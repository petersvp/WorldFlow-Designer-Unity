using System;
using System.Collections.Generic;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace PiDev.WorldFlow.Terrain
{
    public abstract partial class TerrainFieldObject
    {
        const string MeshRootName = "[Meshes]";
        const string BakeAction = "Bake Terrain Chunks";

        // Only references recorded by the owner are managed. Names are for the
        // hierarchy, never evidence that a GameObject or a borrowed mesh is ours.
        [Serializable]
        class ChunkView
        {
            public Vector3Int key;
            public MeshFilter filter;
            public MeshRenderer renderer;
            public Mesh authored;
            [NonSerialized] public Mesh runtime;
            [NonSerialized] public bool temporary, hidden, overridden;
            [NonSerialized] public Material[] originalMaterials;
        }

        [SerializeField, HideInInspector] Transform meshRoot;
        [SerializeField, HideInInspector] List<ChunkView> chunkViews = new();
        [NonSerialized] TerrainMesher chunkGenerator;
        [NonSerialized] Dictionary<Vector3Int,ChunkView> chunkLookup;
        [NonSerialized] HashSet<Vector3Int> activeKeys;
        [NonSerialized] bool temporaryRoot, chunksHidden, restoreRootMesh;

        void QueueEditorChunkBake()
        {
#if UNITY_EDITOR
            if (Application.IsPlaying(gameObject) || !isActiveAndEnabled) return;
            EditorApplication.delayCall -= FlushEditorChunkBake;
            EditorApplication.delayCall += FlushEditorChunkBake;
#endif
        }

#if UNITY_EDITOR
        void ReloadChunkBakes()
        {
            if (Application.IsPlaying(gameObject)) return;
            chunkGenerator?.Dispose();
            chunkGenerator = null;
            BindChunkBakes();
        }

        void FlushEditorChunkBake()
        {
            if (this == null || !isActiveAndEnabled || !isEnabled || Application.IsPlaying(gameObject)) return;
            if (requested || dirtyRegions?.Count > 0) BakeInEditor();
        }
#endif

        void BindChunkBakes()
        {
            foreach (var view in chunkViews)
                if (view.renderer != null && view.filter != null && view.filter.sharedMesh != null)
                    TerrainMesher.BindBaked(view.renderer,commonSettings);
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

        GameObject CreateMeshChild(string label, Transform parent, bool playing)
        {
            var child = new GameObject(label) { layer = gameObject.layer };
            child.transform.SetParent(parent,false);
#if UNITY_EDITOR
            if (!playing) Undo.RegisterCreatedObjectUndo(child,BakeAction);
#endif
            return child;
        }

        void BakeChunkFilters(Camera camera, bool localized)
        {
            bool playing = Application.IsPlaying(gameObject);
            if (meshRoot != null && meshRoot.parent != transform)
                throw new InvalidOperationException("The generated [Meshes] root was moved outside its terrain.");
            if (meshRoot == null && transform.Find(MeshRootName) != null)
                throw new InvalidOperationException("An unrelated [Meshes] child already occupies the terrain output path.");
            if (!playing || chunkLookup == null)
            {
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
            try
            {
                chunkGenerator.Generate(this,ResolveOrigin(camera),localized && meshRoot != null ? dirtyRegions : null);
                bool full = chunkGenerator.FullChunkBake;
                if (!full && chunkGenerator.RebuiltCount == 0) return;
#if UNITY_EDITOR
                if (!playing) Undo.RegisterCompleteObjectUndo(this,BakeAction);
#endif
                if (meshRoot == null)
                {
                    meshRoot = CreateMeshChild(MeshRootName,transform,playing).transform;
                    temporaryRoot = playing;
                }
                // Migrate only a previous bake tracked by this component. Never
                // clear an unrelated MeshFilter on the terrain or its children.
                if (bakedMesh != null && TryGetComponent<MeshFilter>(out var old) && old.sharedMesh == bakedMesh)
                {
#if UNITY_EDITOR
                    if (!playing) Undo.RecordObject(old,BakeAction);
#endif
                    old.sharedMesh = null;
                    restoreRootMesh = playing;
                    if (!playing) bakedMesh = null;
                }
                if (full)
                {
                    activeKeys ??= new();
                    activeKeys.Clear();
                }
                chunkGenerator.ReadChunks(commonSettings,(key,mesh) =>
                {
                    if (full) activeKeys.Add(key);
                    if (!chunkLookup.TryGetValue(key,out var view) || view.filter == null || view.renderer == null)
                    {
                        var child = CreateMeshChild($"C({key.x},{key.y},{key.z})",meshRoot,playing);
                        view = new ChunkView { key = key, temporary = playing };
#if UNITY_EDITOR
                        if (!playing)
                        {
                            view.filter = Undo.AddComponent<MeshFilter>(child);
                            view.renderer = Undo.AddComponent<MeshRenderer>(child);
                        }
                        else
#endif
                        {
                            view.filter = child.AddComponent<MeshFilter>();
                            view.renderer = child.AddComponent<MeshRenderer>();
                        }
                        chunkViews.Add(view);
                        chunkLookup[key] = view;
                    }
                    ApplyChunk(view,mesh,playing);
                });
                if (full) RetireMissing(playing);
            }
            catch
            {
                // Incomplete output cannot be used as a baseline for local edits.
                chunkGenerator.Dispose();
                chunkGenerator = null;
                throw;
            }
            finally
            {
                submittedFrame = Time.frameCount;
                requested = false;
                dirtyRegions?.Clear();
            }
        }

        void ApplyChunk(ChunkView view, Mesh mesh, bool playing)
        {
            if (view.filter.sharedMesh != null && view.filter.sharedMesh != view.authored &&
                view.filter.sharedMesh != view.runtime)
            {
                if (mesh != null)
                {
                    if (playing) Destroy(mesh);
                    else DestroyImmediate(mesh);
                }
                throw new InvalidOperationException($"Chunk {view.key} has a user-assigned mesh.");
            }
#if UNITY_EDITOR
            if (!playing)
            {
                if (mesh != null) Undo.RegisterCreatedObjectUndo(mesh,BakeAction);
                Undo.RecordObjects(new UnityEngine.Object[] { view.filter,view.renderer },BakeAction);
            }
#endif
            if (playing)
            {
                if (!view.overridden && !view.temporary) view.originalMaterials = view.renderer.sharedMaterials;
                view.overridden = true;
                if (view.runtime != null) Destroy(view.runtime);
                view.runtime = mesh;
            }
            else view.authored = mesh;
            view.filter.sharedMesh = mesh;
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
            const int generatedComponents = 3; // Transform, MeshFilter, MeshRenderer
            if (child.transform.childCount != 0 || child.GetComponents<Component>().Length != generatedComponents) return false;
#if UNITY_EDITOR
            if (!playing) { Undo.DestroyObjectImmediate(child); return true; }
#endif
            Destroy(child);
            return true;
        }

        void ReleaseChunkBakes()
        {
#if UNITY_EDITOR
            EditorApplication.delayCall -= FlushEditorChunkBake;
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
                    view.filter.sharedMesh = view.authored;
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
                old.sharedMesh == null) old.sharedMesh = bakedMesh;
            restoreRootMesh = false;
        }
    }
}
