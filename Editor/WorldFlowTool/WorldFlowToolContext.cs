using UnityEditor;
using UnityEditor.EditorTools;
using PiDev.WorldFlow.Core;
using UnityEngine;

namespace PiDev.WorldFlow.Editor
{
    [Icon("Packages/com.pidev.worldflow/Editor/UI/Icons/wfLogo.png")]
    [EditorToolContext("WorldFlow", null)]
    public class WorldFlowToolContext : EditorToolContext
    {
        bool previousHidden;
        public override void OnActivated()
        {
            previousHidden=Tools.hidden;
            WorldFlowEditor.CoreToolChanged+=UpdateHandles;
            Selection.selectionChanged+=UpdateHandles;
            ToolManager.activeToolChanged+=VolumeTool.ToolChanged;
            ToolManager.activeToolChanged+=FloorPlanTool.Cancel;
            ToolManager.activeToolChanged+=UpdateHandles;
            UpdateHandles();
        }

        void UpdateHandles()
        {
            WorldFlowEditor.RefreshContext();
            var context=WorldFlowEditor.context;
            bool coreToolHidesHandles=context!=null &&
                context.ActiveCoreObjectTool is WorldFlowEditorContext.CoreObjectTool.Volume or
                    WorldFlowEditorContext.CoreObjectTool.FloorPlan;
            bool brushTransformHidesHandles=context!=null &&
                context.ActiveCoreObjectTool==WorldFlowEditorContext.CoreObjectTool.None &&
                !TerrainSculpt.IsSculptContext(context) && VolumeTool.HasTransformHandleTarget;
            Tools.hidden=previousHidden || coreToolHidesHandles || brushTransformHidesHandles;
        }

        public override void OnToolGUI(EditorWindow window)
        {
            if (window is not SceneView scene) return;
            UpdateHandles();
            var context=WorldFlowEditor.context;
            if (context==null) return;
            if (context.ActiveCoreObjectTool==WorldFlowEditorContext.CoreObjectTool.None &&
                TerrainSculpt.IsSculptContext(context)) return;
            VolumeTool.DrawAll();
            VolumeTool.DrawAllBounds();
            if (context.ActiveCoreObjectTool==WorldFlowEditorContext.CoreObjectTool.Volume)
                VolumeTool.Scene(scene);
            if (context.ActiveCoreObjectTool==WorldFlowEditorContext.CoreObjectTool.FloorPlan)
                FloorPlanTool.Scene(scene);
            if (context.ActiveCoreObjectTool==WorldFlowEditorContext.CoreObjectTool.None)
            {
                VolumeTool.DrawActiveShapeTransform();
                VolumeTool.EditScene(scene);
            }
        }

        public override void OnWillBeDeactivated()
        {
            WorldFlowEditor.CoreToolChanged-=UpdateHandles;
            Selection.selectionChanged-=UpdateHandles;
            ToolManager.activeToolChanged-=VolumeTool.ToolChanged;
            ToolManager.activeToolChanged-=FloorPlanTool.Cancel;
            ToolManager.activeToolChanged-=UpdateHandles;
            FloorPlanTool.Cancel();
            Tools.hidden=previousHidden;
            VolumeTool.Close();
        }
    }
}
