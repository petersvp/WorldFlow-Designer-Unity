using UnityEditor;
using UnityEditor.Overlays;
using UnityEngine;
using PiDev.WorldFlow.Editor.UI;

namespace PiDev.WorldFlow.Editor
{
    [Icon("Packages/com.pidev.worldflow/Editor/UI/Icons/wfLogo.png")]
    [Overlay(typeof(SceneView), "WorldFlow Subtool", true,
        defaultDockZone = DockZone.RightColumn,
        defaultDockPosition = DockPosition.Bottom,
        defaultDockIndex = 0,
        defaultDisplay = true,
        defaultHeight = 26,
        defaultLayout = Layout.Panel)]
    public class WorldFlowSubToolOverlay : IMGUIOverlay, ITransientOverlay, ICreateHorizontalToolbar
    {
        const float ToolbarHeight = 26f;
        const float ToolbarSpacing = 4f;

        UnityEngine.UIElements.IMGUIContainer toolbarContent;

        protected override Layout supportedLayouts => Layout.HorizontalToolbar;

        public bool visible => WorldFlowOverlay.IsAvailable;

        public override void OnCreated()
        {
            base.OnCreated();
            Selection.selectionChanged += OnSelectionChanged;
        }

        public override void OnWillBeDestroyed()
        {
            Selection.selectionChanged -= OnSelectionChanged;
            toolbarContent = null;
            base.OnWillBeDestroyed();
        }

        public OverlayToolbar CreateHorizontalToolbarContent()
        {
            OverlayToolbar overlayToolbar = new OverlayToolbar();
            toolbarContent = new UnityEngine.UIElements.IMGUIContainer(OnGUI);
            toolbarContent.style.flexShrink = 0f;
            overlayToolbar.style.flexShrink = 0f;
            overlayToolbar.Add(toolbarContent);
            return overlayToolbar;
        }

        public override void OnGUI()
        {
            Rect toolbarRect = GUILayoutUtility.GetRect(0f, ToolbarHeight, GUILayout.ExpandWidth(true));
            WfToolbar toolbar = new WfToolbar(ToolbarHeight)
            {
                Spacing = ToolbarSpacing
            };
            toolbar.Begin(toolbarRect);
            toolbar.Label("WorldFlow Subtool", EditorStyles.boldLabel);
            toolbar.Space();
            toolbar.Label(GetActiveToolName(), EditorStyles.toolbarButton);
            toolbar.Space();
            toolbar.Label("Shared drawing controls and tool settings", EditorStyles.centeredGreyMiniLabel);
            toolbar.End();
        }

        void OnSelectionChanged()
        {
            if (toolbarContent == null) return;
            toolbarContent.MarkDirtyLayout();
            toolbarContent.MarkDirtyRepaint();
        }

        static string GetActiveToolName()
        {
            WorldFlowEditorContext context = WorldFlowEditor.context;
            if (context == null) return "No active tool";

            switch (context.ActiveCoreObjectTool)
            {
                case WorldFlowEditorContext.CoreObjectTool.Spline:
                    return "Spline";
                case WorldFlowEditorContext.CoreObjectTool.Volume:
                    return "Volume";
                case WorldFlowEditorContext.CoreObjectTool.Shape:
                    return "Shape";
                default:
                    return "No active tool";
            }
        }
    }
}
