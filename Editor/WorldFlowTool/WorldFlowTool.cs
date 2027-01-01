using PiDev.WorldFlow;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEngine;

namespace PiDev.WorldFlow.Editor
{
    [EditorTool("WorldFlow", toolPriority = 8009)]
    public sealed class WorldFlowTool : EditorTool
    {
        public override GUIContent toolbarIcon => WorldFlowIcons.Get("wfLogo", "WorldFlow", "WorldFlow Designer", ContentType.Icon);

        public override void OnActivated()
        {
            //Debug.Log("Tool Activated");
        }

        public override void OnWillBeDeactivated()
        {
            TerrainLivePreview.Stop();
            TerrainSculpt.Disengage();
        }

        public override void OnToolGUI(EditorWindow window)
        {
            if (window is not SceneView sceneView) return;
            if (WorldFlowEditor.ActiveCreateTool!=WorldFlowEditorContext.CreateTool.None) return;
            if (ToolManager.activeContextType==typeof(WorldFlowToolContext) &&
                WorldFlowEditor.context?.ActiveCoreObjectTool==WorldFlowEditorContext.CoreObjectTool.FloorPlan) return;

            TerrainSculpt.SceneGUI(sceneView);
        }
    }
}
