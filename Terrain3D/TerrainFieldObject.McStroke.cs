#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    public abstract partial class TerrainFieldObject
    {
        [NonSerialized] TerrainMesher strokeGenerator;
        [NonSerialized] readonly List<Bounds> strokeInput=new();
        [NonSerialized] readonly Dictionary<Vector3Int,TerrainMesher.StrokeMesh> strokeMeshes=new();
        [NonSerialized] MaterialPropertyBlock strokeProperties;
        [NonSerialized] int previewEpoch;
        [NonSerialized] int loggedPreviewEpoch;
        [NonSerialized] Transform strokeRoot;
        [NonSerialized] bool requireStandardBake;

        public bool HasMcPreview => strokeMeshes.Count!=0;
        public bool McPreviewLost => HasMcPreview && (strokeRoot==null || strokeRoot!=meshRoot || strokeRoot.parent!=transform);

        Ray LocalStrokeRay(Ray ray)
        {
            var inverse=transform.worldToLocalMatrix;
            return new Ray(inverse.MultiplyPoint3x4(ray.origin),inverse.MultiplyVector(ray.direction));
        }

        public bool PickMcStroke(Ray ray,float radius,out Vector3 hit,out Vector3 normal)
        {
            hit=normal=default;
            if (strokeGenerator==null || !strokeGenerator.ProjectPick(LocalStrokeRay(ray),radius,
                out var local,out var surface)) return false;
            hit=transform.TransformPoint(local);
            normal=transform.worldToLocalMatrix.transpose.MultiplyVector(surface).normalized;
            return true;
        }

        public bool PreviewMcStroke(Camera camera,Bounds region,Ray? pick)
        {
            strokeInput.Clear();
            strokeInput.Add(region);
            return DrawEditedRegions(camera,pick);
        }

        public bool PreviewMcRegions(Camera camera,Bounds[] regions)
        {
            strokeInput.Clear();
            strokeInput.AddRange(regions);
            return DrawEditedRegions(camera,null);
        }

        public bool PreviewPendingLayers(Camera camera)
        {
            if (requireStandardBake) { requireStandardBake=false; return false; }
            if (requested || retainStrokeBuffers || dirtyRegions==null || dirtyRegions.Count==0 ||
                !SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback) return false;
            strokeInput.Clear();
            strokeInput.AddRange(dirtyRegions);
            if (!DrawEditedRegions(camera,null,true)) return false;
            dirtyRegions.Clear();
            editFocus=null;
            return true;
        }

        bool DrawEditedRegions(Camera camera,Ray? pick,bool layerEdit=false)
        {
            if (this is not DensityFieldObject field ||
                field.densityFieldSettings.meshingMode!=DensityFieldObject.MeshingMode.LegacyMcTest ||
                commonSettings.materials.Count==0 || commonSettings.materials[0]==null ||
                (!layerEdit && !retainStrokeBuffers) || McPreviewLost) return false;
            if (meshRoot==null)
            {
                if (publishingChunks || transform.Find(MeshRootName)!=null) return false;
                meshRoot=CreateMeshChild(MeshRootName,transform).transform;
                IndexChunkViews(false);
            }
            if (meshRoot.parent!=transform) return false;

            using var batch=BakeTrace.BatchLogs();
            strokeGenerator ??= new TerrainMesher(baking:true,chunkBake:true) { deferred=true };
            strokeProperties ??= new MaterialPropertyBlock();
            strokeGenerator.dispatchLog=ChunkDebug.Enabled ? new ChunkDebug.DispatchLog() : null;
            strokeGenerator.ConfigureView(this,camera,strokeInput);
            strokeGenerator.Generate(this,ResolveOrigin(camera),strokeInput);
            ClearExcluded(strokeGenerator,false);
            if (strokeGenerator.scheduled==0 && strokeGenerator.mcExcluded.Count!=0)
            {
                UnityEditor.EditorUtility.SetDirty(this);
                UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(gameObject.scene);
                if (!HasMcPreview && !retainStrokeBuffers) ClearMcStroke();
                return true;
            }
            strokeRoot=meshRoot;
            bool drawn=strokeGenerator.PreviewMc(strokeMeshes,++previewEpoch,commonSettings,strokeProperties,layerEdit);
            if (!drawn && layerEdit && !HasMcPreview)
            {
                strokeGenerator.Dispose();
                strokeGenerator=null;
            }
            if (drawn)
            {
                CollectTintLayers();
                strokeGenerator.TintStroke(strokeMeshes,tints);
                if (pick.HasValue) strokeGenerator.PickStroke(strokeMeshes,LocalStrokeRay(pick.Value));
                BakeTrace.Log($"MC preview chunks={strokeGenerator.RebuiltCount} resident={strokeMeshes.Count} layers={layerEdit} geometryReadbacks=0");
                if (strokeGenerator.dispatchLog!=null) ChunkDebug.Log(this,strokeGenerator.dispatchLog.ToString());
            }
            return drawn;
        }

        public void DrawMcStroke(Camera camera,List<MeshRenderer> sources)
        {
            if (commonSettings.materials.Count==0 || commonSettings.materials[0]==null) return;
            foreach (var target in strokeMeshes.Values)
            for (int i=0;i<target.slotCounts.Length && i<commonSettings.materials.Count;i++)
            {
                if (commonSettings.materials[i]==null) continue;
                if (commonSettings.materialMode==MeshingMaterialMode.MaterialSlots)
                    TerrainMesher.BindArrays(commonSettings,strokeProperties,i);
                Graphics.DrawMesh(target.mesh,transform.localToWorldMatrix,commonSettings.materials[i],
                    gameObject.layer,camera,i,strokeProperties);
            }
            foreach (var view in chunkViews)
            {
                if (view.renderer==null || view.renderer.forceRenderingOff ||
                    !strokeMeshes.ContainsKey(LogicalKey(view.key,view.division))) continue;
                sources.Add(view.renderer);
            }
        }

        public void LogPendingMcRebuild()
        {
            if (strokeMeshes.Count==0 || loggedPreviewEpoch==previewEpoch) return;
            var coordinates=new List<Vector3Int>(strokeMeshes.Keys);
            coordinates.Sort((a,b)=>
            {
                int order=a.x.CompareTo(b.x);
                if (order!=0) return order;
                order=a.y.CompareTo(b.y);
                return order!=0 ? order:a.z.CompareTo(b.z);
            });
            var text=new System.Text.StringBuilder();
            for (int i=0;i<coordinates.Count;i++)
            {
                if (i!=0) text.Append(' ');
                var coordinate=coordinates[i];
                text.Append('(').Append(coordinate.x).Append(',').Append(coordinate.y).Append(',').Append(coordinate.z).Append(')');
            }
            loggedPreviewEpoch=previewEpoch;
            BakeTrace.Log($"MC pending rebuild chunks={coordinates.Count} coords={text}");
        }

        public void ClearMcStroke()
        {
            CancelMcPublication();
            strokeGenerator?.Dispose();
            strokeGenerator=null;
            foreach (var target in strokeMeshes.Values) target.Dispose();
            strokeMeshes.Clear();
            strokeRoot=null;
            previewEpoch=0;
            loggedPreviewEpoch=0;
        }

    }
}
#endif
