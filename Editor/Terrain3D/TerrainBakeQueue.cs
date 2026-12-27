using System;
using System.Collections.Generic;
using PiDev.WorldFlow.Core;
using PiDev.WorldFlow.Noise.Graph;
using PiDev.WorldFlow.Terrain;
using UnityEditor;
using UnityEngine;
using PiDev.WorldFlow.TileVox;
using Object = UnityEngine.Object;

namespace PiDev.WorldFlow.Editor
{
    [InitializeOnLoad]
    static class TerrainBakeQueue
    {
        const double EditDelay = 0.12;
        const double FrameBudget = 0.005;
        const double CameraDelay = 0.25;
        class Request
        {
            public TerrainFieldObject owner;
            public Camera camera;
            public bool trace;
            public double due;
        }
        static readonly List<Request> pending = new();
        static readonly Dictionary<CanvasLayer,Bounds> footprints = new();
        static readonly Dictionary<HeightfieldObject,(Vector3 position,Quaternion rotation,Matrix4x4 projection)> views = new();
        static readonly HashSet<HeightfieldObject> tracked = new();
        static Request current;
        static IEnumerator<int> steps;
        static int progress = -1;
        static bool cancel;

        static TerrainBakeQueue()
        {
            TerrainFieldObject.ScheduleBake = Enqueue;
            TerrainFieldObject.CancelBake = Cancel;
            Undo.postprocessModifications += Modified;
            ObjectChangeEvents.changesPublished += AssetsChanged;
            Undo.undoRedoPerformed += () => EditorApplication.delayCall += UndoChanged;
            Selection.selectionChanged += TrackSelected;
            SceneView.duringSceneGui += CameraChanged;
            AssemblyReloadEvents.beforeAssemblyReload += Clear;
            EditorApplication.playModeStateChanged += _ => Clear();
            EditorApplication.delayCall += TrackSelected;
        }

        static Camera ActiveCamera()
        {
            if (EditorWindow.focusedWindow != null && EditorWindow.focusedWindow.GetType().Name == "GameView" && Camera.main != null)
                return Camera.main;
            var scene = SceneView.lastActiveSceneView;
            return scene != null ? scene.camera : Camera.main;
        }

        static void Enqueue(TerrainFieldObject owner,Camera camera,bool trace)
        {
            if (owner == null || !owner.isActiveAndEnabled || !owner.isEnabled || EditorUtility.IsPersistent(owner)) return;
            if (Application.IsPlaying(owner.gameObject)) return;
            if (owner is HeightfieldObject height) tracked.Add(height);
            var entry = pending.Find(x=>x.owner == owner);
            if (entry == null) { entry = new Request {owner=owner}; pending.Add(entry); }
            entry.trace |= trace;
            if (camera != null) entry.camera = camera;
            entry.due = EditorApplication.timeSinceStartup + (entry.trace ? 0 : EditDelay);
            pending.Remove(entry);
            pending.Insert(0,entry);
            EditorApplication.update -= Tick;
            EditorApplication.update += Tick;
        }

        static void Stop()
        {
            steps?.Dispose();
            steps = null;
            current = null;
            cancel = false;
            if (progress >= 0) Progress.Remove(progress);
            progress = -1;
        }

        public static void PauseAutomatic(HeightfieldObject height)
        {
            pending.RemoveAll(x=>x.owner==height && !x.trace);
            if (current!=null && current.owner==height && !current.trace) Stop();
        }

        static void Cancel(TerrainFieldObject owner)
        {
            pending.RemoveAll(x=>x.owner == owner);
            if (current != null && current.owner == owner) Stop();
            if (owner is HeightfieldObject h) { views.Remove(h); tracked.Remove(h); }
            foreach (var layer in owner.GetComponentsInChildren<CanvasLayer>(true)) footprints.Remove(layer);
        }

        static readonly Dictionary<TileVoxObject,IEnumerator<int>> tiles = new();

        public static void QueueTiles(TileVoxObject owner)
        {
            if (owner == null || Application.isPlaying || EditorUtility.IsPersistent(owner)) return;
            if (tiles.TryGetValue(owner,out var previous)) previous.Dispose();
            tiles[owner] = owner.BakeChunks(ActiveCamera()).GetEnumerator();
            EditorApplication.update -= Tick;
            EditorApplication.update += Tick;
        }

        static void TickTiles()
        {
            using var it = tiles.GetEnumerator();
            if (!it.MoveNext()) return;
            var pair = it.Current;
            try
            {
                if (pair.Key != null && pair.Key.isActiveAndEnabled && pair.Key.isEnabled && pair.Value.MoveNext()) return;
                if (pair.Key != null) EditorUtility.SetDirty(pair.Key);
            }
            catch (Exception ex) { Debug.LogException(ex,pair.Key); }
            pair.Value.Dispose();
            tiles.Remove(pair.Key);
            SceneView.RepaintAll();
        }

        static void Clear()
        {
            Stop();
            foreach (var task in tiles.Values) task.Dispose();
            tiles.Clear();
            pending.Clear();
            views.Clear();
            tracked.Clear();
            footprints.Clear();
            EditorApplication.update -= Tick;
        }

        static void Tick()
        {
            if (EditorApplication.isCompiling || EditorApplication.isPlayingOrWillChangePlaymode) { Clear(); return; }
            if (tiles.Count>0) TickTiles();
            // A changed layout invalidates pending GPU output. Do not mix
            // descriptors from the old bake with the new layer/settings state.
            if (current!=null && current.owner!=null && current.owner.FullBakeRequested &&
                pending.Exists(x=>x.owner==current.owner && x.due<=EditorApplication.timeSinceStartup)) Stop();
            if (cancel || (current != null && (current.owner == null || !current.owner.isActiveAndEnabled || !current.owner.isEnabled)))
            {
                if (current != null) pending.RemoveAll(x=>x.owner == current.owner);
                Stop();
            }
            double now = EditorApplication.timeSinceStartup;
            try
            {
                if (steps == null)
                {
                    if (pending.Count == 0) { if (tiles.Count==0) EditorApplication.update -= Tick; return; }
                    int i = pending.FindIndex(x=>x.due <= now);
                    if (i < 0) return;
                    current = pending[i];
                    pending.RemoveAt(i);
                    var owner = current.owner;
                    if (owner == null || !owner.isActiveAndEnabled || !owner.isEnabled) { Stop(); return; }
                    var camera = current.camera != null ? current.camera : ActiveCamera();
                    steps = owner.BakeSteps(camera,true,current.trace,true).GetEnumerator();
                    progress = Progress.Start("WorldFlow • "+owner.name,"Preparing terrain");
                    Progress.RegisterCancelCallback(progress,()=>{ cancel=true; return true; });
                }
                bool applied=false;
                do
                {
                    if (!steps.MoveNext()) { Stop(); SceneView.RepaintAll(); return; }
                    if (steps.Current == 0) break;
                    applied=true;
                } while (EditorApplication.timeSinceStartup-now < FrameBudget);
                if (applied)
                {
                    Progress.Report(progress,current.owner.BakeProgress,"Applying terrain chunks");
                    SceneView.RepaintAll();
                }
            }
            catch (Exception ex) { Debug.LogException(ex,current?.owner); Stop(); }
        }

        static Bounds Combined(Bounds a,Bounds b)
        {
            if (a.size==Vector3.zero) return b;
            if (b.size!=Vector3.zero) a.Encapsulate(b);
            return a;
        }

        static bool Footprint(CanvasLayer layer,TerrainFieldObject owner,out Bounds box)
        {
            box = default;
            if (layer is ImageHeightfieldLayer image) box = image.imageBounds;
            else if (layer is HeightfieldPaintLayer paint) box = paint.Footprint();
            else if (layer is PaintDensityFieldLayer sculpt && owner is DensityFieldObject field)
                box=Combined(sculpt.edits.Footprint(field.densityFieldSettings),sculpt.paint.Footprint);
            else if (layer is PaintHermiteLayer constraints && owner is DualContouringObject dc)
                box=Combined(constraints.edits.Footprint(dc.dualContouringSettings),constraints.paint.Footprint);
            else if (layer is HeightmapDensityFieldLayer density) box = density.imageBounds;
            else if (layer is HeightFieldHermiteLayer hermite) box = hermite.imageBounds;
            else return false;
            var m = owner.transform.worldToLocalMatrix * layer.transform.localToWorldMatrix;
            var e = box.extents;
            Vector3 extent = default;
            for (int i=0;i<3;i++)
                extent[i] = Mathf.Abs(m[i,0])*e.x+Mathf.Abs(m[i,1])*e.y+Mathf.Abs(m[i,2])*e.z;
            box = new Bounds(m.MultiplyPoint3x4(box.center),extent*2);
            if (owner is HeightfieldObject || layer is PaintDensityFieldLayer || layer is PaintHermiteLayer) return true;
            if (m.m01 != 0 || m.m21 != 0) return false;
            var volume = owner is DensityFieldObject d ? d.densityFieldSettings.terrainBounds :
                ((DualContouringObject)owner).dualContouringSettings.terrainBounds;
            box.center = new Vector3(box.center.x,volume.center.y,box.center.z);
            box.size = new Vector3(box.size.x,volume.size.y,box.size.z);
            return true;
        }

        public static void TrackStroke(CanvasLayer layer,TerrainFieldObject owner)
        {
            if (Footprint(layer,owner,out var box)) footprints[layer]=box;
        }

        static void TrackSelected()
        {
            if (Selection.activeGameObject == null) return;
            var owner = Selection.activeGameObject.GetComponentInParent<TerrainFieldObject>();
            if (owner == null) return;
            foreach (var layer in owner.GetComponentsInChildren<CanvasLayer>(true))
                if (Footprint(layer,owner,out var box)) footprints[layer]=box;
        }

        static void AssetsChanged(ref ObjectChangeEventStream stream)
        {
            for (int i=0;i<stream.length;i++)
            {
                if (stream.GetEventType(i)!=ObjectChangeKind.ChangeAssetObjectProperties) continue;
                stream.GetChangeAssetObjectPropertiesEvent(i,out var change);
                var asset=EditorUtility.InstanceIDToObject(change.instanceId);
                if (asset is not NFLGraph && asset is not NFLGraphNodeResult && asset is not Texture &&
                    asset is not Material && asset is not PiDev.TileVox.Tile && asset is not PiDev.TileVox.TileMapAsset) continue;
                if (asset is PiDev.TileVox.Tile || asset is PiDev.TileVox.TileMapAsset)
                {
                    foreach (var tilesOwner in Object.FindObjectsByType<TileVoxObject>(FindObjectsSortMode.None))
                        if (tilesOwner.tileMap!=null && (tilesOwner.tileMap==asset ||
                            (asset is PiDev.TileVox.Tile tile && tilesOwner.tileMap.tiles.Contains(tile)))) QueueTiles(tilesOwner);
                    continue;
                }
                foreach (var owner in Object.FindObjectsByType<TerrainFieldObject>(FindObjectsSortMode.None))
                {
                    if (Application.IsPlaying(owner.gameObject) && !owner.commonSettings.terrainIsRuntimeDynamic) continue;
                    if ((asset is Material m && owner.commonSettings.materials.Contains(m)) ||
                        (owner is HeightfieldObject hf && hf.heightfieldSettings.lodMap==asset) ||
                        (owner is DensityFieldObject df && df.densityFieldSettings.resolutionMap==asset) ||
                        (owner is DualContouringObject dc && dc.dualContouringSettings.resolutionMap==asset))
                    {
                        owner.RequestMeshing();
                        continue;
                    }
                    foreach (var layer in owner.GetComponentsInChildren<CanvasLayer>())
                    {
                        bool affected = layer switch
                        {
                            NoiseGraphHeightfieldLayer h => Uses(h.heightMap) || Uses(h.biomeMap),
                            NoiseGraphDensityFieldLayer d => Uses(d.field) || Uses(d.biomeMap),
                            NoiseGraphHermiteLayer c => Uses(c.field) || Uses(c.biomeMap),
                            ImageHeightfieldLayer a => a.heightmap==asset || a.biomeMap==asset,
                            HeightmapDensityFieldLayer b => b.heightmap==asset || b.biomeMap==asset,
                            HeightFieldHermiteLayer v => v.heightmap==asset || v.biomeMap==asset,
                            _ => false
                        };
                        if (!affected) continue;
                        if (Footprint(layer,owner,out var region)) owner.RequestMeshing(region);
                        else owner.RequestMeshing();
                    }
                }
                bool Uses(NFLGraphNodeResult result) => result!=null && (result==asset || result.Graph==asset);
            }
        }

        static void UndoChanged()
        {
            if (Selection.activeGameObject == null) return;
            var owner = Selection.activeGameObject.GetComponentInParent<TerrainFieldObject>();
            if (owner != null) owner.RequestMeshing();
            var tileOwner=Selection.activeGameObject.GetComponentInParent<TileVoxObject>();
            if (tileOwner!=null) QueueTiles(tileOwner);
            TrackSelected();
        }

        static UndoPropertyModification[] Modified(UndoPropertyModification[] changes)
        {
            var handled = new HashSet<Object>();
            foreach (var edit in changes)
            {
                var target = edit.currentValue.target;
                if (target == null || !handled.Add(target)) continue;
                if (target is not Component c)
                {
                    if (target is GameObject go) c = go.transform;
                    else continue;
                }
                if (c is TileVoxObject || c is PaintTileVoxLayer)
                {
                    QueueTiles(c.GetComponentInParent<TileVoxObject>());
                    continue;
                }
                var owner = c.GetComponentInParent<TerrainFieldObject>(true);
                if (owner == null || (Application.IsPlaying(owner.gameObject) && !owner.commonSettings.terrainIsRuntimeDynamic)) continue;
                var layer = c.GetComponent<CanvasLayer>();
                if (c is HeightfieldPaintLayer || c is PaintDensityFieldLayer || c is PaintHermiteLayer)
                {
                    if (edit.currentValue.propertyPath.StartsWith("paint.") || edit.currentValue.propertyPath.StartsWith("edits")) continue;
                }
                if (layer != null && Footprint(layer,owner,out var box))
                {
                    if (footprints.TryGetValue(layer,out var old))
                    {
                        owner.RequestMeshing(old);
                        owner.RequestMeshing(box);
                    }
                    else owner.RequestMeshing();
                    footprints[layer] = box;
                }
                else if (c is TerrainFieldObject || layer != null || c is Volume || c.GetComponent<Volume>()!=null || c == owner.transform)
                    owner.RequestMeshing();
            }
            return changes;
        }

        static void CameraChanged(SceneView scene)
        {
            if (Event.current.type != EventType.Repaint || scene != SceneView.lastActiveSceneView ||
                Application.isPlaying) return;
            if (Selection.activeGameObject!=null)
            {
                var selected=Selection.activeGameObject.GetComponentInParent<HeightfieldObject>();
                if (selected!=null) tracked.Add(selected);
            }
            if (tracked.Count==0) return;
            var camera=ActiveCamera();
            foreach (var owner in tracked) TrackCamera(owner,camera);
        }

        static void TrackCamera(HeightfieldObject height,Camera cam)
        {
            if (height == null || !height.isActiveAndEnabled || !height.isEnabled) return;
            if (TerrainLivePreview.Active(height)) return;
            var h = height.heightfieldSettings;
            if (h.meshingMode != HeightfieldObject.MeshingMode.GeometryClipmaps &&
                h.meshingMode != HeightfieldObject.MeshingMode.UniformGrid) return;
            if (h.domainType == HeightfieldObject.HeightfieldDomainType.Quad && h.meshingMode == HeightfieldObject.MeshingMode.UniformGrid) return;
            var pin = height.commonSettings.meshOriginTransform;
            if (cam == null) return;
            Transform t = pin != null && height.commonSettings.meshOriginMode != MeshingOriginMode.ActiveCamera ? pin : cam.transform;
            var driver=t.GetComponent<Camera>();
            var projection=driver!=null ? driver.projectionMatrix : Matrix4x4.identity;
            bool known = views.TryGetValue(height,out var old);
            if (known && (t.position-old.position).sqrMagnitude < h.meshSampleSpacing*h.meshSampleSpacing &&
                (h.domainType != HeightfieldObject.HeightfieldDomainType.CameraArc || (old.rotation == t.rotation && old.projection==projection))) return;
            views[height] = (t.position,t.rotation,projection);
            if (!known) return;
            height.RequestMeshing();
            var job = pending.Find(x=>x.owner == height);
            if (job != null && !job.trace) job.due = EditorApplication.timeSinceStartup+CameraDelay;
        }
    }
}
