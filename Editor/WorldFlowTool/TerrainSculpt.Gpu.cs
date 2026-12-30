using PiDev.WorldFlow.Core;
using PiDev.WorldFlow.Noise.Graph;
using PiDev.WorldFlow.Terrain;
using UnityEditor;
using UnityEngine;

namespace PiDev.WorldFlow.Editor
{
    static partial class TerrainSculpt
    {
        const string StrokeShaderPath="Packages/com.pidev.worldflow/Terrain3D/VolumeStroke.compute";
        static ComputeShader strokeShader;
        static SculptVolume.GpuStroke gpuStroke;
        static CanvasLayer gpuLayer;
        static TerrainFieldObject gpuOwner;
        static RenderTexture gpuNoise;
        static NFLGraphNodeResult gpuGraph;
        static int gpuGroup, gpuRevision;
        static float gpuScale;
        static Bounds gpuRegion, pendingTint;
        static readonly System.Collections.Generic.List<Bounds> gestureRegions=new();
        static TerrainFieldObject previewOwner;
        static CanvasLayer previewLayer;
        static bool gpuEnded, gpuColor, gpuSubmitted, tintDirty;

        static bool BeginGpuStroke(SculptVolume data,CanvasLayer layer,TerrainFieldObject owner,
            float step,Vector3 offset,TerrainBrush input)
        {
            if (!(step>0) || !float.IsFinite(step) || !SystemInfo.supportsComputeShaders ||
                !SystemInfo.supportsAsyncGPUReadback) return false;
            if (strokeShader==null) strokeShader=AssetDatabase.LoadAssetAtPath<ComputeShader>(StrokeShaderPath);
            if (strokeShader==null) return false;
            bool directColor=channel==Channel.Color && previewOwner==null;
            if (gpuStroke!=null && (gpuEnded || gpuLayer!=layer || (gpuSubmitted && gpuColor!=directColor))) FlushGpuStroke();
            var graph=input.graph;
            float scale=graph!=null && graph.Graph!=null ? graph.Graph.scale : 1;
            if (graph==null) ClearGpuNoise();
            else if (gpuNoise==null || gpuGraph!=graph || gpuRevision!=graph.Revision || gpuScale!=scale)
            {
                ClearGpuNoise();
                gpuNoise=NFLGraphNodeResult.Create3DTarget(NoiseResolution,NoiseResolution,NoiseResolution);
                if (!graph.Render3D(gpuNoise,Vector3.zero,Vector3.one*(2*scale),Vector3.zero,transient:true))
                {
                    ClearGpuNoise();
                    throw new System.InvalidOperationException("The selected NoiseFlow brush could not render.");
                }
                gpuGraph=graph;
                gpuScale=scale;
                gpuRevision=graph.Revision;
            }
            if (gpuStroke!=null) return true;
            gpuLayer=layer;
            gpuOwner=owner;
            gpuGroup=group;
            gpuSubmitted=gpuEnded=gpuColor=tintDirty=false;
            gpuStroke=new SculptVolume.GpuStroke(data,strokeShader,step,offset);
            gpuStroke.synchronized=GpuSynchronized;
            return true;
        }

        static void ClearGpuNoise()
        {
            if (gpuNoise!=null) Object.DestroyImmediate(gpuNoise);
            gpuNoise=null;
            gpuGraph=null;
        }

        static void SubmitGpuStroke(Bounds region,bool colorOnly,Ray? pick)
        {
            gestureRegions.Add(region);
            if (!gpuSubmitted) gpuRegion=region;
            else gpuRegion.Encapsulate(region);
            gpuSubmitted=true;
            gpuColor=colorOnly && previewOwner==null;
            if (!gpuColor)
            {
                var scene=SceneView.lastActiveSceneView;
                if (scene!=null && gpuOwner.PreviewMcStroke(scene.camera,region,pick))
                {
                    if (previewOwner==null)
                    {
                        previewOwner=gpuOwner;
                        previewLayer=gpuLayer;
                    }
                    var editedScene=gpuOwner.gameObject.scene;
                    if (!editedScene.isDirty) UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(editedScene);
                    TerrainLivePreview.TrackStroke(gpuOwner);
                    TerrainLivePreview.QueueMcPublication(gpuOwner);
                }
                else if (previewOwner==null || gpuOwner.HasMcPreview)
                    TerrainBakeQueue.RequestStroke(gpuLayer,gpuOwner,region);
            }
            gpuStroke.Sync(region);
        }

        static void GpuSynchronized(Bounds region)
        {
            if (gpuColor)
            {
                if (tintDirty) pendingTint.Encapsulate(region);
                else pendingTint=region;
                tintDirty=true;
            }
            if (!gpuColor && !gpuEnded) return;
            EditorApplication.delayCall-=PublishGpuStroke;
            EditorApplication.delayCall+=PublishGpuStroke;
        }

        static void PublishGpuStroke()
        {
            if (gpuStroke==null) return;
            if (gpuEnded && gpuStroke.Ready) { FlushGpuStroke(); return; }
            if (!tintDirty || gpuOwner==null || gpuLayer==null || gpuStroke.Failed) return;
            TerrainBakeQueue.PaintColors(gpuLayer,gpuOwner,pendingTint,gpuGroup);
            tintDirty=false;
            SceneView.RepaintAll();
        }

        static void EndGpuStroke()
        {
            if (gpuStroke==null) return;
            gpuEnded=true;
            if (gpuStroke.Ready) FlushGpuStroke();
        }

        // A release ends a gesture. The live volume and its mesh buffers belong to the tool session.
        internal static void FinishSculptSession(bool queueMeshes=true)
        {
            RecordGesture();
            if (queueMeshes) EndGpuStroke();
            else FlushGpuStroke();
            var owner=previewOwner;
            var layer=previewLayer;
            previewOwner=null;
            previewLayer=null;
            if (owner!=null)
            {
                owner.SetStrokeActive(false);
                if (queueMeshes && layer!=null && owner.isActiveAndEnabled && owner.HasMcPreview && !owner.McPreviewLost)
                    TerrainLivePreview.QueueMcPublication(owner);
                else owner.ClearMcStroke();
            }
        }

        static void RecordGesture()
        {
            if (gpuStroke==null) return;
            var delta=gpuStroke.EndGesture();
            TerrainStrokeUndo.Record(gpuLayer,gpuOwner,delta,gestureRegions,gpuColor);
            gestureRegions.Clear();
        }

        static void CancelGpuStroke(in UndoRedoInfo info)
        {
            if (info.undoName!=SculptVolume.StrokeUndoName) FinishSculptSession(false);
        }

        internal static void UndoGpuStroke()
        {
            FlushGpuStroke();
            TerrainStrokeUndo.Restore();
            SceneView.RepaintAll();
        }

        internal static void RestoreStroke(TerrainFieldObject owner,CanvasLayer layer,Bounds[] regions,bool color)
        {
            bool editing=previewOwner==owner;
            var scene=SceneView.lastActiveSceneView;
            if (color && !owner.HasMcPreview)
            {
                foreach (var region in regions)
                    if (!owner.UpdatePaintColors(region)) owner.RequestMeshing(region);
                return;
            }
            if (!editing) owner.SetStrokeActive(true);
            try
            {
                if (scene!=null && owner.PreviewMcRegions(scene.camera,regions))
                {
                    TerrainLivePreview.TrackStroke(owner);
                    TerrainLivePreview.QueueMcPublication(owner);
                }
                else foreach (var region in regions) owner.RequestMeshing(region);
            }
            finally { if (!editing) owner.SetStrokeActive(false); }
        }

        internal static void FlushGpuStroke()
        {
            var stroke=gpuStroke;
            if (stroke==null) return;
            RecordGesture();
            EditorApplication.delayCall-=PublishGpuStroke;
            gpuStroke=null;
            bool pending=!stroke.Ready;
            stroke.synchronized=null;
            stroke.Dispose();
            ClearGpuNoise();
            if (stroke.Failed) BakeTrace.Error("Volume stroke page readback failed.",gpuLayer);
            if (gpuSubmitted && gpuColor && gpuLayer!=null && gpuOwner!=null)
            {
                if (pending || tintDirty) gpuOwner.UpdatePaintColors(gpuRegion);
                SceneView.RepaintAll();
            }
            gpuLayer=null;
            gpuOwner=null;
        }
    }
}
