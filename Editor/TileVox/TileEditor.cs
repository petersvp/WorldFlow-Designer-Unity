using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Callbacks;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using PiDev.TileVox;
using PiDev.WorldFlow;
using PiDev.WorldFlow;
using WfToolbar = PiDev.WorldFlow.Editor.UI.WfToolbar;
using WfTagField = PiDev.WorldFlow.Editor.UI.TagField;
using GUI = UnityEngine.GUI;
using Object = UnityEngine.Object;

namespace PiDev.WorldFlow.Editor.TileVox
{
    public class TileEditor : EditorWindow
    {
        private enum EditMode
        {
            None,
            Tile,
            Edges,
            Faces,
            Vertices
        }

        private enum GeometryTransform
        {
            MirrorHorizontal,
            MirrorVertical,
            RotateX,
            RotateY,
            RotateZ
        }

        private static readonly string[] PartNames = { "C", "+X", "-X", "+Y", "-Y", "+Z", "-Z" };
        private static readonly string[] TileTypeNames = { "Volume", "Cap" };
        private static readonly int[] VisiblePartOrder = { 1, 2, 3, 4, 5, 6, 0 };
        private static readonly Color[] PartColors =
        {
            Color.white, Color.red, new Color(1f, 0.5f, 0f), Color.green,
            Color.magenta, Color.blue, Color.cyan
        };
        private static readonly Bounds TileUnitBounds = new Bounds(Vector3.one * 0.5f, Vector3.one);

        [SerializeField] private Tile tile;
        [SerializeField] private Bounds workingBounds = new Bounds(Vector3.one * 0.5f, Vector3.one);
        [SerializeField] private bool[] visibleParts = { true, true, true, true, true, true, true };
        [SerializeField] private bool showWires = true;
        [SerializeField] private bool showCollider;
        [SerializeField] private bool showSides = true;
        [SerializeField] private EditMode editMode = EditMode.Tile;
        [SerializeField] private Vector2 previewRotation = new Vector2(45f, 30f);
        [SerializeField] private float previewZoom = 1f;

        [NonSerialized] private TileMapAsset ownerMap;
        [NonSerialized] private PreviewRenderUtility preview;
        [NonSerialized] private Texture previewTexture;
        [NonSerialized] private Vector2 previewRenderSize;
        [NonSerialized] private bool previewNeedsRender = true;
        [NonSerialized] private GameObject previewRoot;
        [NonSerialized] private MeshFilter[] partFilters;
        [NonSerialized] private MeshRenderer[] partRenderers;
        [NonSerialized] private MeshFilter[] deleteFilters;
        [NonSerialized] private MeshRenderer[] deleteRenderers;
        [NonSerialized] private MeshFilter[] wireFilters;
        [NonSerialized] private MeshRenderer[] wireRenderers;
        [NonSerialized] private MeshFilter groundGridFilter;
        [NonSerialized] private MeshRenderer groundGridRenderer;
        [NonSerialized] private Transform groundGridTransform;
        [NonSerialized] private Mesh groundGridMesh;
        [NonSerialized] private Mesh[] partMeshes;
        [NonSerialized] private Mesh[] colliderMeshes;
        [NonSerialized] private Mesh[] colliderWireMeshes;
        [NonSerialized] private Mesh[] deleteMeshes;
        [NonSerialized] private Mesh[] wireMeshes;
        [NonSerialized] private Material[] previewMaterials;
        [NonSerialized] private Material deleteMaterial;
        [NonSerialized] private Material wireMaterial;
        [NonSerialized] private Material groundGridMaterial;
        [NonSerialized] private Material previewMaterialSource;
        [NonSerialized] private UniversalAdditionalCameraData previewCameraData;
        [NonSerialized] private ScriptableRendererData configuredRendererData;
        [NonSerialized] private RenderPipelineAsset configuredPipeline;
        [NonSerialized] private WfToolbar primaryToolbar;
        [NonSerialized] private WfToolbar secondaryToolbar;
        [NonSerialized] private GUIStyle primaryButtonStyle;
        [NonSerialized] private GUIStyle sideButtonStyle;
        [NonSerialized] private GUIStyle secondaryButtonStyle;
        [NonSerialized] private GUIStyle secondaryToolbarLabelStyle;
        [NonSerialized] private GUIStyle nameFieldStyle;
        [NonSerialized] private WfTagField tagField = new WfTagField();
        [NonSerialized] private GUIStyle gridDirectionLabelStyle;
        [NonSerialized] private List<EditElementSelection> selectedElements = new List<EditElementSelection>();
        [NonSerialized] private List<PickCandidate> edgePickCandidates = new List<PickCandidate>();
        [NonSerialized] private List<PickCandidate> vertexPickCandidates = new List<PickCandidate>();
        [NonSerialized] private Vector2 mouseDownPosition;
        [NonSerialized] private bool pointerDragged;
        [NonSerialized] private bool pointerRotating;
        [NonSerialized] private Rect previewRect;
        [NonSerialized] private int previewControlId;
        [NonSerialized] private EditElementSelection hoveredElement;
        [NonSerialized] private bool hasHoveredElement;

        // Learn to sue this pattern.
        private const float PrimaryToolbarHeight = 30f;
        private const float PreviewFieldOfView = 7f;
        private const float PreviewZoomMinimum = 0.5f;
        private const float PreviewZoomMaximum = 3f;
        private const float PreviewZoomStep = 0.1f;
        private const float PreviewPitchLimit = 65f;
        private const float SelectedEdgeLineWidth = 3f;
        private const float SelectedFaceOutlineWidth = 4f;
        private const float BoundaryThreshold = 0.00001f;
        private const float CoplanarPlaneTolerance = 0.0001f;
        private const float CoplanarNormalDotTolerance = 0.9999f;
        private const float ColliderWireOffset = 0.0005f;
        private const int NegativeYPart = 4;
        private const float SecondaryToolbarHeight = 24f;
        private const float SecondaryToolbarControlInset = 2f;
        private const float SecondaryToolbarControlHeight = SecondaryToolbarHeight - SecondaryToolbarControlInset;
        private const float SideToggleWidth = 28f;
        private const float TileNameMaximumWidth = 100f;
        private const float TileNameWindowWidthRatio = 0.24f;
        private const float TileTypePopupWidth = 64f;
        private const float QuarterTurnDegrees = 90f;
        private const float AssignmentButtonTint = 0.45f;
        private const float HoverVertexRadius = 5f;
        private const float SelectionDragThreshold = 3f;
        private const float MarqueeFillAlpha = 0.12f;
        private const float MarqueeOutlineWidth = 1.5f;
        private const float GroundGridHeight = 0.001f;
        private const float GroundGridExtension = 0.5f;
        private const float GridArrowInset = 0.12f;
        private const float GridArrowLabelOffset = 0.08f;
        private const float GridArrowLineWidth = 2f;
        private const float GridArrowHeadLength = 8f;
        private const float GridArrowHeadHalfWidth = 4f;
        private const float GridArrowLabelWidth = 28f;
        private const float GridArrowLabelHeight = 18f;
        private const int GridArrowFontSize = 11;

        private struct PickCandidate
        {
            public EditElementSelection selection;
            public float distance;
            public Vector2 screenPoint;
            public Vector3 worldPoint;
        }

        private delegate bool UpdateTagList(string[] existingTags, out string[] updatedTags);

        [MenuItem("Window/WorldFlow/Tile Editor")]
        private static void OpenSelectedTile()
        {
            Open(Selection.activeObject as Tile);
        }

        [OnOpenAsset(2)]
        public static bool OnOpenAsset(int instanceId, int line)
        {
            Tile asset = EditorUtility.InstanceIDToObject(instanceId) as Tile;
            if (asset == null) return false;
            Open(asset);
            return true;
        }

        internal static void Open(Tile asset)
        {
            if (asset == null) return;
            TileEditor window = GetWindow<TileEditor>();
            window.SetTile(asset);
            window.Show();
        }

        private void OnEnable()
        {
            Undo.undoRedoPerformed -= OnUndoRedo;
            Undo.undoRedoPerformed += OnUndoRedo;
            wantsMouseMove = true;
            EnsureVisibleParts();
            if (selectedElements == null) selectedElements = new List<EditElementSelection>();
            if (tagField == null) tagField = new WfTagField();
            if (edgePickCandidates == null) edgePickCandidates = new List<PickCandidate>();
            if (vertexPickCandidates == null) vertexPickCandidates = new List<PickCandidate>();
            preview = new PreviewRenderUtility();
            previewCameraData = preview.camera.GetComponent<UniversalAdditionalCameraData>();
            if (previewCameraData == null)
                previewCameraData = preview.camera.gameObject.AddComponent<UniversalAdditionalCameraData>();
            preview.camera.allowMSAA = true;
            previewCameraData.volumeLayerMask = ~0;
            previewCameraData.volumeTrigger = preview.camera.transform;
            CreatePreviewObjects();
            BuildPreviewMaterials();
            if (tile != null)
            {
                ClearManualClassificationFlags(tile);
                SetTile(tile);
            }
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= OnUndoRedo;
            if (preview != null)
            {
                preview.Cleanup();
                preview = null;
            }
            previewTexture = null;
            previewNeedsRender = true;
            DestroyPreviewMeshes();
            if (groundGridMesh != null) DestroyImmediate(groundGridMesh);
            groundGridMesh = null;
            DestroyPreviewMaterials();
        }

        private void OnUndoRedo()
        {
            if (tile != null) InvalidateTilePreview();
            Repaint();
        }

        private void SetTile(Tile asset)
        {
            if (asset == null) return;
            bool changedTile = tile != asset;
            tile = asset;
            ownerMap = FindOwnerMap(tile);
            if (changedTile && TilemapEditor.TryGetPreviewRotation(tile, out Vector2 mapPreviewRotation))
                previewRotation = mapPreviewRotation;
            if (changedTile)
            {
                editMode = EditMode.Tile;
                workingBounds = TileUnitBounds;
                ClearManualClassificationFlags(tile);
            }
            selectedElements.Clear();
            tagField.ClearInput();
            if (workingBounds.size == Vector3.zero) workingBounds = TileUnitBounds;
            titleContent = WorldFlowIcons.Get("wfStructure", "3D tile", "Tile editor",
                ContentType.IconAndText);
            BuildPreviewMaterials();
            RebuildPreviewMeshes();
            Repaint();
        }

        private void OnGUI()
        {
            EnsureVisibleParts();
            if (tile == null)
            {
                EditorGUI.LabelField(new Rect(8f, 8f, position.width - 16f, 24f),
                    "Open or select a Tile asset to edit it.");
                return;
            }

            DrawToolbar();
            DrawContextToolbar();
            float toolbarStackHeight = PrimaryToolbarHeight + SecondaryToolbarHeight;
            previewRect = new Rect(0f, toolbarStackHeight, position.width,
                Mathf.Max(0f, position.height - toolbarStackHeight));
            HandlePreviewInput(previewRect);
            HandleEditorShortcuts(previewRect);
            DrawPreview(previewRect);
            HandleDrop(previewRect);
        }

        private void DrawToolbar()
        {
            EnsureStyles();
            Rect row = new Rect(0f, 0f, position.width, PrimaryToolbarHeight);
            primaryToolbar.Begin(row);

            DrawEditModeToggle(primaryToolbar, EditMode.Tile, "wfStructure", "Tile");
            DrawEditModeToggle(primaryToolbar, EditMode.Edges, "Edge", "Edge");
            DrawEditModeToggle(primaryToolbar, EditMode.Faces, "Face", "Face");
            DrawEditModeToggle(primaryToolbar, EditMode.Vertices, "Vertex", "Vertex");

            primaryToolbar.Space();


            primaryToolbar.Label("Show:", EditorStyles.label);

            bool nextShowWires = DrawIconToggle(primaryToolbar, showWires, "wfWirePreview", "Wires");
            if (nextShowWires != showWires)
            {
                showWires = nextShowWires;
                previewNeedsRender = true;
            }
            bool nextShowCollider = DrawIconToggle(primaryToolbar, showCollider, "wfHull", "Collider");
            if (nextShowCollider != showCollider)
            {
                showCollider = nextShowCollider;
                selectedElements.Clear();
                hasHoveredElement = false;
                previewNeedsRender = true;
            }
            bool showAssignmentColors = DrawIconToggle(primaryToolbar, showSides, "Face", "Sides");
            if (showAssignmentColors != showSides)
            {
                showSides = showAssignmentColors;
                UpdateSidePreviewColors();
            }
            primaryToolbar.Space();

            Color previous = GUI.backgroundColor;
            foreach (int part in VisiblePartOrder)
            {
                GUI.backgroundColor = Color.Lerp(Color.gray, PartColors[part], 1);
                bool nextVisible = primaryToolbar.Toggle(visibleParts[part],
                    new GUIContent(PartNames[part]), sideButtonStyle, SideToggleWidth);
                if (nextVisible != visibleParts[part]) previewNeedsRender = true;
                visibleParts[part] = nextVisible;
            }
            GUI.backgroundColor = previous;

            //primaryToolbar.Label("Edit:", EditorStyles.label);
            primaryToolbar.End();
        }

        private bool DrawIconToggle(WfToolbar toolbar, bool value, string iconName, string label)
        {
            GUIContent content = WorldFlowIcons.Get(iconName, label,
                "Show " + label.ToLowerInvariant(), ContentType.Icon);
            return toolbar.Toggle(value, content);
        }

        private void DrawEditModeToggle(WfToolbar toolbar, EditMode mode, string iconName, string label)
        {
            bool active = editMode == mode;
            bool next = toolbar.Toggle(active,
                WorldFlowIcons.Get(iconName, label, "Edit " + label.ToLowerInvariant(), ContentType.IconAndText),
                primaryButtonStyle);
            if (next && !active) SetEditMode(mode);
            else if (!next && active) SetEditMode(EditMode.None);
        }

        private void DrawContextToolbar()
        {
            EnsureStyles();
            Rect row = new Rect(0f, PrimaryToolbarHeight, position.width, SecondaryToolbarHeight);
            secondaryToolbar.Begin(row);
            if (editMode == EditMode.Tile)
            {
                DrawTileContextToolbar();
            }
            else if (editMode != EditMode.None)
            {
                DrawElementContextToolbar();
            }
            secondaryToolbar.End();
        }

        private void DrawTileContextToolbar()
        {
            float nameWidth = Mathf.Min(TileNameMaximumWidth, position.width * TileNameWindowWidthRatio);
            string nextName = secondaryToolbar.TextField(tile.name, nameFieldStyle, nameWidth);
            if (nextName != tile.name)
            {
                Undo.RecordObject(tile, "Rename Tile");
                tile.name = nextName;
                EditorUtility.SetDirty(tile);
                titleContent = WorldFlowIcons.Get("wfStructure", "3D tile", "Tile editor",
                    ContentType.IconAndText);
                EditorApplication.RepaintProjectWindow();
            }

            int currentType = (int)tile.tileMode;
            int nextType = EditorGUILayout.Popup(currentType, TileTypeNames, EditorStyles.popup,
                GUILayout.Width(TileTypePopupWidth), GUILayout.Height(SecondaryToolbarControlHeight));
            if (nextType != currentType) SetTileMode((TileMode)nextType);

            secondaryToolbar.Space();
            DrawTransformGroup(secondaryToolbar, "Mirror", GeometryTransform.MirrorHorizontal, 2);
            DrawTransformGroup(secondaryToolbar, "Rot", GeometryTransform.RotateX, 3);
        }

        private void DrawElementContextToolbar()
        {
            DrawPreserveToggle();
            DrawTagEditor();
            bool showAssignments = editMode == EditMode.Faces;
            if (showAssignments)
            {
                DrawFaceUVControls();
                DrawAssignmentControls();
            }
            secondaryToolbar.Space();
            if (secondaryToolbar.Button(new GUIContent("Set bounds"), secondaryButtonStyle))
                FitTileToSelectionBounds();
            if (tile.tileMode == TileMode.Cap && secondaryToolbar.Button(
                    new GUIContent("Align Plane", "Move selected triangles vertically until their selection bounds center lies on the -Y plane."),
                    secondaryButtonStyle))
                AlignSelectedTrianglesToFloor();
        }

        private void DrawPreserveToggle()
        {
            bool canEdit = !showCollider && selectedElements.Count > 0;
            bool allPreserved = canEdit;
            foreach (EditElementSelection selection in selectedElements)
            {
                if (!TileSelectionUtility.TryGetTriangle(tile, selection,
                        out TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle triangle)) continue;
                allPreserved &= IsElementPreserved(triangle, selection);
            }

            EditorGUI.BeginDisabledGroup(!canEdit);
            bool nextPreserved = secondaryToolbar.Toggle(allPreserved,
                WorldFlowIcons.Get("uiLock", "Lock", "Preserve selected geometry", ContentType.Icon));
            EditorGUI.EndDisabledGroup();
            if (nextPreserved != allPreserved && canEdit)
                SetSelectedElementsPreserved(nextPreserved);
        }

        private bool IsElementPreserved(
            TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle triangle,
            EditElementSelection selection)
        {
            if (editMode == EditMode.Vertices)
                return GetVertex(triangle, selection.vertex).Preserved;
            if (editMode == EditMode.Faces) return triangle.face.Preserved;
            if (selection.edge == 1) return triangle.edgeBC.Preserved;
            if (selection.edge == 2) return triangle.edgeCA.Preserved;
            return triangle.edgeAB.Preserved;
        }

        private void SetSelectedElementsPreserved(bool value)
        {
            if (tile == null || selectedElements.Count == 0) return;
            Undo.RegisterCompleteObjectUndo(tile, value
                ? "Preserve Tile Geometry" : "Unpreserve Tile Geometry");
            foreach (EditElementSelection selection in selectedElements)
            {
                if (!TileSelectionUtility.TryGetTriangle(tile, selection,
                        out TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle triangle)) continue;
                SetElementPreserved(ref triangle, selection, value);
                TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge> mesh =
                    TilemapEditor.GetTilePart(tile, selection.part);
                mesh.triangles[selection.triangle] = triangle;
            }
            EditorUtility.SetDirty(tile);
            Repaint();
        }

        private void SetElementPreserved(
            ref TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle triangle,
            EditElementSelection selection, bool value)
        {
            if (editMode == EditMode.Vertices)
            {
                if (selection.vertex == 1) triangle.b.Preserved = value;
                else if (selection.vertex == 2) triangle.c.Preserved = value;
                else triangle.a.Preserved = value;
            }
            else if (editMode == EditMode.Faces)
            {
                triangle.face.Preserved = value;
            }
            else if (editMode == EditMode.Edges)
            {
                if (selection.edge == 1) triangle.edgeBC.Preserved = value;
                else if (selection.edge == 2) triangle.edgeCA.Preserved = value;
                else triangle.edgeAB.Preserved = value;
            }
        }

        private void DrawFaceUVControls()
        {
            bool hasFaces = false;
            bool allFloor = true;
            bool allWall = true;
            foreach (EditElementSelection selection in selectedElements)
            {
                if (showCollider) break;
                if (selection.edge >= 0 || selection.vertex >= 0 ||
                    !TileSelectionUtility.TryGetTriangle(tile, selection,
                        out TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle triangle)) continue;
                hasFaces = true;
                allFloor &= triangle.face.uvOrientation == Tile.Face.UVOrientation.Floor;
                allWall &= triangle.face.uvOrientation == Tile.Face.UVOrientation.Wall;
            }

            EditorGUI.BeginDisabledGroup(showCollider || !hasFaces);
            secondaryToolbar.Label("UV", secondaryToolbarLabelStyle);
            bool nextFloor = secondaryToolbar.Toggle(allFloor && hasFaces,
                WorldFlowIcons.Get("fpFloor", "Floor", "Use floor-oriented UV tiling", ContentType.Icon),
                secondaryToolbar.ButtonStyle);
            bool nextWall = secondaryToolbar.Toggle(allWall && hasFaces,
                WorldFlowIcons.Get("fpWall", "Wall", "Use wall-oriented UV tiling", ContentType.Icon),
                secondaryToolbar.ButtonStyle);
            EditorGUI.EndDisabledGroup();

            if (nextFloor != (allFloor && hasFaces))
                SetSelectedFaceUVOrientation(nextFloor
                    ? Tile.Face.UVOrientation.Floor : Tile.Face.UVOrientation.Default);
            else if (nextWall != (allWall && hasFaces))
                SetSelectedFaceUVOrientation(nextWall
                    ? Tile.Face.UVOrientation.Wall : Tile.Face.UVOrientation.Default);
        }

        private void SetSelectedFaceUVOrientation(Tile.Face.UVOrientation orientation)
        {
            if (tile == null) return;
            Undo.RegisterCompleteObjectUndo(tile, "Set Tile Face UV Orientation");
            foreach (EditElementSelection selection in selectedElements)
            {
                if (selection.edge >= 0 || selection.vertex >= 0 ||
                    !TileSelectionUtility.TryGetTriangle(tile, selection,
                        out TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle triangle)) continue;
                triangle.face.uvOrientation = orientation;
                TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge> mesh =
                    TilemapEditor.GetTilePart(tile, selection.part);
                mesh.triangles[selection.triangle] = triangle;
            }
            EditorUtility.SetDirty(tile);
            Repaint();
        }

        private void DrawTagEditor()
        {
            secondaryToolbar.Label("Tags:");
            tagField.Draw(showCollider ? Array.Empty<string>() : GetSelectedTags(),
                AddSelectedTag, RemoveSelectedTag,
                SecondaryToolbarControlHeight, !showCollider && tile != null && selectedElements.Count > 0);
        }

        private void DrawAssignmentControls()
        {
            secondaryToolbar.Space();
            secondaryToolbar.Label("Assign to");
            if (tile.tileMode == TileMode.Cap)
            {
                if (secondaryToolbar.Button(new GUIContent("Cap", "Assign selected faces to the cap mesh."),
                        secondaryButtonStyle))
                    AssignSelectedElements(0);
                DrawDeleteAssignmentButton();
                return;
            }

            Color previous = GUI.backgroundColor;
            foreach (int part in VisiblePartOrder)
            {
                GUI.backgroundColor = Color.Lerp(Color.gray, PartColors[part], AssignmentButtonTint);
                string label = PartNames[part];
                if (secondaryToolbar.Button(new GUIContent(label, "Assign selected elements to " + label),
                        secondaryButtonStyle, SideToggleWidth))
                    AssignSelectedElements(part);
            }
            GUI.backgroundColor = previous;
            DrawDeleteAssignmentButton();
            if (secondaryToolbar.Button(new GUIContent("Reset",
                    "Clear manual assignments and classify triangles automatically"), secondaryButtonStyle))
                ResetManualAssignments();
        }

        private void DrawDeleteAssignmentButton()
        {
            EditorGUI.BeginDisabledGroup(showCollider);
            Color previous = GUI.backgroundColor;
            GUI.backgroundColor = Color.red;
            string tooltip = tile.tileMode == TileMode.Cap
                ? "Mark faces as X. They remain in their classified part; Delete removes them."
                : "Mark faces as X. Delete removes them.";
            if (secondaryToolbar.Button(new GUIContent("X", tooltip),
                    secondaryButtonStyle))
                MarkSelectedFacesForDeletion();
            GUI.backgroundColor = previous;
            EditorGUI.EndDisabledGroup();
        }

        private void DrawTransformGroup(WfToolbar toolbar, string label, GeometryTransform firstOperation,
            int buttonCount)
        {
            toolbar.Label(label, secondaryToolbarLabelStyle);
            for (int i = 0; i < buttonCount; i++)
            {
                GeometryTransform operation = (GeometryTransform)((int)firstOperation + i);
                string buttonLabel;
                if (operation == GeometryTransform.MirrorHorizontal) buttonLabel = "H";
                else if (operation == GeometryTransform.MirrorVertical) buttonLabel = "V";
                else if (operation == GeometryTransform.RotateX) buttonLabel = "X";
                else if (operation == GeometryTransform.RotateY) buttonLabel = "Y";
                else buttonLabel = "Z";
                if (toolbar.Button(new GUIContent(buttonLabel), secondaryButtonStyle))
                    ApplyGeometryTransform(operation);
            }
            toolbar.Space();
        }

        private void EnsureStyles()
        {
            if (primaryToolbar == null) primaryToolbar = new WfToolbar(PrimaryToolbarHeight);
            if (secondaryToolbar == null) secondaryToolbar = new WfToolbar(SecondaryToolbarHeight);
            if (primaryButtonStyle == null)
                primaryButtonStyle = primaryToolbar.CreateButtonStyle(GUI.skin.button);
            if (sideButtonStyle == null)
                sideButtonStyle = primaryToolbar.CreateButtonStyle(GUI.skin.button);
            if (secondaryButtonStyle == null)
                secondaryButtonStyle = secondaryToolbar.CreateButtonStyle(GUI.skin.button);
            if (secondaryToolbarLabelStyle == null)
                secondaryToolbarLabelStyle = new GUIStyle(EditorStyles.miniLabel)
                {
                    alignment = TextAnchor.MiddleCenter
                };
            if (nameFieldStyle == null)
            {
                nameFieldStyle = new GUIStyle(EditorStyles.textField);
                nameFieldStyle.normal.background = null;
                nameFieldStyle.hover.background = null;
                nameFieldStyle.active.background = null;
                nameFieldStyle.focused.background = null;
                nameFieldStyle.border = new RectOffset();
                nameFieldStyle.padding = new RectOffset(2, 2, 2, 2);
            }
        }

        private void DrawPreview(Rect rect)
        {
            if (Event.current.type != EventType.Repaint || preview == null || previewMaterials == null) return;
            Color background = GetBackgroundColor();
            EditorGUI.DrawRect(rect, background);
            if (rect.width <= 0f || rect.height <= 0f) return;

            float renderScale = ownerMap != null && ownerMap.appearanceSettings != null
                ? Mathf.Max(0.1f, ownerMap.appearanceSettings.renderScale) : 2f;
            Vector2 renderSize = rect.size * renderScale;
            if (previewNeedsRender || previewTexture == null || previewRenderSize != renderSize)
            {
                preview.BeginPreview(new Rect(0f, 0f, renderSize.x, renderSize.y), GUIStyle.none);
                ConfigureCamera(renderSize, background);
                Quaternion rotation = Quaternion.Euler(-previewRotation.y, 0f, 0f) *
                                      Quaternion.Euler(0f, -previewRotation.x, 0f);
                previewRoot.transform.SetPositionAndRotation(rotation * -TileUnitBounds.center, rotation);
                previewRoot.transform.localScale = Vector3.one;

                for (int part = 0; part < PartNames.Length; part++)
                {
                    bool visible = IsPartVisible(part);
                    Mesh solidMesh = showCollider ? colliderMeshes[part] : partMeshes[part];
                    partFilters[part].sharedMesh = solidMesh;
                    partRenderers[part].sharedMaterial = previewMaterials[part];
                    partRenderers[part].enabled = visible && solidMesh != null;
                    deleteFilters[part].sharedMesh = deleteMeshes[part];
                    deleteRenderers[part].sharedMaterial = deleteMaterial;
                    deleteRenderers[part].enabled = !showCollider && visible && deleteMeshes[part] != null;
                    wireFilters[part].sharedMesh = showCollider
                        ? colliderWireMeshes[part] : wireMeshes[part];
                    wireRenderers[part].sharedMaterial = wireMaterial;
                    Mesh wireMesh = showCollider ? colliderWireMeshes[part] : wireMeshes[part];
                    wireRenderers[part].enabled = showWires && visible && wireMesh != null;
                }
                groundGridFilter.sharedMesh = groundGridMesh;
                groundGridRenderer.sharedMaterial = groundGridMaterial;
                groundGridRenderer.enabled = groundGridMesh != null && groundGridMaterial != null;

                preview.Render(allowScriptableRenderPipeline: true, updatefov: false);
                previewTexture = preview.EndPreview();
                previewRenderSize = renderSize;
                previewNeedsRender = false;
            }
            if (previewTexture != null) GUI.DrawTexture(rect, previewTexture, ScaleMode.ScaleToFit, true);
            DrawGridDirections(rect);
            DrawWorkingBounds(rect);
            DrawSelection(rect);
            DrawHoveredElement(rect);
            DrawSelectionMarquee(rect);
        }

        private void ConfigureCamera(Vector2 renderSize, Color background)
        {
            TileMapAsset.AppearanceSettings appearance = ownerMap != null ? ownerMap.appearanceSettings : null;
            preview.camera.cameraType = CameraType.Game;
            preview.camera.clearFlags = CameraClearFlags.SolidColor;
            preview.camera.backgroundColor = background;
            preview.camera.orthographic = false;
            preview.camera.allowMSAA = true;
            preview.camera.fieldOfView = PreviewFieldOfView;
            preview.camera.aspect = renderSize.x / renderSize.y;
            float distance = appearance != null ? Mathf.Max(0.1f, appearance.cameraDistance) : 14f;
            distance /= Mathf.Clamp(previewZoom, PreviewZoomMinimum, PreviewZoomMaximum);
            preview.camera.transform.position = new Vector3(0f, 0f, -distance);
            preview.camera.transform.rotation = Quaternion.identity;
            preview.camera.nearClipPlane = 0.01f;
            preview.camera.farClipPlane = distance * 4f;
            previewCameraData.renderPostProcessing = appearance != null && appearance.postProcessingEnabled;
            previewCameraData.renderShadows = appearance == null || appearance.dropShadows;
            previewCameraData.volumeLayerMask = ~0;
            previewCameraData.volumeTrigger = preview.camera.transform;
            ConfigureRendererData();
            TileMapAsset.Lighting lighting = appearance != null ? appearance.lighting :
                new TileMapAsset.Lighting
                {
                    light0Color = Color.white,
                    light0Intensity = 1f,
                    light1Color = Color.white,
                    light1Intensity = 1f
                };
            if (preview.lights.Length > 0)
            {
                preview.lights[0].color = lighting.light0Color;
                preview.lights[0].intensity = lighting.light0Intensity;
                preview.lights[0].shadows = appearance != null && appearance.dropShadows
                    ? LightShadows.Soft : LightShadows.None;
            }
            if (preview.lights.Length > 1)
            {
                preview.lights[1].color = lighting.light1Color;
                preview.lights[1].intensity = lighting.light1Intensity;
                preview.lights[1].shadows = appearance != null && appearance.dropShadows
                    ? LightShadows.Soft : LightShadows.None;
            }
        }

        private void ConfigureRendererData()
        {
            RenderPipelineAsset pipeline = GraphicsSettings.currentRenderPipeline;
            ScriptableRendererData requested = ownerMap != null ? ownerMap.previewRendererData : null;
            if (configuredRendererData == requested && configuredPipeline == pipeline) return;
            int rendererIndex = -1;
            UniversalRenderPipelineAsset urp = pipeline as UniversalRenderPipelineAsset;
            if (requested != null && urp != null)
            {
                var serialized = new SerializedObject(urp);
                SerializedProperty renderers = serialized.FindProperty("m_RendererDataList");
                if (renderers != null && renderers.isArray)
                {
                    for (int i = 0; i < renderers.arraySize; i++)
                    {
                        if (renderers.GetArrayElementAtIndex(i).objectReferenceValue != requested) continue;
                        rendererIndex = i;
                        break;
                    }
                }
            }
            previewCameraData.SetRenderer(rendererIndex);
            configuredRendererData = requested;
            configuredPipeline = pipeline;
        }

        private void CreatePreviewObjects()
        {
            previewRoot = new GameObject("Tile Editor Preview") { hideFlags = HideFlags.HideAndDontSave };
            partFilters = new MeshFilter[PartNames.Length];
            partRenderers = new MeshRenderer[PartNames.Length];
            deleteFilters = new MeshFilter[PartNames.Length];
            deleteRenderers = new MeshRenderer[PartNames.Length];
            wireFilters = new MeshFilter[PartNames.Length];
            wireRenderers = new MeshRenderer[PartNames.Length];
            for (int part = 0; part < PartNames.Length; part++)
            {
                GameObject solidObject = new GameObject(PartNames[part]) { hideFlags = HideFlags.HideAndDontSave };
                solidObject.transform.SetParent(previewRoot.transform, false);
                partFilters[part] = solidObject.AddComponent<MeshFilter>();
                partRenderers[part] = solidObject.AddComponent<MeshRenderer>();
                partRenderers[part].shadowCastingMode = ShadowCastingMode.On;
                partRenderers[part].receiveShadows = true;
                GameObject deleteObject = new GameObject("Deleted " + PartNames[part])
                    { hideFlags = HideFlags.HideAndDontSave };
                deleteObject.transform.SetParent(previewRoot.transform, false);
                deleteFilters[part] = deleteObject.AddComponent<MeshFilter>();
                deleteRenderers[part] = deleteObject.AddComponent<MeshRenderer>();
                deleteRenderers[part].shadowCastingMode = ShadowCastingMode.Off;
                deleteRenderers[part].receiveShadows = false;
                GameObject wireObject = new GameObject("Wire " + PartNames[part])
                    { hideFlags = HideFlags.HideAndDontSave };
                wireObject.transform.SetParent(previewRoot.transform, false);
                wireFilters[part] = wireObject.AddComponent<MeshFilter>();
                wireRenderers[part] = wireObject.AddComponent<MeshRenderer>();
                wireRenderers[part].shadowCastingMode = ShadowCastingMode.Off;
                wireRenderers[part].receiveShadows = false;
            }
            GameObject groundGridObject = new GameObject("Ground Grid")
                { hideFlags = HideFlags.HideAndDontSave };
            groundGridObject.transform.SetParent(previewRoot.transform, false);
            groundGridTransform = groundGridObject.transform;
            groundGridFilter = groundGridObject.AddComponent<MeshFilter>();
            groundGridRenderer = groundGridObject.AddComponent<MeshRenderer>();
            groundGridRenderer.shadowCastingMode = ShadowCastingMode.Off;
            groundGridRenderer.receiveShadows = false;
            groundGridMesh = CreateGroundGridMesh();
            groundGridFilter.sharedMesh = groundGridMesh;
            preview.AddSingleGO(previewRoot);
        }

        private void BuildPreviewMaterials()
        {
            DestroyPreviewMaterials();
            Material source = ownerMap != null && ownerMap.appearanceSettings != null
                ? ownerMap.appearanceSettings.material : null;
            previewMaterialSource = source;
            Shader shader = source != null ? source.shader : Shader.Find("Universal Render Pipeline/Simple Lit");
            if (shader == null) shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Unlit/Color");
            if (shader == null) return;
            previewMaterials = new Material[PartNames.Length];
            previewMaterials[0] = source != null ? new Material(source) : new Material(shader);
            previewMaterials[0].hideFlags = HideFlags.HideAndDontSave;
            for (int part = 1; part < PartNames.Length; part++)
            {
                previewMaterials[part] = new Material(previewMaterials[0]) { hideFlags = HideFlags.HideAndDontSave };
            }
            UpdateSidePreviewColors();
            wireMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave, renderQueue = 3000 };
            SetMaterialColor(wireMaterial, new Color(0.06f, 0.06f, 0.06f, 1f));
            deleteMaterial = new Material(wireMaterial) { hideFlags = HideFlags.HideAndDontSave };
            SetMaterialColor(deleteMaterial, Color.red);
            Shader gridShader = Shader.Find("Universal Render Pipeline/Unlit");
            if (gridShader == null) gridShader = Shader.Find("Unlit/Color");
            if (gridShader != null)
            {
                groundGridMaterial = new Material(gridShader) { hideFlags = HideFlags.HideAndDontSave };
                SetMaterialColor(groundGridMaterial, new Color(0.45f, 0.45f, 0.45f, 1f));
                groundGridRenderer.sharedMaterial = groundGridMaterial;
            }
        }

        private static Mesh CreateGroundGridMesh()
        {
            float min = TileUnitBounds.min.x;
            float max = TileUnitBounds.max.x;
            float start = min - GroundGridExtension;
            float end = max + GroundGridExtension;
            float y = TileUnitBounds.min.y + GroundGridHeight;
            var mesh = new Mesh { name = "Tile Ground Grid", hideFlags = HideFlags.HideAndDontSave };
            mesh.vertices = new[]
            {
                new Vector3(start, y, min), new Vector3(end, y, min),
                new Vector3(start, y, max), new Vector3(end, y, max),
                new Vector3(min, y, start), new Vector3(min, y, end),
                new Vector3(max, y, start), new Vector3(max, y, end)
            };
            mesh.SetIndices(new[] { 0, 1, 2, 3, 4, 5, 6, 7 }, MeshTopology.Lines, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static void SetMaterialColor(Material material, Color color)
        {
            material.color = color;
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
            if (material.HasProperty("_Color")) material.SetColor("_Color", color);
        }

        private void UpdateSidePreviewColors()
        {
            if (previewMaterials == null || previewMaterials.Length != PartNames.Length ||
                previewMaterials[0] == null) return;

            Color baseColor = previewMaterials[0].color;
            for (int part = 1; part < PartNames.Length; part++)
            {
                if (previewMaterials[part] == null) continue;
                bool showPartColors = showSides;
                SetMaterialColor(previewMaterials[part], showPartColors ? PartColors[part] : baseColor);
            }
            previewNeedsRender = true;
        }

        private void RebuildPreviewMeshes()
        {
            previewNeedsRender = true;
            DestroyPreviewMeshes();
            if (tile == null) return;
            partMeshes = new Mesh[PartNames.Length];
            colliderMeshes = new Mesh[PartNames.Length];
            colliderWireMeshes = new Mesh[PartNames.Length];
            deleteMeshes = new Mesh[PartNames.Length];
            wireMeshes = new Mesh[PartNames.Length];
            for (int part = 0; part < PartNames.Length; part++)
            {
                partMeshes[part] = TilemapEditor.CreatePreviewPartMesh(tile, part, false);
                colliderMeshes[part] = CreateColliderPreviewMesh(
                    TilemapEditor.GetTileColliderPart(tile, part));
                colliderWireMeshes[part] = CreateColliderWireMesh(
                    TilemapEditor.GetTileColliderPart(tile, part));
                deleteMeshes[part] = TilemapEditor.CreatePreviewWireMesh(tile, part, true);
                wireMeshes[part] = TilemapEditor.CreatePreviewWireMesh(tile, part, false);
            }
            Repaint();
        }

        private void DestroyPreviewMeshes()
        {
            if (partMeshes != null)
                foreach (Mesh mesh in partMeshes)
                    if (mesh != null) DestroyImmediate(mesh);
            if (colliderMeshes != null)
                foreach (Mesh mesh in colliderMeshes)
                    if (mesh != null) DestroyImmediate(mesh);
            if (colliderWireMeshes != null)
                foreach (Mesh mesh in colliderWireMeshes)
                    if (mesh != null) DestroyImmediate(mesh);
            if (deleteMeshes != null)
                foreach (Mesh mesh in deleteMeshes)
                    if (mesh != null) DestroyImmediate(mesh);
            if (wireMeshes != null)
                foreach (Mesh mesh in wireMeshes)
                    if (mesh != null) DestroyImmediate(mesh);
            partMeshes = null;
            colliderMeshes = null;
            colliderWireMeshes = null;
            deleteMeshes = null;
            wireMeshes = null;
        }

        private static Mesh CreateColliderPreviewMesh(TriangleMeshV<Vector3> triangles)
        {
            if (triangles == null || triangles.triangles == null || triangles.triangles.Count == 0)
                return null;

            const int verticesPerTriangle = 3;
            int vertexCount = triangles.triangles.Count * verticesPerTriangle;
            var vertices = new Vector3[vertexCount];
            var indices = new int[vertexCount];
            for (int triangleIndex = 0; triangleIndex < triangles.triangles.Count; triangleIndex++)
            {
                TriangleMeshV<Vector3>.Triangle triangle = triangles.triangles[triangleIndex];
                int vertexIndex = triangleIndex * verticesPerTriangle;
                vertices[vertexIndex] = triangle.a;
                vertices[vertexIndex + 1] = triangle.b;
                vertices[vertexIndex + 2] = triangle.c;
                indices[vertexIndex] = vertexIndex;
                indices[vertexIndex + 1] = vertexIndex + 1;
                indices[vertexIndex + 2] = vertexIndex + 2;
            }

            var mesh = new Mesh
            {
                name = "Tile Collider Preview",
                hideFlags = HideFlags.HideAndDontSave,
                indexFormat = vertexCount > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16
            };
            mesh.vertices = vertices;
            mesh.triangles = indices;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh CreateColliderWireMesh(TriangleMeshV<Vector3> triangles)
        {
            if (triangles == null || triangles.triangles == null || triangles.triangles.Count == 0)
                return null;
            const int verticesPerTriangle = 3;
            const int indicesPerTriangle = 6;
            int vertexCount = triangles.triangles.Count * verticesPerTriangle;
            var vertices = new Vector3[vertexCount];
            var indices = new int[triangles.triangles.Count * indicesPerTriangle];
            for (int i = 0; i < triangles.triangles.Count; i++)
            {
                TriangleMeshV<Vector3>.Triangle triangle = triangles.triangles[i];
                int vertex = i * verticesPerTriangle;
                Vector3 offset = Vector3.Cross(triangle.b - triangle.a, triangle.c - triangle.a).normalized *
                                 ColliderWireOffset;
                vertices[vertex] = triangle.a + offset;
                vertices[vertex + 1] = triangle.b + offset;
                vertices[vertex + 2] = triangle.c + offset;
                int index = i * indicesPerTriangle;
                indices[index] = vertex;
                indices[index + 1] = vertex + 1;
                indices[index + 2] = vertex + 1;
                indices[index + 3] = vertex + 2;
                indices[index + 4] = vertex + 2;
                indices[index + 5] = vertex;
            }
            var mesh = new Mesh
            {
                name = "Tile Collider Preview Wire",
                hideFlags = HideFlags.HideAndDontSave,
                indexFormat = vertexCount > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16
            };
            mesh.vertices = vertices;
            mesh.SetIndices(indices, MeshTopology.Lines, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        private void DestroyPreviewMaterials()
        {
            if (previewMaterials != null)
                foreach (Material material in previewMaterials)
                    if (material != null) DestroyImmediate(material);
            if (deleteMaterial != null) DestroyImmediate(deleteMaterial);
            if (wireMaterial != null) DestroyImmediate(wireMaterial);
            if (groundGridMaterial != null) DestroyImmediate(groundGridMaterial);
            previewMaterials = null;
            deleteMaterial = null;
            wireMaterial = null;
            groundGridMaterial = null;
        }

        private Color GetBackgroundColor()
        {
            if (ownerMap != null && ownerMap.appearanceSettings != null)
                return ownerMap.appearanceSettings.backgroundColor;
            return EditorGUIUtility.isProSkin
                ? new Color(0.28f, 0.28f, 0.28f, 1f)
                : new Color(0.82f, 0.82f, 0.82f, 1f);
        }

        private bool IsPartVisible(int part)
        {
            return part >= 0 && part < visibleParts.Length && visibleParts[part];
        }

        private void EnsureVisibleParts()
        {
            if (visibleParts != null && visibleParts.Length == PartNames.Length) return;
            visibleParts = new bool[PartNames.Length];
            for (int i = 0; i < visibleParts.Length; i++) visibleParts[i] = true;
        }

        private void HandlePreviewInput(Rect rect)
        {
            int controlId = GUIUtility.GetControlID(FocusType.Keyboard);
            previewControlId = controlId;
            Event current = Event.current;
            if (current.type == EventType.ScrollWheel && GUIUtility.hotControl == 0 &&
                rect.Contains(current.mousePosition))
            {
                previewZoom = Mathf.Clamp(previewZoom - current.delta.y * PreviewZoomStep,
                    PreviewZoomMinimum, PreviewZoomMaximum);
                previewNeedsRender = true;
                current.Use();
                Repaint();
            }
            if (current.type == EventType.MouseMove && GUIUtility.hotControl == 0)
            {
                bool hadHover = hasHoveredElement;
                if (IsElementEditMode() && rect.Contains(current.mousePosition))
                    hasHoveredElement = TryPickElement(current.mousePosition, rect, out hoveredElement);
                else
                    hasHoveredElement = false;
                if (hadHover != hasHoveredElement || hasHoveredElement) Repaint();
            }
            bool rotateButton = current.button == 2 || (editMode == EditMode.Tile && current.button == 0);
            bool selectButton = current.button == 0 && editMode != EditMode.Tile && IsElementEditMode();
            if (current.type == EventType.MouseDown && (rotateButton || selectButton) &&
                rect.Contains(current.mousePosition))
            {
                GUI.FocusControl(null);
                GUIUtility.keyboardControl = controlId;
                mouseDownPosition = current.mousePosition;
                pointerDragged = false;
                pointerRotating = rotateButton;
                GUIUtility.hotControl = controlId;
                current.Use();
            }
            else if (current.type == EventType.MouseDrag && GUIUtility.hotControl == controlId)
            {
                if ((current.mousePosition - mouseDownPosition).sqrMagnitude >=
                    SelectionDragThreshold * SelectionDragThreshold) pointerDragged = true;
                if (pointerRotating)
                {
                    previewRotation.x += current.delta.x;
                    previewRotation.y = Mathf.Clamp(previewRotation.y + current.delta.y,
                        -PreviewPitchLimit, PreviewPitchLimit);
                    previewNeedsRender = true;
                }
                else
                {
                    hasHoveredElement = false;
                }
                current.Use();
                Repaint();
            }
            else if (current.type == EventType.MouseUp && GUIUtility.hotControl == controlId)
            {
                bool click = !pointerDragged;
                bool rotated = pointerRotating;
                GUIUtility.hotControl = 0;
                pointerRotating = false;
                if (!rotated && click && rect.Contains(current.mousePosition) && IsElementEditMode())
                    SelectElement(current.mousePosition, rect, current.control || current.command, current.shift);
                else if (!rotated && pointerDragged && IsElementEditMode())
                    SelectElementsInRect(GetSelectionRect(mouseDownPosition, current.mousePosition), rect,
                        current.control || current.command, current.shift);
                pointerDragged = false;
                Repaint();
                current.Use();
            }
        }

        private void HandleEditorShortcuts(Rect rect)
        {
            Event current = Event.current;
            if (current.type != EventType.KeyDown || current.control || current.command || current.alt) return;
            if (GUIUtility.keyboardControl != 0 && GUIUtility.keyboardControl != previewControlId) return;
            if (GUIUtility.keyboardControl == 0 && !rect.Contains(current.mousePosition)) return;

            EditMode shortcutMode = EditMode.None;
            if (current.keyCode == KeyCode.Alpha1 || current.keyCode == KeyCode.Keypad1)
                shortcutMode = EditMode.Tile;
            else if (current.keyCode == KeyCode.Alpha2 || current.keyCode == KeyCode.Keypad2)
                shortcutMode = EditMode.Edges;
            else if (current.keyCode == KeyCode.Alpha3 || current.keyCode == KeyCode.Keypad3)
                shortcutMode = EditMode.Faces;
            else if (current.keyCode == KeyCode.Alpha4 || current.keyCode == KeyCode.Keypad4)
                shortcutMode = EditMode.Vertices;

            if (shortcutMode != EditMode.None)
            {
                SetEditMode(shortcutMode);
                current.Use();
                return;
            }

            if (current.keyCode == KeyCode.X && editMode == EditMode.Faces)
            {
                MarkSelectedFacesForDeletion();
                current.Use();
            }
            else if (current.keyCode == KeyCode.Delete && editMode == EditMode.Faces)
            {
                DeleteSelectedFacesImmediately();
                current.Use();
            }
        }

        private static Rect GetSelectionRect(Vector2 start, Vector2 end)
        {
            return Rect.MinMaxRect(Mathf.Min(start.x, end.x), Mathf.Min(start.y, end.y),
                Mathf.Max(start.x, end.x), Mathf.Max(start.y, end.y));
        }

        private void SelectElementsInRect(Rect selectionRect, Rect previewArea, bool toggleSelection,
            bool addSelection)
        {
            tagField.ClearInput();
            if (!toggleSelection && !addSelection) selectedElements.Clear();
            for (int part = 0; part < PartNames.Length; part++)
            {
                if (!IsPartVisible(part)) continue;
                int triangleCount = GetPreviewTriangleCount(part);
                for (int triangleIndex = 0; triangleIndex < triangleCount; triangleIndex++)
                {
                    if (!TryGetPreviewTriangle(part, triangleIndex, out Vector3 localA,
                            out Vector3 localB, out Vector3 localC)) continue;
                    Vector2 a = ProjectPoint(localA, previewArea, out float depthA);
                    Vector2 b = ProjectPoint(localB, previewArea, out float depthB);
                    Vector2 c = ProjectPoint(localC, previewArea, out float depthC);
                    if (depthA <= 0f || depthB <= 0f || depthC <= 0f) continue;

                    if (editMode == EditMode.Faces)
                    {
                        if (!TriangleIntersectsRect(a, b, c, selectionRect)) continue;
                        Vector3 localCenter = (localA + localB + localC) / 3f;
                        Vector2 screenCenter = ProjectPoint(localCenter, previewArea, out _);
                        Vector3 worldCenter = previewRoot.transform.TransformPoint(localCenter);
                        if (!IsPointVisible(screenCenter, worldCenter, previewArea)) continue;
                        AddMarqueeSelection(new EditElementSelection
                        {
                            tile = tile,
                            part = part,
                            triangle = triangleIndex,
                            edge = -1,
                            vertex = -1
                        }, toggleSelection);
                    }
                    else if (editMode == EditMode.Vertices)
                    {
                        for (int vertex = 0; vertex < 3; vertex++)
                        {
                            Vector2 point = GetPoint(a, b, c, vertex);
                            if (!selectionRect.Contains(point)) continue;
                            Vector3 localPoint = GetPoint(localA, localB, localC, vertex);
                            Vector3 worldPoint = previewRoot.transform.TransformPoint(localPoint);
                            if (!IsPointVisible(point, worldPoint, previewArea)) continue;
                            AddMarqueeSelection(new EditElementSelection
                            {
                                tile = tile,
                                part = part,
                                triangle = triangleIndex,
                                edge = -1,
                                vertex = vertex
                            }, toggleSelection);
                        }
                    }
                    else if (editMode == EditMode.Edges)
                    {
                        for (int edge = 0; edge < 3; edge++)
                        {
                            int next = (edge + 1) % 3;
                            Vector2 from = GetPoint(a, b, c, edge);
                            Vector2 to = GetPoint(a, b, c, next);
                            if (!SegmentIntersectsRect(from, to, selectionRect)) continue;
                            Vector3 localFrom = GetPoint(localA, localB, localC, edge);
                            Vector3 localTo = GetPoint(localA, localB, localC, next);
                            Vector3 localMidpoint = (localFrom + localTo) * 0.5f;
                            Vector2 screenMidpoint = (from + to) * 0.5f;
                            Vector3 worldMidpoint = previewRoot.transform.TransformPoint(localMidpoint);
                            if (!IsPointVisible(screenMidpoint, worldMidpoint, previewArea)) continue;
                            AddMarqueeSelection(new EditElementSelection
                            {
                                tile = tile,
                                part = part,
                                triangle = triangleIndex,
                                edge = edge,
                                vertex = -1
                            }, toggleSelection);
                        }
                    }
                }
            }
            Repaint();
        }

        private void AddMarqueeSelection(EditElementSelection selection, bool toggleSelection)
        {
            int existingIndex = selectedElements.FindIndex(existing => existing.tile == selection.tile &&
                existing.part == selection.part && existing.triangle == selection.triangle &&
                existing.edge == selection.edge && existing.vertex == selection.vertex);
            if (toggleSelection && existingIndex >= 0) selectedElements.RemoveAt(existingIndex);
            else if (existingIndex < 0) selectedElements.Add(selection);
        }

        private static bool TriangleIntersectsRect(Vector2 a, Vector2 b, Vector2 c, Rect rect)
        {
            if (rect.Contains(a) || rect.Contains(b) || rect.Contains(c)) return true;
            Vector2 topLeft = new Vector2(rect.xMin, rect.yMin);
            Vector2 topRight = new Vector2(rect.xMax, rect.yMin);
            Vector2 bottomRight = new Vector2(rect.xMax, rect.yMax);
            Vector2 bottomLeft = new Vector2(rect.xMin, rect.yMax);
            if (PointInTriangle(topLeft, a, b, c) || PointInTriangle(topRight, a, b, c) ||
                PointInTriangle(bottomRight, a, b, c) || PointInTriangle(bottomLeft, a, b, c)) return true;
            return SegmentIntersectsRect(a, b, rect) || SegmentIntersectsRect(b, c, rect) ||
                   SegmentIntersectsRect(c, a, rect);
        }

        private static bool PointInTriangle(Vector2 point, Vector2 a, Vector2 b, Vector2 c)
        {
            float first = Sign(point, a, b);
            float second = Sign(point, b, c);
            float third = Sign(point, c, a);
            return !(first < 0f || second < 0f || third < 0f) ||
                   !(first > 0f || second > 0f || third > 0f);
        }

        private static float Sign(Vector2 point, Vector2 a, Vector2 b)
        {
            return (point.x - b.x) * (a.y - b.y) - (a.x - b.x) * (point.y - b.y);
        }

        private static bool SegmentIntersectsRect(Vector2 a, Vector2 b, Rect rect)
        {
            if (rect.Contains(a) || rect.Contains(b)) return true;
            Vector2 topLeft = new Vector2(rect.xMin, rect.yMin);
            Vector2 topRight = new Vector2(rect.xMax, rect.yMin);
            Vector2 bottomRight = new Vector2(rect.xMax, rect.yMax);
            Vector2 bottomLeft = new Vector2(rect.xMin, rect.yMax);
            return SegmentsIntersect(a, b, topLeft, topRight) || SegmentsIntersect(a, b, topRight, bottomRight) ||
                   SegmentsIntersect(a, b, bottomRight, bottomLeft) || SegmentsIntersect(a, b, bottomLeft, topLeft);
        }

        private static bool SegmentsIntersect(Vector2 a, Vector2 b, Vector2 c, Vector2 d)
        {
            float abC = Sign(c, a, b);
            float abD = Sign(d, a, b);
            float cdA = Sign(a, c, d);
            float cdB = Sign(b, c, d);
            if ((abC < 0f && abD > 0f || abC > 0f && abD < 0f) &&
                (cdA < 0f && cdB > 0f || cdA > 0f && cdB < 0f)) return true;
            return Mathf.Approximately(abC, 0f) && IsOnSegment(c, a, b) ||
                   Mathf.Approximately(abD, 0f) && IsOnSegment(d, a, b) ||
                   Mathf.Approximately(cdA, 0f) && IsOnSegment(a, c, d) ||
                   Mathf.Approximately(cdB, 0f) && IsOnSegment(b, c, d);
        }

        private static bool IsOnSegment(Vector2 point, Vector2 start, Vector2 end)
        {
            return point.x >= Mathf.Min(start.x, end.x) && point.x <= Mathf.Max(start.x, end.x) &&
                   point.y >= Mathf.Min(start.y, end.y) && point.y <= Mathf.Max(start.y, end.y);
        }

        private void SelectElement(Vector2 mousePosition, Rect rect, bool toggleSelection, bool selectPlane)
        {
            tagField.ClearInput();
            if (!TryPickElement(mousePosition, rect, out EditElementSelection hit))
            {
                if (!toggleSelection) selectedElements.Clear();
                return;
            }

            int existingIndex = selectedElements.FindIndex(selection => selection.tile == hit.tile &&
                selection.part == hit.part && selection.triangle == hit.triangle &&
                selection.edge == hit.edge && selection.vertex == hit.vertex);
            if (editMode == EditMode.Faces && selectPlane)
            {
                if (!toggleSelection) selectedElements.Clear();
                if (showCollider) SelectCoplanarColliderFaces(hit, rect, toggleSelection);
                else TileSelectionUtility.SelectCoplanarFaces(tile, hit, previewRoot.transform,
                        preview.camera.transform.position, GetPreviewCullMode(), GetVisibleSides(), selectedElements,
                        toggleSelection);
            }
            else if (toggleSelection && existingIndex >= 0) selectedElements.RemoveAt(existingIndex);
            else
            {
                if (!toggleSelection) selectedElements.Clear();
                if (existingIndex < 0) selectedElements.Add(hit);
            }
            Repaint();
        }

        private void SelectCoplanarColliderFaces(EditElementSelection hit, Rect rect, bool toggleSelection)
        {
            if (!TryGetPreviewTriangle(hit.part, hit.triangle, out Vector3 sourceA,
                    out Vector3 sourceB, out Vector3 sourceC)) return;
            Vector3 planeOrigin = previewRoot.transform.TransformPoint(sourceA);
            Vector3 planeNormal = Vector3.Cross(
                previewRoot.transform.TransformPoint(sourceB) - planeOrigin,
                previewRoot.transform.TransformPoint(sourceC) - planeOrigin).normalized;
            if (planeNormal.sqrMagnitude < 0.5f) return;

            var planeFaces = new List<EditElementSelection>();
            for (int part = 0; part < PartNames.Length; part++)
            {
                if (!IsPartVisible(part)) continue;
                int triangleCount = GetPreviewTriangleCount(part);
                for (int triangleIndex = 0; triangleIndex < triangleCount; triangleIndex++)
                {
                    if (!TryGetPreviewTriangle(part, triangleIndex, out Vector3 localA,
                            out Vector3 localB, out Vector3 localC)) continue;
                    Vector3 a = previewRoot.transform.TransformPoint(localA);
                    Vector3 b = previewRoot.transform.TransformPoint(localB);
                    Vector3 c = previewRoot.transform.TransformPoint(localC);
                    Vector3 rawNormal = Vector3.Cross(b - a, c - a);
                    if (Mathf.Abs(Vector3.Dot(rawNormal.normalized, planeNormal)) < CoplanarNormalDotTolerance ||
                        Mathf.Abs(Vector3.Dot(a - planeOrigin, planeNormal)) > CoplanarPlaneTolerance ||
                        Mathf.Abs(Vector3.Dot(b - planeOrigin, planeNormal)) > CoplanarPlaneTolerance ||
                        Mathf.Abs(Vector3.Dot(c - planeOrigin, planeNormal)) > CoplanarPlaneTolerance)
                        continue;
                    Vector3 center = (a + b + c) / 3f;
                    float facing = Vector3.Dot(rawNormal, preview.camera.transform.position - center);
                    CullMode cullMode = GetPreviewCullMode();
                    if (cullMode == CullMode.Back && facing <= 0f ||
                        cullMode == CullMode.Front && facing >= 0f) continue;
                    Vector2 screenCenter = ProjectPoint((localA + localB + localC) / 3f, rect, out _);
                    if (!IsPointVisible(screenCenter, center, rect)) continue;
                    planeFaces.Add(new EditElementSelection
                    {
                        tile = tile,
                        part = part,
                        triangle = triangleIndex,
                        edge = -1,
                        vertex = -1
                    });
                }
            }

            bool remove = toggleSelection && planeFaces.Count > 0 && planeFaces.TrueForAll(face =>
                selectedElements.Exists(selection => selection.part == face.part &&
                    selection.triangle == face.triangle && selection.edge < 0));
            foreach (EditElementSelection face in planeFaces)
            {
                int existing = selectedElements.FindIndex(selection => selection.part == face.part &&
                    selection.triangle == face.triangle && selection.edge < 0);
                if (remove && existing >= 0) selectedElements.RemoveAt(existing);
                else if (existing < 0) selectedElements.Add(face);
            }
        }

        private bool TryPickElement(Vector2 mousePosition, Rect rect, out EditElementSelection hit)
        {
            hit = default;
            if (tile == null || preview == null || previewRoot == null || editMode == EditMode.None ||
                rect.width <= 0f || rect.height <= 0f) return false;
            preview.camera.aspect = rect.width / rect.height;
            Vector2 viewport = new Vector2((mousePosition.x - rect.x) / rect.width,
                1f - (mousePosition.y - rect.y) / rect.height);
            Ray ray = preview.camera.ViewportPointToRay(new Vector3(viewport.x, viewport.y, 0f));
            bool found = false;
            float closestFaceDistance = float.PositiveInfinity;
            List<PickCandidate> candidates = null;
            List<PickCandidate> pointCandidates = null;
            if (editMode == EditMode.Edges)
            {
                candidates = edgePickCandidates;
                candidates.Clear();
            }
            else if (editMode == EditMode.Vertices)
            {
                pointCandidates = vertexPickCandidates;
                pointCandidates.Clear();
            }

            for (int part = 0; part < PartNames.Length; part++)
            {
                if (!IsPartVisible(part)) continue;
                int triangleCount = GetPreviewTriangleCount(part);
                for (int triangleIndex = 0; triangleIndex < triangleCount; triangleIndex++)
                {
                    if (!TryGetPreviewTriangle(part, triangleIndex, out Vector3 localA,
                            out Vector3 localB, out Vector3 localC)) continue;
                    Vector3 worldA = previewRoot.transform.TransformPoint(localA);
                    Vector3 worldB = previewRoot.transform.TransformPoint(localB);
                    Vector3 worldC = previewRoot.transform.TransformPoint(localC);
                    if (editMode == EditMode.Faces)
                    {
                        if (!MeshCoreGeometry.RayIntersectsTriangle(ray, worldA, worldB, worldC,
                                GetPreviewCullMode(), out float distance) || distance >= closestFaceDistance) continue;
                        closestFaceDistance = distance;
                        hit = new EditElementSelection
                        {
                            tile = tile,
                            part = part,
                            triangle = triangleIndex,
                            edge = -1,
                            vertex = -1
                        };
                        found = true;
                        continue;
                    }

                    Vector2 screenA = ProjectPoint(localA, rect, out float depthA);
                    Vector2 screenB = ProjectPoint(localB, rect, out float depthB);
                    Vector2 screenC = ProjectPoint(localC, rect, out float depthC);
                    if (editMode == EditMode.Edges)
                    {
                        for (int edge = 0; edge < 3; edge++)
                        {
                            int next = (edge + 1) % 3;
                            Vector2 edgeStart = GetPoint(screenA, screenB, screenC, edge);
                            Vector2 edgeEnd = GetPoint(screenA, screenB, screenC, next);
                            float edgeStartDepth = GetPoint(depthA, depthB, depthC, edge);
                            float edgeEndDepth = GetPoint(depthA, depthB, depthC, next);
                            if (edgeStartDepth <= 0f || edgeEndDepth <= 0f) continue;
                            float distance = DistanceToSegment(mousePosition, edgeStart, edgeEnd, out float t);
                            if (distance > 9f) continue;
                            float inverseDepth = (1f - t) / edgeStartDepth + t / edgeEndDepth;
                            float worldT = inverseDepth > 0f ? (t / edgeEndDepth) / inverseDepth : t;
                            candidates.Add(new PickCandidate
                            {
                                selection = new EditElementSelection
                                {
                                    tile = tile,
                                    part = part,
                                    triangle = triangleIndex,
                                    edge = edge,
                                    vertex = -1
                                },
                                distance = distance,
                                screenPoint = Vector2.Lerp(edgeStart, edgeEnd, t),
                                worldPoint = Vector3.Lerp(GetPoint(worldA, worldB, worldC, edge),
                                    GetPoint(worldA, worldB, worldC, next), worldT)
                            });
                        }
                    }
                    else
                    {
                        for (int vertex = 0; vertex < 3; vertex++)
                        {
                            Vector2 point = GetPoint(screenA, screenB, screenC, vertex);
                            float depth = GetPoint(depthA, depthB, depthC, vertex);
                            float distance = Vector2.Distance(mousePosition, point);
                            if (distance > 9f || depth <= 0f) continue;
                            pointCandidates.Add(new PickCandidate
                            {
                                selection = new EditElementSelection
                                {
                                    tile = tile,
                                    part = part,
                                    triangle = triangleIndex,
                                    edge = -1,
                                    vertex = vertex
                                },
                                distance = distance,
                                screenPoint = point,
                                worldPoint = GetPoint(worldA, worldB, worldC, vertex)
                            });
                        }
                    }
                }
            }

            if (editMode == EditMode.Edges)
                found = SelectNearestVisibleCandidate(candidates, rect, out hit);
            else if (editMode == EditMode.Vertices)
                found = SelectNearestVisibleCandidate(pointCandidates, rect, out hit);

            return found;
        }

        private bool SelectNearestVisibleCandidate(List<PickCandidate> candidates, Rect rect,
            out EditElementSelection selection)
        {
            selection = default;
            if (candidates == null || candidates.Count == 0) return false;
            candidates.Sort(ComparePickCandidates);
            foreach (PickCandidate candidate in candidates)
            {
                if (!IsPointVisible(candidate.screenPoint, candidate.worldPoint, rect)) continue;
                selection = candidate.selection;
                return true;
            }
            return false;
        }

        private static int ComparePickCandidates(PickCandidate left, PickCandidate right)
        {
            return left.distance.CompareTo(right.distance);
        }

        private static Vector2 GetPoint(Vector2 a, Vector2 b, Vector2 c, int index)
        {
            if (index == 1) return b;
            if (index == 2) return c;
            return a;
        }

        private static Vector3 GetPoint(Vector3 a, Vector3 b, Vector3 c, int index)
        {
            if (index == 1) return b;
            if (index == 2) return c;
            return a;
        }

        private static float GetPoint(float a, float b, float c, int index)
        {
            if (index == 1) return b;
            if (index == 2) return c;
            return a;
        }

        private bool IsPointVisible(Vector2 screenPoint, Vector3 point, Rect rect)
        {
            Vector2 viewport = new Vector2((screenPoint.x - rect.x) / rect.width,
                1f - (screenPoint.y - rect.y) / rect.height);
            Ray ray = preview.camera.ViewportPointToRay(new Vector3(viewport.x, viewport.y, 0f));
            float pointDistance = Vector3.Dot(point - ray.origin, ray.direction);
            float closest = float.PositiveInfinity;
            CullMode cullMode = GetPreviewCullMode();
            for (int part = 0; part < PartNames.Length; part++)
            {
                if (!IsPartVisible(part)) continue;
                int triangleCount = GetPreviewTriangleCount(part);
                for (int triangleIndex = 0; triangleIndex < triangleCount; triangleIndex++)
                {
                    if (!TryGetPreviewTriangle(part, triangleIndex, out Vector3 localA,
                            out Vector3 localB, out Vector3 localC)) continue;
                    Vector3 a = previewRoot.transform.TransformPoint(localA);
                    Vector3 b = previewRoot.transform.TransformPoint(localB);
                    Vector3 c = previewRoot.transform.TransformPoint(localC);
                    if (MeshCoreGeometry.RayIntersectsTriangle(ray, a, b, c, cullMode, out float distance) &&
                        distance < closest) closest = distance;
                }
            }
            return float.IsPositiveInfinity(closest) ||
                   pointDistance <= closest + Mathf.Max(0.005f, pointDistance * 0.0001f);
        }

        private Vector2 ProjectPoint(Vector3 point, Rect rect, out float depth)
        {
            Vector3 viewport = preview.camera.WorldToViewportPoint(previewRoot.transform.TransformPoint(point));
            depth = viewport.z;
            return new Vector2(rect.x + viewport.x * rect.width, rect.y + (1f - viewport.y) * rect.height);
        }

        private int GetPreviewTriangleCount(int part)
        {
            if (showCollider)
            {
                TriangleMeshV<Vector3> collider = TilemapEditor.GetTileColliderPart(tile, part);
                return collider != null && collider.triangles != null ? collider.triangles.Count : 0;
            }
            TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge> mesh = TilemapEditor.GetTilePart(tile, part);
            return mesh != null && mesh.triangles != null ? mesh.triangles.Count : 0;
        }

        private bool TryGetPreviewTriangle(int part, int triangleIndex,
            out Vector3 a, out Vector3 b, out Vector3 c)
        {
            a = b = c = Vector3.zero;
            if (showCollider)
            {
                TriangleMeshV<Vector3> mesh = TilemapEditor.GetTileColliderPart(tile, part);
                if (mesh == null || mesh.triangles == null || triangleIndex < 0 ||
                    triangleIndex >= mesh.triangles.Count) return false;
                TriangleMeshV<Vector3>.Triangle triangle = mesh.triangles[triangleIndex];
                a = triangle.a;
                b = triangle.b;
                c = triangle.c;
                return true;
            }

            TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge> mainMesh =
                TilemapEditor.GetTilePart(tile, part);
            if (mainMesh == null || mainMesh.triangles == null || triangleIndex < 0 ||
                triangleIndex >= mainMesh.triangles.Count) return false;
            TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle mainTriangle =
                mainMesh.triangles[triangleIndex];
            a = mainTriangle.a.position;
            b = mainTriangle.b.position;
            c = mainTriangle.c.position;
            return true;
        }

        private static float DistanceToSegment(Vector2 point, Vector2 a, Vector2 b, out float t)
        {
            Vector2 segment = b - a;
            float lengthSquared = segment.sqrMagnitude;
            t = lengthSquared > 0f ? Mathf.Clamp01(Vector2.Dot(point - a, segment) / lengthSquared) : 0f;
            return Vector2.Distance(point, a + segment * t);
        }

        private CullMode GetPreviewCullMode()
        {
            if (previewMaterials == null || previewMaterials.Length == 0 || previewMaterials[0] == null ||
                !previewMaterials[0].HasProperty("_Cull")) return CullMode.Back;
            return (CullMode)previewMaterials[0].GetInt("_Cull");
        }

        private bool[] GetVisibleSides()
        {
            var sides = new bool[PartNames.Length - 1];
            for (int i = 1; i < PartNames.Length; i++) sides[i - 1] = IsPartVisible(i);
            return sides;
        }

        private void DrawSelection(Rect rect)
        {
            if (selectedElements.Count == 0) return;
            GUI.BeginGroup(rect);
            Handles.BeginGUI();
            Color previous = Handles.color;
            Color selectionColor = ownerMap != null && ownerMap.appearanceSettings != null
                ? ownerMap.appearanceSettings.selectionColor : GUI.skin.settings.selectionColor;
            selectionColor = new Color(1, 1, 0, 1f);
            foreach (EditElementSelection selection in selectedElements)
            {
                if (!TryGetPreviewTriangle(selection.part, selection.triangle,
                        out Vector3 localA, out Vector3 localB, out Vector3 localC)) continue;
                Vector2 a = ProjectPoint(localA, rect, out _) - rect.position;
                Vector2 b = ProjectPoint(localB, rect, out _) - rect.position;
                Vector2 c = ProjectPoint(localC, rect, out _) - rect.position;
                if (selection.vertex >= 0)
                {
                    Vector2 point = selection.vertex == 1 ? b : selection.vertex == 2 ? c : a;
                    Handles.color = selectionColor;
                    Handles.DrawSolidDisc(point, Vector3.forward, 5f);
                }
                else if (selection.edge >= 0)
                {
                    Vector2 from = selection.edge == 1 ? b : selection.edge == 2 ? c : a;
                    Vector2 to = selection.edge == 1 ? c : selection.edge == 2 ? a : b;
                    Handles.color = selectionColor;
                    Handles.DrawAAPolyLine(SelectedEdgeLineWidth, from, to);
                }
                else
                {
                    selectionColor.a = 0.28f;
                    Handles.color = selectionColor;
                    Handles.DrawAAConvexPolygon(a, b, c);
                    selectionColor.a = 1f;
                    Handles.color = selectionColor;
                    Handles.DrawAAPolyLine(SelectedFaceOutlineWidth, a, b, c, a);
                }
            }
            Handles.color = previous;
            Handles.EndGUI();
            GUI.EndGroup();
        }

        private void DrawSelectionMarquee(Rect previewArea)
        {
            if (GUIUtility.hotControl != previewControlId || pointerRotating || !pointerDragged) return;
            Rect marquee = GetSelectionRect(mouseDownPosition, Event.current.mousePosition);
            marquee.position -= previewArea.position;
            GUI.BeginGroup(previewArea);
            EditorGUI.DrawRect(marquee, new Color(0.25f, 0.55f, 1f, MarqueeFillAlpha));
            Handles.BeginGUI();
            Color previous = Handles.color;
            Handles.color = new Color(0.3f, 0.65f, 1f, 1f);
            Vector3 topLeft = new Vector3(marquee.xMin, marquee.yMin);
            Vector3 topRight = new Vector3(marquee.xMax, marquee.yMin);
            Vector3 bottomRight = new Vector3(marquee.xMax, marquee.yMax);
            Vector3 bottomLeft = new Vector3(marquee.xMin, marquee.yMax);
            Handles.DrawAAPolyLine(MarqueeOutlineWidth, topLeft, topRight, bottomRight, bottomLeft, topLeft);
            Handles.color = previous;
            Handles.EndGUI();
            GUI.EndGroup();
        }

        private void DrawHoveredElement(Rect rect)
        {
            if (!hasHoveredElement) return;
            foreach (EditElementSelection selection in selectedElements)
            {
                if (selection.tile == hoveredElement.tile && selection.part == hoveredElement.part &&
                    selection.triangle == hoveredElement.triangle && selection.edge == hoveredElement.edge &&
                    selection.vertex == hoveredElement.vertex) return;
            }
            if (!TryGetPreviewTriangle(hoveredElement.part, hoveredElement.triangle,
                    out Vector3 localA, out Vector3 localB, out Vector3 localC)) return;

            Vector2 a = ProjectPoint(localA, rect, out _) - rect.position;
            Vector2 b = ProjectPoint(localB, rect, out _) - rect.position;
            Vector2 c = ProjectPoint(localC, rect, out _) - rect.position;
            GUI.BeginGroup(rect);
            Handles.BeginGUI();
            Color previous = Handles.color;
            Handles.color = new Color(1f, 1f, 1f, 0.5f);
            if (hoveredElement.vertex >= 0)
            {
                Vector2 point = hoveredElement.vertex == 1 ? b : hoveredElement.vertex == 2 ? c : a;
                Handles.DrawSolidDisc(point, Vector3.forward, 5f);
            }
            else if (hoveredElement.edge >= 0)
            {
                Vector2 from = hoveredElement.edge == 1 ? b : hoveredElement.edge == 2 ? c : a;
                Vector2 to = hoveredElement.edge == 1 ? c : hoveredElement.edge == 2 ? a : b;
                Handles.DrawAAPolyLine(SelectedEdgeLineWidth, from, to);
            }
            else
            {
                Handles.color = new Color(1f, 1f, 1f, 0.5f);
                Handles.DrawAAConvexPolygon(a, b, c);
                Handles.color = Color.white;
                Handles.DrawAAPolyLine(SelectedFaceOutlineWidth, a, b, c, a);
            }
            Handles.color = previous;
            Handles.EndGUI();
            GUI.EndGroup();
        }

        private void DrawWorkingBounds(Rect rect)
        {
            Vector3 min = workingBounds.min;
            Vector3 max = workingBounds.max;
            Vector3[] corners =
            {
                new Vector3(min.x, min.y, min.z), new Vector3(max.x, min.y, min.z),
                new Vector3(max.x, min.y, max.z), new Vector3(min.x, min.y, max.z),
                new Vector3(min.x, max.y, min.z), new Vector3(max.x, max.y, min.z),
                new Vector3(max.x, max.y, max.z), new Vector3(min.x, max.y, max.z)
            };
            int[] lines = { 0,1, 1,2, 2,3, 3,0, 4,5, 5,6, 6,7, 7,4, 0,4, 1,5, 2,6, 3,7 };
            GUI.BeginGroup(rect);
            Handles.BeginGUI();
            Color previous = Handles.color;
            Handles.color = Color.green;
            for (int i = 0; i < lines.Length; i += 2)
            {
                Vector2 a = ProjectPoint(corners[lines[i]], rect, out _) - rect.position;
                Vector2 b = ProjectPoint(corners[lines[i + 1]], rect, out _) - rect.position;
                Handles.DrawAAPolyLine(1.5f, a, b);
            }
            Handles.color = previous;
            Handles.EndGUI();
            GUI.EndGroup();
        }

        private void DrawGridDirections(Rect rect)
        {
            if (gridDirectionLabelStyle == null)
            {
                gridDirectionLabelStyle = new GUIStyle(EditorStyles.boldLabel)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontSize = GridArrowFontSize
                };
            }

            float min = TileUnitBounds.min.x;
            float max = TileUnitBounds.max.x;
            float center = TileUnitBounds.center.x;
            float y = TileUnitBounds.min.y + GroundGridHeight;
            float outerMin = min - GroundGridExtension;
            float outerMax = max + GroundGridExtension;
            GUI.BeginGroup(rect);
            Handles.BeginGUI();
            Color previousHandleColor = Handles.color;
            Color previousGuiColor = GUI.color;
            DrawGridDirection(rect, new Vector3(max + GridArrowInset, y, center),
                new Vector3(outerMax - GridArrowInset, y, center),
                new Vector3(outerMax - GridArrowLabelOffset, y, center), "+x", PartColors[1]);
            DrawGridDirection(rect, new Vector3(min - GridArrowInset, y, center),
                new Vector3(outerMin + GridArrowInset, y, center),
                new Vector3(outerMin + GridArrowLabelOffset, y, center), "-x", PartColors[2]);
            DrawGridDirection(rect, new Vector3(center, y, max + GridArrowInset),
                new Vector3(center, y, outerMax - GridArrowInset),
                new Vector3(center, y, outerMax - GridArrowLabelOffset), "+z", PartColors[5]);
            DrawGridDirection(rect, new Vector3(center, y, min - GridArrowInset),
                new Vector3(center, y, outerMin + GridArrowInset),
                new Vector3(center, y, outerMin + GridArrowLabelOffset), "-z", PartColors[6]);
            Handles.color = previousHandleColor;
            GUI.color = previousGuiColor;
            Handles.EndGUI();
            GUI.EndGroup();
        }

        private void DrawGridDirection(Rect rect, Vector3 start, Vector3 end, Vector3 labelPosition,
            string label, Color color)
        {
            Vector2 screenStart = ProjectPoint(start, rect, out _) - rect.position;
            Vector2 screenEnd = ProjectPoint(end, rect, out _) - rect.position;
            Vector2 direction = (screenEnd - screenStart).normalized;
            Vector2 perpendicular = new Vector2(-direction.y, direction.x);
            Vector2 arrowBase = screenEnd - direction * GridArrowHeadLength;
            Handles.color = color;
            Handles.DrawAAPolyLine(GridArrowLineWidth, screenStart, screenEnd);
            Handles.DrawAAConvexPolygon(screenEnd,
                arrowBase + perpendicular * GridArrowHeadHalfWidth,
                arrowBase - perpendicular * GridArrowHeadHalfWidth);

            Vector2 labelScreen = ProjectPoint(labelPosition, rect, out _) - rect.position;
            GUI.color = color;
            GUI.Label(new Rect(labelScreen.x - GridArrowLabelWidth * 0.5f,
                    labelScreen.y - GridArrowLabelHeight * 0.5f,
                    GridArrowLabelWidth, GridArrowLabelHeight), label, gridDirectionLabelStyle);
        }

        private void HandleDrop(Rect rect)
        {
            Event current = Event.current;
            if (current.type != EventType.DragUpdated && current.type != EventType.DragPerform) return;
            if (!rect.Contains(current.mousePosition) || DragAndDrop.objectReferences.Length != 1) return;
            Object dropped = DragAndDrop.objectReferences[0];
            bool valid = dropped is Mesh || dropped is GameObject || dropped is Transform;
            DragAndDrop.visualMode = valid ? DragAndDropVisualMode.Copy : DragAndDropVisualMode.Rejected;
            if (current.type == EventType.DragPerform && valid)
            {
                DragAndDrop.AcceptDrag();
                ImportDroppedObject(dropped);
            }
            current.Use();
        }

        private void ImportDroppedObject(Object dropped)
        {
            GameObject gameObject = GetGameObject(dropped);
            if (gameObject != null)
            {
                Transform boundsMarker = FindBoundsMarker(gameObject.transform);
                if (boundsMarker != null && TryGetBoundsInSpace(boundsMarker, gameObject.transform,
                        out Bounds resolvedBounds))
                {
                    workingBounds = SnapCube(resolvedBounds);
                    Repaint();
                    return;
                }
            }

            Mesh mesh = dropped as Mesh;
            Transform meshTransform = null;
            if (gameObject != null)
            {
                MeshFilter filter = FindSingleMeshFilter(gameObject.transform);
                if (filter == null || filter.sharedMesh == null) return;
                mesh = filter.sharedMesh;
                meshTransform = filter.transform;
            }
            if (mesh == null) return;

            Bounds sourceBounds;
            Matrix4x4 geometryToSourceSpace = Matrix4x4.identity;
            bool hasSourceBounds;
            if (gameObject != null)
            {
                hasSourceBounds = TryResolveSourceBounds(mesh, gameObject, meshTransform, gameObject.transform,
                    out sourceBounds);
                if (meshTransform != null)
                    geometryToSourceSpace = gameObject.transform.worldToLocalMatrix * meshTransform.localToWorldMatrix;
            }
            else
            {
                hasSourceBounds = TryResolveSourceBounds(mesh, null, null, null, out sourceBounds);
                if (hasSourceBounds)
                {
                    GameObject sourceRoot = LoadMeshSourceRoot(mesh);
                    if (sourceRoot != null)
                    {
                        MeshFilter sourceFilter = FindMeshFilter(sourceRoot.transform, mesh);
                        if (sourceFilter != null)
                        {
                            geometryToSourceSpace = sourceRoot.transform.worldToLocalMatrix *
                                                    sourceFilter.transform.localToWorldMatrix;
                            hasSourceBounds = TryResolveSourceBounds(mesh, sourceRoot, sourceFilter.transform,
                                sourceRoot.transform, out sourceBounds);
                        }
                    }
                }
            }
            if (!hasSourceBounds)
                sourceBounds = TransformBounds(mesh.bounds, geometryToSourceSpace);
            List<TriangleFace> triangles = TilemapEditor.ConvertMeshToTriangles(mesh, Quaternion.identity);
            TransformTriangles(triangles, geometryToSourceSpace);
            if (triangles.Count == 0) return;
            foreach (TriangleFace triangle in triangles)
            {
                triangle.a = BoundsMath.RemapBounds(triangle.a, sourceBounds, workingBounds);
                triangle.b = BoundsMath.RemapBounds(triangle.b, sourceBounds, workingBounds);
                triangle.c = BoundsMath.RemapBounds(triangle.c, sourceBounds, workingBounds);
            }

            Undo.RecordObject(tile, "Import Tile Mesh");
            if (showCollider) AssignImportedColliderTriangles(triangles);
            else AssignImportedTriangles(triangles);
            EditorUtility.SetDirty(tile);
            selectedElements.Clear();
            InvalidateTilePreview();
        }

        private void AssignImportedTriangles(List<TriangleFace> triangles)
        {
            for (int part = 0; part < PartNames.Length; part++)
            {
                TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge> mesh = GetOrCreatePart(part);
                mesh.triangles.Clear();
            }
            foreach (TriangleFace source in triangles)
            {
                Vector3 a = source.a.Position;
                Vector3 b = source.b.Position;
                Vector3 c = source.c.Position;
                int part = GetPartAgainstBounds(a, b, c, workingBounds, BoundaryThreshold);
                GetOrCreatePart(part).triangles.Add(new TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle
                {
                    a = TilemapEditor.ToTileVertex(source.a),
                    b = TilemapEditor.ToTileVertex(source.b),
                    c = TilemapEditor.ToTileVertex(source.c),
                    face = new Tile.Face { materialId = source.submeshIndex }
                });
            }
        }

        private void AssignImportedColliderTriangles(List<TriangleFace> triangles)
        {
            if (tile.collisionMesh == null) tile.collisionMesh = new Tile.ColliderMeshComponents();
            for (int part = 0; part < PartNames.Length; part++)
            {
                TriangleMeshV<Vector3> mesh = TilemapEditor.GetTileColliderPart(tile, part);
                if (mesh == null) TilemapEditor.SetTileColliderPart(tile, part, mesh = new TriangleMeshV<Vector3>());
                if (mesh.triangles == null) mesh.triangles = new List<TriangleMeshV<Vector3>.Triangle>();
                else mesh.triangles.Clear();
            }

            foreach (TriangleFace triangle in triangles)
            {
                Vector3 a = triangle.a.Position;
                Vector3 b = triangle.b.Position;
                Vector3 c = triangle.c.Position;
                int part = tile.tileMode == TileMode.Cap ? 0 :
                    GetPartAgainstBounds(a, b, c, workingBounds, BoundaryThreshold);
                TilemapEditor.GetTileColliderPart(tile, part).triangles.Add(
                    new TriangleMeshV<Vector3>.Triangle { a = a, b = b, c = c });
            }
            tile.hasCustomCollider = true;
        }

        private TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge> GetOrCreatePart(int part)
        {
            if (tile.mainMesh == null) tile.mainMesh = new Tile.MainMeshComponents();
            TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge> mesh = TilemapEditor.GetTilePart(tile, part);
            if (mesh == null)
            {
                mesh = new TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>();
                TilemapEditor.SetTilePart(tile, part, mesh);
            }
            if (mesh.triangles == null) mesh.triangles = new List<TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle>();
            return mesh;
        }

        private static int GetPartAgainstBounds(Vector3 a, Vector3 b, Vector3 c, Bounds bounds, float threshold)
        {
            a = BoundsMath.RemapBounds(a, bounds, TilemapEditor.NormalizedTileBounds);
            b = BoundsMath.RemapBounds(b, bounds, TilemapEditor.NormalizedTileBounds);
            c = BoundsMath.RemapBounds(c, bounds, TilemapEditor.NormalizedTileBounds);
            return TilemapEditor.GetLegacyBoundaryPart(a, b, c, threshold);
        }

        private void ApplyGeometryTransform(GeometryTransform operation)
        {
            if (tile == null) return;
            Matrix4x4 transform = CreateGeometryTransform(operation);
            string undoName = showCollider ? "Transform Tile Collider" : "Transform Tile Geometry";
            int undoGroup = BeginGeometryUndo(undoName);
            if (showCollider)
            {
                TransformCollider(tile, transform);
                tile.hasCustomCollider = true;
            }
            else
            {
                TransformMainAndReclassify(tile, transform);
            }
            EditorUtility.SetDirty(tile);
            selectedElements.Clear();
            hasHoveredElement = false;
            InvalidateTilePreview();
            Undo.CollapseUndoOperations(undoGroup);
        }

        private static Matrix4x4 CreateGeometryTransform(GeometryTransform operation)
        {
            Vector3 center = TileUnitBounds.center;
            if (operation == GeometryTransform.MirrorHorizontal)
                return Matrix4x4.Translate(center) * Matrix4x4.Scale(new Vector3(-1f, 1f, 1f)) *
                       Matrix4x4.Translate(-center);
            if (operation == GeometryTransform.MirrorVertical)
                return Matrix4x4.Translate(center) * Matrix4x4.Scale(new Vector3(1f, -1f, 1f)) *
                       Matrix4x4.Translate(-center);
            Vector3 axis = operation == GeometryTransform.RotateX ? Vector3.right :
                operation == GeometryTransform.RotateY ? Vector3.up : Vector3.forward;
            return Matrix4x4.TRS(center, Quaternion.AngleAxis(QuarterTurnDegrees, axis), Vector3.one) *
                   Matrix4x4.Translate(-center);
        }

        public static void MirrorHorizontal(Tile asset)
        {
            MirrorHorizontal(new[] { asset });
        }

        public static void MirrorHorizontal(IList<Tile> assets)
        {
            ApplyGeometryTransform(assets, GeometryTransform.MirrorHorizontal);
        }

        public static void MirrorVertical(Tile asset)
        {
            MirrorVertical(new[] { asset });
        }

        public static void MirrorVertical(IList<Tile> assets)
        {
            ApplyGeometryTransform(assets, GeometryTransform.MirrorVertical);
        }

        public static void RotateX(Tile asset)
        {
            RotateX(new[] { asset });
        }

        public static void RotateX(IList<Tile> assets)
        {
            ApplyGeometryTransform(assets, GeometryTransform.RotateX);
        }

        public static void RotateY(Tile asset)
        {
            RotateY(new[] { asset });
        }

        public static void RotateY(IList<Tile> assets)
        {
            ApplyGeometryTransform(assets, GeometryTransform.RotateY);
        }

        public static void RotateZ(Tile asset)
        {
            RotateZ(new[] { asset });
        }

        public static void RotateZ(IList<Tile> assets)
        {
            ApplyGeometryTransform(assets, GeometryTransform.RotateZ);
        }

        private static void ApplyGeometryTransform(IList<Tile> assets, GeometryTransform operation)
        {
            if (assets == null) return;
            var tiles = new List<Tile>();
            foreach (Tile asset in assets)
            {
                if (asset == null || asset.mainMesh == null || tiles.Contains(asset)) continue;
                tiles.Add(asset);
            }
            if (tiles.Count == 0) return;

            Matrix4x4 transform = CreateGeometryTransform(operation);
            const string undoName = "Transform Tile Geometry";
            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(undoName);
            Undo.RegisterCompleteObjectUndo(tiles.ToArray(), undoName);
            foreach (Tile asset in tiles)
            {
                TransformMainAndReclassify(asset, transform);
                TransformCollider(asset, transform);
                EditorUtility.SetDirty(asset);
            }
            Undo.CollapseUndoOperations(undoGroup);

            foreach (Tile asset in tiles) RefreshTileEditorPreviews(asset);
        }

        private static void TransformMainAndReclassify(Tile asset, Matrix4x4 transform)
        {
            if (asset == null || asset.mainMesh == null) return;
            var transformedParts = new TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>[PartNames.Length];
            for (int part = 0; part < transformedParts.Length; part++)
                transformedParts[part] = new TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>();

            Matrix4x4 normalTransform = transform.inverse.transpose;
            bool reflected = transform.determinant < 0f;
            for (int part = 0; part < PartNames.Length; part++)
            {
                TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge> source = TilemapEditor.GetTilePart(asset, part);
                if (source == null || source.triangles == null) continue;
                foreach (TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle sourceTriangle in source.triangles)
                {
                    var triangle = sourceTriangle;
                    triangle.a = TransformVertex(triangle.a, transform, normalTransform, reflected);
                    triangle.b = TransformVertex(triangle.b, transform, normalTransform, reflected);
                    triangle.c = TransformVertex(triangle.c, transform, normalTransform, reflected);
                    if (reflected)
                    {
                        Tile.Vertex vertex = triangle.b;
                        triangle.b = triangle.c;
                        triangle.c = vertex;
                        Tile.Edge edge = triangle.edgeAB;
                        triangle.edgeAB = triangle.edgeCA;
                        triangle.edgeCA = edge;
                    }
                    int destinationPart = asset.tileMode == TileMode.Cap || triangle.isManuallyAssigned ? part :
                        TilemapEditor.GetLegacyBoundaryPart(triangle.a.position, triangle.b.position,
                            triangle.c.position, BoundaryThreshold);
                    transformedParts[destinationPart].triangles.Add(triangle);
                }
            }

            for (int part = 0; part < transformedParts.Length; part++)
                TilemapEditor.SetTilePart(asset, part, transformedParts[part]);
        }

        private static void RefreshTileEditorPreviews(Tile asset)
        {
            bool foundEditor = false;
            foreach (TileEditor editor in Resources.FindObjectsOfTypeAll<TileEditor>())
            {
                if (editor == null || editor.tile != asset) continue;
                foundEditor = true;
                if (editor.selectedElements != null) editor.selectedElements.Clear();
                editor.hasHoveredElement = false;
                editor.InvalidateTilePreview();
                editor.Repaint();
            }
            if (!foundEditor) TilemapEditor.InvalidateTilePreview(asset);
        }

        private static Tile.Vertex TransformVertex(Tile.Vertex vertex, Matrix4x4 transform,
            Matrix4x4 normalTransform, bool reflected)
        {
            vertex.position = transform.MultiplyPoint3x4(vertex.position);
            vertex.normal = normalTransform.MultiplyVector(vertex.normal).normalized;
            Vector3 tangent = transform.MultiplyVector(
                new Vector3(vertex.tangent.x, vertex.tangent.y, vertex.tangent.z)).normalized;
            vertex.tangent = new Vector4(tangent.x, tangent.y, tangent.z,
                reflected ? -vertex.tangent.w : vertex.tangent.w);
            return vertex;
        }

        private static void TransformCollider(Tile asset, Matrix4x4 transform)
        {
            if (asset.collisionMesh == null) return;
            var transformedParts = new TriangleMeshV<Vector3>[PartNames.Length];
            for (int part = 0; part < transformedParts.Length; part++)
                transformedParts[part] = new TriangleMeshV<Vector3>();
            for (int part = 0; part < PartNames.Length; part++)
            {
                TriangleMeshV<Vector3> source = TilemapEditor.GetTileColliderPart(asset, part);
                if (source == null || source.triangles == null) continue;
                foreach (TriangleMeshV<Vector3>.Triangle sourceTriangle in source.triangles)
                {
                    Vector3 a = transform.MultiplyPoint3x4(sourceTriangle.a);
                    Vector3 b = transform.MultiplyPoint3x4(sourceTriangle.b);
                    Vector3 c = transform.MultiplyPoint3x4(sourceTriangle.c);
                    if (transform.determinant < 0f)
                    {
                        Vector3 vertex = b;
                        b = c;
                        c = vertex;
                    }
                    int destinationPart = TilemapEditor.GetLegacyBoundaryPart(a, b, c, BoundaryThreshold);
                    transformedParts[destinationPart].triangles.Add(
                        new TriangleMeshV<Vector3>.Triangle { a = a, b = b, c = c });
                }
            }
            for (int part = 0; part < transformedParts.Length; part++)
                TilemapEditor.SetTileColliderPart(asset, part, transformedParts[part]);
        }

        private void AssignSelectedElements(int destinationPart)
        {
            if (tile == null || selectedElements.Count == 0) return;
            if (showCollider)
            {
                AssignSelectedColliderElements(destinationPart);
                return;
            }
            Undo.RegisterCompleteObjectUndo(tile, "Assign Tile Faces");
            var assignedParts = new TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>[PartNames.Length];
            for (int part = 0; part < assignedParts.Length; part++)
                assignedParts[part] = new TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>();

            for (int part = 0; part < PartNames.Length; part++)
            {
                TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge> source = TilemapEditor.GetTilePart(tile, part);
                if (source == null || source.triangles == null) continue;
                for (int triangleIndex = 0; triangleIndex < source.triangles.Count; triangleIndex++)
                {
                    var triangle = source.triangles[triangleIndex];
                    bool selected = false;
                    foreach (EditElementSelection selection in selectedElements)
                    {
                        if (selection.part != part || selection.triangle != triangleIndex) continue;
                        if (editMode == EditMode.Edges && selection.edge < 0) continue;
                        if (editMode == EditMode.Faces && (selection.edge >= 0 || selection.vertex >= 0)) continue;
                        selected = true;
                        break;
                    }
                    int partForTriangle = part;
                    if (selected)
                    {
                        triangle.isManuallyAssigned = tile.tileMode != TileMode.Cap;
                        triangle.face.isMarkedForDeletion = false;
                        partForTriangle = tile.tileMode == TileMode.Cap ? part : destinationPart;
                    }
                    else if (tile.tileMode != TileMode.Cap && !triangle.isManuallyAssigned)
                    {
                        partForTriangle = TilemapEditor.GetLegacyBoundaryPart(triangle.a.position,
                            triangle.b.position, triangle.c.position, BoundaryThreshold);
                    }
                    assignedParts[partForTriangle].triangles.Add(triangle);
                }
            }

            for (int part = 0; part < assignedParts.Length; part++)
                TilemapEditor.SetTilePart(tile, part, assignedParts[part]);
            selectedElements.Clear();
            hasHoveredElement = false;
            EditorUtility.SetDirty(tile);
            InvalidateTilePreview();
        }

        private void AssignSelectedColliderElements(int destinationPart)
        {
            Undo.RegisterCompleteObjectUndo(tile, "Assign Tile Collider Faces");
            var assignedParts = new TriangleMeshV<Vector3>[PartNames.Length];
            for (int part = 0; part < assignedParts.Length; part++)
                assignedParts[part] = new TriangleMeshV<Vector3>();

            for (int part = 0; part < PartNames.Length; part++)
            {
                TriangleMeshV<Vector3> source = TilemapEditor.GetTileColliderPart(tile, part);
                if (source == null || source.triangles == null) continue;
                for (int triangleIndex = 0; triangleIndex < source.triangles.Count; triangleIndex++)
                {
                    TriangleMeshV<Vector3>.Triangle triangle = source.triangles[triangleIndex];
                    bool selected = selectedElements.Exists(selection => selection.part == part &&
                        selection.triangle == triangleIndex &&
                        (editMode != EditMode.Edges || selection.edge >= 0) &&
                        (editMode != EditMode.Faces || selection.edge < 0 && selection.vertex < 0));
                    int partForTriangle = selected && tile.tileMode == TileMode.Cap ? 0 :
                        selected ? destinationPart : part;
                    assignedParts[partForTriangle].triangles.Add(triangle);
                }
            }

            for (int part = 0; part < assignedParts.Length; part++)
                TilemapEditor.SetTileColliderPart(tile, part, assignedParts[part]);
            tile.hasCustomCollider = true;
            selectedElements.Clear();
            hasHoveredElement = false;
            EditorUtility.SetDirty(tile);
            InvalidateTilePreview();
        }

        private void MarkSelectedFacesForDeletion()
        {
            if (tile == null || showCollider || editMode != EditMode.Faces) return;
            var markedTriangles = new HashSet<Vector2Int>();
            if (selectedElements.Count > 0)
            {
                foreach (EditElementSelection selection in selectedElements)
                {
                    if (selection.edge >= 0 || selection.vertex >= 0 ||
                        !markedTriangles.Add(new Vector2Int(selection.part, selection.triangle))) continue;
                    if (!TileSelectionUtility.TryGetTriangle(tile, selection,
                            out TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle _))
                        markedTriangles.Remove(new Vector2Int(selection.part, selection.triangle));
                }
            }
            else if (tile.tileMode == TileMode.Cap)
            {
                for (int part = 0; part < PartNames.Length; part++)
                {
                    TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge> mesh = TilemapEditor.GetTilePart(tile, part);
                    if (mesh == null || mesh.triangles == null) continue;
                    for (int triangleIndex = 0; triangleIndex < mesh.triangles.Count; triangleIndex++)
                    {
                        TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle triangle = mesh.triangles[triangleIndex];
                        int classifiedPart = TilemapEditor.GetLegacyBoundaryPart(triangle.a.position,
                            triangle.b.position, triangle.c.position, BoundaryThreshold);
                        if (classifiedPart == NegativeYPart)
                            markedTriangles.Add(new Vector2Int(part, triangleIndex));
                    }
                }
            }

            bool hasNewDeletion = false;
            foreach (Vector2Int address in markedTriangles)
            {
                TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge> mesh = TilemapEditor.GetTilePart(tile, address.x);
                if (mesh == null || mesh.triangles == null || address.y < 0 || address.y >= mesh.triangles.Count ||
                    mesh.triangles[address.y].face.isMarkedForDeletion) continue;
                hasNewDeletion = true;
                break;
            }
            if (!hasNewDeletion) return;

            Undo.RegisterCompleteObjectUndo(tile, "Mark Tile Faces for Deletion");
            foreach (Vector2Int address in markedTriangles)
            {
                TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge> mesh = TilemapEditor.GetTilePart(tile, address.x);
                if (mesh == null || mesh.triangles == null || address.y < 0 || address.y >= mesh.triangles.Count)
                    continue;
                TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle triangle = mesh.triangles[address.y];
                triangle.face.isMarkedForDeletion = true;
                mesh.triangles[address.y] = triangle;
            }
            EditorUtility.SetDirty(tile);
            InvalidateTilePreview();
        }

        private void DeleteSelectedFacesImmediately()
        {
            if (tile == null || editMode != EditMode.Faces || selectedElements.Count == 0) return;
            var selectedFaces = new HashSet<Vector2Int>();
            foreach (EditElementSelection selection in selectedElements)
            {
                if (selection.edge >= 0 || selection.vertex >= 0) continue;
                selectedFaces.Add(new Vector2Int(selection.part, selection.triangle));
            }
            if (selectedFaces.Count == 0) return;

            Undo.RegisterCompleteObjectUndo(tile, "Delete Selected Tile Faces");
            if (showCollider)
            {
                for (int part = 0; part < PartNames.Length; part++)
                {
                    TriangleMeshV<Vector3> mesh = TilemapEditor.GetTileColliderPart(tile, part);
                    if (mesh == null || mesh.triangles == null) continue;
                    for (int triangle = mesh.triangles.Count - 1; triangle >= 0; triangle--)
                        if (selectedFaces.Contains(new Vector2Int(part, triangle)))
                            mesh.triangles.RemoveAt(triangle);
                }
                tile.hasCustomCollider = true;
                selectedElements.Clear();
                hasHoveredElement = false;
                EditorUtility.SetDirty(tile);
                InvalidateTilePreview();
                return;
            }

            for (int part = 0; part < PartNames.Length; part++)
            {
                TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge> mesh = TilemapEditor.GetTilePart(tile, part);
                if (mesh == null || mesh.triangles == null) continue;
                for (int triangle = mesh.triangles.Count - 1; triangle >= 0; triangle--)
                {
                    if (selectedFaces.Contains(new Vector2Int(part, triangle)))
                        mesh.triangles.RemoveAt(triangle);
                }
            }
            selectedElements.Clear();
            hasHoveredElement = false;
            EditorUtility.SetDirty(tile);
            InvalidateTilePreview();
        }

        private void ResetManualAssignments()
        {
            if (tile == null) return;
            if (showCollider)
            {
                Undo.RegisterCompleteObjectUndo(tile, "Reset Tile Collider Classification");
                var classifiedColliderParts = new TriangleMeshV<Vector3>[PartNames.Length];
                for (int part = 0; part < classifiedColliderParts.Length; part++)
                    classifiedColliderParts[part] = new TriangleMeshV<Vector3>();
                for (int part = 0; part < PartNames.Length; part++)
                {
                    TriangleMeshV<Vector3> source = TilemapEditor.GetTileColliderPart(tile, part);
                    if (source == null || source.triangles == null) continue;
                    foreach (TriangleMeshV<Vector3>.Triangle triangle in source.triangles)
                    {
                        int classifiedPart = TilemapEditor.GetLegacyBoundaryPart(triangle.a,
                            triangle.b, triangle.c, BoundaryThreshold);
                        classifiedColliderParts[classifiedPart].triangles.Add(triangle);
                    }
                }
                for (int part = 0; part < classifiedColliderParts.Length; part++)
                    TilemapEditor.SetTileColliderPart(tile, part, classifiedColliderParts[part]);
                tile.hasCustomCollider = true;
                selectedElements.Clear();
                hasHoveredElement = false;
                EditorUtility.SetDirty(tile);
                InvalidateTilePreview();
                return;
            }
            Undo.RegisterCompleteObjectUndo(tile, "Reset Tile Assignments");
            var classifiedParts = new TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>[PartNames.Length];
            for (int part = 0; part < classifiedParts.Length; part++)
                classifiedParts[part] = new TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>();
            for (int part = 0; part < PartNames.Length; part++)
            {
                TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge> source = TilemapEditor.GetTilePart(tile, part);
                if (source == null || source.triangles == null) continue;
                foreach (TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle sourceTriangle in source.triangles)
                {
                    var triangle = sourceTriangle;
                    triangle.isManuallyAssigned = false;
                    int destinationPart = tile.tileMode == TileMode.Cap ? part :
                        TilemapEditor.GetLegacyBoundaryPart(triangle.a.position,
                            triangle.b.position, triangle.c.position, BoundaryThreshold);
                    classifiedParts[destinationPart].triangles.Add(triangle);
                }
            }
            for (int part = 0; part < classifiedParts.Length; part++)
                TilemapEditor.SetTilePart(tile, part, classifiedParts[part]);
            selectedElements.Clear();
            hasHoveredElement = false;
            EditorUtility.SetDirty(tile);
            InvalidateTilePreview();
        }

        private string[] GetSelectedTags()
        {
            foreach (EditElementSelection selection in selectedElements)
            {
                if (!TileSelectionUtility.TryGetTriangle(tile, selection,
                        out TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle triangle)) continue;
                string[] tags = GetElementTags(triangle, selection);
                return tags == null ? Array.Empty<string>() : tags;
            }
            return Array.Empty<string>();
        }

        private string[] GetElementTags(TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle triangle,
            EditElementSelection selection)
        {
            if (editMode == EditMode.Vertices) return GetVertex(triangle, selection.vertex).tags;
            if (editMode == EditMode.Faces) return triangle.face.tags;
            if (selection.edge == 1) return triangle.edgeBC.tags;
            if (selection.edge == 2) return triangle.edgeCA.tags;
            return triangle.edgeAB.tags;
        }

        private void AddSelectedTag(string text)
        {
            string tag = text.Trim();
            if (tag.Length == 0 || tile == null || selectedElements.Count == 0) return;
            Undo.RecordObject(tile, "Add Tile Tag");
            UpdateSelectedTags((string[] existingTags, out string[] updatedTags) =>
            {
                if (Array.IndexOf(existingTags, tag) >= 0)
                {
                    updatedTags = existingTags;
                    return false;
                }
                updatedTags = new string[existingTags.Length + 1];
                existingTags.CopyTo(updatedTags, 0);
                updatedTags[existingTags.Length] = tag;
                return true;
            });
            EditorUtility.SetDirty(tile);
        }

        private void RemoveSelectedTag(string tag)
        {
            if (tile == null || selectedElements.Count == 0) return;
            Undo.RecordObject(tile, "Remove Tile Tag");
            UpdateSelectedTags((string[] existingTags, out string[] updatedTags) =>
            {
                int removeIndex = Array.IndexOf(existingTags, tag);
                if (removeIndex < 0)
                {
                    updatedTags = existingTags;
                    return false;
                }
                updatedTags = new string[existingTags.Length - 1];
                if (removeIndex > 0) Array.Copy(existingTags, 0, updatedTags, 0, removeIndex);
                if (removeIndex < existingTags.Length - 1)
                    Array.Copy(existingTags, removeIndex + 1, updatedTags, removeIndex,
                        existingTags.Length - removeIndex - 1);
                return true;
            });
            EditorUtility.SetDirty(tile);
        }

        private void UpdateSelectedTags(UpdateTagList update)
        {
            foreach (EditElementSelection selection in selectedElements)
            {
                if (!TileSelectionUtility.TryGetTriangle(tile, selection,
                        out TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle triangle)) continue;
                string[] existingTags = GetElementTags(triangle, selection) ?? Array.Empty<string>();
                if (!update(existingTags, out string[] updatedTags)) continue;
                SetElementTags(ref triangle, selection, updatedTags);
                TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge> mesh =
                    TilemapEditor.GetTilePart(tile, selection.part);
                mesh.triangles[selection.triangle] = triangle;
            }
        }

        private void SetElementTags(
            ref TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle triangle,
            EditElementSelection selection, string[] tags)
        {
            if (editMode == EditMode.Vertices)
            {
                if (selection.vertex == 1) triangle.b.tags = tags;
                else if (selection.vertex == 2) triangle.c.tags = tags;
                else triangle.a.tags = tags;
            }
            else if (editMode == EditMode.Faces)
            {
                triangle.face.tags = tags;
            }
            else if (editMode == EditMode.Edges)
            {
                if (selection.edge == 1) triangle.edgeBC.tags = tags;
                else if (selection.edge == 2) triangle.edgeCA.tags = tags;
                else triangle.edgeAB.tags = tags;
            }
        }

        private void SetTileMode(TileMode mode)
        {
            SetTileMode(tile, mode);
        }

        internal static void SetTileMode(Tile asset, TileMode mode)
        {
            SetTileMode(new[] { asset }, mode);
        }

        internal static void SetTileMode(IList<Tile> assets, TileMode mode)
        {
            if (assets == null) return;
            var changedTiles = new List<Tile>();
            foreach (Tile asset in assets)
            {
                if (asset == null || asset.tileMode == mode || changedTiles.Contains(asset)) continue;
                changedTiles.Add(asset);
            }
            if (changedTiles.Count == 0) return;

            const string undoName = "Change Tile Type";
            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(undoName);
            Undo.RegisterCompleteObjectUndo(changedTiles.ToArray(), undoName);
            foreach (Tile asset in changedTiles)
            {
                bool classifyVolume = asset.tileMode == TileMode.Cap && mode == TileMode.Volume;
                bool classifyCap = asset.tileMode == TileMode.Volume && mode == TileMode.Cap;
                asset.tileMode = mode;
                if (classifyCap) MarkUnclassifiedGroundFacesForDeletion(asset);
                if (classifyVolume) ReclassifyTileForVolume(asset);
                EditorUtility.SetDirty(asset);

                bool foundEditor = false;
                foreach (TileEditor editor in Resources.FindObjectsOfTypeAll<TileEditor>())
                {
                    if (editor == null || editor.tile != asset) continue;
                    foundEditor = true;
                    editor.UpdateSidePreviewColors();
                    editor.InvalidateTilePreview();
                    editor.Repaint();
                }
                if (!foundEditor) TilemapEditor.InvalidateTilePreview(asset);
            }
            Undo.CollapseUndoOperations(undoGroup);
        }

        private static void MarkUnclassifiedGroundFacesForDeletion(Tile asset)
        {
            for (int part = 0; part < PartNames.Length; part++)
            {
                TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge> mesh = TilemapEditor.GetTilePart(asset, part);
                if (mesh == null || mesh.triangles == null) continue;
                for (int index = 0; index < mesh.triangles.Count; index++)
                {
                    TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle triangle = mesh.triangles[index];
                    if (triangle.isManuallyAssigned || triangle.face.isMarkedForDeletion ||
                        TilemapEditor.GetLegacyBoundaryPart(triangle.a.position, triangle.b.position,
                            triangle.c.position, BoundaryThreshold) != NegativeYPart) continue;
                    triangle.face.isMarkedForDeletion = true;
                    mesh.triangles[index] = triangle;
                }
            }
        }

        private static void ReclassifyTileForVolume(Tile asset)
        {
            if (asset.mainMesh == null) return;
            var classifiedParts = new TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>[PartNames.Length];
            for (int part = 0; part < classifiedParts.Length; part++)
                classifiedParts[part] = new TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>();

            for (int part = 0; part < PartNames.Length; part++)
            {
                TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge> source = TilemapEditor.GetTilePart(asset, part);
                if (source == null || source.triangles == null) continue;
                foreach (TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle sourceTriangle in source.triangles)
                {
                    var triangle = sourceTriangle;
                    triangle.isManuallyAssigned = false;
                    int destination = TilemapEditor.GetLegacyBoundaryPart(triangle.a.position,
                        triangle.b.position, triangle.c.position, BoundaryThreshold);
                    classifiedParts[destination].triangles.Add(triangle);
                }
            }
            for (int part = 0; part < classifiedParts.Length; part++)
                TilemapEditor.SetTilePart(asset, part, classifiedParts[part]);
        }

        private void SetEditMode(EditMode mode)
        {
            if (editMode == mode) return;
            editMode = mode;
            selectedElements.Clear();
            tagField.ClearInput();
            hasHoveredElement = false;
            Repaint();
        }

        private bool IsElementEditMode()
        {
            return editMode == EditMode.Edges || editMode == EditMode.Faces || editMode == EditMode.Vertices;
        }

        private void FitTileToSelectionBounds()
        {
            if (tile == null || selectedElements.Count == 0 || !TryGetSelectionBounds(out Bounds sourceBounds)) return;
            if (sourceBounds.extents.x == 0f || sourceBounds.extents.y == 0f || sourceBounds.extents.z == 0f) return;

            Bounds destinationBounds = TilemapEditor.NormalizedTileBounds;
            if (showCollider)
            {
                FitColliderToSelectionBounds(sourceBounds, destinationBounds);
                return;
            }
            const string undoName = "Fit Tile to Unit Bounds";
            int undoGroup = BeginGeometryUndo(undoName, true);
            if (tile.mainMesh == null) tile.mainMesh = new Tile.MainMeshComponents();

            var remappedParts = new TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>[PartNames.Length];
            for (int part = 0; part < remappedParts.Length; part++)
                remappedParts[part] = new TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>();

            var destinationParts = new int[PartNames.Length][];
            var destinationTriangleIndices = new int[PartNames.Length][];
            for (int part = 0; part < PartNames.Length; part++)
            {
                TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge> sourceMesh =
                    TilemapEditor.GetTilePart(tile, part);
                if (sourceMesh == null || sourceMesh.triangles == null) continue;

                destinationParts[part] = new int[sourceMesh.triangles.Count];
                destinationTriangleIndices[part] = new int[sourceMesh.triangles.Count];
                for (int triangleIndex = 0; triangleIndex < sourceMesh.triangles.Count; triangleIndex++)
                {
                    TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle triangle =
                        sourceMesh.triangles[triangleIndex];
                    bool manuallyClassified = triangle.isManuallyAssigned;
                    triangle.a = BoundsMath.RemapBounds(triangle.a, sourceBounds, destinationBounds);
                    triangle.b = BoundsMath.RemapBounds(triangle.b, sourceBounds, destinationBounds);
                    triangle.c = BoundsMath.RemapBounds(triangle.c, sourceBounds, destinationBounds);

                    int destinationPart = tile.tileMode == TileMode.Cap || manuallyClassified ? part :
                        TilemapEditor.GetLegacyBoundaryPart(triangle.a.position, triangle.b.position,
                            triangle.c.position, BoundaryThreshold);
                    List<TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle> destinationTriangles =
                        remappedParts[destinationPart].triangles;
                    int destinationTriangleIndex = destinationTriangles.Count;
                    destinationTriangles.Add(triangle);
                    destinationParts[part][triangleIndex] = destinationPart;
                    destinationTriangleIndices[part][triangleIndex] = destinationTriangleIndex;
                }
            }

            for (int part = 0; part < remappedParts.Length; part++)
                TilemapEditor.SetTilePart(tile, part, remappedParts[part]);

            for (int i = 0; i < selectedElements.Count; i++)
            {
                EditElementSelection selection = selectedElements[i];
                if (selection.part < 0 || selection.part >= destinationParts.Length ||
                    destinationParts[selection.part] == null || selection.triangle < 0 ||
                    selection.triangle >= destinationParts[selection.part].Length) continue;
                int sourcePart = selection.part;
                int sourceTriangle = selection.triangle;
                selection.part = destinationParts[sourcePart][sourceTriangle];
                selection.triangle = destinationTriangleIndices[sourcePart][sourceTriangle];
                selectedElements[i] = selection;
            }

            workingBounds = destinationBounds;
            EditorUtility.SetDirty(tile);
            InvalidateTilePreview();
            Undo.CollapseUndoOperations(undoGroup);
        }

        private void FitColliderToSelectionBounds(Bounds sourceBounds, Bounds destinationBounds)
        {
            const string undoName = "Fit Tile Collider to Unit Bounds";
            int undoGroup = BeginGeometryUndo(undoName, true);
            var remappedParts = new TriangleMeshV<Vector3>[PartNames.Length];
            var destinationParts = new int[PartNames.Length][];
            var destinationTriangleIndices = new int[PartNames.Length][];
            for (int part = 0; part < PartNames.Length; part++)
            {
                remappedParts[part] = new TriangleMeshV<Vector3>();
                TriangleMeshV<Vector3> source = TilemapEditor.GetTileColliderPart(tile, part);
                if (source == null || source.triangles == null) continue;
                destinationParts[part] = new int[source.triangles.Count];
                destinationTriangleIndices[part] = new int[source.triangles.Count];
                for (int triangleIndex = 0; triangleIndex < source.triangles.Count; triangleIndex++)
                {
                    TriangleMeshV<Vector3>.Triangle sourceTriangle = source.triangles[triangleIndex];
                    Vector3 a = BoundsMath.RemapBounds(sourceTriangle.a, sourceBounds, destinationBounds);
                    Vector3 b = BoundsMath.RemapBounds(sourceTriangle.b, sourceBounds, destinationBounds);
                    Vector3 c = BoundsMath.RemapBounds(sourceTriangle.c, sourceBounds, destinationBounds);
                    int destinationPart = TilemapEditor.GetLegacyBoundaryPart(a, b, c, BoundaryThreshold);
                    int destinationIndex = remappedParts[destinationPart].triangles.Count;
                    remappedParts[destinationPart].triangles.Add(
                        new TriangleMeshV<Vector3>.Triangle { a = a, b = b, c = c });
                    destinationParts[part][triangleIndex] = destinationPart;
                    destinationTriangleIndices[part][triangleIndex] = destinationIndex;
                }
            }
            for (int part = 0; part < remappedParts.Length; part++)
                TilemapEditor.SetTileColliderPart(tile, part, remappedParts[part]);

            for (int i = 0; i < selectedElements.Count; i++)
            {
                EditElementSelection selection = selectedElements[i];
                if (selection.part < 0 || selection.part >= destinationParts.Length ||
                    destinationParts[selection.part] == null || selection.triangle < 0 ||
                    selection.triangle >= destinationParts[selection.part].Length) continue;
                int sourcePart = selection.part;
                int sourceTriangle = selection.triangle;
                selection.part = destinationParts[sourcePart][sourceTriangle];
                selection.triangle = destinationTriangleIndices[sourcePart][sourceTriangle];
                selectedElements[i] = selection;
            }

            tile.hasCustomCollider = true;
            workingBounds = destinationBounds;
            EditorUtility.SetDirty(tile);
            InvalidateTilePreview();
            Undo.CollapseUndoOperations(undoGroup);
        }

        private void AlignSelectedTrianglesToFloor()
        {
            if (tile == null || selectedElements.Count == 0 ||
                !TryGetSelectionBounds(out Bounds selectionBounds)) return;

            float verticalOffset = TilemapEditor.NormalizedTileBounds.min.y - selectionBounds.center.y;
            if (Mathf.Abs(verticalOffset) <= BoundaryThreshold) return;

            int undoGroup = BeginGeometryUndo("Align Tile Cap to Floor");
            for (int part = 0; part < PartNames.Length; part++)
            {
                if (!showCollider)
                {
                    TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge> mesh = TilemapEditor.GetTilePart(tile, part);
                    if (mesh != null && mesh.triangles != null)
                    {
                        for (int i = 0; i < mesh.triangles.Count; i++)
                        {
                            var triangle = mesh.triangles[i];
                            triangle.a.position.y += verticalOffset;
                            triangle.b.position.y += verticalOffset;
                            triangle.c.position.y += verticalOffset;
                            mesh.triangles[i] = triangle;
                        }
                    }
                }
                else
                {
                    TriangleMeshV<Vector3> collider = TilemapEditor.GetTileColliderPart(tile, part);
                    if (collider == null || collider.triangles == null) continue;
                    for (int i = 0; i < collider.triangles.Count; i++)
                    {
                        var triangle = collider.triangles[i];
                        triangle.a.y += verticalOffset;
                        triangle.b.y += verticalOffset;
                        triangle.c.y += verticalOffset;
                        collider.triangles[i] = triangle;
                    }
                }
            }
            if (showCollider) tile.hasCustomCollider = true;
            EditorUtility.SetDirty(tile);
            InvalidateTilePreview();
            Undo.CollapseUndoOperations(undoGroup);
        }

        private int BeginGeometryUndo(string undoName, bool includeWindowState = false)
        {
            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName(undoName);
            Undo.RegisterCompleteObjectUndo(tile, undoName);
            if (includeWindowState) Undo.RegisterCompleteObjectUndo(this, undoName);
            return undoGroup;
        }

        private bool TryGetSelectionBounds(out Bounds bounds)
        {
            bool initialized = false;
            bounds = default;
            foreach (EditElementSelection selection in selectedElements)
            {
                if (showCollider)
                {
                    if (!TryGetPreviewTriangle(selection.part, selection.triangle,
                            out Vector3 colliderA, out Vector3 colliderB, out Vector3 colliderC)) continue;
                    if (selection.vertex >= 0)
                    {
                        EncapsulateSelectedVertex(GetPoint(colliderA, colliderB, colliderC, selection.vertex),
                            ref initialized, ref bounds);
                    }
                    else if (selection.edge >= 0)
                    {
                        EncapsulateSelectedVertex(GetPoint(colliderA, colliderB, colliderC, selection.edge),
                            ref initialized, ref bounds);
                        EncapsulateSelectedVertex(GetPoint(colliderA, colliderB, colliderC,
                            (selection.edge + 1) % 3), ref initialized, ref bounds);
                    }
                    else
                    {
                        EncapsulateSelectedVertex(colliderA, ref initialized, ref bounds);
                        EncapsulateSelectedVertex(colliderB, ref initialized, ref bounds);
                        EncapsulateSelectedVertex(colliderC, ref initialized, ref bounds);
                    }
                    continue;
                }
                if (!TileSelectionUtility.TryGetTriangle(tile, selection,
                        out TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle triangle)) continue;

                if (selection.vertex >= 0)
                {
                    EncapsulateSelectedVertex(GetVertex(triangle, selection.vertex).position,
                        ref initialized, ref bounds);
                }
                else if (selection.edge >= 0)
                {
                    EncapsulateSelectedVertex(GetVertex(triangle, selection.edge).position,
                        ref initialized, ref bounds);
                    EncapsulateSelectedVertex(GetVertex(triangle, (selection.edge + 1) % 3).position,
                        ref initialized, ref bounds);
                }
                else
                {
                    EncapsulateSelectedVertex(triangle.a.position, ref initialized, ref bounds);
                    EncapsulateSelectedVertex(triangle.b.position, ref initialized, ref bounds);
                    EncapsulateSelectedVertex(triangle.c.position, ref initialized, ref bounds);
                }
            }
            return initialized;
        }

        private static void EncapsulateSelectedVertex(Vector3 position, ref bool initialized, ref Bounds bounds)
        {
            if (!initialized)
            {
                bounds = new Bounds(position, Vector3.zero);
                initialized = true;
            }
            else
            {
                bounds.Encapsulate(position);
            }
        }

        private static void ClearManualClassificationFlags(Tile asset)
        {
            if (asset == null || asset.mainMesh == null) return;
            for (int part = 0; part < PartNames.Length; part++)
            {
                TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge> mesh = TilemapEditor.GetTilePart(asset, part);
                if (mesh == null || mesh.triangles == null) continue;
                for (int i = 0; i < mesh.triangles.Count; i++)
                {
                    TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle triangle = mesh.triangles[i];
                    triangle.isManuallyAssigned = false;
                    mesh.triangles[i] = triangle;
                }
            }
        }

        private static Tile.Vertex GetVertex(
            TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle triangle, int index)
        {
            if (index == 1) return triangle.b;
            if (index == 2) return triangle.c;
            return triangle.a;
        }

        private static Bounds SnapCube(Bounds source)
        {
            Vector3 center = source.center;
            center.x = Mathf.Round(center.x * 2f) * 0.5f;
            center.y = Mathf.Round(center.y * 2f) * 0.5f;
            center.z = Mathf.Round(center.z * 2f) * 0.5f;
            Vector3 minOffset = source.min - center;
            Vector3 maxOffset = source.max - center;
            Vector3 maximumOffset = Vector3.Max(
                new Vector3(Mathf.Abs(minOffset.x), Mathf.Abs(minOffset.y), Mathf.Abs(minOffset.z)),
                new Vector3(Mathf.Abs(maxOffset.x), Mathf.Abs(maxOffset.y), Mathf.Abs(maxOffset.z)));
            float halfSize = Mathf.Max(maximumOffset.x, maximumOffset.y, maximumOffset.z);
            halfSize = Mathf.Max(0.25f, Mathf.Ceil(halfSize * 2f) * 0.5f);
            return new Bounds(center, Vector3.one * (halfSize * 2f));
        }

        private void InvalidateTilePreview()
        {
            RebuildPreviewMeshes();
            TilemapEditor.InvalidateTilePreview(tile);
        }

        private static TileMapAsset FindOwnerMap(Tile asset)
        {
            if (asset == null) return null;
            string path = AssetDatabase.GetAssetPath(asset);
            if (string.IsNullOrEmpty(path)) return null;
            foreach (Object subAsset in AssetDatabase.LoadAllAssetsAtPath(path))
            {
                TileMapAsset map = subAsset as TileMapAsset;
                if (map != null && map.tiles != null && map.tiles.Contains(asset)) return map;
            }
            return null;
        }

        private static GameObject GetGameObject(Object item)
        {
            if (item is GameObject gameObject) return gameObject;
            if (item is Transform transform && transform != null) return transform.gameObject;
            return null;
        }

        private static Transform FindBoundsMarker(Transform parent)
        {
            if (parent == null) return null;
            if (string.Equals(parent.name, "Bounds", StringComparison.OrdinalIgnoreCase) &&
                parent.GetComponent<MeshFilter>() != null) return parent;
            foreach (Transform child in parent)
            {
                Transform marker = FindBoundsMarker(child);
                if (marker != null) return marker;
            }
            return null;
        }

        private static MeshFilter FindSingleMeshFilter(Transform parent)
        {
            if (parent == null) return null;
            MeshFilter[] filters = parent.GetComponentsInChildren<MeshFilter>(true);
            MeshFilter single = null;
            foreach (MeshFilter filter in filters)
            {
                if (filter == null || filter.sharedMesh == null ||
                    string.Equals(filter.name, "Bounds", StringComparison.OrdinalIgnoreCase)) continue;
                if (single != null) return null;
                single = filter;
            }
            return single;
        }

        private static bool TryGetBoundsInSpace(Transform marker, Transform reference, out Bounds bounds)
        {
            MeshFilter filter = marker != null ? marker.GetComponent<MeshFilter>() : null;
            if (filter == null || filter.sharedMesh == null || reference == null)
            {
                bounds = default;
                return false;
            }
            Matrix4x4 matrix = reference.worldToLocalMatrix * marker.localToWorldMatrix;
            bounds = TransformBounds(filter.sharedMesh.bounds, matrix);
            return true;
        }

        private static Bounds TransformBounds(Bounds bounds, Matrix4x4 matrix)
        {
            Vector3 min = bounds.min;
            Vector3 max = bounds.max;
            Vector3 first = matrix.MultiplyPoint3x4(new Vector3(min.x, min.y, min.z));
            Bounds transformed = new Bounds(first, Vector3.zero);
            transformed.Encapsulate(matrix.MultiplyPoint3x4(new Vector3(max.x, min.y, min.z)));
            transformed.Encapsulate(matrix.MultiplyPoint3x4(new Vector3(min.x, max.y, min.z)));
            transformed.Encapsulate(matrix.MultiplyPoint3x4(new Vector3(min.x, min.y, max.z)));
            transformed.Encapsulate(matrix.MultiplyPoint3x4(new Vector3(max.x, max.y, min.z)));
            transformed.Encapsulate(matrix.MultiplyPoint3x4(new Vector3(max.x, min.y, max.z)));
            transformed.Encapsulate(matrix.MultiplyPoint3x4(new Vector3(min.x, max.y, max.z)));
            transformed.Encapsulate(matrix.MultiplyPoint3x4(new Vector3(max.x, max.y, max.z)));
            return transformed;
        }

        private static void TransformTriangles(List<TriangleFace> triangles, Matrix4x4 matrix)
        {
            Matrix4x4 normalMatrix = matrix.inverse.transpose;
            bool reflected = matrix.determinant < 0f;
            foreach (TriangleFace triangle in triangles)
            {
                TransformVertex(ref triangle.a, matrix, normalMatrix, reflected);
                TransformVertex(ref triangle.b, matrix, normalMatrix, reflected);
                TransformVertex(ref triangle.c, matrix, normalMatrix, reflected);
                if (!reflected) continue;
                MeshVertex vertex = triangle.b;
                triangle.b = triangle.c;
                triangle.c = vertex;
            }
        }

        private static void TransformVertex(ref MeshVertex vertex, Matrix4x4 matrix, Matrix4x4 normalMatrix,
            bool reflected)
        {
            vertex.Position = matrix.MultiplyPoint3x4(vertex.Position);
            vertex.Normal = normalMatrix.MultiplyVector(vertex.Normal).normalized;
            Vector3 tangent = matrix.MultiplyVector(new Vector3(vertex.Tangent.x, vertex.Tangent.y,
                vertex.Tangent.z)).normalized;
            vertex.Tangent = new Vector4(tangent.x, tangent.y, tangent.z,
                reflected ? -vertex.Tangent.w : vertex.Tangent.w);
        }

        private static bool TryResolveSourceBounds(Mesh mesh, GameObject droppedRoot, Transform meshTransform,
            Transform boundsReference, out Bounds bounds)
        {
            GameObject sourceRoot = droppedRoot != null ? droppedRoot : LoadMeshSourceRoot(mesh);
            Transform marker = sourceRoot != null ? FindBoundsMarker(sourceRoot.transform) : null;
            if (marker == null)
            {
                bounds = default;
                return false;
            }

            Transform reference = boundsReference != null ? boundsReference :
                meshTransform != null ? meshTransform : sourceRoot.transform;
            return TryGetBoundsInSpace(marker, reference, out bounds);
        }

        private static GameObject LoadMeshSourceRoot(Mesh mesh)
        {
            if (mesh == null) return null;
            string path = AssetDatabase.GetAssetPath(mesh);
            return string.IsNullOrEmpty(path) ? null : AssetDatabase.LoadAssetAtPath<GameObject>(path);
        }

        private static MeshFilter FindMeshFilter(Transform root, Mesh mesh)
        {
            if (root == null || mesh == null) return null;
            foreach (MeshFilter filter in root.GetComponentsInChildren<MeshFilter>(true))
                if (filter != null && filter.sharedMesh == mesh) return filter;
            return null;
        }
    }
}
