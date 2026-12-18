using UnityEditor;
using UnityEditor.EditorTools;
using UnityEditor.Overlays;
using UnityEngine;
using WorldFlow.Core;
using PiDev.WorldFlow;

namespace WorldFlow.Editor
{
    [Overlay(typeof(SceneView), "WorldFlow", true,
        defaultDockZone = DockZone.TopToolbar,
        defaultDockPosition = DockPosition.Top,
        defaultDockIndex = 0,
        defaultDisplay = true,
        defaultHeight = 28,
        defaultLayout = Layout.HorizontalToolbar)]
    public class WorldFlowOverlay
        : IMGUIOverlay, ITransientOverlay, ICreateHorizontalToolbar
    {
        private const float ToolbarHeight = 26f;
        private const float ToolbarIconWidth = 28f;
        private const float PopupOffset = 36f;

        private UnityEngine.UIElements.IMGUIContainer toolbarContent;

        protected override Layout supportedLayouts => Layout.HorizontalToolbar;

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

        private void OnSelectionChanged()
        {
            // Context text changes the measured IMGUI width, so remeasure the toolbar.
            if (toolbarContent == null) return;
            toolbarContent.MarkDirtyLayout();
            toolbarContent.MarkDirtyRepaint();
        }

        public bool visible => ToolManager.activeToolType == typeof(WorldFlowTool) || HasSelectionContext();

        private static bool HasSelectionContext()
        {
            GameObject selected = Selection.activeGameObject;
            return selected != null &&
                (selected.GetComponentInParent<CanvasObject>(true) != null ||
                selected.GetComponentInParent<WorldFlowCanvas>(true) != null ||
                 selected.GetComponentInParent<CanvasLayer>(true) != null);
        }

        public override void OnGUI()
        {
            GameObject selected = Selection.activeGameObject;
            WorldFlowCanvas canvas = selected != null ? selected.GetComponentInParent<WorldFlowCanvas>(true) : null;
            CanvasObject canvasObject = selected != null ? selected.GetComponentInParent<CanvasObject>(true) : null;
            CanvasLayer layer = selected != null ? selected.GetComponentInParent<CanvasLayer>(true) : null;
            // A canvas alone or a selection outside a WorldFlow object uses the full creation row.
            bool showFullCreate = canvasObject == null && layer == null;

            GUIStyle buttonStyle = new GUIStyle(EditorStyles.toolbarButton) { fixedHeight = ToolbarHeight, imagePosition = ImagePosition.ImageLeft };
            EditorGUILayout.BeginHorizontal();
            if (showFullCreate)
            {
                CreateWFObjectsHzButtons(buttonStyle);
            }
            else
            {
                CreateWFObjectsSingleButton(buttonStyle);
                DrawContextButtons(selected, canvas, canvasObject, layer, buttonStyle);
            }
            EditorGUILayout.EndHorizontal();
        }

        private static void CreateWFObjectsHzButtons(GUIStyle buttonStyle)
        {
            GUIStyle labelStyle = new GUIStyle(EditorStyles.label) { alignment = TextAnchor.MiddleLeft, fixedHeight = ToolbarHeight };
            GUILayout.Label("Create:", labelStyle, GUILayout.ExpandWidth(false));
            if (ToolbarButton("wfTerrain", "Terrain ▾", "Create terrain", buttonStyle))
                ShowCreatePopup(CreatePopup.Page.Terrain);
            if (ToolbarButton("wfFloorPlan", "Architectural ▾", "Create architectural objects", buttonStyle))
                ShowCreatePopup(CreatePopup.Page.Architectural);
            ToolbarButton("wfFCanvas", "Empty Canvas", "Create an empty canvas", buttonStyle);
        }

        private static void CreateWFObjectsSingleButton(GUIStyle buttonStyle)
        {
            if (ToolbarButton("wfLogo", "▾", "Create WorldFlow objects", buttonStyle, ContentType.IconAndText))
                ShowCreatePopup(CreatePopup.Page.Root);
        }

        // Temporary buttons expose the resolved selection context while the Designer is developed.
        private static void DrawContextButtons(GameObject selected, WorldFlowCanvas canvas,
            CanvasObject canvasObject, CanvasLayer layer, GUIStyle buttonStyle)
        {
            ToolbarButton(null, "Selection: " + (selected != null ? selected.name : "None"), "", buttonStyle);
            ToolbarButton(null, "Canvas: " + (canvas != null ? canvas.name : "None"), "", buttonStyle);
            ToolbarButton(null, "Object: " + (canvasObject != null ? canvasObject.name : "None"), "", buttonStyle);
            ToolbarButton(null, "Layer: " + (layer != null ? layer.name : "None"), "", buttonStyle);
        }

        private static bool ToolbarButton(string icon, string label, string tooltip, GUIStyle style, ContentType contentType = ContentType.IconAndText)
        {
            label = " " + label;
            GUIContent content = WorldFlowIcons.Get(icon, label, tooltip, contentType);
            float width = contentType == ContentType.Icon && content.image != null
                ? ToolbarIconWidth
                : style.CalcSize(new GUIContent(label)).x + ToolbarIconWidth;
            return GUILayout.Button(content, style, GUILayout.Width(width), GUILayout.Height(ToolbarHeight));
        }

        private static void ShowCreatePopup(CreatePopup.Page page)
        {
            Rect anchor = GUILayoutUtility.GetLastRect();
            anchor.y += PopupOffset;
            PopupWindow.Show(anchor, page == CreatePopup.Page.Root ? new RootCreatePopup() : new CreatePopup(page));
        }

        private class RootCreatePopup : CreatePopup
        {
            // Unity toggles an existing popup off when its content type matches the new one.
            public RootCreatePopup() : base(Page.Root) { }
        }

        private class CreatePopup : PopupWindowContent
        {
            public enum Page { Root, Terrain, Architectural }

            private const float PopupWidth = 360f;
            private const float RowHeight = 52f;
            private const float HeadingHeight = 20f;
            private const float IconSize = 32f;
            private const float IconLeft = 8f;
            private const float IconTop = 10f;
            private const float TextLeft = 48f;
            private const float TextRight = 8f;
            private const float TitleTop = 6f;
            private const float SubtitleTop = 27f;
            private const float SubtitleHeight = 18f;

            private readonly Page page;

            public CreatePopup(Page page)
            {
                this.page = page;
            }

            public override Vector2 GetWindowSize()
            {
                int rows = page == Page.Root ? 3 : page == Page.Terrain ? 5 : 8;
                int headings = page == Page.Root ? 0 : page == Page.Terrain ? 2 : 4;
                return new Vector2(PopupWidth, rows * RowHeight + headings * HeadingHeight);
            }

            public override void OnGUI(Rect rect)
            {
                if (page == Page.Root)
                {
                    if (Item("wfTerrain", "Terrain", "Create heightfield or volumetric terrain")) ShowSubmenu(Page.Terrain);
                    if (Item("wfFloorPlan", "Architectural", "Create tilemaps, CSG and buildings")) ShowSubmenu(Page.Architectural);
                    if (Item("wfFCanvas", "Empty Canvas", "Create an empty WorldFlow canvas")) editorWindow.Close();
                }
                else if (page == Page.Terrain)
                {
                    Heading("Heightfield terrains");
                    Entry("wfTerrain", "Unity Terrain Effector", "Allows altering Unity terrain data");
                    Entry("wfTerrain", "WorldFlow Terrain", "Optimized rendering, tessellation and displacement");
                    Heading("Volumetric terrains");
                    Entry("wfTerrain", "Density Field Volume", "Caves, cliffs and overhangs");
                    Entry("wfTerrain", "Dual Contouring", "Caves, cliffs, overhangs and hard features");
                    Entry("wfTileMap", "Tilemap terrain", "Build terrain from 3D tile assets");
                }
                else
                {
                    Heading("TileVox");
                    Entry("wfTileMap", "New Voxel Tilemap Object", "Create a voxel tilemap");
                    Entry("wfTileMap", "Existing Tilemap Asset", "Place an existing tilemap asset");
                    Entry("wfFTile", "Define TileVox shapes", "Create and edit TileVox shapes");
                    Heading("Constructive Solids");
                    Entry("wfShape", "New CSG Volume", "Build geometry with additive and subtractive operations");
                    Entry("wfShape", "Place CSG Asset", "Place an existing CSG asset");
                    Entry("wfShape", "Import CSG Data", "Import constructive solids data");
                    Heading("FloorPlan Buildings");
                    Entry("wfFloorPlan", "FloorPlan Building", "Create a FloorPlan building");
                    Heading("Helpers");
                    Entry("wfQuad", "Reference Plane", "Place a reference plane");
                }
            }

            private void ShowSubmenu(Page page)
            {
                Rect row = GUILayoutUtility.GetLastRect();
                Rect anchor = new Rect(row.xMax, row.y, 0f, 0f);
                anchor.x += PopupWidth;
                PopupWindow.Show(anchor, new CreatePopup(page));
            }

            private static void Heading(string text)
            {
                GUIStyle style = new GUIStyle(EditorStyles.boldLabel)
                {
                    fontSize = 13,
                    margin = new RectOffset(),
                    padding = new RectOffset(8, 0, 0, 0)
                };
                GUILayout.Label(text, style, GUILayout.Height(HeadingHeight));
            }

            private void Entry(string icon, string title, string subtitle)
            {
                if (Item(icon, title, subtitle)) editorWindow.Close();
            }

            private static bool Item(string icon, string title, string subtitle)
            {
                Rect row = GUILayoutUtility.GetRect(0f, RowHeight, GUILayout.ExpandWidth(true));
                GUIStyle rowStyle = new GUIStyle(EditorStyles.toolbarButton) { fixedHeight = 0f, stretchHeight = true };
                bool clicked = GUI.Button(row, GUIContent.none, rowStyle);
                GUIContent iconContent = WorldFlowIcons.Get(icon, title, subtitle, ContentType.Icon);
                GUI.Label(new Rect(row.x + IconLeft, row.y + IconTop, IconSize, IconSize), iconContent);
                GUI.Label(new Rect(row.x + TextLeft, row.y + TitleTop, row.width - TextLeft - TextRight, HeadingHeight), title, EditorStyles.boldLabel);
                GUI.Label(new Rect(row.x + TextLeft, row.y + SubtitleTop, row.width - TextLeft - TextRight, SubtitleHeight), subtitle, EditorStyles.miniLabel);
                return clicked;
            }
        }
    }
}
