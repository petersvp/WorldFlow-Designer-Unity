using System.Collections.Generic;
using System;
using UnityEditor;
using UnityEditor.Callbacks;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;
using PiDev.TileVox;
using PiDev.WorldFlow;
using PiDev.WorldFlow;
using WfToolbar = PiDev.WorldFlow.Editor.UI.WfToolbar;

namespace PiDev.WorldFlow.Editor.TileVox
{
    public class TilemapEditor : EditorWindow
    {
        private static readonly string[] PartNames = { "Center", "+X", "-X", "+Y", "-Y", "+Z", "-Z" };
        private static readonly Color[] PreviewSideColors =
        {
            Color.red,
            new Color(1f, 0.5f, 0f),
            Color.green,
            Color.magenta,
            Color.blue,
            Color.cyan
        };
        internal static readonly Bounds NormalizedTileBounds = new Bounds(Vector3.one * 0.5f, Vector3.one);
        private static readonly Dictionary<Tile, Texture2D> tileAssetPreviewTextures = new Dictionary<Tile, Texture2D>();
        private static GUIStyle dropShadowLabelStyle;
        [NonSerialized] private GUIStyle previewToolbarStyle;
        [NonSerialized] private GUIStyle previewToolbarButtonStyle;
        [NonSerialized] private WfToolbar tileTransformToolbar;
        [NonSerialized] private GUIStyle tileTransformButtonStyle;
        [NonSerialized] private GUIStyle tileTransformLabelStyle;
        private const float PreviewTileSize = 100f;
        private const float PreviewTileSpacing = 6f;
        private static readonly Vector3 TileGroundCenter = new Vector3(0.5f, 0f, 0.5f);
        private const float PreviewFieldOfView = 7f;
        private const float PreviewModeButtonWidth = 34f;
        private const float PreviewPitchLimit = 65f;
        private const float TileInspectorLabelWidth = 58f;
        private const float TileSettingsLabelWidth = 154f;
        private const float TileTransformToolbarHeight = 22f;
        private const float BoundaryThreshold = 0.00001f;

        private const string TileReorderDragKey = "PiDev.WorldFlow.TileVox.TilemapEditor.Reorder";

        private TileMapAsset tileMap;
        private Tile selectedTile;
        private readonly List<int> selectedTileIndices = new List<int>();
        private int selectionAnchorIndex = -1;
        private int reorderPressIndex = -1;
        private Vector2 reorderMouseDownPosition;
        [NonSerialized] private bool pendingReplacementDrag;
        [NonSerialized] private int[] pendingReplacementTargetIndices;
        [NonSerialized] private Object[] projectSelectionBeforeGalleryClick;
        private Vector2 galleryScroll;
        private Vector2 previewRotation = new Vector2(45f, 30f);
        public float previewToolbarHeight = 36f;
        public float tileInspectorInset = 8f;
        [SerializeField] private bool showClassification;
        [NonSerialized] private Vector2 previewMouseDownPosition;
        [NonSerialized] private bool previewPointerDragged;
        private bool drawCollider;
        private bool drawWireframe = true;
        private float leftPanelWidth = 278f;
        [SerializeField] private float editAreaHeight = 180f;
        private Rect editAreaRect;
        private Rect reorderMarkerRect;
        [NonSerialized] private Material previewMaterialSource;
        [NonSerialized] private PreviewRenderUtility preview;
        [NonSerialized] private GameObject previewRoot;
        [NonSerialized] private GameObject previewPrefab;
        [NonSerialized] private GameObject previewPrefabSource;
        [NonSerialized] private MeshFilter[] previewPartFilters;
        [NonSerialized] private MeshRenderer[] previewPartRenderers;
        [NonSerialized] private MeshFilter[] previewWireFilters;
        [NonSerialized] private MeshRenderer[] previewWireRenderers;
        [NonSerialized] private UniversalAdditionalCameraData previewCameraData;
        [NonSerialized] private ScriptableRendererData configuredRendererData;
        [NonSerialized] private RenderPipelineAsset configuredRenderPipeline;
        [NonSerialized] private Material[] previewMaterials;
        [NonSerialized] private Mesh selectedWirePreviewMesh;
        [NonSerialized] private List<Tile> selectedWireTileSnapshot = new List<Tile>();
        [NonSerialized] private Dictionary<Tile, List<Mesh>> previewPartMeshes;
        [NonSerialized] private Dictionary<Tile, List<Mesh>> previewWireMeshes;
        [NonSerialized] private Material wireMaterial;
        [NonSerialized] private List<PreviewTileDraw> previewTiles;

        private class TileReorderPayload
        {
            public TileMapAsset sourceMap;
            public int[] sourceIndices;
            public int[] replacementTargetIndices;
        }

        private struct PreviewTileDraw
        {
            public Tile tile;
            public int index;
            public Rect contentRect;
            public Rect clipRect;
            public Vector2 scroll;
            public bool isSelected;
        }

        [MenuItem("Window/WorldFlow/TileMap Editor")]
        private static void OpenSelectedMap()
        {
            OpenMap(Selection.activeObject as TileMapAsset);
        }

        [OnOpenAsset(1)]
        private static bool OnOpenAsset(int instanceId, int line)
        {
            TileMapAsset map = EditorUtility.InstanceIDToObject(instanceId) as TileMapAsset;
            if (map == null) return false;
            OpenMap(map);
            return true;
        }

        internal static void CreateNewMapAssetAndOpen()
        {
            string path = EditorUtility.SaveFilePanelInProject(
                "Create 3D TileMap", "TileMap", "asset", "Choose where to save the new TileMap asset.");
            if (string.IsNullOrEmpty(path)) return;

            TileMapAsset map = ScriptableObject.CreateInstance<TileMapAsset>();
            AssetDatabase.CreateAsset(map, path);
            OpenMap(map);
        }

        internal static void OpenMap(TileMapAsset map)
        {
            TilemapEditor window = GetWindow<TilemapEditor>(typeof(SceneView));
            window.titleContent = WorldFlowIcons.Get("wfTileMap", "3D Tilemap", "Tile map editor",
                ContentType.IconAndText);
            window.SetMap(map);
            window.Show();
        }

        private void OnEnable()
        {
            previewPartMeshes = new Dictionary<Tile, List<Mesh>>();
            previewWireMeshes = new Dictionary<Tile, List<Mesh>>();
            previewTiles = new List<PreviewTileDraw>();
            PreviewRenderUtility renderUtility = new PreviewRenderUtility();
            preview = renderUtility;
            previewCameraData = preview.camera.GetComponent<UniversalAdditionalCameraData>();
            if (previewCameraData == null)
                previewCameraData = preview.camera.gameObject.AddComponent<UniversalAdditionalCameraData>();
            preview.camera.allowMSAA = true;
            previewCameraData.requiresDepthTexture = true;
            previewCameraData.requiresColorTexture = true;
            previewCameraData.volumeLayerMask = ~0;
            previewCameraData.volumeTrigger = preview.camera.transform;
            Shader shader = Shader.Find("Universal Render Pipeline/Simple Lit");
            if (shader == null) shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null) shader = Shader.Find("Unlit/Color");
            if (shader == null) shader = Shader.Find("Standard");
            BuildPreviewMaterials(shader);
            Shader wireShader = shader;
            if (wireShader != null)
            {
                wireMaterial = new Material(wireShader) { hideFlags = HideFlags.HideAndDontSave };
                SetPreviewMaterialColor(wireMaterial, new Color(0.06f, 0.06f, 0.06f, 1f));
                wireMaterial.renderQueue = 3000;
            }
            CreatePreviewRenderers();
            if (tileMap == null)
            {
                SetMap(Selection.activeObject as TileMapAsset);
            }
            else
            {
                InitializeAppearanceTheme(tileMap);
                InitializeLegacyDefaultBounds();
                bool removedNullTiles = RemoveNullTileEntries(tileMap);
                bool removedOrphanedTiles = RemoveOrphanedTileSubAssets();
                if (selectedTileIndices.Count == 0 && tileMap.tiles != null && tileMap.tiles.Count > 0)
                {
                    int selectedIndex = tileMap.tiles.IndexOf(selectedTile);
                    if (selectedIndex < 0) selectedIndex = 0;
                    selectedTile = tileMap.tiles[selectedIndex];
                    selectedTileIndices.Add(selectedIndex);
                    selectionAnchorIndex = selectedIndex;
                    if (selectedTile != null) tileAssetPreviewTextures.Remove(selectedTile);
                }
            }
        }

        private void OnDisable()
        {
            if (preview != null)
            {
                preview.Cleanup();
                preview = null;
            }
            if (previewRoot != null)
            {
                DestroyImmediate(previewRoot);
                previewRoot = null;
            }
            previewPrefab = null;
            previewPrefabSource = null;
            ClearPreviewCache();
            ClearSelectedWirePreviewMesh();
            previewPartFilters = null;
            previewPartRenderers = null;
            previewWireFilters = null;
            previewWireRenderers = null;
            previewWireMeshes = null;
            if (previewMaterials != null)
            {
                foreach (Material material in previewMaterials)
                    if (material != null) DestroyImmediate(material);
                previewMaterials = null;
            }
            if (wireMaterial != null)
            {
                DestroyImmediate(wireMaterial);
                wireMaterial = null;
            }
        }

        private void CreatePreviewRenderers()
        {
            previewRoot = new GameObject("TileVox Preview Geometry")
            {
                hideFlags = HideFlags.HideAndDontSave
            };
            previewPartFilters = new MeshFilter[PartNames.Length];
            previewPartRenderers = new MeshRenderer[PartNames.Length];
            for (int i = 0; i < PartNames.Length; i++)
            {
                var partObject = new GameObject(PartNames[i])
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
                partObject.transform.SetParent(previewRoot.transform, false);
                previewPartFilters[i] = partObject.AddComponent<MeshFilter>();
                MeshRenderer renderer = partObject.AddComponent<MeshRenderer>();
                renderer.shadowCastingMode = ShadowCastingMode.On;
                renderer.receiveShadows = true;
                renderer.reflectionProbeUsage = ReflectionProbeUsage.BlendProbesAndSkybox;
                previewPartRenderers[i] = renderer;
            }

            previewWireFilters = new MeshFilter[PartNames.Length];
            previewWireRenderers = new MeshRenderer[PartNames.Length];
            for (int i = 0; i < PartNames.Length; i++)
            {
                var wireObject = new GameObject("Wire " + PartNames[i])
                {
                    hideFlags = HideFlags.HideAndDontSave
                };
                wireObject.transform.SetParent(previewRoot.transform, false);
                previewWireFilters[i] = wireObject.AddComponent<MeshFilter>();
                MeshRenderer renderer = wireObject.AddComponent<MeshRenderer>();
                renderer.shadowCastingMode = ShadowCastingMode.Off;
                renderer.receiveShadows = false;
                renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
                previewWireRenderers[i] = renderer;
            }
            preview.AddSingleGO(previewRoot);
        }

        private static void SetPreviewMaterialColor(Material material, Color color)
        {
            material.color = color;
            if (material.HasProperty("_BaseColor")) material.SetColor("_BaseColor", color);
            if (material.HasProperty("_Color")) material.SetColor("_Color", color);
        }

        private void BuildPreviewMaterials(Shader fallbackShader = null)
        {
            if (previewMaterials != null)
            {
                foreach (Material material in previewMaterials)
                    if (material != null) DestroyImmediate(material);
            }

            TileMapAsset.AppearanceSettings appearance = GetAppearance();
            Material source = appearance != null ? appearance.material : null;
            previewMaterialSource = source;
            if (source == null && fallbackShader == null)
            {
                fallbackShader = Shader.Find("Universal Render Pipeline/Simple Lit");
                if (fallbackShader == null) fallbackShader = Shader.Find("Universal Render Pipeline/Lit");
                if (fallbackShader == null) fallbackShader = Shader.Find("Universal Render Pipeline/Unlit");
                if (fallbackShader == null) fallbackShader = Shader.Find("Unlit/Color");
                if (fallbackShader == null) fallbackShader = Shader.Find("Standard");
            }
            if (source == null && fallbackShader == null)
            {
                previewMaterials = null;
                return;
            }

            previewMaterials = new Material[PartNames.Length];
            previewMaterials[0] = source != null ? new Material(source) : new Material(fallbackShader);
            previewMaterials[0].name = "TileVox Preview Material";
            previewMaterials[0].hideFlags = HideFlags.HideAndDontSave;
            if (source == null) SetPreviewMaterialColor(previewMaterials[0], new Color(0.82f, 0.82f, 0.82f));
            for (int i = 1; i < previewMaterials.Length; i++)
            {
                previewMaterials[i] = new Material(previewMaterials[0])
                {
                    name = "TileVox Preview " + PartNames[i],
                    hideFlags = HideFlags.HideAndDontSave
                };
                SetPreviewMaterialColor(previewMaterials[i], PreviewSideColors[i - 1]);
            }
        }

        private void EnsurePreviewMaterials()
        {
            TileMapAsset.AppearanceSettings appearance = GetAppearance();
            Material source = appearance != null ? appearance.material : null;
            if (source == previewMaterialSource && previewMaterials != null) return;
            BuildPreviewMaterials();
        }

        internal static void RefreshPreviewMaterials(TileMapAsset map)
        {
            if (map == null) return;
            TilemapEditor[] windows = Resources.FindObjectsOfTypeAll<TilemapEditor>();
            foreach (TilemapEditor window in windows)
            {
                if (window == null || window.tileMap != map) continue;
                window.EnsurePreviewMaterials();
                window.Repaint();
            }
        }

        private void OnSelectionChange()
        {
            TileMapAsset selectedMap = Selection.activeObject as TileMapAsset;
            if (selectedMap != null && selectedMap != tileMap) SetMap(selectedMap);
            Repaint();
        }

        private void SetMap(TileMapAsset map)
        {
            ClearPreviewCache();
            tileMap = map;
            InitializeAppearanceTheme(tileMap);
            EnsurePreviewMaterials();
            InitializeLegacyDefaultBounds();
            bool removedNullTiles = RemoveNullTileEntries(tileMap);
            bool removedOrphanedTiles = RemoveOrphanedTileSubAssets();
            selectedTile = tileMap != null && tileMap.tiles != null && tileMap.tiles.Count > 0 ? tileMap.tiles[0] : null;
            selectedTileIndices.Clear();
            selectionAnchorIndex = selectedTile != null ? 0 : -1;
            if (selectedTile != null)
            {
                selectedTileIndices.Add(0);
                tileAssetPreviewTextures.Remove(selectedTile);
            }
            Repaint();
        }

        internal static void InitializeAppearanceTheme(TileMapAsset map)
        {
            if (map == null) return;
            if (map.appearanceSettings == null) map.appearanceSettings = new TileMapAsset.AppearanceSettings();
            TileMapAsset.AppearanceSettings appearance = map.appearanceSettings;
            if (appearance.themeColorsInitialized) return;
            SetThemeColors(appearance);
            appearance.themeColorsInitialized = true;
            EditorUtility.SetDirty(map);
        }

        internal static void SetThemeColors(TileMapAsset.AppearanceSettings appearance)
        {
            bool proSkin = EditorGUIUtility.isProSkin;
            appearance.backgroundColor = proSkin
                ? new Color(0.28f, 0.28f, 0.28f, 1f)
                : new Color(0.82f, 0.82f, 0.82f, 1f);
            appearance.selectionColor = GUI.skin.settings.selectionColor;
            appearance.selectionColor.a = 0.25f;
            appearance.tileDropAreaColor = proSkin
                ? new Color(0.1f, 0.8f, 0.2f, 0.25f)
                : new Color(0.1f, 0.55f, 0.15f, 0.22f);
        }

        private TileMapAsset.AppearanceSettings GetAppearance()
        {
            return tileMap != null ? tileMap.appearanceSettings : null;
        }

        private Color GetAppearanceColor(bool dropArea, bool selected = false)
        {
            TileMapAsset.AppearanceSettings appearance = GetAppearance();
            if (appearance != null)
            {
                if (dropArea) return appearance.tileDropAreaColor;
                return selected
                    ? Color.Lerp(appearance.backgroundColor, appearance.selectionColor,
                        Mathf.Clamp01(appearance.selectionColor.a))
                    : appearance.backgroundColor;
            }
            return dropArea
                ? new Color(0.1f, 0.8f, 0.2f, 0.25f)
                : EditorGUIUtility.isProSkin
                    ? new Color(0.28f, 0.28f, 0.28f, 1f)
                    : new Color(0.82f, 0.82f, 0.82f, 1f);
        }

        private Color GetSelectionOutlineColor()
        {
            TileMapAsset.AppearanceSettings appearance = GetAppearance();
            Color color = appearance != null ? appearance.selectionColor : GUI.skin.settings.selectionColor;
            color.a = 1f;
            return color;
        }

        private Color GetSelectionFillColor()
        {
            TileMapAsset.AppearanceSettings appearance = GetAppearance();
            return appearance != null ? appearance.selectionColor : GUI.skin.settings.selectionColor;
        }

        private void InitializeLegacyDefaultBounds()
        {
            if (tileMap == null || tileMap.bounds.center != Vector3.one * 0.5f || tileMap.bounds.size != Vector3.one) return;
            // The former editor defaulted the source reference to [-0.5, 0.5], then remapped it to [0, 1].
            Undo.RecordObject(tileMap, "Initialize Tile Map Bounds");
            tileMap.bounds = new Bounds(Vector3.zero, Vector3.one);
            RegenerateTileParts();
            EditorUtility.SetDirty(tileMap);
        }

        private bool RemoveOrphanedTileSubAssets()
        {
            if (tileMap == null) return false;
            string mapPath = AssetDatabase.GetAssetPath(tileMap);
            if (string.IsNullOrEmpty(mapPath)) return false;

            var referencedTiles = new HashSet<Tile>();
            if (tileMap.tiles != null)
                foreach (Tile tile in tileMap.tiles)
                    if (tile != null) referencedTiles.Add(tile);

            Object[] assets = AssetDatabase.LoadAllAssetsAtPath(mapPath);
            bool removedAny = false;
            foreach (Object asset in assets)
            {
                if (!(asset is Tile tile) || tile == null || referencedTiles.Contains(tile)) continue;
                ClearPreviewCache(tile);
                DestroyImmediate(tile, true);
                removedAny = true;
            }
            if (removedAny) EditorUtility.SetDirty(tileMap);
            return removedAny;
        }

        internal static bool RemoveNullTileEntries(TileMapAsset map)
        {
            if (map == null || map.tiles == null) return false;
            int removedCount = map.tiles.RemoveAll(tile => tile == null);
            if (removedCount == 0) return false;
            EditorUtility.SetDirty(map);
            return true;
        }

        private void OnGUI()
        {
            EnsurePreviewMaterials();
            HandlePreviewMaterialDrop();
            if (Event.current.type == EventType.DragExited && GetTileReorderPayload() != null)
                DragAndDrop.SetGenericData(TileReorderDragKey, null);

            if (Event.current.type == EventType.KeyDown &&
                (Event.current.keyCode == KeyCode.Delete || Event.current.keyCode == KeyCode.Backspace) &&
                selectedTileIndices.Count > 0 && !EditorGUIUtility.editingTextField &&
                EditorGUIUtility.GetObjectPickerControlID() == 0)
            {
                RemoveSelectedTiles();
                Event.current.Use();
            }
            else if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.A &&
                     (Event.current.control || Event.current.command) && !EditorGUIUtility.editingTextField)
            {
                SelectAllTiles();
                Event.current.Use();
            }

            DrawSplitter();
            Rect left = new Rect(0f, 0f, leftPanelWidth, position.height);
            Rect right = new Rect(leftPanelWidth + 4f, 0f, position.width - leftPanelWidth - 4f, position.height);
            DrawLeftPanel(left);
            DrawGallery(right);
        }

        private void HandlePreviewMaterialDrop()
        {
            Event current = Event.current;
            if (tileMap == null || current.type != EventType.DragUpdated && current.type != EventType.DragPerform) return;
            if (DragAndDrop.objectReferences.Length != 1 ||
                !(DragAndDrop.objectReferences[0] is Material material) || material == null) return;

            DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
            if (current.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                Undo.RecordObject(tileMap, "Set Tile Map Preview Material");
                if (tileMap.appearanceSettings == null)
                    tileMap.appearanceSettings = new TileMapAsset.AppearanceSettings();
                tileMap.appearanceSettings.material = material;
                EditorUtility.SetDirty(tileMap);
                EnsurePreviewMaterials();
                InvalidateGalleryPreviewTextures();
            }
            current.Use();
        }

        private void DrawSplitter()
        {
            Rect splitter = new Rect(leftPanelWidth, 0f, 4f, position.height);
            DrawRectOutline(splitter, new Color(0.25f, 0.25f, 0.25f, 0.55f), 1f);
            EditorGUIUtility.AddCursorRect(splitter, MouseCursor.ResizeHorizontal);
            int controlId = GUIUtility.GetControlID(FocusType.Passive);
            Event current = Event.current;
            if (current.type == EventType.MouseDown && splitter.Contains(current.mousePosition))
            {
                GUIUtility.hotControl = controlId;
                current.Use();
            }
            else if (current.type == EventType.MouseDrag && GUIUtility.hotControl == controlId)
            {
                leftPanelWidth = Mathf.Clamp(leftPanelWidth + current.delta.x, 230f, position.width * 0.65f);
                current.Use();
                Repaint();
            }
            else if (current.type == EventType.MouseUp && GUIUtility.hotControl == controlId)
            {
                GUIUtility.hotControl = 0;
                current.Use();
            }
        }

        private void HandleEditAreaResize(Rect rect)
        {
            Rect resizeRect = new Rect(rect.x, rect.yMax - 2f, rect.width, 4f);
            EditorGUIUtility.AddCursorRect(resizeRect, MouseCursor.ResizeVertical);
            int controlId = GUIUtility.GetControlID(FocusType.Passive);
            Event current = Event.current;
            if (current.type == EventType.MouseDown && resizeRect.Contains(current.mousePosition))
            {
                GUIUtility.hotControl = controlId;
                current.Use();
            }
            else if (current.type == EventType.MouseDrag && GUIUtility.hotControl == controlId)
            {
                float maximumHeight = Mathf.Max(100f, position.height - 220f);
                editAreaHeight = Mathf.Clamp(editAreaHeight + current.delta.y, 100f, maximumHeight);
                current.Use();
                Repaint();
            }
            else if (current.type == EventType.MouseUp && GUIUtility.hotControl == controlId)
            {
                GUIUtility.hotControl = 0;
                current.Use();
            }
            if (current.type == EventType.Repaint)
                EditorGUI.DrawRect(resizeRect, new Color(0.25f, 0.25f, 0.25f, 0.6f));
        }

        private void DrawLeftPanel(Rect area)
        {
            editAreaRect = default;
            GUILayout.BeginArea(area);
            DrawBoundsDropPanel();

            GUILayout.Label("Edit area", EditorStyles.boldLabel);
            editAreaRect = GUILayoutUtility.GetRect(area.width, editAreaHeight,
                GUILayout.ExpandWidth(true));
            HandleEditAreaResize(editAreaRect);
            Rect previewContent = editAreaRect;
            previewContent.yMin += Mathf.Max(1f, previewToolbarHeight);
            HandlePreviewRotation(previewContent);
            DrawEditArea();
            GUILayout.Space(4f);
            DrawHorizontalSeparator();
            DrawTileNameField();
            EditorGUILayout.LabelField("Tile settings", EditorStyles.boldLabel);
            DrawTileModeField();
            DrawTileBooleanField("Enable UV Processing", TileBooleanSetting.EnableUVGeneration);

            GUILayout.Space(2f);
            DrawHorizontalSeparator();
            GUILayout.Space(2f);
            EditorGUILayout.LabelField("Orientation behavior", EditorStyles.boldLabel);
            DrawTileBooleanField("Auto Ground Rotation", TileBooleanSetting.AutoGroundRotation);
            DrawTileBooleanField("Auto Ground Mirroring", TileBooleanSetting.AutoGroundMirroring);
            DrawTileBooleanField("Auto Wall Rotation", TileBooleanSetting.AutoWallRotation);
            DrawTileBooleanField("Auto Vertical Mirroring", TileBooleanSetting.AutoVerticalMirroring);

            GUILayout.Space(2f);
            DrawHorizontalSeparator();
            GUILayout.Space(2f);
            DrawPrefabSettings();

            GUILayout.Space(2f);
            DrawHorizontalSeparator();
            GUILayout.Space(2f);
            EditorGUILayout.LabelField("Edit tiles", EditorStyles.boldLabel);
            DrawTileTransformField();
            GUILayout.EndArea();
        }

        private void DrawBoundsDropPanel()
        {
            Rect panel = GUILayoutUtility.GetRect(32f, EditorGUIUtility.singleLineHeight * 3f + 4f,
                GUILayout.ExpandWidth(true));
            var labelStyle = new GUIStyle(GUI.skin.label)
            {
                alignment = TextAnchor.UpperCenter,
                richText = true
            };
            labelStyle.normal.textColor = new Color(0f, 0f, 0f, 0.6f);
            GUI.Label(panel, "<b>Bounds</b> (Drop mesh to set)", labelStyle);
            Rect fieldRect = new Rect(panel.x, panel.y + EditorGUIUtility.singleLineHeight + 2f,
                panel.width, EditorGUIUtility.singleLineHeight * 2f);
            if (tileMap != null)
            {
                EditorGUI.BeginChangeCheck();
                Bounds bounds = EditorGUI.BoundsField(fieldRect, tileMap.bounds);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(tileMap, "Edit Tile Map Bounds");
                    tileMap.bounds = bounds;
                    EditorUtility.SetDirty(tileMap);
                }
            }
            else
            {
                GUI.Label(fieldRect, "No Tile Map selected", labelStyle);
            }

            Event current = Event.current;
            bool pointerOverPanel = panel.Contains(current.mousePosition);
            if (current.type == EventType.Repaint && pointerOverPanel && DragAndDrop.objectReferences.Length > 0)
            {
                bool canDrop = DragAndDrop.visualMode != DragAndDropVisualMode.Rejected;
                EditorGUI.DrawRect(panel, canDrop
                    ? GetAppearanceColor(true)
                    : new Color(1f, 0f, 0f, 0.25f));
            }
            if (!pointerOverPanel || tileMap == null ||
                current.type != EventType.DragUpdated && current.type != EventType.DragPerform) return;

            bool valid = DragAndDrop.objectReferences.Length == 1 && CanResolveDroppedBounds(DragAndDrop.objectReferences[0]);
            DragAndDrop.visualMode = valid ? DragAndDropVisualMode.Copy : DragAndDropVisualMode.Rejected;
            if (current.type == EventType.DragPerform && valid)
            {
                if (GetDroppedBounds(DragAndDrop.objectReferences[0], out Bounds droppedBounds))
                {
                    DragAndDrop.AcceptDrag();
                    Undo.RecordObject(tileMap, "Set Tile Map Bounds");
                    tileMap.bounds = droppedBounds;
                    EditorUtility.SetDirty(tileMap);
                }
            }
            current.Use();
        }

        private static bool CanResolveDroppedBounds(Object item)
        {
            if (item is Mesh mesh && mesh != null) return true;
            if (item is TileMapAsset sourceMap && sourceMap != null) return true;
            if (item is GameObject gameObject && gameObject != null) return true;
            return item is Transform transform && transform != null;
        }

        private static bool GetDroppedBounds(Object item, out Bounds bounds)
        {
            if (item is Mesh mesh && mesh != null)
            {
                bounds = mesh.bounds;
                return true;
            }

            if (item is TileMapAsset sourceMap && sourceMap != null)
            {
                bounds = sourceMap.bounds;
                return true;
            }

            GameObject gameObject = null;
            if (item is GameObject droppedObject) gameObject = droppedObject;
            else if (item is Transform droppedTransform && droppedTransform != null) gameObject = droppedTransform.gameObject;
            if (gameObject != null)
            {
                Transform marker = FindBoundsMarker(gameObject);
                if (marker != null && TryGetLocalMeshBounds(marker.gameObject, out bounds)) return true;
                if (string.Equals(gameObject.name, "Bounds", StringComparison.OrdinalIgnoreCase) &&
                    TryGetLocalMeshBounds(gameObject, out bounds)) return true;
                return GetLegacyGameObjectBounds(gameObject, out bounds);
            }

            bounds = default;
            return false;
        }

        private static Transform FindBoundsMarker(GameObject gameObject)
        {
            if (gameObject == null) return null;
            return FindBoundsMarker(gameObject.transform);
        }

        private static Transform FindBoundsMarker(Transform parent)
        {
            foreach (Transform child in parent)
            {
                if (string.Equals(child.name, "Bounds", StringComparison.OrdinalIgnoreCase)) return child;
                Transform nested = FindBoundsMarker(child);
                if (nested != null) return nested;
            }
            return null;
        }

        private static bool GetLegacyGameObjectBounds(GameObject gameObject, out Bounds bounds)
        {
            Renderer[] renderers = gameObject.GetComponentsInChildren<Renderer>();
            if (renderers.Length == 0)
            {
                bounds = default;
                return false;
            }

            bounds = renderers[0].bounds;
            for (int i = 1; i < renderers.Length; i++)
                bounds.Encapsulate(renderers[i].bounds);
            bounds.center -= gameObject.transform.position;
            return true;
        }

        private static bool TryGetLocalMeshBounds(GameObject gameObject, out Bounds bounds)
        {
            MeshFilter filter = gameObject.GetComponent<MeshFilter>();
            if (filter != null && filter.sharedMesh != null)
            {
                bounds = filter.sharedMesh.bounds;
                return true;
            }
            bounds = default;
            return false;
        }

        private void DrawGallery(Rect area)
        {
            if (tileMap != null && tileMap.tiles == null) tileMap.tiles = new List<Tile>();
            float viewportWidth = Mathf.Max(1f, area.width - 16f);
            float viewportHeight = Mathf.Max(1f, area.height - 16f);
            Rect viewportRect = new Rect(0f, 0f, viewportWidth, viewportHeight);
            GUILayout.BeginArea(new Rect(area.x + 8f, area.y + 8f, viewportWidth, viewportHeight));
            if (tileMap == null)
            {
                GUI.Label(viewportRect, "Nothing selected", EditorStyles.centeredGreyMiniLabel);
                GUILayout.EndArea();
                DrawRectOutline(area, new Color(0.25f, 0.25f, 0.25f, 0.55f), 1f);
                return;
            }
            if (previewTiles == null) previewTiles = new List<PreviewTileDraw>();
            previewTiles.Clear();
            if (GetTileReorderPayload() == null)
            {
                reorderMarkerRect = default;
            }
            galleryScroll = EditorGUILayout.BeginScrollView(galleryScroll, false, false,
                GUIStyle.none, GUIStyle.none, GUIStyle.none);
            Rect contentViewport = new Rect(galleryScroll.x, galleryScroll.y, viewportWidth, viewportHeight);
            float width = Mathf.Max(PreviewTileSize, viewportWidth - 16f);
            int columns = Mathf.Max(1, Mathf.FloorToInt((width + PreviewTileSpacing) /
                                                        (PreviewTileSize + PreviewTileSpacing)));
            int rows = Mathf.CeilToInt(tileMap.tiles.Count / (float)columns);
            int index = 0;
            for (int row = 0; row < rows; row++)
            {
                if (row > 0) GUILayout.Space(PreviewTileSpacing);
                EditorGUILayout.BeginHorizontal();
                for (int column = 0; column < columns; column++)
                {
                    if (index >= tileMap.tiles.Count) break;
                    if (column > 0) GUILayout.Space(PreviewTileSpacing);
                    Tile tile = tileMap.tiles[index++];
                    DrawGalleryTile(tile, index - 1, contentViewport);
                }
                GUILayout.FlexibleSpace();
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.EndScrollView();
            GUI.BeginGroup(viewportRect);
            foreach (PreviewTileDraw item in previewTiles)
            {
                Rect cardRect = item.contentRect;
                cardRect.position -= item.scroll;
                if (Event.current.type == EventType.Repaint)
                {
                    Texture tilePreview = null;
                    if (tileAssetPreviewTextures.TryGetValue(item.tile, out Texture2D cachedPreview) &&
                        cachedPreview != null)
                        tilePreview = cachedPreview;
                    else
                        tilePreview = RenderTilePreview(item.tile, cardRect.size,
                            item.isSelected ? GetAppearanceColor(false, true) : GetAppearanceColor(false),
                            saveAsAssetPreview: true);
                    if (tilePreview != null)
                    {
                        GUI.DrawTexture(cardRect, tilePreview, ScaleMode.StretchToFill, true);
                    }
                }
                DrawRectOutline(cardRect,
                    selectedTileIndices.Contains(item.index)
                        ? GetSelectionOutlineColor()
                        : new Color(0.18f, 0.18f, 0.18f, 0.2f),
                    selectedTileIndices.Contains(item.index) ? 2f : 1f);
                if (Event.current.type == EventType.Repaint && cardRect.Contains(Event.current.mousePosition) &&
                    CanReplaceTile(DragAndDrop.objectReferences))
                {
                    EditorGUI.DrawRect(cardRect, new Color(0.1f, 0.8f, 0.2f, 0.25f));
                    DrawDropShadowLabel(cardRect, "Replace tile?");
                    DrawRectOutline(cardRect, new Color(0.1f, 0.8f, 0.2f, 0.95f), 2f);
                }
                TileReorderPayload reorderPayload = GetTileReorderPayload();
                if (Event.current.type == EventType.Repaint && reorderPayload != null &&
                    cardRect.Contains(Event.current.mousePosition) &&
                    Mathf.Abs(Event.current.mousePosition.x - cardRect.center.x) <= cardRect.width * 0.2f)
                {
                    EditorGUI.DrawRect(cardRect, new Color(0.1f, 0.8f, 0.2f, 0.25f));
                    DrawDropShadowLabel(cardRect, "Replace Mesh / Collider");
                    DrawRectOutline(cardRect, new Color(0.1f, 0.8f, 0.2f, 0.95f), 2f);
                }
            }
            if (Event.current.type == EventType.Repaint && reorderMarkerRect.width > 0f)
                EditorGUI.DrawRect(reorderMarkerRect, GetSelectionOutlineColor());
            GUI.EndGroup();
            GUILayout.EndArea();
            DrawRectOutline(area, new Color(0.25f, 0.25f, 0.25f, 0.55f), 1f);
            HandleGalleryDrop(area);
        }

        private void DrawGalleryTile(Tile tile, int tileIndex, Rect contentViewport)
        {
            if (tile == null)
            {
                GUILayout.Space(PreviewTileSize);
                return;
            }

            Rect previewRect = GUILayoutUtility.GetRect(PreviewTileSize, PreviewTileSize,
                GUILayout.Width(PreviewTileSize), GUILayout.Height(PreviewTileSize));
            Rect clipRect = IntersectRects(previewRect, contentViewport);
            if (clipRect.width > 0f && clipRect.height > 0f)
                previewTiles.Add(new PreviewTileDraw
                {
                    tile = tile,
                    index = tileIndex,
                    contentRect = previewRect,
                    clipRect = clipRect,
                    scroll = galleryScroll,
                    isSelected = selectedTileIndices.Contains(tileIndex)
                });
            HandleGalleryTileInput(tile, tileIndex, previewRect);
            HandleTileReorderDrop(tileIndex, previewRect);
            HandleTileDrop(tile, previewRect);
        }

        private static Rect IntersectRects(Rect first, Rect second)
        {
            float xMin = Mathf.Max(first.xMin, second.xMin);
            float yMin = Mathf.Max(first.yMin, second.yMin);
            float xMax = Mathf.Min(first.xMax, second.xMax);
            float yMax = Mathf.Min(first.yMax, second.yMax);
            return xMax <= xMin || yMax <= yMin ? new Rect() : Rect.MinMaxRect(xMin, yMin, xMax, yMax);
        }

        private static void DrawRectOutline(Rect rect, Color color, float thickness)
        {
            if (Event.current.type != EventType.Repaint) return;
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, rect.width, thickness), color);
            EditorGUI.DrawRect(new Rect(rect.x, rect.yMax - thickness, rect.width, thickness), color);
            EditorGUI.DrawRect(new Rect(rect.x, rect.y, thickness, rect.height), color);
            EditorGUI.DrawRect(new Rect(rect.xMax - thickness, rect.y, thickness, rect.height), color);
        }

        private static void DrawDropShadowLabel(Rect rect, string text)
        {
            if (dropShadowLabelStyle == null)
            {
                dropShadowLabelStyle = new GUIStyle(EditorStyles.boldLabel)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontSize = 16,
                    wordWrap = true
                };
                dropShadowLabelStyle.normal.textColor = Color.white;
                dropShadowLabelStyle.hover.textColor = Color.white;
                dropShadowLabelStyle.active.textColor = Color.white;
                dropShadowLabelStyle.focused.textColor = Color.white;
            }
            EditorGUI.DropShadowLabel(rect, text, dropShadowLabelStyle);
        }

        private void HandleGalleryTileInput(Tile tile, int tileIndex, Rect rect)
        {
            Event current = Event.current;
            int controlId = GUIUtility.GetControlID(tileIndex + 1, FocusType.Passive);
            if (current.type == EventType.MouseDown && current.button == 0 && rect.Contains(current.mousePosition))
            {
                if (current.clickCount > 1)
                {
                    TileEditor.Open(tile);
                    if (projectSelectionBeforeGalleryClick != null)
                        Selection.objects = projectSelectionBeforeGalleryClick;
                    GUIUtility.hotControl = 0;
                    reorderPressIndex = -1;
                    current.Use();
                    return;
                }
                projectSelectionBeforeGalleryClick = Selection.objects;
                bool hasModifiers = current.shift || current.control || current.command;
                pendingReplacementDrag = !hasModifiers && selectedTileIndices.Count > 0 &&
                                         !selectedTileIndices.Contains(tileIndex);
                pendingReplacementTargetIndices = pendingReplacementDrag
                    ? selectedTileIndices.ToArray() : null;
                if (!pendingReplacementDrag)
                    SelectTile(tile, tileIndex, current.shift, current.control || current.command);
                reorderPressIndex = tileIndex;
                reorderMouseDownPosition = current.mousePosition;
                GUIUtility.hotControl = controlId;
                current.Use();
            }
            else if (current.type == EventType.MouseDrag && GUIUtility.hotControl == controlId &&
                     reorderPressIndex == tileIndex &&
                     (current.mousePosition - reorderMouseDownPosition).sqrMagnitude >= 25f)
            {
                BeginTileReorderDrag(tileIndex);
                GUIUtility.hotControl = 0;
                reorderPressIndex = -1;
                current.Use();
            }
            else if (current.type == EventType.MouseUp && GUIUtility.hotControl == controlId)
            {
                GUIUtility.hotControl = 0;
                if (pendingReplacementDrag)
                {
                    SelectTile(tile, tileIndex, false, false);
                    pendingReplacementDrag = false;
                    pendingReplacementTargetIndices = null;
                }
                reorderPressIndex = -1;
                current.Use();
            }
        }

        private void BeginTileReorderDrag(int draggedIndex)
        {
            if (selectedTileIndices.Count == 0) return;
            bool replacingSelection = pendingReplacementDrag;
            if (!replacingSelection) selectedTileIndices.Sort();
            DragAndDrop.PrepareStartDrag();
            var payload = new TileReorderPayload
            {
                sourceMap = tileMap,
                sourceIndices = replacingSelection ? new[] { draggedIndex } : selectedTileIndices.ToArray(),
                replacementTargetIndices = replacingSelection ? pendingReplacementTargetIndices : null
            };
            pendingReplacementDrag = false;
            pendingReplacementTargetIndices = null;
            DragAndDrop.SetGenericData(TileReorderDragKey, payload);
            var draggedTiles = new Object[payload.sourceIndices.Length];
            for (int i = 0; i < payload.sourceIndices.Length; i++)
                draggedTiles[i] = tileMap.tiles[payload.sourceIndices[i]];
            DragAndDrop.objectReferences = draggedTiles;
            DragAndDrop.StartDrag("Move Tiles");
        }

        private TileReorderPayload GetTileReorderPayload()
        {
            TileReorderPayload payload = DragAndDrop.GetGenericData(TileReorderDragKey) as TileReorderPayload;
            return payload != null && payload.sourceMap == tileMap ? payload : null;
        }

        private void HandleTileReorderDrop(int targetIndex, Rect rect)
        {
            Event current = Event.current;
            TileReorderPayload payload = GetTileReorderPayload();
            if (payload == null || !rect.Contains(current.mousePosition)) return;
            bool replaceDrop = payload.sourceIndices.Length == 1 &&
                               Mathf.Abs(current.mousePosition.x - rect.center.x) <= rect.width * 0.2f;
            if (current.type == EventType.DragUpdated)
            {
                DragAndDrop.visualMode = replaceDrop ? DragAndDropVisualMode.Copy : DragAndDropVisualMode.Move;
                if (replaceDrop)
                {
                    reorderMarkerRect = default;
                }
                else
                {
                    bool insertAfter = current.mousePosition.x >= rect.center.x;
                    float markerX = insertAfter ? rect.xMax : rect.xMin;
                    reorderMarkerRect = new Rect(markerX - galleryScroll.x - 1.5f,
                        rect.yMin - galleryScroll.y, 3f, rect.height);
                }
                current.Use();
                Repaint();
            }
            else if (current.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                if (replaceDrop && payload.sourceIndices.Length == 1)
                {
                    int sourceIndex = payload.sourceIndices[0];
                    if (sourceIndex >= 0 && sourceIndex < tileMap.tiles.Count)
                    {
                        Tile source = tileMap.tiles[sourceIndex];
                        List<Tile> targets = GetReplacementTargets(payload, targetIndex);
                        ShowTileDataReplaceMenu(source, targets);
                    }
                }
                else
                {
                    bool insertAfter = current.mousePosition.x >= rect.center.x;
                    ReorderTiles(payload.sourceIndices, targetIndex + (insertAfter ? 1 : 0));
                }
                DragAndDrop.SetGenericData(TileReorderDragKey, null);
                reorderMarkerRect = default;
                current.Use();
            }
        }

        private List<Tile> GetReplacementTargets(TileReorderPayload payload, int targetIndex)
        {
            var targets = new List<Tile>();
            if (payload.replacementTargetIndices == null)
            {
                if (targetIndex >= 0 && targetIndex < tileMap.tiles.Count &&
                    tileMap.tiles[targetIndex] != null)
                    targets.Add(tileMap.tiles[targetIndex]);
                return targets;
            }

            foreach (int index in payload.replacementTargetIndices)
            {
                if (index < 0 || index >= tileMap.tiles.Count) continue;
                Tile target = tileMap.tiles[index];
                if (target != null && !targets.Contains(target)) targets.Add(target);
            }
            return targets;
        }

        private void ShowTileDataReplaceMenu(Tile source, List<Tile> targets)
        {
            if (source == null || targets == null || targets.Count == 0) return;
            targets.RemoveAll(target => target == null || target == source);
            if (targets.Count == 0) return;
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("Mesh"), false, () => CopyTileMeshData(source, targets));
            menu.AddItem(new GUIContent("Collider"), false, () => CopyTileColliderData(source, targets));
            menu.ShowAsContext();
        }

        private void CopyTileMeshData(Tile source, List<Tile> targets)
        {
            if (source == null || targets == null || targets.Count == 0) return;
            Undo.RecordObjects(targets.ToArray(), "Copy Tile Mesh");
            foreach (Tile target in targets)
            {
                target.mainMesh = CloneMainMesh(source.mainMesh);
                EditorUtility.SetDirty(target);
                ClearPreviewCache(target);
            }
            Repaint();
        }

        private void CopyTileColliderData(Tile source, List<Tile> targets)
        {
            if (source == null || targets == null || targets.Count == 0) return;
            Tile.ColliderMeshComponents colliderMesh = source.hasCustomCollider
                ? CloneColliderMesh(source.collisionMesh)
                : ConvertMainMeshToCollider(source);
            Undo.RecordObjects(targets.ToArray(), "Copy Tile Collider");
            foreach (Tile target in targets)
            {
                target.collisionMesh = CloneColliderMesh(colliderMesh);
                target.hasCustomCollider = true;
                EditorUtility.SetDirty(target);
                ClearPreviewCache(target);
            }
            Repaint();
        }

        private static Tile.ColliderMeshComponents ConvertMainMeshToCollider(Tile source)
        {
            return new Tile.ColliderMeshComponents
            {
                center = ConvertMainPartToCollider(source, 0),
                positiveX = ConvertMainPartToCollider(source, 1),
                negativeX = ConvertMainPartToCollider(source, 2),
                positiveY = ConvertMainPartToCollider(source, 3),
                negativeY = ConvertMainPartToCollider(source, 4),
                positiveZ = ConvertMainPartToCollider(source, 5),
                negativeZ = ConvertMainPartToCollider(source, 6)
            };
        }

        private static TriangleMeshV<Vector3> ConvertMainPartToCollider(Tile source, int part)
        {
            var collider = new TriangleMeshV<Vector3>();
            if (source.mainMesh == null) return collider;
            TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge> mesh = GetTilePart(source, part);
            if (mesh == null || mesh.triangles == null) return collider;
            foreach (TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle triangle in mesh.triangles)
            {
                collider.triangles.Add(new TriangleMeshV<Vector3>.Triangle
                {
                    a = triangle.a.position,
                    b = triangle.b.position,
                    c = triangle.c.position
                });
            }
            return collider;
        }

        private static Tile.MainMeshComponents CloneMainMesh(Tile.MainMeshComponents source)
        {
            if (source == null) return new Tile.MainMeshComponents();
            return new Tile.MainMeshComponents
            {
                center = CloneTriangleMesh(source.center),
                positiveX = CloneTriangleMesh(source.positiveX),
                negativeX = CloneTriangleMesh(source.negativeX),
                positiveY = CloneTriangleMesh(source.positiveY),
                negativeY = CloneTriangleMesh(source.negativeY),
                positiveZ = CloneTriangleMesh(source.positiveZ),
                negativeZ = CloneTriangleMesh(source.negativeZ)
            };
        }

        private static TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge> CloneTriangleMesh(
            TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge> source)
        {
            var copy = new TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>();
            if (source == null || source.triangles == null) return copy;
            foreach (TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle sourceTriangle in source.triangles)
            {
                var triangle = sourceTriangle;
                triangle.face.tags = CloneTags(triangle.face.tags);
                Tile.Edge edge = triangle.edgeAB;
                edge.tags = CloneTags(edge.tags);
                triangle.edgeAB = edge;
                edge = triangle.edgeBC;
                edge.tags = CloneTags(edge.tags);
                triangle.edgeBC = edge;
                edge = triangle.edgeCA;
                edge.tags = CloneTags(edge.tags);
                triangle.edgeCA = edge;
                copy.triangles.Add(triangle);
            }
            return copy;
        }

        private static Tile.ColliderMeshComponents CloneColliderMesh(Tile.ColliderMeshComponents source)
        {
            if (source == null) return new Tile.ColliderMeshComponents();
            return new Tile.ColliderMeshComponents
            {
                center = CloneColliderTriangleMesh(source.center),
                positiveX = CloneColliderTriangleMesh(source.positiveX),
                negativeX = CloneColliderTriangleMesh(source.negativeX),
                positiveY = CloneColliderTriangleMesh(source.positiveY),
                negativeY = CloneColliderTriangleMesh(source.negativeY),
                positiveZ = CloneColliderTriangleMesh(source.positiveZ),
                negativeZ = CloneColliderTriangleMesh(source.negativeZ)
            };
        }

        private static TriangleMeshV<Vector3> CloneColliderTriangleMesh(TriangleMeshV<Vector3> source)
        {
            var copy = new TriangleMeshV<Vector3>();
            if (source != null && source.triangles != null)
                copy.triangles.AddRange(source.triangles);
            return copy;
        }

        private static string[] CloneTags(string[] tags) => tags == null ? null : (string[])tags.Clone();

        private void ReorderTiles(int[] sourceIndices, int targetIndex)
        {
            if (sourceIndices == null || sourceIndices.Length == 0 || tileMap.tiles == null) return;
            HashSet<Tile> previousSelection = CaptureSelectedTiles();
            var indices = new List<int>(sourceIndices);
            indices.Sort();
            var movedTiles = new List<Tile>(indices.Count);
            int insertIndex = targetIndex;
            for (int i = 0; i < indices.Count; i++)
            {
                int index = indices[i];
                if (index < 0 || index >= tileMap.tiles.Count) continue;
                if (index < targetIndex) insertIndex--;
                movedTiles.Add(tileMap.tiles[index]);
            }
            if (movedTiles.Count == 0) return;

            Undo.RecordObject(tileMap, "Reorder Tiles");
            for (int i = indices.Count - 1; i >= 0; i--)
            {
                int index = indices[i];
                if (index >= 0 && index < tileMap.tiles.Count) tileMap.tiles.RemoveAt(index);
            }
            insertIndex = Mathf.Clamp(insertIndex, 0, tileMap.tiles.Count);
            for (int i = 0; i < movedTiles.Count; i++)
                tileMap.tiles.Insert(insertIndex + i, movedTiles[i]);

            selectedTileIndices.Clear();
            for (int i = 0; i < movedTiles.Count; i++) selectedTileIndices.Add(insertIndex + i);
            selectionAnchorIndex = insertIndex;
            selectedTile = tileMap.tiles[insertIndex];
            InvalidateSelectionPreviewChanges(previousSelection);
            SyncUnityTileSelection();
            EditorUtility.SetDirty(tileMap);
            Repaint();
        }

        private void HandleTileDrop(Tile tile, Rect rect)
        {
            Event current = Event.current;
            if (!rect.Contains(current.mousePosition) || !CanReplaceTile(DragAndDrop.objectReferences)) return;
            if (current.type == EventType.DragUpdated)
            {
                DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
                current.Use();
            }
            else if (current.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                Object dropped = DragAndDrop.objectReferences[0];
                Mesh mesh = GetSingleTileMesh(dropped);
                if (mesh != null)
                {
                    Quaternion rotation = GetSingleTileRotation(dropped);
                    var menu = new GenericMenu();
                    menu.AddItem(new GUIContent("Mesh"), false,
                        () => ReplaceTileMesh(tile, mesh, rotation));
                    menu.AddItem(new GUIContent("Collider"), false,
                        () => ReplaceTileColliderMesh(tile, mesh, rotation));
                    menu.ShowAsContext();
                }
                Repaint();
                current.Use();
            }
        }

        private void HandleGalleryDrop(Rect area)
        {
            Event current = Event.current;
            if (!area.Contains(current.mousePosition)) return;
            TileReorderPayload reorderPayload = GetTileReorderPayload();
            if (reorderPayload != null)
            {
                if (current.type == EventType.DragUpdated)
                {
                    DragAndDrop.visualMode = DragAndDropVisualMode.Move;
                    current.Use();
                }
                else if (current.type == EventType.DragPerform)
                {
                    DragAndDrop.AcceptDrag();
                    ReorderTiles(reorderPayload.sourceIndices, tileMap.tiles.Count);
                    DragAndDrop.SetGenericData(TileReorderDragKey, null);
                    current.Use();
                }
                return;
            }
            if (IsDraggingTilesFromCurrentMap())
            {
                if (current.type == EventType.DragUpdated)
                {
                    DragAndDrop.visualMode = DragAndDropVisualMode.Move;
                    current.Use();
                }
                return;
            }
            bool valid = CanImport(DragAndDrop.objectReferences);
            if (current.type == EventType.DragUpdated)
            {
                DragAndDrop.visualMode = valid ? DragAndDropVisualMode.Copy : DragAndDropVisualMode.Rejected;
                current.Use();
            }
            else if (current.type == EventType.DragPerform && valid)
            {
                DragAndDrop.AcceptDrag();
                ImportDroppedObjects(DragAndDrop.objectReferences);
                Repaint();
                current.Use();
            }
            else if (current.type == EventType.Repaint && DragAndDrop.objectReferences.Length > 0)
            {
                EditorGUI.DrawRect(area, valid ? GetAppearanceColor(true) : new Color(0.9f, 0.1f, 0.1f, 0.2f));
                DrawDropShadowLabel(area, valid ? "Drop to add tile" : "Cannot drop this");
                DrawRectOutline(area, valid ? new Color(0.1f, 0.8f, 0.2f, 0.95f) : new Color(0.9f, 0.1f, 0.1f, 0.95f), 2f);
            }
        }

        private static bool CanImport(Object[] objects)
        {
            if (objects == null || objects.Length == 0) return false;
            foreach (Object item in objects)
            {
                if (item is Mesh mesh && mesh != null) continue;
                if (item is Tile tile && tile != null) continue;
                GameObject gameObject = GetGameObject(item);
                if (gameObject != null && CanImportGameObject(gameObject)) continue;
                return false;
            }
            return true;
        }

        private bool IsDraggingTilesFromCurrentMap()
        {
            if (tileMap == null || tileMap.tiles == null || DragAndDrop.objectReferences.Length == 0) return false;
            foreach (Object item in DragAndDrop.objectReferences)
                if (!(item is Tile tile) || tile == null || !tileMap.tiles.Contains(tile)) return false;
            return true;
        }

        private static bool CanReplaceTile(Object[] objects) =>
            objects != null && objects.Length == 1 && GetSingleTileMesh(objects[0]) != null;

        private static bool CanImportGameObject(GameObject gameObject)
        {
            if (IsTileset(gameObject))
            {
                return HasTileMesh(gameObject.transform, FindBoundsMarker(gameObject));
            }
            return IsSingleTile(gameObject) && gameObject.GetComponent<MeshFilter>() != null;
        }

        private static bool HasTileMesh(Transform parent, Transform boundsMarker)
        {
            if (boundsMarker != null)
            {
                MeshFilter boundsFilter = boundsMarker.GetComponent<MeshFilter>();
                if (boundsFilter != null && boundsFilter.sharedMesh != null) return true;
            }
            foreach (Transform child in parent)
            {
                if (child == boundsMarker) continue;
                MeshFilter filter = child.GetComponent<MeshFilter>();
                if (filter != null && filter.sharedMesh != null) return true;
                if (HasTileMesh(child, boundsMarker)) return true;
            }
            return false;
        }

        private static bool IsTileset(GameObject gameObject)
        {
            if (FindBoundsMarker(gameObject) != null) return true;
            bool hasTileChild = false;
            foreach (Transform child in gameObject.transform)
            {
                if (child.GetComponent<MeshFilter>() != null && child.name != "E" && child.name != "W" &&
                    child.name != "S" && child.name != "N" && child.name != "I") hasTileChild = true;
            }
            return hasTileChild;
        }

        private static bool IsSingleTile(GameObject gameObject)
        {
            if (gameObject.transform.childCount == 0) return true;
            foreach (Transform child in gameObject.transform)
                if (child.name != "E" && child.name != "W" && child.name != "S" &&
                    child.name != "N" && child.name != "I") return false;
            return true;
        }

        private static GameObject GetGameObject(Object item)
        {
            if (item is GameObject gameObject) return gameObject;
            if (item is Transform transform && transform != null) return transform.gameObject;
            return null;
        }

        private static Mesh GetSingleTileMesh(Object item)
        {
            if (item is Mesh mesh && mesh != null) return mesh;
            GameObject gameObject = GetGameObject(item);
            if (gameObject == null || !IsSingleTile(gameObject)) return null;
            MeshFilter filter = gameObject.GetComponent<MeshFilter>();
            return filter != null ? filter.sharedMesh : null;
        }

        private static Quaternion GetSingleTileRotation(Object item)
        {
            GameObject gameObject = GetGameObject(item);
            return gameObject != null ? gameObject.transform.rotation : Quaternion.identity;
        }

        private void ImportDroppedObjects(Object[] objects)
        {
            string mapPath = AssetDatabase.GetAssetPath(tileMap);
            if (string.IsNullOrEmpty(mapPath)) return;
            bool hasResolvedBounds = TryResolveDroppedBounds(objects, out Bounds resolvedBounds);
            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Import Tiles");
            Undo.RegisterCompleteObjectUndo(tileMap, "Import Tiles");
            if (hasResolvedBounds)
            {
                tileMap.bounds = resolvedBounds;
                EditorUtility.SetDirty(tileMap);
            }
            foreach (Object item in objects)
            {
                if (item is Tile tile)
                {
                    if (!tileMap.tiles.Contains(tile)) tileMap.tiles.Add(tile);
                    continue;
                }
                if (item is Mesh mesh)
                {
                    AddTile(mesh, item.name, mapPath, Quaternion.identity);
                    continue;
                }

                GameObject gameObject = GetGameObject(item);
                if (gameObject == null) continue;
                if (string.Equals(gameObject.name, "Bounds", StringComparison.OrdinalIgnoreCase))
                {
                    MeshFilter boundsFilter = gameObject.GetComponent<MeshFilter>();
                    if (boundsFilter != null && boundsFilter.sharedMesh != null)
                        AddTile(boundsFilter.sharedMesh, gameObject.name, mapPath, gameObject.transform.rotation);
                    continue;
                }
                if (IsTileset(gameObject))
                {
                    ImportTilesetMeshes(gameObject.transform, FindBoundsMarker(gameObject), mapPath);
                }
                else
                {
                    MeshFilter filter = gameObject.GetComponent<MeshFilter>();
                    if (filter != null && filter.sharedMesh != null)
                        AddTile(filter.sharedMesh, gameObject.name, mapPath, gameObject.transform.rotation);
                }
            }
            EditorUtility.SetDirty(tileMap);
            Undo.CollapseUndoOperations(undoGroup);
        }

        private void ImportTilesetMeshes(Transform parent, Transform boundsMarker, string mapPath)
        {
            if (boundsMarker != null)
            {
                MeshFilter boundsFilter = boundsMarker.GetComponent<MeshFilter>();
                if (boundsFilter != null && boundsFilter.sharedMesh != null)
                    AddTile(boundsFilter.sharedMesh, boundsMarker.name, mapPath, boundsMarker.rotation);
            }
            ImportTilesetChildren(parent, boundsMarker, mapPath);
        }

        private void ImportTilesetChildren(Transform parent, Transform boundsMarker, string mapPath)
        {
            foreach (Transform child in parent)
            {
                if (child == boundsMarker) continue;
                MeshFilter filter = child.GetComponent<MeshFilter>();
                if (filter != null && filter.sharedMesh != null)
                    AddTile(filter.sharedMesh, child.name, mapPath, child.rotation);
                ImportTilesetChildren(child, boundsMarker, mapPath);
            }
        }

        private static bool TryResolveDroppedBounds(Object[] objects, out Bounds bounds)
        {
            if (objects != null)
            {
                foreach (Object item in objects)
                {
                    if (item is Mesh mesh && mesh != null &&
                        string.Equals(item.name, "Bounds", StringComparison.OrdinalIgnoreCase))
                    {
                        bounds = mesh.bounds;
                        return true;
                    }

                    GameObject gameObject = GetGameObject(item);
                    if (gameObject == null) continue;
                    Transform marker = FindBoundsMarker(gameObject);
                    if (marker != null && TryGetLocalMeshBounds(marker.gameObject, out bounds)) return true;
                    if (string.Equals(gameObject.name, "Bounds", StringComparison.OrdinalIgnoreCase) &&
                        TryGetLocalMeshBounds(gameObject, out bounds)) return true;
                }
            }
            bounds = default;
            return false;
        }

        private void AddTile(Mesh mesh, string tileName, string mapPath, Quaternion rotation)
        {
            HashSet<Tile> previousSelection = CaptureSelectedTiles();
            Tile tile = CreateInstance<Tile>();
            tile.name = tileName;
            AssignTileParts(tile, tileMap.bounds, ConvertMeshToTriangles(mesh, rotation));
            AssetDatabase.AddObjectToAsset(tile, mapPath);
            Undo.RegisterCreatedObjectUndo(tile, "Import Tile");
            tileMap.tiles.Add(tile);
            selectedTileIndices.Clear();
            selectedTileIndices.Add(tileMap.tiles.Count - 1);
            selectionAnchorIndex = tileMap.tiles.Count - 1;
            selectedTile = tile;
            InvalidateSelectionPreviewChanges(previousSelection);
            SyncUnityTileSelection();
        }

        private void ReplaceTileMesh(Tile tile, Mesh mesh, Quaternion rotation)
        {
            if (tile == null) return;
            Undo.RecordObject(tile, "Replace Tile Mesh");
            AssignTileParts(tile, tileMap.bounds, ConvertMeshToTriangles(mesh, rotation));
            EditorUtility.SetDirty(tile);
            ClearPreviewCache(tile);
        }

        private void ReplaceTileColliderMesh(Tile tile, Mesh mesh, Quaternion rotation)
        {
            if (tile == null) return;
            Undo.RecordObject(tile, "Replace Tile Collider Mesh");
            AssignTileColliderParts(tile, tileMap.bounds, ConvertMeshToTriangles(mesh, rotation));
            EditorUtility.SetDirty(tile);
            ClearPreviewCache(tile);
        }

        private void HandlePreviewRotation(Rect rect)
        {
            int controlId = GUIUtility.GetControlID(FocusType.Keyboard);
            Event current = Event.current;
            if (current.type == EventType.MouseDown && rect.Contains(current.mousePosition))
            {
                GUI.FocusControl(null);
                GUIUtility.keyboardControl = controlId;
                previewMouseDownPosition = current.mousePosition;
                previewPointerDragged = false;
                GUIUtility.hotControl = controlId;
                current.Use();
            }
            else if (current.type == EventType.MouseDrag && GUIUtility.hotControl == controlId)
            {
                if ((current.mousePosition - previewMouseDownPosition).sqrMagnitude >= 9f)
                    previewPointerDragged = true;
                previewRotation.x += current.delta.x;
                previewRotation.y = Mathf.Clamp(previewRotation.y + current.delta.y,
                    -PreviewPitchLimit, PreviewPitchLimit);
                current.Use();
                Repaint();
            }
            else if (current.type == EventType.MouseUp && GUIUtility.hotControl == controlId)
            {
                GUIUtility.hotControl = 0;
                if (previewPointerDragged)
                    InvalidateGalleryPreviewTextures();
                Repaint();
                current.Use();
            }
        }

        private void DrawEditArea()
        {
            if (editAreaRect.width <= 0f || editAreaRect.height <= 0f) return;
            EditorGUI.DrawRect(editAreaRect, GetAppearanceColor(false));
            float toolbarHeight = Mathf.Max(1f, previewToolbarHeight);
            if (previewToolbarStyle == null)
                previewToolbarStyle = new GUIStyle(EditorStyles.toolbar);
            if (previewToolbarButtonStyle == null)
                previewToolbarButtonStyle = new GUIStyle(EditorStyles.toolbarButton);
            previewToolbarStyle.fixedHeight = toolbarHeight;
            previewToolbarButtonStyle.fixedHeight = toolbarHeight - 2f;

            Rect toolbar = new Rect(editAreaRect.x, editAreaRect.y, editAreaRect.width, toolbarHeight);
            GUI.Box(toolbar, GUIContent.none, previewToolbarStyle);
            bool nextDrawWireframe = GUI.Toggle(
                new Rect(toolbar.x, toolbar.y, PreviewModeButtonWidth, toolbarHeight), drawWireframe,
                WorldFlowIcons.Get("wfWirePreview", "Wire", "Wireframe", ContentType.Icon),
                previewToolbarButtonStyle);
            if (nextDrawWireframe != drawWireframe)
            {
                drawWireframe = nextDrawWireframe;
                InvalidateGalleryPreviewTextures();
            }

            bool nextDrawCollider = GUI.Toggle(
                new Rect(toolbar.x + PreviewModeButtonWidth, toolbar.y,
                    PreviewModeButtonWidth, toolbarHeight), drawCollider,
                WorldFlowIcons.Get("wfHull", "Collider", "Collider", ContentType.Icon),
                previewToolbarButtonStyle);
            if (nextDrawCollider != drawCollider)
            {
                drawCollider = nextDrawCollider;
                InvalidateGalleryPreviewTextures();
            }

            bool nextShowClassification = GUI.Toggle(
                new Rect(toolbar.x + PreviewModeButtonWidth * 2f, toolbar.y,
                    PreviewModeButtonWidth, toolbarHeight), showClassification,
                WorldFlowIcons.Get("Face", "Face", "Show tile side classification colors", ContentType.Icon),
                previewToolbarButtonStyle);
            if (nextShowClassification != showClassification)
            {
                showClassification = nextShowClassification;
                InvalidateGalleryPreviewTextures();
            }

            Rect content = editAreaRect;
            content.yMin += toolbarHeight;
            Color backgroundColor = GetAppearanceColor(false);
            EditorGUI.DrawRect(content, backgroundColor);
            if (Event.current.type != EventType.Repaint) return;
            if (selectedTileIndices.Count > 1)
            {
                Texture rendered = RenderTilePreview(null, content.size, backgroundColor, wireOnly: true,
                    editArea: true);
                if (rendered != null) GUI.DrawTexture(content, rendered, ScaleMode.ScaleToFit, true);
                if (preview != null) preview.camera.aspect = content.width / content.height;
                if (drawCollider)
                    foreach (int index in selectedTileIndices)
                        if (index >= 0 && index < tileMap.tiles.Count)
                            DrawColliderPreviewOverlay(content, tileMap.tiles[index]);
            }
            else if (selectedTile == null)
                DrawDropShadowLabel(content, "Nothing selected");
            else
            {
                Texture rendered = RenderTilePreview(selectedTile, content.size, backgroundColor, editArea: true);
                if (rendered != null) GUI.DrawTexture(content, rendered, ScaleMode.ScaleToFit, true);
                if (preview != null) preview.camera.aspect = content.width / content.height;
                if (drawCollider) DrawColliderPreviewOverlay(content, selectedTile);
            }
        }
        internal static bool TryGetPreviewRotation(Tile tile, out Vector2 rotation)
        {
            rotation = default;
            TilemapEditor fallback = null;
            foreach (TilemapEditor editor in Resources.FindObjectsOfTypeAll<TilemapEditor>())
            {
                if (editor == null || editor.tileMap == null || editor.tileMap.tiles == null ||
                    !editor.tileMap.tiles.Contains(tile)) continue;
                if (editor.selectedTile == tile)
                {
                    rotation = editor.previewRotation;
                    return true;
                }
                if (fallback == null) fallback = editor;
            }
            if (fallback == null) return false;
            rotation = fallback.previewRotation;
            return true;
        }

        private bool IsPreviewPartVisible(int part)
        {
            return true;
        }

        private void DrawHorizontalSeparator()
        {
            Rect separator = GUILayoutUtility.GetRect(0f, 1f, GUILayout.ExpandWidth(true));
            EditorGUI.DrawRect(separator, new Color(0.25f, 0.25f, 0.25f, 0.7f));
        }

        private void DrawTileNameField()
        {
            bool canEdit = selectedTile != null && selectedTileIndices.Count == 1;
            Rect row = GUILayoutUtility.GetRect(0f, EditorGUIUtility.singleLineHeight,
                GUILayout.ExpandWidth(true));
            float inset = Mathf.Max(0f, tileInspectorInset);
            Rect label = new Rect(row.x + inset, row.y, TileInspectorLabelWidth, row.height);
            Rect field = new Rect(label.xMax, row.y, Mathf.Max(0f, row.xMax - label.xMax), row.height);
            EditorGUI.BeginDisabledGroup(!canEdit);
            EditorGUI.BeginChangeCheck();
            EditorGUI.LabelField(label, "Name");
            string nextName = EditorGUI.TextField(field, canEdit ? selectedTile.name : string.Empty);
            if (EditorGUI.EndChangeCheck() && canEdit)
            {
                Undo.RecordObject(selectedTile, "Rename Tile");
                selectedTile.name = nextName;
                EditorUtility.SetDirty(selectedTile);
                EditorApplication.RepaintProjectWindow();
            }
            EditorGUI.EndDisabledGroup();
        }

        private void DrawTileModeField()
        {
            bool canEdit = tileMap != null && tileMap.tiles != null && selectedTileIndices.Count > 0;
            bool allVolume = canEdit;
            bool allCap = canEdit;
            if (canEdit)
            {
                foreach (int index in selectedTileIndices)
                {
                    if (index < 0 || index >= tileMap.tiles.Count || tileMap.tiles[index] == null) continue;
                    allVolume &= tileMap.tiles[index].tileMode == TileMode.Volume;
                    allCap &= tileMap.tiles[index].tileMode == TileMode.Cap;
                }
            }

            Rect row = GUILayoutUtility.GetRect(0f, EditorGUIUtility.singleLineHeight,
                GUILayout.ExpandWidth(true));
            Rect label = new Rect(row.x, row.y, TileInspectorLabelWidth, row.height);
            float buttonStart = label.xMax;
            float volumeWidth = EditorStyles.miniButtonLeft.CalcSize(new GUIContent("Volume")).x;
            float capWidth = EditorStyles.miniButtonRight.CalcSize(new GUIContent("Cap")).x;
            Rect volumeRect = new Rect(buttonStart, row.y, volumeWidth, row.height);
            Rect capRect = new Rect(volumeRect.xMax, row.y, capWidth, row.height);

            EditorGUI.BeginDisabledGroup(!canEdit);
            EditorGUI.LabelField(label, "Tile mode: ");
            bool previousMixedValue = EditorGUI.showMixedValue;
            EditorGUI.showMixedValue = !allVolume && !allCap;
            bool nextVolume = GUI.Toggle(volumeRect, allVolume, "Volume", EditorStyles.miniButtonLeft);
            bool nextCap = GUI.Toggle(capRect, allCap, "Cap", EditorStyles.miniButtonRight);
            EditorGUI.showMixedValue = previousMixedValue;
            EditorGUI.EndDisabledGroup();
            if (!canEdit) return;
            if (nextVolume && !allVolume)
                TileEditor.SetTileMode(GetSelectedTileAssets(), TileMode.Volume);
            else if (nextCap && !allCap)
                TileEditor.SetTileMode(GetSelectedTileAssets(), TileMode.Cap);
        }

        private void DrawTileTransformField()
        {
            bool canEdit = tileMap != null && tileMap.tiles != null && selectedTileIndices.Count > 0;
            if (tileTransformToolbar == null)
            {
                tileTransformToolbar = new WfToolbar(TileTransformToolbarHeight)
                {
                    HorizontalPadding = Mathf.Max(0f, tileInspectorInset)
                };
                tileTransformButtonStyle = tileTransformToolbar.CreateButtonStyle(GUI.skin.button);
                tileTransformLabelStyle = new GUIStyle(EditorStyles.miniLabel)
                {
                    margin = new RectOffset(0, 0, 0, 0)
                };
            }

            tileTransformToolbar.HorizontalPadding = Mathf.Max(0f, tileInspectorInset);
            EditorGUI.BeginDisabledGroup(!canEdit);
            GUILayout.BeginHorizontal(tileTransformToolbar.BackgroundStyle,
                GUILayout.ExpandWidth(true), GUILayout.Height(TileTransformToolbarHeight));
            tileTransformToolbar.Label("Mirror", tileTransformLabelStyle);
            if (tileTransformToolbar.Button(new GUIContent("H", "Mirror horizontally"),
                    tileTransformButtonStyle))
                TileEditor.MirrorHorizontal(GetSelectedTileAssets());
            if (tileTransformToolbar.Button(new GUIContent("V", "Mirror vertically"),
                    tileTransformButtonStyle))
                TileEditor.MirrorVertical(GetSelectedTileAssets());
            tileTransformToolbar.Space();
            tileTransformToolbar.Label("Rot", tileTransformLabelStyle);
            if (tileTransformToolbar.Button(new GUIContent("X", "Rotate 90 degrees around X"),
                    tileTransformButtonStyle))
                TileEditor.RotateX(GetSelectedTileAssets());
            if (tileTransformToolbar.Button(new GUIContent("Y", "Rotate 90 degrees around Y"),
                    tileTransformButtonStyle))
                TileEditor.RotateY(GetSelectedTileAssets());
            if (tileTransformToolbar.Button(new GUIContent("Z", "Rotate 90 degrees around Z"),
                    tileTransformButtonStyle))
                TileEditor.RotateZ(GetSelectedTileAssets());
            GUILayout.EndHorizontal();
            EditorGUI.EndDisabledGroup();
        }

        private void DrawPrefabSettings()
        {
            EditorGUILayout.LabelField("Prefab spawning", EditorStyles.boldLabel);
            Tile tile = selectedTile;
            Tile.TilePrefabSettings settings = tile != null ? tile.prefabSettings : null;
            GetPrefabSettingsRow("Prefab", out Rect prefabField);
            EditorGUI.BeginDisabledGroup(tile == null);
            EditorGUI.BeginChangeCheck();
            GameObject nextPrefab = (GameObject)EditorGUI.ObjectField(prefabField,
                settings != null ? settings.prefab : null, typeof(GameObject), false);
            bool prefabChanged = EditorGUI.EndChangeCheck();
            if (prefabChanged)
            {
                Undo.RecordObject(tile, "Set Tile Prefab");
                if (settings == null)
                    tile.prefabSettings = settings = new Tile.TilePrefabSettings();
                settings.prefab = nextPrefab;
                EditorUtility.SetDirty(tile);
                Repaint();
            }
            EditorGUI.EndDisabledGroup();
            if (prefabChanged || tile == null || settings == null || settings.prefab == null) return;

            Vector3 nextOffset = settings.offset;
            Vector3 nextScale = settings.scale;
            bool nextAutoRotate = settings.autoRotate;
            EditorGUI.BeginChangeCheck();
            nextOffset = DrawPrefabVectorField("Offset", nextOffset);
            nextScale = DrawPrefabVectorField("Scale", nextScale);
            GetPrefabSettingsRow("Auto Rotate", out Rect rotateField);
            nextAutoRotate = EditorGUI.Toggle(rotateField, nextAutoRotate);
            if (!EditorGUI.EndChangeCheck()) return;

            Undo.RecordObject(tile, "Edit Tile Prefab Settings");
            settings.offset = nextOffset;
            settings.scale = nextScale;
            settings.autoRotate = nextAutoRotate;
            EditorUtility.SetDirty(tile);
            Repaint();
        }

        private void GetPrefabSettingsRow(string label, out Rect fieldRect)
        {
            Rect row = GUILayoutUtility.GetRect(0f, EditorGUIUtility.singleLineHeight,
                GUILayout.ExpandWidth(true));
            Rect labelRect = new Rect(row.x + tileInspectorInset, row.y,
                TileInspectorLabelWidth, row.height);
            fieldRect = new Rect(labelRect.xMax, row.y,
                Mathf.Max(0f, row.xMax - labelRect.xMax), row.height);
            EditorGUI.LabelField(labelRect, label);
        }

        private Vector3 DrawPrefabVectorField(string label, Vector3 value)
        {
            GetPrefabSettingsRow(label, out Rect fieldRect);
            return EditorGUI.Vector3Field(fieldRect, GUIContent.none, value);
        }

        private enum TileBooleanSetting
        {
            EnableUVGeneration,
            AutoGroundRotation,
            AutoGroundMirroring,
            AutoWallRotation,
            AutoVerticalMirroring
        }

        private void DrawTileBooleanField(string label, TileBooleanSetting setting)
        {
            bool canEdit = tileMap != null && tileMap.tiles != null && selectedTileIndices.Count > 0;
            bool value = false;
            bool mixed = false;
            bool hasValue = false;
            if (canEdit)
            {
                foreach (int index in selectedTileIndices)
                {
                    if (index < 0 || index >= tileMap.tiles.Count || tileMap.tiles[index] == null) continue;
                    bool tileValue = GetTileBooleanValue(tileMap.tiles[index], setting);
                    if (!hasValue)
                    {
                        value = tileValue;
                        hasValue = true;
                    }
                    else if (value != tileValue)
                    {
                        mixed = true;
                    }
                }
            }

            Rect row = GUILayoutUtility.GetRect(0f, EditorGUIUtility.singleLineHeight,
                GUILayout.ExpandWidth(true));
            float inset = Mathf.Max(0f, tileInspectorInset);
            Rect labelRect = new Rect(row.x + inset, row.y,
                TileSettingsLabelWidth, row.height);
            Rect toggleRect = new Rect(labelRect.xMax, row.y,
                Mathf.Max(0f, row.xMax - labelRect.xMax), row.height);
            EditorGUI.LabelField(labelRect, label);
            EditorGUI.BeginDisabledGroup(!canEdit);
            bool previousMixedValue = EditorGUI.showMixedValue;
            EditorGUI.showMixedValue = mixed;
            EditorGUI.BeginChangeCheck();
            bool nextValue = EditorGUI.Toggle(toggleRect, value);
            bool changed = EditorGUI.EndChangeCheck();
            EditorGUI.showMixedValue = previousMixedValue;
            EditorGUI.EndDisabledGroup();
            if (!changed || !canEdit) return;

            List<Tile> tiles = GetSelectedTileAssets();
            Undo.RecordObjects(tiles.ToArray(), "Set Tile " + label);
            foreach (Tile tile in tiles)
            {
                SetTileBooleanValue(tile, setting, nextValue);
                EditorUtility.SetDirty(tile);
            }
        }

        private static bool GetTileBooleanValue(Tile tile, TileBooleanSetting setting)
        {
            switch (setting)
            {
                case TileBooleanSetting.EnableUVGeneration: return tile.enableUVGeneration;
                case TileBooleanSetting.AutoGroundRotation: return tile.autoGroundRotation;
                case TileBooleanSetting.AutoGroundMirroring: return tile.autoGroundMirroring;
                case TileBooleanSetting.AutoWallRotation: return tile.autoWallRotation;
                case TileBooleanSetting.AutoVerticalMirroring: return tile.autoVerticalMirroring;
                default: return false;
            }
        }

        private static void SetTileBooleanValue(Tile tile, TileBooleanSetting setting, bool value)
        {
            switch (setting)
            {
                case TileBooleanSetting.EnableUVGeneration: tile.enableUVGeneration = value; break;
                case TileBooleanSetting.AutoGroundRotation: tile.autoGroundRotation = value; break;
                case TileBooleanSetting.AutoGroundMirroring: tile.autoGroundMirroring = value; break;
                case TileBooleanSetting.AutoWallRotation: tile.autoWallRotation = value; break;
                case TileBooleanSetting.AutoVerticalMirroring: tile.autoVerticalMirroring = value; break;
            }
        }

        private List<Tile> GetSelectedTileAssets()
        {
            var selectedTiles = new List<Tile>(selectedTileIndices.Count);
            foreach (int index in selectedTileIndices)
            {
                if (index < 0 || index >= tileMap.tiles.Count) continue;
                Tile tile = tileMap.tiles[index];
                if (tile != null) selectedTiles.Add(tile);
            }
            return selectedTiles;
        }

        private void DrawColliderPreviewOverlay(Rect rect, Tile tile)
        {
            if (tile == null || tile.collisionMesh == null || preview == null || previewRoot == null) return;
            GUI.BeginGroup(rect);
            Handles.BeginGUI();
            Color previousColor = Handles.color;
            for (int part = 0; part < PartNames.Length; part++)
            {
                if (!IsPreviewPartVisible(part)) continue;
                TriangleMeshV<Vector3> mesh = GetTileColliderPart(tile, part);
                if (mesh == null || mesh.triangles == null) continue;
                foreach (TriangleMeshV<Vector3>.Triangle triangle in mesh.triangles)
                {
                    Vector2 a = ProjectPreviewPoint(triangle.a, rect, out _) - rect.position;
                    Vector2 b = ProjectPreviewPoint(triangle.b, rect, out _) - rect.position;
                    Vector2 c = ProjectPreviewPoint(triangle.c, rect, out _) - rect.position;
                    Handles.color = new Color(0.1f, 1f, 0.1f, 0.9f);
                    Handles.DrawAAPolyLine(1.5f, a, b, c, a);
                }
            }
            Handles.color = previousColor;
            Handles.EndGUI();
            GUI.EndGroup();
        }

        private Vector2 ProjectPreviewPoint(Vector3 point, Rect rect, out float depth)
        {
            Vector3 viewport = preview.camera.WorldToViewportPoint(previewRoot.transform.TransformPoint(point));
            depth = viewport.z;
            return new Vector2(rect.x + viewport.x * rect.width,
                rect.y + (1f - viewport.y) * rect.height);
        }

        private Texture RenderTilePreview(Tile tile, Vector2 size, Color backgroundColor, bool wireOnly = false,
            bool saveAsAssetPreview = false, bool editArea = false)
        {
            if (preview == null || previewMaterials == null || (!wireOnly && tile == null) ||
                size.x <= 0f || size.y <= 0f)
                return null;
            Mesh selectedWireMesh = wireOnly ? GetSelectedTilesWirePreviewMesh() : null;
            if (wireOnly && selectedWireMesh == null) return null;
            Texture rendered = null;
            bool previewStarted = false;
            bool createAssetPreview = saveAsAssetPreview && tile != null &&
                                     (!tileAssetPreviewTextures.TryGetValue(tile, out Texture2D cachedPreview) ||
                                      cachedPreview == null);
            try
            {
                TileMapAsset.AppearanceSettings appearance = GetAppearance();
                float renderScale = appearance != null ? Mathf.Max(0.1f, appearance.renderScale) : 2f;
                float cameraDistance = appearance != null ? Mathf.Max(0.1f, appearance.cameraDistance) : 14f;
                Vector2 renderSize = size * renderScale;
                Rect renderRect = new Rect(0f, 0f, renderSize.x, renderSize.y);
                if (createAssetPreview) preview.BeginStaticPreview(renderRect);
                else preview.BeginPreview(renderRect, GUIStyle.none);
                previewStarted = true;
                preview.camera.cameraType = CameraType.Game;
                preview.camera.clearFlags = CameraClearFlags.SolidColor;
                preview.camera.backgroundColor = backgroundColor;
                preview.camera.orthographic = false;
                preview.camera.allowMSAA = true;
                ConfigurePreviewRenderer();
                preview.camera.fieldOfView = PreviewFieldOfView;
                preview.camera.aspect = renderSize.x / renderSize.y;
                preview.camera.transform.position = new Vector3(0f, 0f, -cameraDistance);
                preview.camera.transform.rotation = Quaternion.identity;
                preview.camera.nearClipPlane = 0.01f;
                preview.camera.farClipPlane = cameraDistance * 4f;
                TileMapAsset.Lighting lighting = appearance != null ? appearance.lighting : default;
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

                Quaternion rotation = Quaternion.Euler(-previewRotation.y, 0f, 0f) *
                                      Quaternion.Euler(0f, -previewRotation.x, 0f);
                previewRoot.transform.SetPositionAndRotation(
                    rotation * new Vector3(-0.5f, -0.5f, -0.5f), rotation);
                previewRoot.transform.localScale = Vector3.one;
                ConfigurePrefabPreview(tile, editArea);
                bool capMode = tile != null && tile.tileMode == TileMode.Cap;
                List<Mesh> meshes = wireOnly ? null : GetPreviewPartMeshes(tile);
                for (int i = 0; i < previewPartRenderers.Length; i++)
                {
                    bool visible = capMode || IsPreviewPartVisible(i);
                    if (!wireOnly) previewPartFilters[i].sharedMesh = meshes[i];
                    previewPartRenderers[i].sharedMaterial = showClassification
                        ? previewMaterials[i] : previewMaterials[0];
                    previewPartRenderers[i].enabled = !wireOnly && visible && meshes[i] != null;
                }
                List<Mesh> wires = wireOnly ? null : GetPreviewWireMeshes(tile);
                for (int i = 0; i < previewWireRenderers.Length; i++)
                {
                    Mesh wireMesh = wireOnly
                        ? (i == 0 ? selectedWireMesh : null)
                        : wires[i];
                    previewWireFilters[i].sharedMesh = wireMesh;
                    previewWireRenderers[i].sharedMaterial = wireMaterial;
                    previewWireRenderers[i].enabled =
                        (wireOnly || drawWireframe) &&
                        (capMode || IsPreviewPartVisible(i)) &&
                        wireMesh != null && wireMaterial != null;
                }
                preview.Render(
                    allowScriptableRenderPipeline: true,
                    updatefov: false);
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
            }
            finally
            {
                if (previewStarted)
                {
                    try
                    {
                        rendered = createAssetPreview ? preview.EndStaticPreview() : preview.EndPreview();
                    }
                    catch (Exception exception)
                    {
                        Debug.LogException(exception);
                    }
                }
            }
            if (createAssetPreview && rendered is Texture2D assetPreview)
            {
                tileAssetPreviewTextures[tile] = assetPreview;
                EditorApplication.RepaintProjectWindow();
            }
            return rendered;
        }

        private void ConfigurePrefabPreview(Tile tile, bool editArea)
        {
            bool showPrefab = editArea && tile != null && tile == selectedTile &&
                              selectedTileIndices.Count == 1;
            Tile.TilePrefabSettings settings = tile != null ? tile.prefabSettings : null;
            GameObject source = settings != null ? settings.prefab : null;
            if (previewPrefabSource != source)
            {
                if (previewPrefab != null) DestroyImmediate(previewPrefab);
                previewPrefab = null;
                previewPrefabSource = source;
                if (source != null)
                {
                    previewPrefab = Object.Instantiate(source, previewRoot.transform, false);
                    previewPrefab.name = source.name + " (TileVox Preview)";
                    previewPrefab.hideFlags = HideFlags.HideAndDontSave;
                }
            }

            if (!showPrefab || previewPrefab == null)
            {
                if (previewPrefab != null) previewPrefab.SetActive(false);
                return;
            }
            previewPrefab.transform.localPosition = TileGroundCenter + settings.offset;
            previewPrefab.transform.localScale = settings.scale;
            previewPrefab.SetActive(true);
        }

        internal static Texture2D GetTileAssetPreview(Tile tile, int width, int height)
        {
            if (tile == null) return null;
            if (tileAssetPreviewTextures.TryGetValue(tile, out Texture2D cachedPreview) && cachedPreview != null)
                return cachedPreview;

            TilemapEditor[] windows = Resources.FindObjectsOfTypeAll<TilemapEditor>();
            foreach (TilemapEditor window in windows)
            {
                if (window.tileMap == null || window.tileMap.tiles == null || !window.tileMap.tiles.Contains(tile))
                    continue;
                Texture rendered = window.RenderTilePreview(tile, new Vector2(width, height),
                    window.GetAppearanceColor(false), saveAsAssetPreview: true);
                return rendered as Texture2D;
            }
            return null;
        }

        internal static void InvalidateTilePreview(Tile tile)
        {
            if (tile == null) return;
            tileAssetPreviewTextures.Remove(tile);
            TilemapEditor[] windows = Resources.FindObjectsOfTypeAll<TilemapEditor>();
            foreach (TilemapEditor window in windows)
            {
                if (window == null || window.tileMap == null || window.tileMap.tiles == null ||
                    !window.tileMap.tiles.Contains(tile)) continue;
                window.ClearPreviewCache(tile);
                window.Repaint();
            }
            EditorApplication.RepaintProjectWindow();
        }

        private void ConfigurePreviewRenderer()
        {
            if (previewCameraData == null)
                previewCameraData = preview.camera.GetComponent<UniversalAdditionalCameraData>();
            if (previewCameraData == null) return;

            TileMapAsset.AppearanceSettings appearance = GetAppearance();
            previewCameraData.renderPostProcessing = appearance == null || appearance.postProcessingEnabled;
            previewCameraData.renderShadows = appearance == null || appearance.dropShadows;
            previewCameraData.requiresDepthTexture = true;
            previewCameraData.requiresColorTexture = true;
            previewCameraData.volumeLayerMask = ~0;
            previewCameraData.volumeTrigger = preview.camera.transform;

            RenderPipelineAsset activePipeline = GraphicsSettings.currentRenderPipeline;
            ScriptableRendererData requestedRenderer = tileMap != null ? tileMap.previewRendererData : null;
            if (configuredRendererData == requestedRenderer && configuredRenderPipeline == activePipeline) return;

            int rendererIndex = -1;
            UniversalRenderPipelineAsset urpAsset = activePipeline as UniversalRenderPipelineAsset;
            if (requestedRenderer != null && urpAsset != null)
            {
                var serializedPipeline = new SerializedObject(urpAsset);
                SerializedProperty rendererList = serializedPipeline.FindProperty("m_RendererDataList");
                if (rendererList != null && rendererList.isArray)
                {
                    for (int i = 0; i < rendererList.arraySize; i++)
                    {
                        if (rendererList.GetArrayElementAtIndex(i).objectReferenceValue != requestedRenderer) continue;
                        rendererIndex = i;
                        break;
                    }
                }
                if (rendererIndex < 0)
                    Debug.LogWarning("Tile Map preview renderer data must be in the active Universal RP asset's Renderer List.", tileMap);
            }

            previewCameraData.SetRenderer(rendererIndex);
            configuredRendererData = requestedRenderer;
            configuredRenderPipeline = activePipeline;
        }

        private List<Mesh> GetPreviewPartMeshes(Tile tile)
        {
            if (previewPartMeshes == null) previewPartMeshes = new Dictionary<Tile, List<Mesh>>();
            if (previewPartMeshes.TryGetValue(tile, out List<Mesh> cached)) return cached;

            var meshes = new List<Mesh>(PartNames.Length);
            bool capMode = tile.tileMode == TileMode.Cap;
            bool? deleteMarked = capMode ? false : (bool?)null;
            for (int i = 0; i < PartNames.Length; i++)
                meshes.Add(CreatePreviewPartMesh(tile, i, deleteMarked));
            previewPartMeshes[tile] = meshes;
            return meshes;
        }

        private List<Mesh> GetPreviewWireMeshes(Tile tile)
        {
            if (previewWireMeshes == null) previewWireMeshes = new Dictionary<Tile, List<Mesh>>();
            if (previewWireMeshes.TryGetValue(tile, out List<Mesh> cached)) return cached;
            var meshes = new List<Mesh>(PartNames.Length);
            bool capMode = tile.tileMode == TileMode.Cap;
            bool? deleteMarked = capMode ? false : (bool?)null;
            for (int i = 0; i < PartNames.Length; i++)
                meshes.Add(CreatePreviewWireMesh(tile, i, deleteMarked));
            previewWireMeshes[tile] = meshes;
            return meshes;
        }

        private Mesh GetSelectedTilesWirePreviewMesh()
        {
            if (selectedWireTileSnapshot == null) selectedWireTileSnapshot = new List<Tile>();
            int validSelectionCount = 0;
            for (int i = 0; i < selectedTileIndices.Count; i++)
            {
                int index = selectedTileIndices[i];
                if (tileMap != null && tileMap.tiles != null && index >= 0 && index < tileMap.tiles.Count &&
                    tileMap.tiles[index] != null) validSelectionCount++;
            }

            bool matches = selectedWireTileSnapshot.Count == validSelectionCount;
            int selectedPosition = 0;
            if (matches)
            {
                for (int i = 0; i < selectedTileIndices.Count; i++)
                {
                    int index = selectedTileIndices[i];
                    if (tileMap == null || tileMap.tiles == null || index < 0 || index >= tileMap.tiles.Count) continue;
                    Tile tile = tileMap.tiles[index];
                    if (tile == null) continue;
                    if (selectedWireTileSnapshot[selectedPosition++] == tile) continue;
                    matches = false;
                    break;
                }
            }
            if (matches) return selectedWirePreviewMesh;

            ClearSelectedWirePreviewMesh();
            var vertices = new List<Vector3>();
            var combinedIndices = new List<int>();
            for (int i = 0; i < selectedTileIndices.Count; i++)
            {
                int index = selectedTileIndices[i];
                if (tileMap == null || tileMap.tiles == null || index < 0 || index >= tileMap.tiles.Count) continue;
                Tile selected = tileMap.tiles[index];
                if (selected == null) continue;
                selectedWireTileSnapshot.Add(selected);
                List<Mesh> tileWires = GetPreviewWireMeshes(selected);
                for (int part = 0; part < tileWires.Count; part++)
                {
                    if (selected.tileMode != TileMode.Cap && !IsPreviewPartVisible(part)) continue;
                    Mesh tileWire = tileWires[part];
                    if (tileWire == null) continue;
                    int vertexOffset = vertices.Count;
                    vertices.AddRange(tileWire.vertices);
                    int[] wireIndices = tileWire.GetIndices(0);
                    for (int j = 0; j < wireIndices.Length; j++)
                        combinedIndices.Add(vertexOffset + wireIndices[j]);
                }
            }
            if (vertices.Count == 0) return null;

            selectedWirePreviewMesh = new Mesh
            {
                name = "TileVox Selected Wire Preview",
                hideFlags = HideFlags.HideAndDontSave
            };
            if (vertices.Count > 65535) selectedWirePreviewMesh.indexFormat = IndexFormat.UInt32;
            selectedWirePreviewMesh.SetVertices(vertices);
            selectedWirePreviewMesh.SetIndices(combinedIndices, MeshTopology.Lines, 0);
            selectedWirePreviewMesh.RecalculateBounds();
            return selectedWirePreviewMesh;
        }

        private void ClearSelectedWirePreviewMesh()
        {
            if (selectedWirePreviewMesh != null) DestroyImmediate(selectedWirePreviewMesh);
            selectedWirePreviewMesh = null;
            if (selectedWireTileSnapshot != null) selectedWireTileSnapshot.Clear();
        }

        internal static Mesh CreatePreviewPartMesh(Tile tile, int part)
        {
            return CreatePreviewPartMesh(tile, part, null);
        }

        internal static Mesh CreatePreviewPartMesh(Tile tile, int part, bool deleteMarked)
        {
            return CreatePreviewPartMesh(tile, part, (bool?)deleteMarked);
        }

        private static Mesh CreatePreviewPartMesh(Tile tile, int part, bool? deleteMarked)
        {
            TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge> partMesh = GetTilePart(tile, part);
            if (partMesh == null || partMesh.triangles == null || partMesh.triangles.Count == 0) return null;
            int triangleCount = 0;
            foreach (TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle triangle in partMesh.triangles)
                if (IncludePreviewTriangle(triangle, deleteMarked)) triangleCount++;
            if (triangleCount == 0) return null;
            int vertexCount = triangleCount * 3;
            var vertices = new Vector3[vertexCount];
            var normals = new Vector3[vertexCount];
            var tangents = new Vector4[vertexCount];
            var uv1 = new List<Vector4>(vertexCount);
            var indices = new int[vertexCount];
            int outputTriangle = 0;
            for (int i = 0; i < partMesh.triangles.Count; i++)
            {
                TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle triangle = partMesh.triangles[i];
                if (!IncludePreviewTriangle(triangle, deleteMarked)) continue;
                int vertex = outputTriangle++ * 3;
                vertices[vertex] = triangle.a.position;
                vertices[vertex + 1] = triangle.b.position;
                vertices[vertex + 2] = triangle.c.position;
                Vector3 faceNormal = Vector3.Cross(triangle.b.position - triangle.a.position,
                    triangle.c.position - triangle.a.position).normalized;
                Vector3 absoluteNormal = new Vector3(Mathf.Abs(faceNormal.x), Mathf.Abs(faceNormal.y),
                    Mathf.Abs(faceNormal.z));
                AddLegacyUv(uv1, triangle.a.position, absoluteNormal);
                AddLegacyUv(uv1, triangle.b.position, absoluteNormal);
                AddLegacyUv(uv1, triangle.c.position, absoluteNormal);
                normals[vertex] = triangle.a.normal;
                normals[vertex + 1] = triangle.b.normal;
                normals[vertex + 2] = triangle.c.normal;
                tangents[vertex] = triangle.a.tangent;
                tangents[vertex + 1] = triangle.b.tangent;
                tangents[vertex + 2] = triangle.c.tangent;
                indices[vertex] = vertex;
                indices[vertex + 1] = vertex + 1;
                indices[vertex + 2] = vertex + 2;
            }
            var mesh = new Mesh { name = "TileVox Preview Part", hideFlags = HideFlags.HideAndDontSave };
            if (vertexCount > 65535) mesh.indexFormat = IndexFormat.UInt32;
            mesh.vertices = vertices;
            mesh.triangles = indices;
            mesh.normals = normals;
            mesh.tangents = tangents;
            mesh.SetUVs(0, uv1);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static bool IncludePreviewTriangle(
            TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle triangle, bool? deleteMarked)
        {
            if (deleteMarked.HasValue && triangle.face.isMarkedForDeletion != deleteMarked.Value) return false;
            return true;
        }

        private static void AddLegacyUv(List<Vector4> uv1, Vector3 position, Vector3 absoluteNormal)
        {
            Vector2 uv;
            if (absoluteNormal.x >= absoluteNormal.y && absoluteNormal.x >= absoluteNormal.z)
                uv = new Vector2(position.z, position.y);
            else if (absoluteNormal.y >= absoluteNormal.x && absoluteNormal.y >= absoluteNormal.z)
                uv = new Vector2(position.x, position.z);
            else
                uv = new Vector2(position.x, position.y);
            uv1.Add(new Vector4(uv.x, uv.y, 0f, 0f));
        }

        internal static Mesh CreatePreviewWireMesh(Tile tile, int part)
        {
            return CreatePreviewWireMesh(tile, part, null);
        }

        internal static Mesh CreatePreviewWireMesh(Tile tile, int part, bool deleteMarked)
        {
            return CreatePreviewWireMesh(tile, part, (bool?)deleteMarked);
        }

        private static Mesh CreatePreviewWireMesh(Tile tile, int part, bool? deleteMarked)
        {
            TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge> partMesh = GetTilePart(tile, part);
            if (partMesh == null || partMesh.triangles == null || partMesh.triangles.Count == 0) return null;
            int triangleCount = 0;
            foreach (TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle triangle in partMesh.triangles)
                if (IncludePreviewTriangle(triangle, deleteMarked)) triangleCount++;
            if (triangleCount == 0) return null;
            int vertexCount = triangleCount * 3;
            var vertices = new Vector3[vertexCount];
            var lines = new int[triangleCount * 6];
            int outputTriangle = 0;
            for (int i = 0; i < partMesh.triangles.Count; i++)
            {
                TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle triangle = partMesh.triangles[i];
                if (!IncludePreviewTriangle(triangle, deleteMarked)) continue;
                int vertex = outputTriangle++ * 3;
                Vector3 a = triangle.a.position;
                Vector3 b = triangle.b.position;
                Vector3 c = triangle.c.position;
                Vector3 offset = Vector3.Cross(b - a, c - a).normalized * 0.0005f;
                vertices[vertex] = a + offset;
                vertices[vertex + 1] = b + offset;
                vertices[vertex + 2] = c + offset;
                int line = (vertex / 3) * 6;
                lines[line] = vertex;
                lines[line + 1] = vertex + 1;
                lines[line + 2] = vertex + 1;
                lines[line + 3] = vertex + 2;
                lines[line + 4] = vertex + 2;
                lines[line + 5] = vertex;
            }
            var mesh = new Mesh { name = "TileVox Preview Wire", hideFlags = HideFlags.HideAndDontSave };
            if (vertexCount > 65535) mesh.indexFormat = IndexFormat.UInt32;
            mesh.vertices = vertices;
            mesh.SetIndices(lines, MeshTopology.Lines, 0);
            mesh.RecalculateBounds();
            return mesh;
        }

        private void SelectTile(Tile tile, int index, bool shift, bool control)
        {
            HashSet<Tile> previousSelection = CaptureSelectedTiles();
            if (shift)
            {
                int anchor = selectionAnchorIndex >= 0 && selectionAnchorIndex < tileMap.tiles.Count
                    ? selectionAnchorIndex
                    : selectedTileIndices.Count > 0 ? selectedTileIndices[0] : index;
                selectedTileIndices.Clear();
                for (int i = Mathf.Min(anchor, index); i <= Mathf.Max(anchor, index); i++)
                    selectedTileIndices.Add(i);
                selectedTile = tile;
            }
            else if (control)
            {
                if (selectedTileIndices.Contains(index)) selectedTileIndices.Remove(index);
                else selectedTileIndices.Add(index);
                selectionAnchorIndex = index;
                selectedTile = selectedTileIndices.Contains(index)
                    ? tile
                    : selectedTileIndices.Count > 0 ? tileMap.tiles[selectedTileIndices[selectedTileIndices.Count - 1]] : null;
            }
            else
            {
                selectedTileIndices.Clear();
                selectedTileIndices.Add(index);
                selectionAnchorIndex = index;
                selectedTile = tile;
            }
            InvalidateSelectionPreviewChanges(previousSelection);
            SyncUnityTileSelection();
            GUI.FocusControl(null);
            Repaint();
        }

        private void SelectAllTiles()
        {
            HashSet<Tile> previousSelection = CaptureSelectedTiles();
            selectedTileIndices.Clear();
            if (tileMap.tiles == null || tileMap.tiles.Count == 0)
            {
                selectedTile = null;
                selectionAnchorIndex = -1;
                InvalidateSelectionPreviewChanges(previousSelection);
                SyncUnityTileSelection();
                Repaint();
                return;
            }
            for (int i = 0; i < tileMap.tiles.Count; i++) selectedTileIndices.Add(i);
            selectionAnchorIndex = 0;
            selectedTile = tileMap.tiles[0];
            InvalidateSelectionPreviewChanges(previousSelection);
            SyncUnityTileSelection();
            GUI.FocusControl(null);
            Repaint();
        }

        private HashSet<Tile> CaptureSelectedTiles()
        {
            var selected = new HashSet<Tile>();
            if (tileMap == null || tileMap.tiles == null) return selected;
            foreach (int index in selectedTileIndices)
            {
                if (index < 0 || index >= tileMap.tiles.Count) continue;
                Tile tile = tileMap.tiles[index];
                if (tile != null) selected.Add(tile);
            }
            return selected;
        }

        private void InvalidateSelectionPreviewChanges(HashSet<Tile> previousSelection)
        {
            HashSet<Tile> currentSelection = CaptureSelectedTiles();
            foreach (Tile tile in previousSelection)
                if (tile != null && !currentSelection.Contains(tile)) tileAssetPreviewTextures.Remove(tile);
            foreach (Tile tile in currentSelection)
                if (tile != null && !previousSelection.Contains(tile)) tileAssetPreviewTextures.Remove(tile);
        }

        private void RemoveSelectedTiles()
        {
            if (tileMap.tiles == null || selectedTileIndices.Count == 0) return;
            HashSet<Tile> previousSelection = CaptureSelectedTiles();
            selectedTileIndices.Sort();
            int nextIndex = selectedTileIndices[0];
            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Delete Tiles");
            Undo.RegisterCompleteObjectUndo(tileMap, "Delete Tiles");
            for (int i = selectedTileIndices.Count - 1; i >= 0; i--)
            {
                int index = selectedTileIndices[i];
                if (index < 0 || index >= tileMap.tiles.Count) continue;
                Tile removedTile = tileMap.tiles[index];
                ClearPreviewCache(removedTile);
                tileMap.tiles.RemoveAt(index);
                if (removedTile != null && !tileMap.tiles.Contains(removedTile) &&
                    AssetDatabase.GetAssetPath(removedTile) == AssetDatabase.GetAssetPath(tileMap))
                    Undo.DestroyObjectImmediate(removedTile);
            }
            selectedTileIndices.Clear();
            if (tileMap.tiles.Count > 0)
            {
                int index = Mathf.Min(nextIndex, tileMap.tiles.Count - 1);
                selectedTileIndices.Add(index);
                selectedTile = tileMap.tiles[index];
                selectionAnchorIndex = index;
            }
            else
            {
                selectedTile = null;
                selectionAnchorIndex = -1;
            }
            InvalidateSelectionPreviewChanges(previousSelection);
            SyncUnityTileSelection();
            EditorUtility.SetDirty(tileMap);
            Undo.CollapseUndoOperations(undoGroup);
            Repaint();
        }

        private void SyncUnityTileSelection()
        {
            if (tileMap == null || tileMap.tiles == null)
            {
                Selection.objects = Array.Empty<Object>();
                return;
            }

            var selectedObjects = new List<Object>(selectedTileIndices.Count);
            foreach (int index in selectedTileIndices)
            {
                if (index < 0 || index >= tileMap.tiles.Count) continue;
                Tile tile = tileMap.tiles[index];
                if (tile != null) selectedObjects.Add(tile);
            }
            Selection.objects = selectedObjects.ToArray();
        }

        private void ClearPreviewCache()
        {
            ClearPreviewMeshes(previewPartMeshes);
            ClearPreviewMeshes(previewWireMeshes);
            ClearSelectedWirePreviewMesh();
            if (tileMap != null && tileMap.tiles != null)
                foreach (Tile tile in tileMap.tiles)
                    if (tile != null) tileAssetPreviewTextures.Remove(tile);
        }

        private void InvalidateGalleryPreviewTextures()
        {
            tileAssetPreviewTextures.Clear();
            EditorApplication.RepaintProjectWindow();
            Repaint();
        }

        private static void ClearPreviewMeshes(Dictionary<Tile, List<Mesh>> cache)
        {
            if (cache == null) return;
            foreach (List<Mesh> meshes in cache.Values)
            {
                foreach (Mesh mesh in meshes)
                    if (mesh != null) DestroyImmediate(mesh);
            }
            cache.Clear();
        }

        private void ClearPreviewCache(Tile tile)
        {
            if (tile == null) return;
            tileAssetPreviewTextures.Remove(tile);
            ClearSelectedWirePreviewMesh();
            if (previewPartMeshes != null && previewPartMeshes.TryGetValue(tile, out List<Mesh> partMeshes))
            {
                foreach (Mesh mesh in partMeshes)
                    if (mesh != null) DestroyImmediate(mesh);
                previewPartMeshes.Remove(tile);
            }
            if (previewWireMeshes != null && previewWireMeshes.TryGetValue(tile, out List<Mesh> wireMeshes))
            {
                foreach (Mesh mesh in wireMeshes)
                    if (mesh != null) DestroyImmediate(mesh);
                previewWireMeshes.Remove(tile);
            }
        }

        private void RegenerateTileParts()
        {
            if (tileMap == null || tileMap.tiles == null) return;
            foreach (Tile tile in tileMap.tiles)
            {
                if (tile == null) continue;
                var triangles = new List<TriangleFace>();
                for (int part = 0; part < PartNames.Length; part++)
                {
                    TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge> mesh = GetTilePart(tile, part);
                    if (mesh == null || mesh.triangles == null) continue;
                    foreach (TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle triangle in mesh.triangles)
                        triangles.Add(new TriangleFace(
                            ToMeshVertex(triangle.a),
                            ToMeshVertex(triangle.b),
                            ToMeshVertex(triangle.c),
                            0,
                            (uint)triangle.face.materialId,
                            triangle.face.materialId));
                }
                Undo.RecordObject(tile, "Classify Tile Mesh Parts");
                AssignTileParts(tile, triangles);
                EditorUtility.SetDirty(tile);
            }
            ClearPreviewCache();
        }

        internal static List<TriangleFace> ConvertMeshToTriangles(Mesh mesh, Quaternion rotation)
        {
            var triangles = new List<TriangleFace>();
            if (mesh == null) return triangles;
            Vector3[] vertices = mesh.vertices;
            Vector3[] normals = mesh.normals;
            Vector4[] tangents = mesh.tangents;
            Color[] colors = mesh.colors;
            var uvChannels = new List<Vector4>[8];
            var uvDimensions = new int[8];
            for (int channel = 0; channel < 8; channel++)
            {
                uvChannels[channel] = new List<Vector4>();
                var attribute = (VertexAttribute)((int)VertexAttribute.TexCoord0 + channel);
                uvDimensions[channel] = mesh.GetVertexAttributeDimension(attribute);
                if (uvDimensions[channel] > 0) mesh.GetUVs(channel, uvChannels[channel]);
            }
            for (int subMesh = 0; subMesh < mesh.subMeshCount; subMesh++)
            {
                if (mesh.GetTopology(subMesh) != MeshTopology.Triangles) continue;
                int[] indices = mesh.GetTriangles(subMesh);
                for (int i = 0; i + 2 < indices.Length; i += 3)
                    triangles.Add(new TriangleFace(
                        GetMeshVertex(indices[i]),
                        GetMeshVertex(indices[i + 1]),
                        GetMeshVertex(indices[i + 2]), 0, 0, subMesh));
            }
            return triangles;

            MeshVertex GetMeshVertex(int index)
            {
                var vertex = new MeshVertex(rotation * vertices[index]);
                if (normals.Length == vertices.Length) vertex.Normal = rotation * normals[index];
                if (tangents.Length == vertices.Length)
                {
                    Vector3 tangent = rotation * new Vector3(tangents[index].x, tangents[index].y, tangents[index].z);
                    vertex.Tangent = new Vector4(tangent.x, tangent.y, tangent.z, tangents[index].w);
                }
                if (colors.Length == vertices.Length) vertex.Color = colors[index];
                for (int channel = 0; channel < 8; channel++)
                    if (uvChannels[channel].Count == vertices.Length)
                        vertex.SetUV(channel, uvChannels[channel][index], uvDimensions[channel]);
                return vertex;
            }
        }

        private static void AssignTileParts(Tile tile, Bounds bounds, IList<TriangleFace> triangles)
        {
            var normalizedTriangles = new List<TriangleFace>(triangles.Count);
            foreach (TriangleFace triangle in triangles)
            {
                normalizedTriangles.Add(new TriangleFace(
                    BoundsMath.RemapBounds(triangle.a, bounds, NormalizedTileBounds),
                    BoundsMath.RemapBounds(triangle.b, bounds, NormalizedTileBounds),
                    BoundsMath.RemapBounds(triangle.c, bounds, NormalizedTileBounds),
                    triangle.color, triangle.material, triangle.submeshIndex));
            }
            AssignTileParts(tile, normalizedTriangles);
        }

        internal static void AssignTileParts(Tile tile, IList<TriangleFace> triangles)
        {
            for (int part = 0; part < PartNames.Length; part++)
            {
                TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge> mesh = GetTilePart(tile, part);
                if (mesh == null) SetTilePart(tile, part, mesh = new TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>());
                if (mesh.triangles == null) mesh.triangles = new List<TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle>();
                else mesh.triangles.Clear();
            }

            const float threshold = 0.00001f;
            foreach (TriangleFace triangle in triangles)
            {
                int part = GetLegacyBoundaryPart(triangle.a, triangle.b, triangle.c, threshold);
                GetTilePart(tile, part).triangles.Add(new TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle
                {
                    a = ToTileVertex(triangle.a),
                    b = ToTileVertex(triangle.b),
                    c = ToTileVertex(triangle.c),
                    face = new Tile.Face { materialId = triangle.submeshIndex }
                });
            }
        }

        internal static Tile.Vertex ToTileVertex(MeshVertex vertex)
        {
            return new Tile.Vertex
            {
                position = vertex.Position,
                normal = vertex.Normal,
                tangent = vertex.Tangent,
                color = vertex.Color,
                uv = vertex.UV0
            };
        }

        private static MeshVertex ToMeshVertex(Tile.Vertex vertex)
        {
            var meshVertex = new MeshVertex(vertex.position);
            meshVertex.Normal = vertex.normal;
            meshVertex.Tangent = vertex.tangent;
            meshVertex.Color = vertex.color;
            meshVertex.UV0 = vertex.uv;
            return meshVertex;
        }

        private static void AssignTileColliderParts(Tile tile, Bounds bounds, IList<TriangleFace> triangles)
        {
            if (tile.collisionMesh == null) tile.collisionMesh = new Tile.ColliderMeshComponents();
            tile.hasCustomCollider = true;
            for (int part = 0; part < PartNames.Length; part++)
            {
                TriangleMeshV<Vector3> mesh = GetTileColliderPart(tile, part);
                if (mesh == null) SetTileColliderPart(tile, part, mesh = new TriangleMeshV<Vector3>());
                if (mesh.triangles == null) mesh.triangles = new List<TriangleMeshV<Vector3>.Triangle>();
                else mesh.triangles.Clear();
            }

            const float threshold = 0.00001f;
            foreach (TriangleFace triangle in triangles)
            {
                Vector3 a = BoundsMath.RemapBounds(triangle.a.Position, bounds, NormalizedTileBounds);
                Vector3 b = BoundsMath.RemapBounds(triangle.b.Position, bounds, NormalizedTileBounds);
                Vector3 c = BoundsMath.RemapBounds(triangle.c.Position, bounds, NormalizedTileBounds);
                int part = GetLegacyBoundaryPart(a, b, c, threshold);
                GetTileColliderPart(tile, part).triangles.Add(new TriangleMeshV<Vector3>.Triangle
                {
                    a = a,
                    b = b,
                    c = c
                });
            }
        }

        internal static TriangleMeshV<Vector3> GetTileColliderPart(Tile tile, int part)
        {
            if (tile == null || tile.collisionMesh == null) return null;
            switch (part)
            {
                case 1: return tile.collisionMesh.positiveX;
                case 2: return tile.collisionMesh.negativeX;
                case 3: return tile.collisionMesh.positiveY;
                case 4: return tile.collisionMesh.negativeY;
                case 5: return tile.collisionMesh.positiveZ;
                case 6: return tile.collisionMesh.negativeZ;
                default: return tile.collisionMesh.center;
            }
        }

        internal static void SetTileColliderPart(Tile tile, int part, TriangleMeshV<Vector3> mesh)
        {
            if (tile == null) return;
            if (tile.collisionMesh == null) tile.collisionMesh = new Tile.ColliderMeshComponents();
            switch (part)
            {
                case 1: tile.collisionMesh.positiveX = mesh; break;
                case 2: tile.collisionMesh.negativeX = mesh; break;
                case 3: tile.collisionMesh.positiveY = mesh; break;
                case 4: tile.collisionMesh.negativeY = mesh; break;
                case 5: tile.collisionMesh.positiveZ = mesh; break;
                case 6: tile.collisionMesh.negativeZ = mesh; break;
                default: tile.collisionMesh.center = mesh; break;
            }
        }

        internal static TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge> GetTilePart(Tile tile, int part)
        {
            switch (part)
            {
                case 1: return tile.mainMesh.positiveX;
                case 2: return tile.mainMesh.negativeX;
                case 3: return tile.mainMesh.positiveY;
                case 4: return tile.mainMesh.negativeY;
                case 5: return tile.mainMesh.positiveZ;
                case 6: return tile.mainMesh.negativeZ;
                default: return tile.mainMesh.center;
            }
        }

        internal static void SetTilePart(Tile tile, int part, TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge> mesh)
        {
            switch (part)
            {
                case 1: tile.mainMesh.positiveX = mesh; break;
                case 2: tile.mainMesh.negativeX = mesh; break;
                case 3: tile.mainMesh.positiveY = mesh; break;
                case 4: tile.mainMesh.negativeY = mesh; break;
                case 5: tile.mainMesh.positiveZ = mesh; break;
                case 6: tile.mainMesh.negativeZ = mesh; break;
                default: tile.mainMesh.center = mesh; break;
            }
        }

        internal static int GetLegacyBoundaryPart(Vector3 a, Vector3 b, Vector3 c, float threshold)
        {
            int xPositive = CountAtLeast(a.x, b.x, c.x, 1f - threshold);
            int xNegative = CountAtMost(a.x, b.x, c.x, threshold);
            int yPositive = CountAtLeast(a.y, b.y, c.y, 1f - threshold);
            int yNegative = CountAtMost(a.y, b.y, c.y, threshold);
            int zPositive = CountAtLeast(a.z, b.z, c.z, 1f - threshold);
            int zNegative = CountAtMost(a.z, b.z, c.z, threshold);

            if (xPositive > 2) return 1;
            if (xNegative > 2) return 2;
            if (zPositive > 2) return 5;
            if (zNegative > 2) return 6;
            if (yPositive > 2) return 3;
            if (yNegative > 2) return 4;
            return 0;
        }

        private static int CountAtLeast(float a, float b, float c, float threshold) =>
            (a >= threshold ? 1 : 0) + (b >= threshold ? 1 : 0) + (c >= threshold ? 1 : 0);

        private static int CountAtMost(float a, float b, float c, float threshold) =>
            (a <= threshold ? 1 : 0) + (b <= threshold ? 1 : 0) + (c <= threshold ? 1 : 0);
    }
}

internal class TileMapAssetSaveProcessor : AssetModificationProcessor
{
    private static string[] OnWillSaveAssets(string[] paths)
    {
        if (paths == null) return paths;
        foreach (string path in paths)
        {
            TileMapAsset map = AssetDatabase.LoadAssetAtPath<TileMapAsset>(path);
            PiDev.WorldFlow.Editor.TileVox.TilemapEditor.RemoveNullTileEntries(map);
        }
        return paths;
    }
}
