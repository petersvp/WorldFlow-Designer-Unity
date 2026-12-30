using System;
using System.Collections.Generic;
using PiDev.WorldFlow.Core;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace PiDev.WorldFlow.Terrain
{
    public abstract partial class TerrainFieldObject
    {
        const string MeshRootName = "[Meshes]";
        // Generated chunks are disposable bake results. Keep their changes out of Undo.
        // const string BakeAction = "Bake Terrain Chunks";

        // Only references recorded by the owner are managed. Names are for the
        // hierarchy, never evidence that a GameObject or a borrowed mesh is ours.
        [Serializable]
        class ChunkView
        {
            public Vector3Int key;
            public int division=1;
            public MeshFilter filter;
            public MeshRenderer renderer;
            public Mesh authored;
            public Color32[] baseColors;
            public Texture2D displacement;
            public Bounds displacedBounds;
            [NonSerialized] public bool fixedSurface, generatedHere;
            [NonSerialized] public Mesh runtime;
            [NonSerialized] public bool temporary, hidden, overridden;
            [NonSerialized] public Material[] originalMaterials;
        }

        [SerializeField, HideInInspector] Transform meshRoot;
        [NonSerialized] Transform activeBakeRoot;
        [NonSerialized] bool publishingChunks;
        public bool BakeRootLost => publishingChunks &&
            (activeBakeRoot==null || activeBakeRoot!=meshRoot || activeBakeRoot.parent!=transform);
        [SerializeField, HideInInspector] List<ChunkView> chunkViews = new();
        [NonSerialized] TerrainMesher chunkGenerator;
        [NonSerialized] bool retainStrokeBuffers;
        [NonSerialized] Dictionary<(Vector3Int,int),ChunkView> chunkLookup;
        [NonSerialized] HashSet<ChunkView> activeKeys;
        [NonSerialized] readonly Dictionary<Vector3Int,List<ChunkView>> sections=new();
        [NonSerialized] bool temporaryRoot, chunksHidden, restoreRootMesh;

#if UNITY_EDITOR
        public static Action<TerrainFieldObject,Camera,bool> ScheduleBake;
        public static Action<TerrainFieldObject> CancelBake;
        public void SetStrokeActive(bool active)
        {
            retainStrokeBuffers=active && VolumeSettings!=null;
            if (!retainStrokeBuffers)
            {
                strokeGenerator?.Dispose();
                strokeGenerator=null;
            }
            if (retainStrokeBuffers || publishingChunks || Application.IsPlaying(gameObject)) return;
            chunkGenerator?.Dispose();
            chunkGenerator=null;
        }
        public void DeleteGeneratedMeshes()
        {
            if (meshRoot==null || meshRoot.parent!=transform || Application.IsPlaying(gameObject)) return;
            foreach (var view in chunkViews)
                if (view.filter!=null && view.filter.transform.IsChildOf(meshRoot))
                    ReleaseGeneratedMesh(view,null);
            DestroyImmediate(meshRoot.gameObject);
            meshRoot=null;
            ClearMcStroke();
            CancelBake?.Invoke(this);
            SetStrokeActive(false);
            dirtyRegions=null;
            editFocus=null;
            chunkLookup=null;
            sections.Clear();
            chunkViews.RemoveAll(view=>view.filter==null);
            EditorUtility.SetDirty(this);
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(gameObject.scene);
            ++SurfaceRevision;
        }
        public float BakeProgress => chunkGenerator == null ? 0 : (float)chunkGenerator.completed/Math.Max(1,chunkGenerator.scheduled);
        public int AppliedChunkCount { get; private set; }

        [NonSerialized] TerrainMesher preview;
        [NonSerialized] Vector3 previewOrigin;
        [NonSerialized] bool previewDirty;
        [NonSerialized] bool liveEditing;
        public void SetLiveEditing(bool active)
        {
            liveEditing=active;
            if (active) return;
            ReleasePreview();
            if (requested || dirtyRegions?.Count>0) QueueEditorChunkBake();
        }

        public void ReleasePreview()
        {
            preview?.Dispose();
            preview=null;
        }

        public void DrawPreview(Camera camera)
        {
            var position=ResolveOrigin(camera);
            if (preview==null || previewDirty || !previewOrigin.Equals(position))
            {
                bool scroll=preview!=null && !previewDirty;
                preview ??= new TerrainMesher { scenePreview=true };
                preview.Generate(this,position,null,scroll);
                preview.PrepareDraw(commonSettings);
                previewOrigin=position;
                previewDirty=false;
            }
            preview.Draw(this,camera);
        }

        public int SurfaceRevision { get; private set; }

        public void CollectSculptHits(Ray ray,List<(float entry,MeshFilter filter)> candidates)
        {
            candidates.Clear();
            foreach (var view in chunkViews)
            {
                var renderer=view.renderer;
                if (renderer==null || !renderer.enabled || renderer.forceRenderingOff ||
                    !renderer.gameObject.activeInHierarchy || view.filter==null) continue;
                if (renderer.bounds.IntersectRay(ray,out float entry))
                    candidates.Add((Mathf.Max(0,entry),view.filter));
            }
            candidates.Sort((a,b)=>a.entry.CompareTo(b.entry));
        }

        public IEnumerable<(Mesh mesh,Texture2D displacement)> PreviewSources(Vector3 p,float radius)
        {
            foreach (var view in chunkViews)
            {
                if (view.filter==null || view.authored==null || view.filter.sharedMesh!=view.authored ||
                    !view.authored.isReadable) continue;
                var box=view.displacement!=null ? view.displacedBounds : view.authored.bounds;
                if (box.min.x>p.x+radius || box.max.x<p.x-radius ||
                    box.min.z>p.z+radius || box.max.z<p.z-radius) continue;
                yield return (view.authored,view.displacement);
            }
        }

        public void HidePreviewSources(List<MeshRenderer> hidden)
        {
            foreach (var view in chunkViews)
                if (view.renderer!=null && !view.renderer.forceRenderingOff)
                {
                    hidden.Add(view.renderer);
                    view.renderer.forceRenderingOff=true;
                }
        }

        void ReloadChunkBakes(in UndoRedoInfo info)
        {
            if (info.undoName==SculptVolume.StrokeUndoName) return;
            if (Application.IsPlaying(gameObject)) return;
            ReleasePreview();
            CancelBake?.Invoke(this);
            chunkGenerator?.Dispose();
            chunkGenerator = null;
            BindChunkBakes();
        }
#endif
        void QueueEditorChunkBake()
        {
#if UNITY_EDITOR
            previewDirty=true;
            if (liveEditing) { UnityEditor.SceneView.RepaintAll(); return; }
            if (!Application.IsPlaying(gameObject) && isActiveAndEnabled)
                ScheduleBake?.Invoke(this,null,false);
#endif
        }

        void BindChunkBakes()
        {
            foreach (var view in chunkViews)
                if (view.renderer != null && view.filter != null && view.filter.sharedMesh != null)
                {
                    TerrainMesher.BindBaked(view.renderer,commonSettings,view.displacement);
                    GeneratedMeshCollider.Bind(view.filter,view.filter.sharedMesh);
                    if (view.displacement!=null) view.renderer.localBounds=view.displacedBounds;
                }
        }

        void HideChunkBakes()
        {
            if (chunksHidden) return;
            foreach (var view in chunkViews)
            {
                if (view.renderer == null || view.renderer.forceRenderingOff) continue;
                view.renderer.forceRenderingOff = true;
                view.hidden = true;
            }
            chunksHidden = true;
            chunkGenerator?.Dispose();
            chunkGenerator = null;
        }

        void ShowChunkBakes()
        {
            if (!chunksHidden) return;
            foreach (var view in chunkViews)
            {
                if (view.hidden && view.renderer != null) view.renderer.forceRenderingOff = false;
                view.hidden = false;
            }
            chunksHidden = false;
        }

        GameObject CreateMeshChild(string label, Transform parent)
        {
            if (parent==null || BakeRootLost) throw new OperationCanceledException("Terrain mesh parent removed.");
            var child = new GameObject(label) { layer = gameObject.layer };
            child.transform.SetParent(parent,false);
            // Undo.RegisterCreatedObjectUndo(child,BakeAction);
            return child;
        }

        void BakeChunkFilters(Camera camera, bool localized)
        {
#if UNITY_EDITOR
            if (!Application.IsPlaying(gameObject))
            {
                if (!localized || !(dirtyRegions?.Count>0)) return;
                ScheduleBake?.Invoke(this,camera,false);
                return;
            }
#endif
            TerrainMesher.Finish(BakeSteps(camera,localized,false,false));
        }

        public IEnumerable<int> BakeSteps(Camera camera,bool localized,bool trace,bool deferred,ChunkDebug.DispatchLog dispatchLog=null)
        {
            AppliedChunkCount=0;
#if UNITY_EDITOR
            int bakeEpoch=previewEpoch;
#endif
            using var bakeTrace=new BakeTrace($"{name}#{GetInstanceID()} localized={localized} deferred={deferred} dirty={dirtyRegions?.Count ?? 0} views={chunkViews.Count}");
            var timer = trace ? System.Diagnostics.Stopwatch.StartNew() : null;
            bool playing = Application.IsPlaying(gameObject);
            if (!playing && localized && !(dirtyRegions?.Count>0)) { bakeTrace.Result("no dirty regions"); yield break; }
            if (meshRoot != null && meshRoot.parent != transform)
                throw new InvalidOperationException("The generated [Meshes] root was moved outside its terrain.");
            if (meshRoot == null && transform.Find(MeshRootName) != null)
                throw new InvalidOperationException("An unrelated [Meshes] child already occupies the terrain output path.");
            if (!playing || chunkLookup == null) IndexChunkViews(playing);
            if (ready)
            {
                resident?.Dispose();
                resident = null;
                ready = false;
                RestoreBake();
            }
            chunkGenerator ??= new TerrainMesher(baking:true,chunkBake:true);
            var log=dispatchLog ?? (ChunkDebug.Enabled ? new ChunkDebug.DispatchLog() : null);
            chunkGenerator.dispatchLog=log;
            var regions = localized && (!playing || (!requested && meshRoot!=null)) ? dirtyRegions : null;
            dirtyRegions = null;
            requested = false;
            bool finished = false;
            try
            {
                chunkGenerator.deferred = deferred;
                chunkGenerator.refreshSurface = playing ? null : RefreshSurface;
                chunkGenerator.ConfigureView(this,camera,regions);
                if (editFocus.HasValue) chunkGenerator.brush=editFocus;
                editFocus=null;
                if (trace)
                {
                    chunkGenerator.dispatchTimes = new();
                    chunkGenerator.adaptiveCounts = new();
                }
                double start = timer?.Elapsed.TotalMilliseconds ?? 0;
                chunkGenerator.Generate(this,ResolveOrigin(camera),regions);
                double generateMs = (timer?.Elapsed.TotalMilliseconds ?? 0) - start;
                bool full = chunkGenerator.strictEmptyMask || (playing ? chunkGenerator.FullChunkBake : !localized);
                if (!full) ClearExcluded(chunkGenerator,playing);
                if (!full && chunkGenerator.RebuiltCount == 0) { finished=true; bakeTrace.Result("no affected chunks"); yield break; }
                // Undo.RegisterCompleteObjectUndo(this,BakeAction);
                if (meshRoot == null)
                {
                    meshRoot = CreateMeshChild(MeshRootName,transform).transform;
                    temporaryRoot = playing;
                }
                activeBakeRoot=meshRoot;
                publishingChunks=true;
                // Migrate only a previous bake tracked by this component. Never
                // clear an unrelated MeshFilter on the terrain or its children.
                if (bakedMesh != null && TryGetComponent<MeshFilter>(out var old) && old.sharedMesh == bakedMesh)
                {
                    // Undo.RecordObject(old,BakeAction);
                    old.sharedMesh = null;
                    GeneratedMeshCollider.Bind(old,null);
                    restoreRootMesh = playing;
                    if (!playing) bakedMesh = null;
                }
                if (full)
                {
                    activeKeys ??= new();
                    activeKeys.Clear();
                }
                start = timer?.Elapsed.TotalMilliseconds ?? 0;
                foreach (var wait in chunkGenerator.ReadChunks(commonSettings,(key,mesh) =>
                {
                    if (BakeRootLost)
                    {
                        if (mesh!=null)
                        {
                            if (playing) Destroy(mesh); else DestroyImmediate(mesh);
                        }
                        throw new OperationCanceledException("Terrain mesh parent removed.");
                    }
                    if (mesh != null && mesh.vertexCount == 0)
                    {
                        if (playing) Destroy(mesh);
                        else DestroyImmediate(mesh);
                        mesh = null;
                    }
                    int division=chunkGenerator.Subdivision;
                    var logical=LogicalKey(key,division);
#if UNITY_EDITOR
                    if (!playing && strokeMeshes.TryGetValue(logical,out var previewMesh))
                    {
                        if (previewMesh.epoch>bakeEpoch)
                        {
                            if (mesh!=null) DestroyImmediate(mesh);
                            if (full && chunkLookup.TryGetValue((key,division),out var retained)) activeKeys.Add(retained);
                            return;
                        }
                        strokeMeshes.Remove(logical);
                        previewMesh.Dispose();
                    }
#endif
                    if (VolumeSettings!=null) RetireSections(logical,division,playing);
                    if (division>1 && chunkLookup.TryGetValue((logical,1),out var previous) &&
                        previous.filter!=null && previous.filter.sharedMesh!=null)
                        ApplyChunk(previous,null,playing);
                    if (mesh == null)
                    {
                        // Full bakes retire missing keys below. Local erasure
                        // must also clear any previous geometry at this key.
                        if (!full && chunkLookup.TryGetValue((key,division),out var empty) && empty.filter != null && empty.renderer != null)
                            ApplyChunk(empty,null,playing);
                        return;
                    }
                    Transform parent=meshRoot;
                    if (division>1)
                    {
                        var container=GetView(logical,1,meshRoot,playing);
                        if (full) activeKeys.Add(container);
                        parent=container.filter.transform;
                    }
                    var view=GetView(key,division,parent,playing);
                    if (full) activeKeys.Add(view);
                    view.filter.gameObject.name = chunkGenerator.ChunkName(key);
                    ApplyChunk(view,mesh,playing);
                }))
                {
                    yield return wait;
                    // Check before resuming the readback or worker iterator.
                    if (BakeRootLost) { bakeTrace.Result("root lost"); yield break; }
                }
                double readMs = (timer?.Elapsed.TotalMilliseconds ?? 0) - start;
                if (full) RetireMissing(playing);
#if UNITY_EDITOR
                if (full && !playing && bakeEpoch==previewEpoch && HasMcPreview) ClearMcStroke();
                if (!playing) UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(gameObject.scene);
#endif
                if (trace)
                {
                    timer.Stop();
                    if (chunkGenerator.DensityBatchCount > 0)
                        BakeTrace.Write($"{chunkGenerator.DensityBatchCount} density batches, {chunkGenerator.NonemptyChunks} nonempty chunks, " +
                            $"{chunkGenerator.BatchDispatchCount} dispatches ({chunkGenerator.BatchSubmitMs:F3} ms submit)",this);
                    // Defer console output until after timing so logging doesn't dominate small bakes.
                    foreach (var call in chunkGenerator.dispatchTimes)
                    {
                        string program = call.program.name;
                        if (program == "UniformGrid") program = "UG";
                        BakeTrace.Write($"{call.ms:F3} ms submit | {program} {call.kernel} ({call.groups} groups)", this);
                    }
                    BakeTrace.Write($"{generateMs:F3} ms Generate", this);
                    const int MaxChunkLogs = 32;
                    if (chunkGenerator.adaptiveCounts.Count>MaxChunkLogs)
                        BakeTrace.Write($"{chunkGenerator.adaptiveCounts.Count} adaptive chunks, {chunkGenerator.adaptiveCounts.FindAll(c=>c.indices==0).Count} empty",this);
                    else foreach (var chunk in chunkGenerator.adaptiveCounts)
                        BakeTrace.Write($"C{chunk.key} GPU output {chunk.indices} indices", this);
                    BakeTrace.Write($"{readMs:F3} ms ReadChunks ({chunkGenerator.RebuiltCount} chunks, includes GPU wait)", this);
                    BakeTrace.Write($"{timer.Elapsed.TotalMilliseconds:F3} ms Bake total", this);
                }
                bakeTrace.Result($"full={full} rebuilt={chunkGenerator.RebuiltCount} views={chunkViews.Count}");
                finished = true;
            }
            finally
            {
#if UNITY_EDITOR
                if (BakeRootLost || (!finished && bakeEpoch==previewEpoch && !retainStrokeBuffers)) ClearMcStroke();
#endif
                if (BakeRootLost)
                {
                    dirtyRegions=null;
                    editFocus=null;
                    chunkViews.RemoveAll(view=>view.filter==null || view.renderer==null);
                }
                publishingChunks=false;
                activeBakeRoot=null;
                if (chunkGenerator!=null) chunkGenerator.dispatchLog=null;
                if (dispatchLog==null && log!=null) ChunkDebug.Log(this,$"Mesher submitted {log}");
                BakeTrace.Memory($"Bake cleanup finished={finished} retain={retainStrokeBuffers} views={chunkViews.Count}");
                if (finished && !playing) lastEditorRebuiltCount = chunkGenerator.RebuiltCount;
                if (!finished || (!playing && !retainStrokeBuffers))
                {
                    chunkGenerator?.Dispose();
                    chunkGenerator = null;
                    chunkLookup = null;
                    activeKeys = null;
                    if (playing) requested = true;
                }
                if (trace && chunkGenerator != null)
                {
                    chunkGenerator.dispatchTimes = null;
                    chunkGenerator.adaptiveCounts = null;
                }
                submittedFrame = Time.frameCount;

            }
        }

        void IndexChunkViews(bool playing)
        {
            if (!playing) chunkViews.RemoveAll(view=>view.filter==null || view.renderer==null);
            chunkLookup ??= new();
            chunkLookup.Clear();
            sections.Clear();
            foreach (var view in chunkViews)
                if (view.filter!=null && view.renderer!=null)
                {
                    view.division=Math.Max(1,view.division);
                    chunkLookup[(view.key,view.division)]=view;
                    if (view.division>1) TrackSection(view);
                }
        }

        static Vector3Int LogicalKey(Vector3Int key,int division)
        {
            int Floor(int value)=>value/division-(value%division<0 ? 1 : 0);
            return new Vector3Int(Floor(key.x),Floor(key.y),Floor(key.z));
        }

        internal bool ChangingSectionLayout(Vector3Int logical,int division)
        {
            if (sections.TryGetValue(logical,out var parts) && parts.Exists(part=>part.division!=division)) return true;
            return division>1 && chunkLookup!=null && chunkLookup.TryGetValue((logical,1),out var whole) &&
                whole.filter!=null && whole.filter.sharedMesh!=null;
        }

        void TrackSection(ChunkView view)
        {
            var parent=LogicalKey(view.key,view.division);
            if (!sections.TryGetValue(parent,out var list)) sections[parent]=list=new();
            list.Add(view);
        }

        void ClearExcluded(TerrainMesher generator,bool playing)
        {
            if (generator.mcExcluded.Count==0) return;
            if (chunkLookup==null) IndexChunkViews(playing);
            foreach (var key in generator.mcExcluded)
            {
#if UNITY_EDITOR
                if (strokeMeshes.Remove(key,out var preview)) preview.Dispose();
#endif
                RetireSections(key,1,playing);
                if (chunkLookup.TryGetValue((key,1),out var view) && view.filter!=null && view.renderer!=null)
                    ApplyChunk(view,null,playing);
            }
        }

        ChunkView GetView(Vector3Int key,int division,Transform parent,bool playing)
        {
            if (chunkLookup.TryGetValue((key,division),out var view) && view.filter!=null && view.renderer!=null)
            {
                if (view.filter.transform.parent!=parent && view.filter.transform.IsChildOf(meshRoot))
                    view.filter.transform.SetParent(parent,false);
                return view;
            }
            string label=division==1 ? $"C({key.x},{key.y},{key.z})" : chunkGenerator.ChunkName(key);
            var child=CreateMeshChild(label,parent);
            child.AddComponent<MeshCollider>();
            view=new ChunkView { key=key,division=division,temporary=playing,
                filter=child.AddComponent<MeshFilter>(),renderer=child.AddComponent<MeshRenderer>() };
            chunkViews.Add(view);
            chunkLookup[(key,division)]=view;
            if (division>1) TrackSection(view);
            return view;
        }

        void RetireSections(Vector3Int logical,int division,bool playing)
        {
            if (!sections.TryGetValue(logical,out var list)) return;
            for (int i=list.Count-1;i>=0;i--)
            {
                var part=list[i];
                if (part.division==division) continue;
                if (part.filter!=null && part.filter.sharedMesh!=null) ApplyChunk(part,null,playing);
                if (playing && !part.temporary) continue;
                RemoveTemporaryChild(part,playing);
                chunkLookup.Remove((part.key,part.division));
                chunkViews.Remove(part);
                list.RemoveAt(i);
            }
            if (list.Count==0) sections.Remove(logical);
        }

        bool RefreshSurface(Vector3Int key,Color[] pixels,Bounds box)
        {
            if (!chunkLookup.TryGetValue((key,1),out var view) || !view.fixedSurface ||
                view.filter==null || view.renderer==null || view.authored==null || view.filter.sharedMesh!=view.authored ||
                view.authored.vertexCount!=chunkGenerator.CurrentVertexCount) return false;
            // Shader-only height updates cannot move a cooked physics surface.
            // Let the normal chunk path replace both meshes together.
            if (!view.filter.TryGetComponent<MeshCollider>(out var collider) || collider.enabled) return false;
            const int width = TerrainMesher.MapWidth;
            if (view.displacement==null)
                view.displacement=new Texture2D(width,pixels.Length/width,TextureFormat.RGBAFloat,false,true)
                    {name=view.authored.name+" height",filterMode=FilterMode.Point};
            view.displacement.SetPixelData(pixels,0);
            view.displacement.Apply(false);
#if UNITY_EDITOR
            ++SurfaceRevision;
#endif
            view.displacedBounds=box;
            view.renderer.localBounds=box;
            TerrainMesher.BindBaked(view.renderer,commonSettings,view.displacement);
            ++AppliedChunkCount;
            return true;
        }

        internal bool DirectPaint => !Application.IsPlaying(gameObject) &&
            (VolumeSettings==null || VolumeSettings.colorBoundaries==PiDev.TileVox.Meshing.TerrainBoundaryMode.None);

        readonly List<CanvasLayer> paintLayers=new();
        readonly List<(SculptVolume paint,Matrix4x4 grid,float alpha)> tints=new();
        readonly List<Vector3> paintVertices=new();
        readonly List<Color32> paintColors=new();

        void CollectTintLayers()
        {
            tints.Clear();
            GetComponentsInChildren(false,paintLayers);
            for (int i=paintLayers.Count-1;i>=0;i--)
            {
                var layer=paintLayers[i];
                if (!layer.isActiveAndEnabled || !layer.isEnabled || layer.GetComponentInParent<CanvasObject>()!=this) continue;
                switch (layer)
                {
                    case HeightfieldPaintLayer h when this is HeightfieldObject: Add(h.paint,h.alpha); break;
                    case PaintDensityFieldLayer d when this is DensityFieldObject: Add(d.paint,d.alpha); break;
                    case PaintHermiteLayer c when this is DualContouringObject: Add(c.paint,c.alpha); break;
                }
                void Add(SculptVolume paint,float alpha)
                {
                    if (alpha>0 && paint.HasColor)
                        tints.Add((paint,paint.ToGrid*layer.transform.worldToLocalMatrix*transform.localToWorldMatrix,alpha));
                }
            }
        }

        // Keep the untinted result so erasing and Undo never compound a previous stroke.
        void TintChunk(ChunkView view,Bounds? region=null)
        {
            var mesh=view.authored;
            var local=transform.worldToLocalMatrix*view.filter.transform.localToWorldMatrix;
            mesh.GetVertices(paintVertices);
            mesh.GetColors(paintColors);
            while (paintColors.Count<mesh.vertexCount) paintColors.Add(Color.white);
            if (view.baseColors==null || view.baseColors.Length!=paintColors.Count) view.baseColors=paintColors.ToArray();
            for (int i=0;i<paintVertices.Count;i++)
            {
                var p=local.MultiplyPoint3x4(paintVertices[i]);
                if (region.HasValue && !region.Value.Contains(p)) continue;
                Color c=view.baseColors[i];
                var rgb=new Vector3(c.r,c.g,c.b);
                foreach (var tint in tints)
                    rgb=tint.paint.Tint(tint.grid.MultiplyPoint3x4(p),rgb,tint.alpha);
                paintColors[i]=new Color(rgb.x,rgb.y,rgb.z,c.a);
            }
            mesh.SetColors(paintColors);
#if UNITY_EDITOR
            EditorUtility.SetDirty(mesh);
#endif
        }

        public bool UpdatePaintColors(Bounds region)
        {
            if (!DirectPaint || meshRoot==null || chunkViews.Count==0) return false;
            if (VolumeSettings==null)
            {
                var extent=region.extents;
                extent.y=float.MaxValue;
                region.extents=extent;
            }
            CollectTintLayers();
            foreach (var view in chunkViews)
            {
                var mesh=view.authored;
                if (mesh==null || view.filter==null || view.filter.sharedMesh!=mesh) continue;
                var bounds=mesh.bounds;
                bounds.center=transform.InverseTransformPoint(view.filter.transform.TransformPoint(bounds.center));
                if (!region.Intersects(bounds)) continue;
                if (!mesh.isReadable) return false;
#if UNITY_EDITOR
                if (EditorUtility.IsPersistent(mesh)) return false;
#endif
                TintChunk(view,region);
            }
#if UNITY_EDITOR
            EditorUtility.SetDirty(this);
#endif
            return true;
        }

        void ReleaseGeneratedMesh(ChunkView view, Mesh replacement)
        {
            if (view.displacement!=null) DestroyImmediate(view.displacement);
            view.displacement=null;
#if UNITY_EDITOR
            if (view.generatedHere && view.authored!=null && view.filter.sharedMesh==view.authored &&
                !EditorUtility.IsPersistent(view.authored) && view.authored!=replacement)
            {
                view.filter.sharedMesh=null;
                DestroyImmediate(view.authored);
            }
#endif
        }

        void ApplyChunk(ChunkView view, Mesh mesh, bool playing)
        {
            bool changed=mesh!=null || view.filter.sharedMesh!=null;
            using var publication=new BakeTrace($"{name} key={view.key} division={view.division} vertices={(mesh!=null?mesh.vertexCount:0)} playing={playing}");
            // if (mesh != null) Undo.RegisterCreatedObjectUndo(mesh,BakeAction);
            // Undo.RecordObjects(new UnityEngine.Object[] { view.filter,view.renderer },BakeAction);
            if (playing)
            {
                if (!view.overridden && !view.temporary) view.originalMaterials = view.renderer.sharedMaterials;
                view.overridden = true;
                if (view.runtime != null) Destroy(view.runtime);
                view.runtime = mesh;
            }
            else
            {
                ReleaseGeneratedMesh(view,mesh);
#if UNITY_EDITOR
                view.generatedHere=mesh!=null;
#endif
                view.fixedSurface=mesh!=null && chunkGenerator!=null && chunkGenerator.fixedSurface;
                view.authored=mesh;
                view.baseColors=null;
                if (mesh!=null && DirectPaint)
                {
                    CollectTintLayers();
                    if (tints.Count!=0) TintChunk(view);
                }
            }
#if UNITY_EDITOR
            ++SurfaceRevision;
#endif
            view.renderer.ResetLocalBounds();
            view.filter.sharedMesh = mesh;
            BakeTrace.Log($"Binding collider {view.key}");
            GeneratedMeshCollider.Bind(view.filter,mesh);
            if (changed) ++AppliedChunkCount;
            if (mesh == null) { publication.Result($"cleared {view.key}"); return; }
            if (commonSettings.materialMode == MeshingMaterialMode.MaterialSlots)
                view.renderer.sharedMaterials = commonSettings.materials.ToArray();
            else if (commonSettings.materials.Count > 0)
                view.renderer.sharedMaterials = new[] { commonSettings.materials[0] };
            TerrainMesher.BindBaked(view.renderer,commonSettings);
            publication.Result($"published {view.key} views={chunkViews.Count}");
        }

        void RetireMissing(bool playing)
        {
            for (int i=chunkViews.Count-1; i>=0; --i)
            {
                var view = chunkViews[i];
                if (view.filter == null || view.renderer == null) { chunkViews.RemoveAt(i); continue; }
                if (activeKeys.Contains(view)) continue;
                if (view.filter.sharedMesh != null) ApplyChunk(view,null,playing);
                if (playing && !view.temporary) continue;
                RemoveTemporaryChild(view,playing);
                if (chunkLookup.TryGetValue((view.key,view.division),out var current) && current==view)
                    chunkLookup.Remove((view.key,view.division));
                chunkViews.RemoveAt(i);
            }
        }

        bool RemoveTemporaryChild(ChunkView view, bool playing)
        {
            if (meshRoot == null || view.filter == null || !view.filter.transform.IsChildOf(meshRoot) || view.filter.transform==meshRoot ||
                view.filter.sharedMesh != null || view.renderer == null || view.renderer.gameObject != view.filter.gameObject) return false;
            GameObject child = view.filter.gameObject;
            const int baseComponents = 3; // Transform, MeshFilter, MeshRenderer
            int generatedComponents=baseComponents+(child.TryGetComponent<MeshCollider>(out _)?1:0);
            if (child.transform.childCount != 0 || child.GetComponents<Component>().Length != generatedComponents) return false;
#if UNITY_EDITOR
            // Undo.DestroyObjectImmediate(child);
            if (!playing) { DestroyImmediate(child); return true; }
#endif
            Destroy(child);
            return true;
        }

        void ReleaseChunkBakes()
        {
            retainStrokeBuffers=false;
#if UNITY_EDITOR
            liveEditing=false;
            ClearMcStroke();
            ReleasePreview();
            CancelBake?.Invoke(this);
            Undo.undoRedoEvent -= ReloadChunkBakes;
#endif
            chunkGenerator?.Dispose();
            chunkGenerator = null;
            chunkLookup = null;
            int retiring = 0;
            for (int i=chunkViews.Count-1; i>=0; --i)
            {
                var view = chunkViews[i];
                if (!view.overridden) continue;
                if (view.filter != null && view.filter.sharedMesh == view.runtime)
                {
                    view.filter.sharedMesh = view.authored;
                    GeneratedMeshCollider.Bind(view.filter,view.authored);
                }
                if (view.runtime != null) Destroy(view.runtime);
                view.runtime = null;
                view.overridden = false;
                if (view.temporary)
                {
                    if (RemoveTemporaryChild(view,true) && view.division==1) ++retiring;
                    chunkViews.RemoveAt(i);
                }
                else if (view.renderer != null)
                {
                    view.renderer.sharedMaterials = view.originalMaterials;
                    view.originalMaterials = null;
                    TerrainMesher.BindBaked(view.renderer,commonSettings,view.displacement);
                    if (view.displacement!=null) view.renderer.localBounds=view.displacedBounds;
                }
            }
            if (temporaryRoot && meshRoot != null && meshRoot.parent == transform &&
                meshRoot.childCount == retiring && meshRoot.GetComponents<Component>().Length == 1)
            {
                meshRoot.name = "[Retiring Meshes]";
                Destroy(meshRoot.gameObject);
                meshRoot = null;
                temporaryRoot = false;
            }
            if (restoreRootMesh && bakedMesh != null && TryGetComponent<MeshFilter>(out var old) &&
                old.sharedMesh == null)
            {
                old.sharedMesh = bakedMesh;
                GeneratedMeshCollider.Bind(old,bakedMesh);
            }
            restoreRootMesh = false;
        }
    }
}
