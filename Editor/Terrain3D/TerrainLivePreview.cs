using System.Collections.Generic;
using PiDev.WorldFlow.Terrain;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace PiDev.WorldFlow.Editor
{
    [InitializeOnLoad]
    static class TerrainLivePreview
    {
        static HeightfieldObject owner;
        static Camera target;
        static readonly List<MeshRenderer> hidden=new();
        static readonly List<TerrainFieldObject> strokes=new();
        static readonly List<TerrainFieldObject> publishing=new();
        static readonly List<MeshRenderer> hiddenChunks=new();
        static readonly List<MeshRenderer> submittedSources=new();
        static Camera submittedCamera;
        static TerrainLivePreview()
        {
            SceneView.duringSceneGui+=Draw;
            SceneView.beforeSceneGui+=SubmitStrokes;
            RenderPipelineManager.beginCameraRendering+=Before;
            RenderPipelineManager.endCameraRendering+=After;
            AssemblyReloadEvents.beforeAssemblyReload+=Stop;
            AssemblyReloadEvents.beforeAssemblyReload+=FinishPreviews;
            Undo.undoRedoEvent+=OnUndo;
            EditorApplication.playModeStateChanged+=_=>FinishPreviews();
            Camera.onPreCull+=BeforeBuiltIn;
            Camera.onPostRender+=AfterBuiltIn;
            EditorApplication.playModeStateChanged+=_=>Stop();
            Selection.selectionChanged+=()=>
            {
                var go=Selection.activeGameObject;
                if (go==null || go.GetComponentInParent<HeightfieldObject>()!=owner) Stop();
            };
        }

        public static bool Active(HeightfieldObject height) => owner!=null && owner==height;
        public static bool Supported(HeightfieldObject height)
        {
            var h=height.heightfieldSettings;
            return !Application.isPlaying && h.domainType!=HeightfieldObject.HeightfieldDomainType.CameraArc &&
                (h.meshingMode==HeightfieldObject.MeshingMode.GeometryClipmaps ||
                 h.meshingMode==HeightfieldObject.MeshingMode.UniformGrid);
        }

        public static void Toggle(HeightfieldObject height)
        {
            bool enable=!Active(height);
            Stop();
            if (enable)
            {
                owner=height;
                TerrainBakeQueue.PauseAutomatic(height);
                height.SetLiveEditing(true);
            }
            SceneView.RepaintAll();
        }

        internal static void Stop()
        {
            Restore();
            if (owner!=null) owner.SetLiveEditing(false);
            owner=null;
            target=null;
        }

        internal static void TrackStroke(TerrainFieldObject terrain)
        {
            if (!strokes.Contains(terrain)) strokes.Add(terrain);
        }

        internal static void QueueMcPublication(TerrainFieldObject terrain)
        {
            if (publishing.Contains(terrain)) return;
            if (publishing.Count==0) EditorApplication.update+=Publish;
            publishing.Add(terrain);
        }

        static void Publish()
        {
            var terrain=publishing[0];
            try
            {
                if (terrain!=null && !terrain.PublishMcChunk(false,TerrainSculpt.Drawing(terrain)))
                {
                    if (publishing.Count>1)
                    {
                        publishing.RemoveAt(0);
                        publishing.Add(terrain);
                    }
                    return;
                }
            }
            catch (System.Exception ex)
            {
                if (terrain!=null) terrain.ClearMcStroke();
                Debug.LogException(ex);
            }
            publishing.RemoveAt(0);
            if (publishing.Count==0) EditorApplication.update-=Publish;
        }

        internal static void FlushPublications(UnityEngine.SceneManagement.Scene scene)
        {
            foreach (var terrain in strokes)
                if (terrain!=null && terrain.HasMcPreview && (!scene.IsValid() || terrain.gameObject.scene==scene))
                    while (!terrain.PublishMcChunk(true)) { }
        }

        static void FinishPreviews()
        {
            TerrainSculpt.FlushGpuStroke();
            FlushPublications(default);
            ClearStrokes();
        }

        static void OnUndo(in UndoRedoInfo info)
        {
            if (info.undoName!=SculptVolume.StrokeUndoName) ClearStrokes();
        }

        static void ClearStrokes()
        {
            EditorApplication.update-=Publish;
            publishing.Clear();
            RestoreChunks();
            submittedCamera=null;
            submittedSources.Clear();
            foreach (var terrain in strokes)
                if (terrain!=null) terrain.ClearMcStroke();
            strokes.Clear();
        }

        static void SubmitStrokes(SceneView scene)
        {
            if (Event.current.type!=EventType.Repaint) return;
            submittedCamera=scene.camera;
            submittedSources.Clear();
            for (int i=strokes.Count-1;i>=0;i--)
            {
                var terrain=strokes[i];
                if (terrain==null || !terrain.HasMcPreview || terrain.McPreviewLost)
                {
                    if (terrain!=null && terrain.McPreviewLost) terrain.ClearMcStroke();
                    strokes.RemoveAt(i);
                }
                else terrain.DrawMcStroke(scene.camera,submittedSources);
            }
        }

        static void Draw(SceneView scene)
        {
            if (Event.current.type!=EventType.Repaint || scene!=SceneView.lastActiveSceneView || owner==null) return;
            if (!Supported(owner) || !owner.isActiveAndEnabled || !owner.isEnabled) { Stop(); return; }
            try
            {
                target=scene.camera;
                owner.DrawPreview(target);
            }
            catch (System.Exception ex)
            {
                var height=owner;
                Stop();
                Debug.LogWarning("WorldFlow preview stopped. "+ex.Message,height);
                height.RequestMeshing();
            }
        }

        static void Before(ScriptableRenderContext context,Camera camera)
        {
            HideChunks(camera);
            if (owner!=null && camera==target) owner.HidePreviewSources(hidden);
        }
        static void After(ScriptableRenderContext context,Camera camera)
        {
            if (camera.cameraType==CameraType.SceneView) RestoreChunks();
            if (camera==target) Restore();
        }
        static void BeforeBuiltIn(Camera camera)
        {
            if (GraphicsSettings.currentRenderPipeline==null) HideChunks(camera);
        }
        static void AfterBuiltIn(Camera camera)
        {
            if (GraphicsSettings.currentRenderPipeline==null && camera.cameraType==CameraType.SceneView) RestoreChunks();
        }
        static void HideChunks(Camera camera)
        {
            // Only hide sources whose replacements were submitted for this camera.
            // The input handler may have added another chunk since submission.
            if (camera!=submittedCamera) return;
            submittedCamera=null;
            foreach (var renderer in submittedSources)
            {
                if (renderer==null || renderer.forceRenderingOff) continue;
                hiddenChunks.Add(renderer);
                renderer.forceRenderingOff=true;
            }
            submittedSources.Clear();
        }
        static void RestoreChunks()
        {
            foreach (var renderer in hiddenChunks)
                if (renderer!=null) renderer.forceRenderingOff=false;
            hiddenChunks.Clear();
        }
        static void Restore()
        {
            foreach (var renderer in hidden)
                if (renderer!=null) renderer.forceRenderingOff=false;
            hidden.Clear();
        }
    }
}
