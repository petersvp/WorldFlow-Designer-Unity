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
        static TerrainLivePreview()
        {
            SceneView.duringSceneGui+=Draw;
            RenderPipelineManager.beginCameraRendering+=Before;
            RenderPipelineManager.endCameraRendering+=After;
            AssemblyReloadEvents.beforeAssemblyReload+=Stop;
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
            if (owner!=null && camera==target) owner.HidePreviewSources(hidden);
        }
        static void After(ScriptableRenderContext context,Camera camera)
        {
            if (camera==target) Restore();
        }
        static void Restore()
        {
            foreach (var renderer in hidden)
                if (renderer!=null) renderer.forceRenderingOff=false;
            hidden.Clear();
        }
    }
}
