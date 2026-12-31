using UnityEngine;
using UnityEditor;
using UnityEditor.EditorTools;
using PiDev.WorldFlow.Core;

namespace PiDev.WorldFlow.Editor
{
    public static class WorldFlowEditor
    {
        public static bool active;

        // This needs to be state based 
        // - Canvas 
        //  - Object
        //   - Layer
        //    - Element 

        public static WorldFlowEditorContext context;

        public static void Activate()
        {
            active = true;
        }

        public static void Deactivate()
        {
            active = false;
        }

        public static void RefreshContext()
        {
            if (context == null)
                context = new WorldFlowEditorContext();

            GameObject selected = Selection.activeGameObject;
            context.SelectedObject = selected;
            context.SelectedComponent = null;
            context.Canvas = null;
            context.Object = null;
            context.Layer = null;
            if (selected == null) return;

            context.Canvas = selected.GetComponentInParent<WorldFlowCanvas>(true);
            context.Object = selected.GetComponentInParent<CanvasObject>(true);
            context.Layer = selected.GetComponentInParent<CanvasLayer>(true);
            BrushSource source=selected.GetComponentInParent<BrushSource>(true);
            if (source!=null)
            {
                if (context.Object==null) context.Object=source.Owner;
                if (context.Layer==null) context.Layer=source.Layer as CanvasLayer;
                if (context.Canvas==null && context.Object!=null)
                    context.Canvas=context.Object.GetComponentInParent<WorldFlowCanvas>(true);
            }

            if (context.Object == null && context.Layer == null && selected.GetComponent<PiDev.WorldFlow.FloorPlan.DrawingPlan>()==null)
                context.ActiveCoreObjectTool = WorldFlowEditorContext.CoreObjectTool.None;

            if (context.Layer != null)
                context.SelectedComponent = context.Layer;
            else if (context.Object != null)
                context.SelectedComponent = context.Object;
            else if (context.Canvas != null)
                context.SelectedComponent = context.Canvas;
        }

        internal static event System.Action CoreToolChanged;

        public static void SetActiveCoreObjectTool(WorldFlowEditorContext.CoreObjectTool tool)
        {
            RefreshContext();
            if (context.ActiveCoreObjectTool!=tool) { VolumeTool.Close(); FloorPlanTool.Cancel(); }
            context.ActiveCoreObjectTool = tool;

            if (tool == WorldFlowEditorContext.CoreObjectTool.None)
                ToolManager.SetActiveContext<GameObjectToolContext>();
            else
                ToolManager.SetActiveContext<WorldFlowToolContext>();
            CoreToolChanged?.Invoke();
            if (tool is WorldFlowEditorContext.CoreObjectTool.Volume or WorldFlowEditorContext.CoreObjectTool.FloorPlan)
                WorldFlowSubToolOverlay.ShowBrush();
        }

        public static void ActivateContext()
        {
            RefreshContext();
            if (context.ActiveCoreObjectTool!=WorldFlowEditorContext.CoreObjectTool.None)
            {
                VolumeTool.Close();
                FloorPlanTool.Cancel();
                context.ActiveCoreObjectTool=WorldFlowEditorContext.CoreObjectTool.None;
            }
            ToolManager.SetActiveContext<WorldFlowToolContext>();
            CoreToolChanged?.Invoke();
        }

        public static void OnSceneGUI(SceneView view)
        {
        }

        public static void OnOverlayGUI()
        {
        }
    }
}
