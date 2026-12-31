using UnityEditor;
using UnityEditor.EditorTools;
using UnityEditor.Overlays;
using System.Collections.Generic;
using UnityEngine;
using PiDev.WorldFlow.Core;
using PiDev.WorldFlow.Terrain;
using PiDev.WorldFlow;

namespace PiDev.WorldFlow.Editor
{
    [Icon("Packages/com.pidev.worldflow/Editor/UI/Icons/wfLogo.png")]
    [Overlay(typeof(SceneView), "WorldFlow", true,
        defaultDockZone = DockZone.LeftColumn,
        defaultDockPosition = DockPosition.Bottom,
        defaultDockIndex = 0,
        defaultDisplay = true,
        defaultHeight = 28,
        defaultLayout = Layout.HorizontalToolbar)]
    public class WorldFlowOverlay
        : IMGUIOverlay, ITransientOverlay, ICreateHorizontalToolbar
    {
        private const float ToolbarHeight = 26f;
        private const float ToolbarIconWidth = 28f;
        private const float CoreFactorySpacerWidth = 4f;
        private static readonly List<EditorWindow> openCreatePopups = new List<EditorWindow>();
        private static Rect createPopupScreenAnchor;

        internal static bool HasOpenCreatePopups => openCreatePopups.Count > 0;
        internal static Rect CreatePopupScreenAnchor => createPopupScreenAnchor;

        private UnityEngine.UIElements.IMGUIContainer toolbarContent;

        protected override Layout supportedLayouts => Layout.HorizontalToolbar;

        public override void OnCreated()
        {
            base.OnCreated();
            Selection.selectionChanged += OnSelectionChanged;
            WorldFlowEditor.RefreshContext();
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
            WorldFlowEditor.RefreshContext();
            // Context text changes the measured IMGUI width, so remeasure the toolbar.
            if (toolbarContent == null) return;
            toolbarContent.MarkDirtyLayout();
            toolbarContent.MarkDirtyRepaint();
        }

        public bool visible => IsAvailable;

        internal static bool IsAvailable =>
            ToolManager.activeToolType == typeof(WorldFlowTool) || HasSelectionContext();

        private static bool HasSelectionContext()
        {
            GameObject selected = Selection.activeGameObject;
            return selected != null &&
                (selected.GetComponentInParent<CanvasObject>(true) != null ||
                selected.GetComponentInParent<WorldFlowCanvas>(true) != null ||
                 selected.GetComponentInParent<CanvasLayer>(true) != null ||
                 selected.GetComponentInParent<BrushSource>(true) != null);
        }

        public override void OnGUI()
        {
            GameObject selected = Selection.activeGameObject;
            WorldFlowCanvas canvas = selected != null ? selected.GetComponentInParent<WorldFlowCanvas>(true) : null;
            CanvasObject canvasObject = selected != null ? selected.GetComponentInParent<CanvasObject>(true) : null;
            CanvasLayer layer = selected != null ? selected.GetComponentInParent<CanvasLayer>(true) : null;
            BrushSource source = selected != null ? selected.GetComponentInParent<BrushSource>(true) : null;
            if (source != null)
            {
                if (canvasObject == null) canvasObject = source.Owner;
                if (layer == null) layer = source.Layer as CanvasLayer;
                if (canvas == null && canvasObject != null)
                    canvas = canvasObject.GetComponentInParent<WorldFlowCanvas>(true);
            }
            // A canvas alone or a selection outside a WorldFlow object uses the full creation row.
            bool showFullCreate = canvasObject == null && layer == null;

            GUIStyle buttonStyle = new GUIStyle(EditorStyles.toolbarButton) { fixedHeight = ToolbarHeight, imagePosition = ImagePosition.ImageLeft };
            EditorGUILayout.BeginHorizontal();
            if (showFullCreate)
            {
                CreateWFObjectsHzButtons(buttonStyle, canvas);
            }
            else
            {
                CreateWFObjectsSingleButton(buttonStyle, canvas);
                DrawObjectLayerFactory(canvasObject, buttonStyle);
                if (canvasObject is PiDev.WorldFlow.FloorPlan.FloorPlanObject &&
                    ToolbarButton("wfFloorPlan","Draw","Edit FloorPlan sketches",buttonStyle,ContentType.IconAndText))
                    FloorPlanTool.Open(layer!=null?layer.gameObject:canvasObject.gameObject);
                GUILayout.Space(CoreFactorySpacerWidth);
                DrawCoreObjectsFactory(buttonStyle);
                if (canvasObject is PiDev.WorldFlow.TileVox.TileVoxObject tiles &&
                    ToolbarButton("wfSurface","Bake","Bake TileVox chunks",buttonStyle,ContentType.Text))
                    TerrainBakeQueue.QueueTiles(tiles);
                if (canvasObject is TerrainFieldObject sculptOwner && !sculptOwner.IsLocked() &&
                    ToolbarButton("wfSurface","Sculpt","Activate the brush and show WorldFlow Subtool",buttonStyle,ContentType.Text))
                    TerrainSculpt.StartSculpt(sculptOwner);
                if (canvasObject is HeightfieldObject height && TerrainLivePreview.Supported(height) &&
                    ToolbarButton("wfSurface",TerrainLivePreview.Active(height) ? "Stop Live" : "Live",
                        "Preview resident geometry in the active Scene View",buttonStyle,ContentType.Text))
                    TerrainLivePreview.Toggle(height);
                // Temporary terrain mesher diagnostics.
                if (canvasObject is TerrainFieldObject terrain &&
                    ToolbarButton("wfSurface", "Bake", "Bake terrain chunks and log CPU and GPU calls", buttonStyle, ContentType.Text))
                {
                    BakeTrace.Reset("Bake",terrain);
                    TerrainSculpt.FinishSculptSession(false);
                    terrain.BakeWithDiagnostics(null);
                }
                if (canvasObject is TerrainFieldObject output &&
                    ToolbarButton("wfSurface","Fuck","Delete generated [Meshes] and cancel this terrain bake",buttonStyle,ContentType.Text))
                {
                    BakeTrace.Reset("Fuck",output);
                    output.DeleteGeneratedMeshes();
                    TerrainSculpt.FinishSculptSession(false);
                }
            }
            ChunkDebug.Enabled=GUILayout.Toggle(ChunkDebug.Enabled,
                WorldFlowIcons.Get("wfSurface","CDbg","Log terrain and TileVox requests, chunk IDs and meshing batches",ContentType.Text),
                buttonStyle,GUILayout.ExpandWidth(false));
            EditorGUILayout.EndHorizontal();
        }

        private static void CreateWFObjectsHzButtons(GUIStyle buttonStyle, WorldFlowCanvas canvas)
        {
            GUIStyle labelStyle = new GUIStyle(EditorStyles.label) { alignment = TextAnchor.MiddleLeft, fixedHeight = ToolbarHeight };
            GUILayout.Label("Create:", labelStyle, GUILayout.ExpandWidth(false));
            CanvasObjectCreationMenu.GroupDefinition terrain = CanvasObjectCreationMenu.GetGroup(CanvasObjectCreationMenu.GroupId.Terrain);
            if (ToolbarButton(terrain.icon, terrain.title + " ▾", terrain.subtitle, buttonStyle))
                ShowCreatePopup(CreatePopup.Page.Terrain, canvas);
            CanvasObjectCreationMenu.GroupDefinition architectural = CanvasObjectCreationMenu.GetGroup(CanvasObjectCreationMenu.GroupId.Architectural);
            if (ToolbarButton(architectural.icon, architectural.title + " ▾", architectural.subtitle, buttonStyle))
                ShowCreatePopup(CreatePopup.Page.Architectural, canvas);
            CanvasObjectCreationMenu.EntryDefinition emptyCanvas = CanvasObjectCreationMenu.EmptyCanvas;
            if (ToolbarButton(emptyCanvas.icon, emptyCanvas.title, emptyCanvas.subtitle, buttonStyle))
                emptyCanvas.Execute(canvas, true);
        }

        private static void CreateWFObjectsSingleButton(GUIStyle buttonStyle, WorldFlowCanvas canvas)
        {
            if (ToolbarButton("wfLogo", "▾", "Create WorldFlow objects", buttonStyle, ContentType.IconAndText))
                ShowCreatePopup(CreatePopup.Page.Root, canvas);
        }

        private static void DrawObjectLayerFactory(CanvasObject canvasObject, GUIStyle buttonStyle)
        {
            if (canvasObject == null || !ToolbarButton("wfLayers", "▾", "Create a layer on this object", buttonStyle,
                    ContentType.IconAndText))
                return;

            Rect anchor = GUILayoutUtility.GetLastRect();
            anchor.y += CanvasObjectCreationMenu.PopupOffset;
            Rect screenAnchor = GUIUtility.GUIToScreenRect(anchor);
            CanvasObjectCreationMenu.LayerDefinition[] layerOptions = CanvasObjectCreationMenu.GetLayerOptions(canvasObject);
            EditorApplication.delayCall += () =>
            {
                if (canvasObject == null) return;
                CloseCreatePopups();
                CanvasObjectCreationMenu.LayerChoiceWindow.OpenAtAnchor(canvasObject, layerOptions, screenAnchor);
            };
        }

        private static void DrawCoreObjectsFactory(GUIStyle buttonStyle)
        {
            DrawCoreObjectToggle("fpSpline", "Create Spline", WorldFlowEditorContext.CoreObjectTool.Spline, buttonStyle);
            DrawCoreObjectToggle("wfHull", "Create Hull", WorldFlowEditorContext.CoreObjectTool.Volume, buttonStyle);
            DrawCoreObjectToggle("wfSurface", "Create Nurbs", WorldFlowEditorContext.CoreObjectTool.Shape, buttonStyle);
        }

        private static void DrawCoreObjectToggle(string icon, string tooltip,
            WorldFlowEditorContext.CoreObjectTool tool, GUIStyle style)
        {
            WorldFlowEditorContext context = WorldFlowEditor.context;
            bool isActive = context != null &&
                ToolManager.activeContextType == typeof(WorldFlowToolContext) &&
                context.ActiveCoreObjectTool == tool;
            GUIContent content = WorldFlowIcons.Get(icon, "", tooltip, ContentType.Icon);
            float width = content.image != null
                ? ToolbarIconWidth
                : style.CalcSize(new GUIContent(" ")).x + ToolbarIconWidth;
            bool nextActive = GUILayout.Toggle(isActive, content, style,
                GUILayout.Width(width), GUILayout.Height(ToolbarHeight));
            if (nextActive != isActive)
            {
                WorldFlowEditor.SetActiveCoreObjectTool(nextActive
                    ? tool
                    : WorldFlowEditorContext.CoreObjectTool.None);
            }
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

        private static void ShowCreatePopup(CreatePopup.Page page, WorldFlowCanvas canvas)
        {
            Rect anchor = GUILayoutUtility.GetLastRect();
            anchor.y += CanvasObjectCreationMenu.PopupOffset;
            createPopupScreenAnchor = GUIUtility.GUIToScreenRect(anchor);
            PopupWindow.Show(anchor, page == CreatePopup.Page.Root
                ? new RootCreatePopup(canvas) : new CreatePopup(page, canvas));
        }

        internal static void CloseCreatePopups()
        {
            while (openCreatePopups.Count > 0)
            {
                int lastIndex = openCreatePopups.Count - 1;
                EditorWindow popup = openCreatePopups[lastIndex];
                openCreatePopups.RemoveAt(lastIndex);
                if (popup != null) popup.Close();
            }
        }

        private class RootCreatePopup : CreatePopup
        {
            // Unity toggles an existing popup off when its content type matches the new one.
            public RootCreatePopup(WorldFlowCanvas canvas) : base(Page.Root, canvas) { }
        }

        private class CreatePopup : PopupWindowContent
        {
            public enum Page { Root, Terrain, Architectural }

            private const float PopupWidth = 360f;
            // The root menu only has short rows, so its popup is narrower than the submenus.
            private const float RootPopupWidth = 300f;

            private readonly Page page;
            private readonly WorldFlowCanvas canvas;

            private float Width => page == Page.Root ? RootPopupWidth : PopupWidth;

            public CreatePopup(Page page, WorldFlowCanvas canvas)
            {
                this.page = page;
                this.canvas = canvas;
            }

            public override void OnOpen()
            {
                if (editorWindow != null && !openCreatePopups.Contains(editorWindow))
                    openCreatePopups.Add(editorWindow);
            }

            public override void OnClose()
            {
                if (editorWindow != null) openCreatePopups.Remove(editorWindow);
            }

            public override Vector2 GetWindowSize()
            {
                int rows = 0;
                int headings = 0;
                if (page == Page.Root)
                {
                    rows = CanvasObjectCreationMenu.Groups.Length;
                }
                else
                {
                    CanvasObjectCreationMenu.GroupDefinition group = GetGroup();
                    rows = group.leadingEntries.Length;
                    headings = group.sections.Length;
                    for (int sectionIndex = 0; sectionIndex < group.sections.Length; sectionIndex++)
                        rows += group.sections[sectionIndex].entries.Length;
                }

                return new Vector2(Width, rows * CanvasObjectCreationMenu.RowHeight +
                    headings * CanvasObjectCreationMenu.HeadingHeight);
            }

            public override void OnGUI(Rect rect)
            {
                if (page == Page.Root)
                {
                    CanvasObjectCreationMenu.GroupDefinition[] groups = CanvasObjectCreationMenu.Groups;
                    for (int i = 0; i < groups.Length; i++)
                    {
                        CanvasObjectCreationMenu.GroupDefinition group = groups[i];
                        Page targetPage = group.id == CanvasObjectCreationMenu.GroupId.Terrain
                            ? Page.Terrain
                            : Page.Architectural;
                        if (CanvasObjectCreationMenu.DrawAction(group.icon, group.title, group.subtitle,
                            () => ShowSubmenu(targetPage)))
                            return;
                    }

                }
                else
                {
                    CanvasObjectCreationMenu.GroupDefinition group = GetGroup();
                    for (int entryIndex = 0; entryIndex < group.leadingEntries.Length; entryIndex++)
                    {
                        if (!CanvasObjectCreationMenu.DrawEntry(group.leadingEntries[entryIndex], canvas, true)) continue;
                        CloseCreatePopups();
                        return;
                    }

                    for (int sectionIndex = 0; sectionIndex < group.sections.Length; sectionIndex++)
                    {
                        CanvasObjectCreationMenu.SectionDefinition section = group.sections[sectionIndex];
                        Heading(section.title);
                        for (int entryIndex = 0; entryIndex < section.entries.Length; entryIndex++)
                        {
                            if (!CanvasObjectCreationMenu.DrawEntry(section.entries[entryIndex], canvas, true)) continue;
                            CloseCreatePopups();
                            return;
                        }
                    }
                }
            }

            private CanvasObjectCreationMenu.GroupDefinition GetGroup()
            {
                CanvasObjectCreationMenu.GroupId groupId = page == Page.Terrain
                    ? CanvasObjectCreationMenu.GroupId.Terrain
                    : CanvasObjectCreationMenu.GroupId.Architectural;
                return CanvasObjectCreationMenu.GetGroup(groupId);
            }

            private void ShowSubmenu(Page page)
            {
                Rect row = GUILayoutUtility.GetLastRect();
                Rect anchor = new Rect(row.xMax, row.y, 0f, 0f);
                // Offset by the parent popup's width, not the submenu's.
                anchor.x += Width;
                PopupWindow.Show(anchor, new CreatePopup(page, canvas));
            }

            private static void Heading(string text)
            {
                GUIStyle style = new GUIStyle(EditorStyles.boldLabel)
                {
                    fontSize = 13,
                    margin = new RectOffset(),
                    padding = new RectOffset(8, 0, 0, 0)
                };
                GUILayout.Label(text, style, GUILayout.Height(CanvasObjectCreationMenu.HeadingHeight));
            }
        }
    }
}
