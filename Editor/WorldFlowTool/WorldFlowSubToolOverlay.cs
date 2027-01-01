using UnityEditor;
using UnityEditor.Overlays;
using UnityEditor.EditorTools;
using PiDev.WorldFlow.Terrain;
using UnityEngine;
using UnityEngine.UIElements;

namespace PiDev.WorldFlow.Editor
{
    [Icon("Packages/com.pidev.worldflow/Editor/UI/Icons/wfLogo.png")]
    [Overlay(typeof(SceneView), "WorldFlow.SubtoolPanel", "WorldFlow Subtool", true,
        defaultDockZone = DockZone.RightColumn,
        defaultDockPosition = DockPosition.Bottom,
        defaultDockIndex = 0,
        defaultDisplay = true,
        defaultLayout = Layout.Panel)]
    public class WorldFlowSubToolOverlay : Overlay, ITransientOverlay
    {
        internal static event System.Action ShowRequested;
        internal static void ShowBrush() => ShowRequested?.Invoke();

        void ShowControls()
        {
            displayed=true;
            OnSelectionChanged();
        }

        const float PanelWidth=300f, LabelWidth=110f;
        IMGUIContainer panel;

        protected override Layout supportedLayouts => Layout.Panel;

        public bool visible => WorldFlowOverlay.IsAvailable &&
            (WorldFlowEditor.ActiveCreateTool!=WorldFlowEditorContext.CreateTool.None ||
                CoreToolActive || VolumeTool.HasContextEditableShapes() || VolumeTool.HasActiveShapeSelection() ||
                VolumeTool.HasShapeCollectionSelection() || HasTerrainControls());

        public override void OnCreated()
        {
            base.OnCreated();
            OnSelectionChanged();
            ToolManager.activeContextChanged += OnSelectionChanged;
            ToolManager.activeToolChanged += OnSelectionChanged;
            WorldFlowEditor.ToolModeChanged += OnSelectionChanged;
            ShowRequested += ShowControls;
            Selection.selectionChanged += OnSelectionChanged;
        }

        public override void OnWillBeDestroyed()
        {
            ToolManager.activeContextChanged -= OnSelectionChanged;
            ToolManager.activeToolChanged -= OnSelectionChanged;
            WorldFlowEditor.ToolModeChanged -= OnSelectionChanged;
            ShowRequested -= ShowControls;
            Selection.selectionChanged -= OnSelectionChanged;
            panel = null;
            base.OnWillBeDestroyed();
        }

        public override VisualElement CreatePanelContent()
        {
            panel=new IMGUIContainer(DrawPanel);
            panel.style.width=PanelWidth;
            return panel;
        }

        void DrawPanel()
        {
            float previous=EditorGUIUtility.labelWidth;
            using var body=new EditorGUILayout.VerticalScope(EditorStyles.inspectorDefaultMargins);
            try
            {
                EditorGUIUtility.labelWidth=LabelWidth;
                EditorGUI.BeginChangeCheck();
                if (WorldFlowEditor.ActiveCreateTool==WorldFlowEditorContext.CreateTool.Hull)
                    VolumeTool.Panel();
                else if (WorldFlowEditor.ActiveCreateTool!=WorldFlowEditorContext.CreateTool.None)
                    EditorGUILayout.LabelField("TODO: Create " + WorldFlowEditor.ActiveCreateTool,EditorStyles.wordWrappedLabel);
                else if (CoreToolActive && WorldFlowEditor.context.ActiveCoreObjectTool==WorldFlowEditorContext.CoreObjectTool.FloorPlan)
                    FloorPlanTool.Panel();
                else if (CoreToolActive)
                    EditorGUILayout.LabelField("TODO: Subtool for " + displayName,EditorStyles.wordWrappedLabel);
                else if (VolumeTool.EditPanel()) { }
                else if (VolumeTool.EditShapesPanel()) { }
                else TerrainSculpt.DrawControls();
                if (EditorGUI.EndChangeCheck()) SceneView.RepaintAll();
            }
            finally { EditorGUIUtility.labelWidth=previous; }
        }

        void OnSelectionChanged()
        {
            WorldFlowEditor.RefreshContext();
            displayName=ContextName(WorldFlowEditor.context);
            if (panel == null) return;
            panel.MarkDirtyLayout();
            panel.MarkDirtyRepaint();
        }

        static bool CoreToolActive => ToolManager.activeContextType==typeof(WorldFlowToolContext) &&
            WorldFlowEditor.context!=null &&
            WorldFlowEditor.context.ActiveCoreObjectTool!=WorldFlowEditorContext.CoreObjectTool.None;

        static bool HasTerrainControls()
        {
            return TerrainSculpt.HasTerrainToolContext(WorldFlowEditor.context);
        }

        static string ContextName(WorldFlowEditorContext context)
        {
            if (WorldFlowEditor.ActiveCreateTool==WorldFlowEditorContext.CreateTool.Hull)
                return "Hull • "+(context.Object!=null?context.Object.name:"WorldFlow");
            if (WorldFlowEditor.ActiveCreateTool==WorldFlowEditorContext.CreateTool.Spline) return "Spline";
            if (WorldFlowEditor.ActiveCreateTool==WorldFlowEditorContext.CreateTool.Nurbs) return "Nurbs";
            if (CoreToolActive) return context.ActiveCoreObjectTool.ToString();
            if (context.Object is TerrainFieldObject)
            {
                switch (context.Layer)
                {
                    case HeightfieldPaintLayer _: return "Heightfield Sculpt";
                    case PaintDensityFieldLayer _: return "Density Sculpt";
                    case PaintHermiteLayer _: return "Hermite Sculpt";
                    case ImageHeightfieldLayer _: return "Heightfield Image";
                    case HeightmapDensityFieldLayer _: return "Density Image";
                    case HeightFieldHermiteLayer _: return "Hermite Image";
                }
            }
            var component=context.SelectedComponent;
            if (component!=null)
                return ObjectNames.NicifyVariableName(component.GetType().Name)+" · "+component.name;
            return context.SelectedObject!=null ? context.SelectedObject.name : "WorldFlow";
        }
    }
}
