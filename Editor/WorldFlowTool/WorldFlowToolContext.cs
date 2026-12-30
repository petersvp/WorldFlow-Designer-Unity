using UnityEditor;
using UnityEditor.EditorTools;
using PiDev.WorldFlow.Core;
using UnityEngine;

namespace PiDev.WorldFlow.Editor
{
    [Icon("Packages/com.pidev.worldflow/Editor/UI/Icons/wfLogo.png")]
    [EditorToolContext("WorldFlow", typeof(CanvasElement))]
    public class WorldFlowToolContext : EditorToolContext
    {
        bool previousHidden;
        public override void OnActivated()
        {
            previousHidden=Tools.hidden;
            WorldFlowEditor.CoreToolChanged+=UpdateHandles;
            ToolManager.activeToolChanged+=VolumeTool.ToolChanged;
            ToolManager.activeToolChanged+=FloorPlanTool.Cancel;
            UpdateHandles();
        }

        void UpdateHandles() => Tools.hidden=previousHidden ||
            WorldFlowEditor.context?.ActiveCoreObjectTool is WorldFlowEditorContext.CoreObjectTool.Volume or WorldFlowEditorContext.CoreObjectTool.FloorPlan;

        public override void OnToolGUI(EditorWindow window)
        {
            if (window is SceneView scene && WorldFlowEditor.context?.ActiveCoreObjectTool==WorldFlowEditorContext.CoreObjectTool.Volume)
                VolumeTool.Scene(scene);
            if (window is SceneView drawing && WorldFlowEditor.context?.ActiveCoreObjectTool==WorldFlowEditorContext.CoreObjectTool.FloorPlan)
                FloorPlanTool.Scene(drawing);
        }

        public override void OnWillBeDeactivated()
        {
            WorldFlowEditor.CoreToolChanged-=UpdateHandles;
            ToolManager.activeToolChanged-=VolumeTool.ToolChanged;
            ToolManager.activeToolChanged-=FloorPlanTool.Cancel;
            FloorPlanTool.Cancel();
            Tools.hidden=previousHidden;
            VolumeTool.Close();
        }
    }
}
