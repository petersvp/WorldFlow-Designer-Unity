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
            public MeshFilter filter;
            public MeshRenderer renderer;
            public Mesh authored;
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
        [NonSerialized] Dictionary<Vector3Int,ChunkView> chunkLookup;
        [NonSerialized] HashSet<Vector3Int> activeKeys;
        [NonSerialized] bool temporaryRoot, chunksHidden, restoreRootMesh;

#if UNITY_EDITOR
        public static Action<TerrainFieldObject,Camera,bool> ScheduleBake;
        public static Action<TerrainFieldObject> CancelBake;
        public float BakeProgress => chunkGenerator == null ? 0 : (float)chunkGenerator.completed/Math.Max(1,chunkGenerator.scheduled);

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

        void ReloadChunkBakes()
        {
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
            var timer = trace ? System.Diagnostics.Stopwatch.StartNew() : null;
            bool playing = Application.IsPlaying(gameObject);
            if (!playing && localized && !(dirtyRegions?.Count>0)) yield break;
            if (meshRoot != null && meshRoot.parent != transform)
                throw new InvalidOperationException("The generated [Meshes] root was moved outside its terrain.");
            if (meshRoot == null && transform.Find(MeshRootName) != null)
                throw new InvalidOperationException("An unrelated [Meshes] child already occupies the terrain output path.");
            if (!playing || chunkLookup == null)
            {
                if (!playing) chunkViews.RemoveAll(view=>view.filter==null || view.renderer==null);
                chunkLookup ??= new();
                chunkLookup.Clear();
                foreach (var view in chunkViews)
                    if (view.filter != null && view.renderer != null)
                        chunkLookup.Add(view.key,view);
            }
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
                bool full = playing ? chunkGenerator.FullChunkBake : !localized;
                if (!full && chunkGenerator.RebuiltCount == 0) { finished = true; yield break; }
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
                    if (mesh == null)
                    {
                        // Full bakes retire missing keys below. Local erasure
                        // must also clear any previous geometry at this key.
                        if (!full && chunkLookup.TryGetValue(key,out var empty) && empty.filter != null && empty.renderer != null)
                            ApplyChunk(empty,null,playing);
                        return;
                    }
                    if (full) activeKeys.Add(key);
                    if (!chunkLookup.TryGetValue(key,out var view) || view.filter == null || view.renderer == null)
                    {
                        var child = CreateMeshChild(chunkGenerator.ChunkName(key),meshRoot);
                        view = new ChunkView { key = key, temporary = playing };
                        // view.filter = Undo.AddComponent<MeshFilter>(child);
                        // view.renderer = Undo.AddComponent<MeshRenderer>(child);
                        view.filter = child.AddComponent<MeshFilter>();
                        view.renderer = child.AddComponent<MeshRenderer>();
                        chunkViews.Add(view);
                        chunkLookup[key] = view;
                    }
                    view.filter.gameObject.name = chunkGenerator.ChunkName(key);
                    ApplyChunk(view,mesh,playing);
                }))
                {
                    yield return wait;
                    // Check before resuming the readback or worker iterator.
                    if (BakeRootLost) yield break;
                }
                double readMs = (timer?.Elapsed.TotalMilliseconds ?? 0) - start;
                if (full) RetireMissing(playing);
#if UNITY_EDITOR
                if (!playing) UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(gameObject.scene);
#endif
                if (trace)
                {
                    timer.Stop();
                    if (chunkGenerator.DensityBatchCount > 0)
                        Debug.Log($"{chunkGenerator.DensityBatchCount} density batches, {chunkGenerator.NonemptyChunks} nonempty chunks, " +
                            $"{chunkGenerator.BatchDispatchCount} dispatches ({chunkGenerator.BatchSubmitMs:F3} ms submit)",this);
                    // Defer console output until after timing so logging doesn't dominate small bakes.
                    foreach (var call in chunkGenerator.dispatchTimes)
                    {
                        string program = call.program.name;
                        if (program == "UniformGrid") program = "UG";
                        Debug.Log($"{call.ms:F3} ms submit | {program} {call.kernel} ({call.groups} groups)", this);
                    }
                    Debug.Log($"{generateMs:F3} ms Generate", this);
                    const int MaxChunkLogs = 32;
                    if (chunkGenerator.adaptiveCounts.Count>MaxChunkLogs)
                        Debug.Log($"{chunkGenerator.adaptiveCounts.Count} adaptive chunks, {chunkGenerator.adaptiveCounts.FindAll(c=>c.indices==0).Count} empty",this);
                    else foreach (var chunk in chunkGenerator.adaptiveCounts)
                        Debug.Log($"C{chunk.key} GPU output {chunk.indices} indices", this);
                    Debug.Log($"{readMs:F3} ms ReadChunks ({chunkGenerator.RebuiltCount} chunks, includes GPU wait)", this);
                    Debug.Log($"{timer.Elapsed.TotalMilliseconds:F3} ms Bake total", this);
                }
                finished = true;
            }
            finally
            {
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
                if (finished && !playing) lastEditorRebuiltCount = chunkGenerator.RebuiltCount;
                if (!finished || !playing)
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

        bool RefreshSurface(Vector3Int key,Color[] pixels,Bounds box)
        {
            if (!chunkLookup.TryGetValue(key,out var view) || !view.fixedSurface ||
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
            return true;
        }

        void ApplyChunk(ChunkView view, Mesh mesh, bool playing)
        {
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
                if (view.displacement!=null) DestroyImmediate(view.displacement);
#if UNITY_EDITOR
                if (view.generatedHere && view.authored!=null && view.filter.sharedMesh==view.authored &&
                    !EditorUtility.IsPersistent(view.authored) && view.authored!=mesh)
                {
                    view.filter.sharedMesh=null;
                    DestroyImmediate(view.authored);
                }
                view.generatedHere=mesh!=null;
#endif
                view.displacement=null;
                view.fixedSurface=mesh!=null && chunkGenerator.fixedSurface;
                view.authored=mesh;
            }
#if UNITY_EDITOR
            ++SurfaceRevision;
#endif
            view.renderer.ResetLocalBounds();
            view.filter.sharedMesh = mesh;
            GeneratedMeshCollider.Bind(view.filter,mesh);
            if (mesh == null) return;
            if (commonSettings.materialMode == MeshingMaterialMode.MaterialSlots)
                view.renderer.sharedMaterials = commonSettings.materials.ToArray();
            else if (commonSettings.materials.Count > 0)
                view.renderer.sharedMaterials = new[] { commonSettings.materials[0] };
            TerrainMesher.BindBaked(view.renderer,commonSettings);
        }

        void RetireMissing(bool playing)
        {
            for (int i=chunkViews.Count-1; i>=0; --i)
            {
                var view = chunkViews[i];
                if (view.filter == null || view.renderer == null) { chunkViews.RemoveAt(i); continue; }
                if (activeKeys.Contains(view.key)) continue;
                if (view.filter.sharedMesh != null) ApplyChunk(view,null,playing);
                if (playing && !view.temporary) continue;
                RemoveTemporaryChild(view,playing);
                chunkLookup.Remove(view.key);
                chunkViews.RemoveAt(i);
            }
        }

        bool RemoveTemporaryChild(ChunkView view, bool playing)
        {
            if (meshRoot == null || view.filter == null || view.filter.transform.parent != meshRoot ||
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
#if UNITY_EDITOR
            liveEditing=false;
            ReleasePreview();
            CancelBake?.Invoke(this);
            Undo.undoRedoPerformed -= ReloadChunkBakes;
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
                    if (RemoveTemporaryChild(view,true)) ++retiring;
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
