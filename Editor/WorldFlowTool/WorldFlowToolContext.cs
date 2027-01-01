using UnityEditor;
using UnityEditor.EditorTools;
using UnityEditor.ShortcutManagement;
using PiDev.WorldFlow.Core;
using UnityEngine;

namespace PiDev.WorldFlow.Editor
{
    [Icon("Packages/com.pidev.worldflow/Editor/UI/Icons/wfLogo.png")]
    [EditorToolContext("WorldFlow", null)]
    public class WorldFlowToolContext : EditorToolContext,IShortcutContext
    {
        bool previousHidden;
        public bool active => ToolManager.activeContextType==typeof(WorldFlowToolContext);

        [Shortcut("WorldFlow/Delete Active Brush",typeof(WorldFlowToolContext),KeyCode.Delete)]
        static void DeleteActiveBrush() => VolumeTool.DeleteActiveShape();

        [Shortcut("WorldFlow/Duplicate Brush or GameObject",typeof(WorldFlowToolContext),KeyCode.D,ShortcutModifiers.Action)]
        static void DuplicateBrushOrGameObject() => VolumeTool.DuplicateActiveSelection();

        public override void OnActivated()
        {
            WorldFlowEditor.StopCreateFlow();
            ShortcutManager.RegisterContext(this);
            previousHidden=Tools.hidden;
            WorldFlowEditor.ToolModeChanged+=UpdateHandles;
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
                context.ActiveCoreObjectTool==WorldFlowEditorContext.CoreObjectTool.FloorPlan;
            bool brushTransformHidesHandles=context!=null &&
                context.ActiveCoreObjectTool==WorldFlowEditorContext.CoreObjectTool.None &&
                !TerrainSculpt.IsSculptContext(context) && VolumeTool.HasTransformHandleTarget;
            Tools.hidden=previousHidden || coreToolHidesHandles || brushTransformHidesHandles;
        }

        public override void OnToolGUI(EditorWindow window)
        {
            if (window is not SceneView scene) return;
            UpdateHandles();
            if (VolumeTool.HandleDelete())
            {
                scene.Repaint();
                return;
            }
            if (WorldFlowEditor.ActiveCreateTool!=WorldFlowEditorContext.CreateTool.None) return;
            var context=WorldFlowEditor.context;
            if (context==null) return;
            if (context.ActiveCoreObjectTool==WorldFlowEditorContext.CoreObjectTool.None &&
                TerrainSculpt.IsSculptContext(context)) return;
            VolumeTool.DrawAll();
            VolumeTool.DrawAllBounds();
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
            WorldFlowEditor.StopCreateFlow();
            ShortcutManager.UnregisterContext(this);
            WorldFlowEditor.ToolModeChanged-=UpdateHandles;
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
