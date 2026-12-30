using PiDev.WorldFlow.Core;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    /// <summary>Shared runtime scheduling, output ownership and edit-time baking for sampled terrain.</summary>
    [ExecuteAlways]
    public abstract partial class TerrainFieldObject : CanvasObject
    {
        bool Delaunay => this is HeightfieldObject h &&
            h.heightfieldSettings.meshingMode == HeightfieldObject.MeshingMode.AdaptiveDelaunayTriangulation;
        internal virtual VolumeFieldSettings VolumeSettings => null;
        bool DensityBake => VolumeSettings != null && !VolumeSettings.UseResident;
        public TerrainCommonSettings commonSettings = new();
        [HideInInspector] public TerrainLodPaint lodPaint=new();
        public Vector3 LodMapOrigin
        {
            get
            {
                if (VolumeSettings!=null) return VolumeSettings.chunkingOffset;
                var offset=((HeightfieldObject)this).heightfieldSettings.chunkingOffset;
                return new Vector3(offset.x,0,offset.y);
            }
        }
        public float LodMapPitch => TerrainLodPaint.SampleStride*(VolumeSettings!=null
            ? VolumeSettings.voxelSize : ((HeightfieldObject)this).heightfieldSettings.meshSampleSpacing);
        public TerrainLodMode lodMode;
        [HideInInspector] public bool planarLodMap=true,volumeLodMap;
        public bool CanPaintLod => lodMode!=TerrainLodMode.Automatic && (planarLodMap || (VolumeSettings!=null && volumeLodMap));

        [Tooltip("Terrain-object-local convex hull cutters and mask behavior for this terrain.")]
        public ClippingSettings clippingSettings = new();

        [System.NonSerialized] TerrainMesher resident;
        [System.NonSerialized] System.Collections.Generic.List<Bounds> dirtyRegions;
        [System.NonSerialized] bool requested;
        [System.NonSerialized] Vector3? editFocus;
        [System.NonSerialized] bool ready;
        [System.NonSerialized] int submittedFrame = -1;
        [SerializeField, HideInInspector] Mesh bakedMesh;
        [System.NonSerialized] MeshRenderer hiddenBake;

        void RestoreBake()
        {
            ShowChunkBakes();
            if (hiddenBake != null) hiddenBake.forceRenderingOff = false;
            hiddenBake = null;
        }

        /// <summary>Coalesce runtime rebuilds until LateUpdate. In edit mode only the live preview is invalidated.</summary>
        public void RequestMeshing()
        {
#if UNITY_EDITOR
            if (!Application.IsPlaying(gameObject))
            {
                previewDirty=true;
                if (liveEditing) UnityEditor.SceneView.RepaintAll();
                else if (ChunkDebug.Enabled) ChunkDebug.Log(this,"Unbounded edit • waiting for explicit Bake");
                return;
            }
#endif
            if (ChunkDebug.Enabled) ChunkDebug.Log(this,"Request full terrain");
            requested = true;
            editFocus=null;
            dirtyRegions?.Clear();
            QueueEditorChunkBake();
        }

        /// <summary>Queue a changed terrain-local bounds (XZ for heightfields). Include the whole affected field
        /// region (including texture filtering). Sampling halos and shared edges are automatic.
        /// Global editor changes require the Bake button.
        /// Editor requests update baked chunk filters. Runtime requests use the active output path.</summary>
        public void RequestMeshing(Bounds localBounds)
        {
            if (ChunkDebug.Enabled) ChunkDebug.Log(this,$"Request local {localBounds} • full pending={requested}");
            editFocus=localBounds.center;
            if (chunkGenerator!=null)
            {
                chunkGenerator.brush=editFocus;
                if (publishingChunks && VolumeSettings!=null) chunkGenerator.SupersedeQueuedOutputs(localBounds);
            }
            if (requested) { QueueEditorChunkBake(); return; }
            dirtyRegions ??= new();
            dirtyRegions.Add(localBounds);
            QueueEditorChunkBake();
        }

        [System.NonSerialized] int lastEditorRebuiltCount;
        public int LastRebuiltChunkCount => (ready ? resident : chunkGenerator ?? resident)?.RebuiltCount ?? lastEditorRebuiltCount;
        public int ResidentChunkCount => (ready ? resident : chunkGenerator ?? resident)?.ChunkCount ?? 0;

        Vector3 ResolveOrigin(Camera camera)
        {
            if (!Application.IsPlaying(gameObject) && this is HeightfieldObject height &&
                (height.heightfieldSettings.meshingMode == HeightfieldObject.MeshingMode.GeometryClipmaps ||
                 height.heightfieldSettings.meshingMode == HeightfieldObject.MeshingMode.UniformGrid))
            {
                var pin = commonSettings.meshOriginTransform;
                if (pin != null && commonSettings.meshOriginMode != MeshingOriginMode.ActiveCamera)
                    return transform.InverseTransformPoint(pin.position);
                if (camera != null) return transform.InverseTransformPoint(camera.transform.position);
            }
            switch (commonSettings.meshOriginMode)
            {
                case MeshingOriginMode.OriginObject:
                    if (commonSettings.meshOriginTransform == null)
                        throw new System.InvalidOperationException("Assign a meshing origin transform.");
                    return transform.InverseTransformPoint(commonSettings.meshOriginTransform.position);
                case MeshingOriginMode.ActiveCamera:
                    if (camera == null) camera = Camera.current;
                    if (camera == null) camera = Camera.main;
                    if (camera == null) throw new System.InvalidOperationException("Supply an active meshing camera.");
                    return transform.InverseTransformPoint(camera.transform.position);
                default:
                    return Vector3.zero;
            }
        }

        /// <summary>Submit a runtime resident rebuild immediately. Pass the driving camera for multi-camera
        /// scenes. Automatic updates use Camera.main outside a camera render callback.</summary>
        public void UpdateMeshing(Camera camera = null)
        {
            if (DensityBake || Delaunay) BakeMeshFilter(camera);
            else Rebuild(camera, false);
        }

        void Rebuild(Camera camera, bool localized, bool scroll = false)
        {
            if (!Application.IsPlaying(gameObject))
                throw new System.InvalidOperationException("Use BakeMesh or BakeMeshFilter outside play mode.");
            if (!isEnabled || !isActiveAndEnabled) return;
            bool wasReady = ready;
            requested = ready = false;
            resident ??= new TerrainMesher();
            try
            {
                if (Delaunay || DensityBake)
                    throw new System.NotSupportedException("This configuration uses baked output. Use BakeMesh or BakeMeshFilter.");
                resident.Generate(this, ResolveOrigin(camera), localized && wasReady ? dirtyRegions : null, scroll && wasReady);
                resident.PrepareDraw(commonSettings);
            }
            catch
            {
                RestoreBake();
                throw;
            }
            finally { dirtyRegions?.Clear(); }
            if (!wasReady) HideChunkBakes();
            if (!wasReady && TryGetComponent<MeshFilter>(out var filter) && filter.sharedMesh != null &&
                filter.sharedMesh == bakedMesh &&
                TryGetComponent<MeshRenderer>(out var renderer) && !renderer.forceRenderingOff)
            {
                hiddenBake = renderer;
                renderer.forceRenderingOff = true;
            }
            submittedFrame = Time.frameCount;
            ready = true;
        }

        /// <summary>Synchronously generate a standalone terrain-local mesh. Caller owns the result.</summary>
        public Mesh BakeMesh(Camera camera = null)
        {
            using var generator = new TerrainMesher(baking: true);
            generator.Generate(this, ResolveOrigin(camera), null);
            return generator.ReadMesh(commonSettings);
        }

        /// <summary>Build all runtime chunk filters. In edit mode use the Bake button
        /// for a full rebuild or the bounds overload for a local edit.</summary>
        public void BakeMeshFilter(Camera camera = null) => BakeChunkFilters(camera, false);

        public void BakeMeshFilter(Bounds localBounds, Camera camera = null)
        {
            dirtyRegions ??= new();
            dirtyRegions.Add(localBounds);
            BakeChunkFilters(camera,!requested);
        }

#if UNITY_EDITOR
        public void BakeWithDiagnostics(Camera camera)
        {
            ScheduleBake?.Invoke(this,camera,true);
        }

#endif

        protected void OnEnable()
        {
#if UNITY_EDITOR
            UnityEditor.Undo.undoRedoEvent += ReloadChunkBakes;
#endif
            lastInputs=Application.IsPlaying(gameObject) && commonSettings.terrainIsRuntimeDynamic ? InputSignature() : null;
            BindChunkBakes();
            if (bakedMesh!=null && TryGetComponent<MeshFilter>(out var filter) && filter.sharedMesh==bakedMesh)
                GeneratedMeshCollider.Bind(filter,bakedMesh);
            if (Application.IsPlaying(gameObject) && commonSettings.terrainIsRuntimeDynamic && commonSettings.updateMode == UpdateMode.OnAwake) RequestMeshing();
            if (bakedMesh != null && TryGetComponent<MeshRenderer>(out var renderer))
                TerrainMesher.BindBaked(renderer, commonSettings);
        }

        protected void LateUpdate()
        {
            // Edit-time enable only restores nonserialized material property blocks.
            if (!Application.IsPlaying(gameObject)) return;
            if (!commonSettings.terrainIsRuntimeDynamic)
            {
                lastInputs=null;
                if (ready) { RestoreBake(); ready = false; resident?.Dispose(); resident = null; }
                return;
            }
            int inputs=InputSignature();
            if (inputs!=lastInputs && !requested && !(dirtyRegions?.Count>0)) RequestMeshing();
            lastInputs=inputs;
            bool bakeOnly = Delaunay || DensityBake ||
                (VolumeSettings == null && !ready && meshRoot != null &&
                 (commonSettings.updateMode == UpdateMode.Manual || commonSettings.updateMode == UpdateMode.None));
            if (isEnabled && DensityBake && commonSettings.updateMode == UpdateMode.EveryFrame &&
                submittedFrame != Time.frameCount && !(dirtyRegions?.Count > 0)) RequestMeshing();
            if (!isEnabled || bakeOnly)
            {
                if (ready) RestoreBake();
                requested |= ready;
                ready = false;
                if (isEnabled && bakeOnly && (requested || dirtyRegions?.Count > 0)) BakeChunkFilters(null, !requested);
                return;
            }
            if (requested) UpdateMeshing();
            else if (VolumeSettings != null && dirtyRegions?.Count > 0) Rebuild(null, true);
            else if (commonSettings.updateMode == UpdateMode.EveryFrame && submittedFrame != Time.frameCount)
                Rebuild(null, false, !(dirtyRegions?.Count > 0));
            else if (dirtyRegions?.Count > 0) Rebuild(null, true);
            if (ready) resident.Draw(this);
        }

        protected void OnDisable()
        {
            RestoreBake();
            ReleaseChunkBakes();
            resident?.Dispose();
            resident = null;
            dirtyRegions?.Clear();
            submittedFrame = -1;
            ready = requested = false;
        }
    }
}
