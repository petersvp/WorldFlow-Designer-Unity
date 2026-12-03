using System.Collections.Generic;
using System;
using UnityEditor;
using UnityEditor.Callbacks;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;
using TileVox;
using WorldFlow;

namespace WorldFlow.Editor.TileVox
{
    public class TilemapEditor : EditorWindow
    {
        private static readonly string[] PartNames = { "Center", "+X", "-X", "+Y", "-Y", "+Z", "-Z" };
        private static readonly Bounds NormalizedTileBounds = new Bounds(Vector3.one * 0.5f, Vector3.one);
        private const float PreviewTileSize = 100f;
        private const float PreviewTileSpacing = 6f;
        private const float PreviewFieldOfView = 7f;
        private const float PreviewCameraDistance = 14f;
        private const float PreviewRenderScale = 2f;
        private static readonly Color TileSelectionColor = new Color(1f, 0.8f, 0f, 0.5f);
        private static Color TileBackgroundColor => EditorGUIUtility.isProSkin
            ? new Color(0.28f, 0.28f, 0.28f, 0.7f)
            : new Color(0.82f, 0.82f, 0.82f, 0.7f);
        private static Color SelectedPreviewBackground => EditorGUIUtility.isProSkin
            ? new Color(0.28f, 0.28f, 0.28f, 0.7f)
            : new Color(0.82f, 0.82f, 0.82f, 0.7f);

        private const string TileReorderDragKey = "WorldFlow.TileVox.TilemapEditor.Reorder";

        private TileMapAsset tileMap;
        private Tile selectedTile;
        private readonly List<int> selectedTileIndices = new List<int>();
        private int selectionAnchorIndex = -1;
        private int reorderPressIndex = -1;
        private Vector2 reorderMouseDownPosition;
        private Vector2 galleryScroll;
        private Vector2 previewRotation = new Vector2(45f, 30f);
        private bool drawWire = true;
        private bool drawCollider = true;
        private bool drawTexture = true;
        private bool drawEdgeColors = true;
        private float leftPanelWidth = 278f;
        private Rect selectedPreviewRect;
        private Rect reorderMarkerRect;
        [SerializeField] private Material previewMaterial;
        [NonSerialized] private PreviewRenderUtility preview;
        [NonSerialized] private GameObject previewRoot;
        [NonSerialized] private MeshFilter[] previewPartFilters;
        [NonSerialized] private MeshRenderer[] previewPartRenderers;
        [NonSerialized] private MeshFilter[] previewWireFilters;
        [NonSerialized] private MeshRenderer[] previewWireRenderers;
        [NonSerialized] private UniversalAdditionalCameraData previewCameraData;
        [NonSerialized] private ScriptableRendererData configuredRendererData;
        [NonSerialized] private RenderPipelineAsset configuredRenderPipeline;
        [NonSerialized] private Material[] previewMaterials;
        [NonSerialized] private MaterialPropertyBlock[] previewColorBlocks;
        [NonSerialized] private MaterialPropertyBlock whitePreviewColorBlock;
        [NonSerialized] private Dictionary<Tile, List<Mesh>> previewPartMeshes;
        [NonSerialized] private Dictionary<Tile, List<Mesh>> previewWireMeshes;
        [NonSerialized] private Material wireMaterial;
        [NonSerialized] private List<PreviewTileDraw> previewTiles;

        private class TileReorderPayload
        {
            public TileMapAsset sourceMap;
            public int[] sourceIndices;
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

        [MenuItem("Window/WorldFlow/TileVox/Tile Map Editor")]
        private static void OpenSelectedMap()
        {
            TilemapEditor window = GetWindow<TilemapEditor>(typeof(SceneView));
            window.titleContent = new GUIContent("Tilemap");
            window.SetMap(Selection.activeObject as TileMapAsset);
            window.Show();
        }

        [OnOpenAsset(1)]
        private static bool OnOpenAsset(int instanceId, int line)
        {
            TileMapAsset map = EditorUtility.InstanceIDToObject(instanceId) as TileMapAsset;
            if (map == null) return false;
            TilemapEditor window = GetWindow<TilemapEditor>(typeof(SceneView));
            window.titleContent = new GUIContent("3D Tilemap");
            window.SetMap(map);
            window.Show();
            return true;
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
            previewCameraData.renderPostProcessing = true;
            previewCameraData.renderShadows = true;
            previewCameraData.requiresDepthTexture = true;
            previewCameraData.requiresColorTexture = true;
            previewCameraData.volumeLayerMask = ~0;
            previewCameraData.volumeTrigger = preview.camera.transform;
            Shader shader = Shader.Find("Universal Render Pipeline/Simple Lit");
            if (shader == null) shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null) shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null) shader = Shader.Find("Unlit/Color");
            if (shader == null) shader = Shader.Find("Standard");
            Debug.Log("Shader = " + shader == null ? "NULL " : shader.name);

            if (shader != null)
            {
                Color[] colors =
                {
                    new Color(0.82f, 0.82f, 0.82f),
                    new Color(0.92f, 0.34f, 0.30f), new Color(0.52f, 0.18f, 0.16f),
                    new Color(0.38f, 0.78f, 0.40f), new Color(0.20f, 0.46f, 0.24f),
                    new Color(0.34f, 0.58f, 0.94f), new Color(0.20f, 0.34f, 0.60f)
                };
                previewMaterials = new Material[colors.Length];
                previewColorBlocks = new MaterialPropertyBlock[colors.Length];
                whitePreviewColorBlock = CreatePreviewColorBlock(Color.white);
                for (int i = 0; i < colors.Length; i++)
                {
                    previewMaterials[i] = new Material(shader);
                    SetPreviewMaterialColor(previewMaterials[i], colors[i]);
                    previewColorBlocks[i] = CreatePreviewColorBlock(colors[i]);
                }
                wireMaterial = new Material(shader);
                Color wireColor = new Color(0.06f, 0.06f, 0.06f, 1f);
                SetPreviewMaterialColor(wireMaterial, wireColor);
                wireMaterial.renderQueue = 3000;
            }
            CreatePreviewRenderers();
            if (preview.lights.Length > 0) preview.lights[0].shadows = LightShadows.Soft;
            if (tileMap == null)
            {
                SetMap(Selection.activeObject as TileMapAsset);
            }
            else
            {
                InitializeLegacyDefaultBounds();
                if (RemoveOrphanedTileSubAssets()) AssetDatabase.SaveAssets();
                if (selectedTileIndices.Count == 0 && tileMap.tiles != null && tileMap.tiles.Count > 0)
                {
                    int selectedIndex = tileMap.tiles.IndexOf(selectedTile);
                    if (selectedIndex < 0) selectedIndex = 0;
                    selectedTile = tileMap.tiles[selectedIndex];
                    selectedTileIndices.Add(selectedIndex);
                    selectionAnchorIndex = selectedIndex;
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
            ClearPreviewCache();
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

        private static MaterialPropertyBlock CreatePreviewColorBlock(Color color)
        {
            var properties = new MaterialPropertyBlock();
            properties.SetColor("_BaseColor", color);
            properties.SetColor("_Color", color);
            return properties;
        }

        private void OnSelectionChange()
        {
            TileMapAsset selectedMap = Selection.activeObject as TileMapAsset;
            if (selectedMap != null || Selection.activeObject == null) SetMap(selectedMap);
            Repaint();
        }

        private void SetMap(TileMapAsset map)
        {
            ClearPreviewCache();
            tileMap = map;
            InitializeLegacyDefaultBounds();
            if (RemoveOrphanedTileSubAssets()) AssetDatabase.SaveAssets();
            selectedTile = tileMap != null && tileMap.tiles != null && tileMap.tiles.Count > 0 ? tileMap.tiles[0] : null;
            selectedTileIndices.Clear();
            selectionAnchorIndex = selectedTile != null ? 0 : -1;
            if (selectedTile != null) selectedTileIndices.Add(0);
            Repaint();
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
                Undo.DestroyObjectImmediate(tile);
                removedAny = true;
            }
            if (removedAny) EditorUtility.SetDirty(tileMap);
            return removedAny;
        }

        private void OnGUI()
        {
            HandlePreviewMaterialDrop();
            if (Event.current.type == EventType.DragExited && GetTileReorderPayload() != null)
                DragAndDrop.SetGenericData(TileReorderDragKey, null);

            if (Event.current.type == EventType.KeyDown &&
                (Event.current.keyCode == KeyCode.Delete || Event.current.keyCode == KeyCode.Backspace) &&
                selectedTileIndices.Count > 0 && !EditorGUIUtility.editingTextField)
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
            if (current.type != EventType.DragUpdated && current.type != EventType.DragPerform) return;
            if (DragAndDrop.objectReferences.Length != 1 ||
                !(DragAndDrop.objectReferences[0] is Material material) || material == null) return;

            DragAndDrop.visualMode = DragAndDropVisualMode.Copy;
            if (current.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                previewMaterial = material;
                Repaint();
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

        private void DrawLeftPanel(Rect area)
        {
            selectedPreviewRect = default;
            GUILayout.BeginArea(new Rect(area.x + 8f, area.y + 8f, area.width - 16f, area.height - 16f));
            DrawBoundsDropPanel();

            GUILayout.Space(8f);
            selectedPreviewRect = GUILayoutUtility.GetRect(area.width - 20f, area.width * 0.62f,
                GUILayout.ExpandWidth(true));
            Rect previewContent = selectedPreviewRect;
            previewContent.yMin += 16f;
            HandlePreviewRotation(previewContent);
            DrawSelectedTilePreview();
            GUILayout.EndArea();
            DrawRectOutline(area, new Color(0.25f, 0.25f, 0.25f, 0.55f), 1f);
        }

        private void DrawBoundsDropPanel()
        {
            Rect panel = GUILayoutUtility.GetRect(32f, EditorGUIUtility.singleLineHeight * 3f + 4f,
                GUILayout.ExpandWidth(true));
            var labelStyle = new GUIStyle(GUI.skin.textArea)
            {
                alignment = TextAnchor.UpperCenter,
                richText = true
            };
            GUI.Box(panel, GUIContent.none, GUI.skin.textArea);
            labelStyle.normal.textColor = new Color(0f, 0f, 0f, 0.6f);
            GUI.Label(panel, "<b>Bounds</b> (Drop mesh to set)", labelStyle);
            Rect fieldRect = new Rect(panel.x + 2f, panel.y + EditorGUIUtility.singleLineHeight + 2f,
                panel.width - 4f, EditorGUIUtility.singleLineHeight * 2f);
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
                GUI.Label(fieldRect, "No Tile Map selected", GUI.skin.box);
            }

            Event current = Event.current;
            bool pointerOverPanel = panel.Contains(current.mousePosition);
            if (current.type == EventType.Repaint && pointerOverPanel && DragAndDrop.objectReferences.Length > 0)
            {
                bool canDrop = DragAndDrop.visualMode != DragAndDropVisualMode.Rejected;
                EditorGUI.DrawRect(panel, canDrop
                    ? new Color(0f, 1f, 0f, 0.25f)
                    : new Color(1f, 0f, 0f, 0.25f));
            }
            DrawRectOutline(panel, new Color(0.25f, 0.25f, 0.25f, 0.7f), 1f);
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
                    Texture tilePreview = RenderTilePreview(item.tile, cardRect.size,
                        item.isSelected ? TileSelectionColor : TileBackgroundColor);
                    if (tilePreview != null)
                    {
                        GUI.DrawTexture(cardRect, tilePreview, ScaleMode.StretchToFill, true);
                    }
                }
                DrawRectOutline(cardRect,
                    selectedTileIndices.Contains(item.index)
                        ? new Color(1f, 0.72f, 0.18f, 0.95f) // var?
                        : new Color(0.18f, 0.18f, 0.18f, 0.2f), //var?
                    selectedTileIndices.Contains(item.index) ? 2f : 1f);
                if (Event.current.type == EventType.Repaint && cardRect.Contains(Event.current.mousePosition) &&
                    CanReplaceTile(DragAndDrop.objectReferences))
                {
                    EditorGUI.DrawRect(cardRect, new Color(0.1f, 0.8f, 0.2f, 0.25f));
                    EditorGUI.DropShadowLabel(cardRect, "Replace tile?", EditorStyles.boldLabel);
                    DrawRectOutline(cardRect, new Color(0.1f, 0.8f, 0.2f, 0.95f), 2f);
                }
            }
            if (Event.current.type == EventType.Repaint && reorderMarkerRect.width > 0f)
                EditorGUI.DrawRect(reorderMarkerRect, new Color(1f, 0.8f, 0f, 1f));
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

        private void HandleGalleryTileInput(Tile tile, int tileIndex, Rect rect)
        {
            Event current = Event.current;
            int controlId = GUIUtility.GetControlID(tileIndex + 1, FocusType.Passive);
            if (current.type == EventType.MouseDown && current.button == 0 && rect.Contains(current.mousePosition))
            {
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
                BeginTileReorderDrag();
                GUIUtility.hotControl = 0;
                reorderPressIndex = -1;
                current.Use();
            }
            else if (current.type == EventType.MouseUp && GUIUtility.hotControl == controlId)
            {
                GUIUtility.hotControl = 0;
                reorderPressIndex = -1;
                current.Use();
            }
        }

        private void BeginTileReorderDrag()
        {
            if (selectedTileIndices.Count == 0) return;
            selectedTileIndices.Sort();
            DragAndDrop.PrepareStartDrag();
            var payload = new TileReorderPayload
            {
                sourceMap = tileMap,
                sourceIndices = selectedTileIndices.ToArray()
            };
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
            if (current.type == EventType.DragUpdated)
            {
                DragAndDrop.visualMode = DragAndDropVisualMode.Move;
                bool insertAfter = current.mousePosition.x >= rect.center.x;
                float markerX = insertAfter ? rect.xMax : rect.xMin;
                reorderMarkerRect = new Rect(markerX - galleryScroll.x - 1.5f,
                    rect.yMin - galleryScroll.y, 3f, rect.height);
                current.Use();
                Repaint();
            }
            else if (current.type == EventType.DragPerform)
            {
                DragAndDrop.AcceptDrag();
                bool insertAfter = current.mousePosition.x >= rect.center.x;
                ReorderTiles(payload.sourceIndices, targetIndex + (insertAfter ? 1 : 0));
                DragAndDrop.SetGenericData(TileReorderDragKey, null);
                reorderMarkerRect = default;
                current.Use();
            }
        }

        private void ReorderTiles(int[] sourceIndices, int targetIndex)
        {
            if (sourceIndices == null || sourceIndices.Length == 0 || tileMap.tiles == null) return;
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
            EditorUtility.SetDirty(tileMap);
            AssetDatabase.SaveAssets();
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
                    ReplaceTileMesh(tile, mesh, GetSingleTileRotation(dropped));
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
                EditorGUI.DrawRect(area, valid ? new Color(0.1f, 0.8f, 0.2f, 0.18f) : new Color(0.9f, 0.1f, 0.1f, 0.2f));
                EditorGUI.DropShadowLabel(area, valid ? "Drop to add tile" : "Cannot drop this", EditorStyles.boldLabel);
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
            Undo.RecordObject(tileMap, "Add Tiles to Tile Map");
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
            AssetDatabase.SaveAssets();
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
            Tile tile = CreateInstance<Tile>();
            tile.name = tileName;
            AssignTileParts(tile, tileMap.bounds, ConvertMeshToTriangles(mesh, rotation));
            AssetDatabase.AddObjectToAsset(tile, mapPath);
            tileMap.tiles.Add(tile);
            selectedTileIndices.Clear();
            selectedTileIndices.Add(tileMap.tiles.Count - 1);
            selectionAnchorIndex = tileMap.tiles.Count - 1;
            selectedTile = tile;
        }

        private void ReplaceTileMesh(Tile tile, Mesh mesh, Quaternion rotation)
        {
            if (tile == null) return;
            Undo.RecordObject(tile, "Replace Tile Mesh");
            AssignTileParts(tile, tileMap.bounds, ConvertMeshToTriangles(mesh, rotation));
            EditorUtility.SetDirty(tile);
            ClearPreviewCache(tile);
        }

        private void HandlePreviewRotation(Rect rect)
        {
            int controlId = GUIUtility.GetControlID(FocusType.Passive);
            Event current = Event.current;
            if (current.type == EventType.MouseDown && rect.Contains(current.mousePosition))
            {
                GUIUtility.hotControl = controlId;
                current.Use();
            }
            else if (current.type == EventType.MouseDrag && GUIUtility.hotControl == controlId)
            {
                previewRotation.x += current.delta.x;
                previewRotation.y = Mathf.Clamp(previewRotation.y + current.delta.y, -30f, 30f);
                current.Use();
                Repaint();
            }
            else if (current.type == EventType.MouseUp && GUIUtility.hotControl == controlId)
            {
                GUIUtility.hotControl = 0;
                Repaint();
                current.Use();
            }
        }

        private void DrawSelectedTilePreview()
        {
            if (selectedPreviewRect.width <= 0f || selectedPreviewRect.height <= 0f) return;
            GUI.Box(selectedPreviewRect, GUIContent.none, GUI.skin.textArea);
            Rect toolbar = new Rect(selectedPreviewRect.x, selectedPreviewRect.y,
                selectedPreviewRect.width, 16f);
            GUI.color = new Color(0.7f, 0.7f, 0.7f, 1f);
            drawWire = GUI.Toggle(new Rect(toolbar.x, toolbar.y, 40f, 16f), drawWire, "Wire", GUI.skin.button);
            drawCollider = GUI.Toggle(new Rect(toolbar.x + 40f, toolbar.y, 60f, 16f), drawCollider, "Collider", GUI.skin.button);
            drawTexture = GUI.Toggle(new Rect(toolbar.x + 100f, toolbar.y, 60f, 16f), drawTexture, "Texture", GUI.skin.button);
            drawEdgeColors = GUI.Toggle(new Rect(toolbar.x + 160f, toolbar.y, 50f, 16f), drawEdgeColors, "Edges", GUI.skin.button);
            GUI.color = Color.white;

            Rect content = selectedPreviewRect;
            content.yMin += 16f;
            content.xMin += 1f;
            content.xMax -= 1f;
            content.yMax -= 1f;
            EditorGUI.DrawRect(content, SelectedPreviewBackground);
            if (Event.current.type == EventType.Repaint)
            {
                if (selectedTile == null)
                    EditorGUI.DropShadowLabel(content, "Nothing selected", EditorStyles.centeredGreyMiniLabel);
                else
                {
                    Texture rendered = RenderTilePreview(selectedTile, content.size, SelectedPreviewBackground);
                    if (rendered != null) GUI.DrawTexture(content, rendered, ScaleMode.ScaleToFit, true);
                }
            }
            DrawRectOutline(selectedPreviewRect, new Color(0.25f, 0.25f, 0.25f, 0.65f), 1f);
        }

        private Texture RenderTilePreview(Tile tile, Vector2 size, Color backgroundColor)
        {
            if (preview == null || previewMaterials == null || tile == null || size.x <= 0f || size.y <= 0f)
                return null;
            Texture rendered = null;
            bool previewStarted = false;
            try
            {
                Vector2 renderSize = size * PreviewRenderScale;
                preview.BeginPreview(new Rect(0f, 0f, renderSize.x, renderSize.y), GUIStyle.none);
                previewStarted = true;
                preview.camera.cameraType = CameraType.Game;
                preview.camera.clearFlags = CameraClearFlags.SolidColor;
                preview.camera.backgroundColor = backgroundColor;
                preview.camera.orthographic = false;
                preview.camera.allowMSAA = true;
                ConfigurePreviewRenderer();
                preview.camera.fieldOfView = PreviewFieldOfView;
                preview.camera.aspect = renderSize.x / renderSize.y;
                preview.camera.transform.position = new Vector3(0f, 0f, -PreviewCameraDistance);
                preview.camera.transform.rotation = Quaternion.identity;
                preview.camera.nearClipPlane = 0.01f;
                preview.camera.farClipPlane = PreviewCameraDistance * 4f;
                preview.lights[0].color = Color.white;
                preview.lights[0].intensity = 1.2f;

                Quaternion rotation = Quaternion.Euler(-previewRotation.y, 0f, 0f) *
                                      Quaternion.Euler(0f, -previewRotation.x, 0f);
                previewRoot.transform.SetPositionAndRotation(
                    rotation * new Vector3(-0.5f, -0.5f, -0.5f), rotation);
                previewRoot.transform.localScale = Vector3.one;
                List<Mesh> meshes = GetPreviewPartMeshes(tile);
                for (int i = 0; i < meshes.Count; i++)
                {
                    previewPartFilters[i].sharedMesh = meshes[i];
                    previewPartRenderers[i].sharedMaterial = previewMaterial != null
                        ? previewMaterial : previewMaterials[i];
                    previewPartRenderers[i].SetPropertyBlock(
                        drawEdgeColors ? previewColorBlocks[i] : whitePreviewColorBlock);
                    previewPartRenderers[i].enabled = meshes[i] != null;
                }
                List<Mesh> wires = GetPreviewWireMeshes(tile);
                for (int i = 0; i < wires.Count; i++)
                {
                    previewWireFilters[i].sharedMesh = wires[i];
                    previewWireRenderers[i].sharedMaterial = wireMaterial;
                    previewWireRenderers[i].enabled = drawWire && wires[i] != null && wireMaterial != null;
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
                        rendered = preview.EndPreview();
                    }
                    catch (Exception exception)
                    {
                        Debug.LogException(exception);
                    }
                }
            }
            return rendered;
        }

        private void ConfigurePreviewRenderer()
        {
            if (previewCameraData == null)
                previewCameraData = preview.camera.GetComponent<UniversalAdditionalCameraData>();
            if (previewCameraData == null) return;

            previewCameraData.renderPostProcessing = true;
            previewCameraData.renderShadows = true;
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
            for (int i = 0; i < PartNames.Length; i++)
                meshes.Add(CreatePreviewPartMesh(tile, i));
            previewPartMeshes[tile] = meshes;
            return meshes;
        }

        private List<Mesh> GetPreviewWireMeshes(Tile tile)
        {
            if (previewWireMeshes == null) previewWireMeshes = new Dictionary<Tile, List<Mesh>>();
            if (previewWireMeshes.TryGetValue(tile, out List<Mesh> cached)) return cached;
            var meshes = new List<Mesh>(PartNames.Length);
            for (int i = 0; i < PartNames.Length; i++)
                meshes.Add(CreatePreviewWireMesh(tile, i));
            previewWireMeshes[tile] = meshes;
            return meshes;
        }

        private static Mesh CreatePreviewPartMesh(Tile tile, int part)
        {
            TriangleMesh partMesh = GetTilePart(tile, part);
            if (partMesh == null || partMesh.triangles == null || partMesh.triangles.Count == 0) return null;
            int vertexCount = partMesh.triangles.Count * 3;
            var vertices = new Vector3[vertexCount];
            var normals = new Vector3[vertexCount];
            var indices = new int[vertexCount];
            for (int i = 0; i < partMesh.triangles.Count; i++)
            {
                TriangleFace triangle = partMesh.triangles[i];
                int vertex = i * 3;
                vertices[vertex] = triangle.a.position;
                vertices[vertex + 1] = triangle.b.position;
                vertices[vertex + 2] = triangle.c.position;
                Vector3 faceNormal = Vector3.Cross(triangle.b.position - triangle.a.position,
                    triangle.c.position - triangle.a.position).normalized;
                normals[vertex] = (triangle.a.attributeMask & (uint)VertexAttributeMask.Normal) != 0
                    ? triangle.a.normal : faceNormal;
                normals[vertex + 1] = (triangle.b.attributeMask & (uint)VertexAttributeMask.Normal) != 0
                    ? triangle.b.normal : faceNormal;
                normals[vertex + 2] = (triangle.c.attributeMask & (uint)VertexAttributeMask.Normal) != 0
                    ? triangle.c.normal : faceNormal;
                indices[vertex] = vertex;
                indices[vertex + 1] = vertex + 1;
                indices[vertex + 2] = vertex + 2;
            }
            var mesh = new Mesh { name = "TileVox Preview Part", hideFlags = HideFlags.HideAndDontSave };
            if (vertexCount > 65535) mesh.indexFormat = IndexFormat.UInt32;
            mesh.vertices = vertices;
            mesh.triangles = indices;
            mesh.normals = normals;
            mesh.RecalculateBounds();
            return mesh;
        }

        private static Mesh CreatePreviewWireMesh(Tile tile, int part)
        {
            TriangleMesh partMesh = GetTilePart(tile, part);
            if (partMesh == null || partMesh.triangles == null || partMesh.triangles.Count == 0) return null;
            int vertexCount = partMesh.triangles.Count * 3;
            var vertices = new Vector3[vertexCount];
            var lines = new int[partMesh.triangles.Count * 6];
            for (int i = 0; i < partMesh.triangles.Count; i++)
            {
                TriangleFace triangle = partMesh.triangles[i];
                int vertex = i * 3;
                Vector3 a = triangle.a;
                Vector3 b = triangle.b;
                Vector3 c = triangle.c;
                Vector3 offset = Vector3.Cross(b - a, c - a).normalized * 0.0005f;
                vertices[vertex] = a + offset;
                vertices[vertex + 1] = b + offset;
                vertices[vertex + 2] = c + offset;
                int line = i * 6;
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
            GUI.FocusControl(null);
            Repaint();
        }

        private void SelectAllTiles()
        {
            selectedTileIndices.Clear();
            if (tileMap.tiles == null || tileMap.tiles.Count == 0)
            {
                selectedTile = null;
                selectionAnchorIndex = -1;
                Repaint();
                return;
            }
            for (int i = 0; i < tileMap.tiles.Count; i++) selectedTileIndices.Add(i);
            selectionAnchorIndex = 0;
            selectedTile = tileMap.tiles[0];
            GUI.FocusControl(null);
            Repaint();
        }

        private void RemoveSelectedTiles()
        {
            if (tileMap.tiles == null || selectedTileIndices.Count == 0) return;
            selectedTileIndices.Sort();
            int nextIndex = selectedTileIndices[0];
            Undo.RecordObject(tileMap, "Remove Tiles From Tile Map");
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
            RemoveOrphanedTileSubAssets();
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
            EditorUtility.SetDirty(tileMap);
            AssetDatabase.SaveAssets();
            Repaint();
        }

        private void ClearPreviewCache()
        {
            ClearPreviewMeshes(previewPartMeshes);
            ClearPreviewMeshes(previewWireMeshes);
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
                    TriangleMesh mesh = GetTilePart(tile, part);
                    if (mesh != null && mesh.triangles != null) triangles.AddRange(mesh.triangles);
                }
                Undo.RecordObject(tile, "Classify Tile Mesh Parts");
                AssignTileParts(tile, triangles);
                EditorUtility.SetDirty(tile);
            }
            ClearPreviewCache();
        }

        private static List<TriangleFace> ConvertMeshToTriangles(Mesh mesh, Quaternion rotation)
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

        private static void AssignTileParts(Tile tile, IList<TriangleFace> triangles)
        {
            for (int part = 0; part < PartNames.Length; part++)
            {
                TriangleMesh mesh = GetTilePart(tile, part);
                if (mesh == null) SetTilePart(tile, part, mesh = new TriangleMesh());
                if (mesh.triangles == null) mesh.triangles = new List<TriangleFace>();
                else mesh.triangles.Clear();
            }

            const float threshold = 0.00001f;
            foreach (TriangleFace triangle in triangles)
            {
                int part = GetLegacyBoundaryPart(triangle.a, triangle.b, triangle.c, threshold);
                GetTilePart(tile, part).triangles.Add(triangle);
            }
        }

        private static TriangleMesh GetTilePart(Tile tile, int part)
        {
            switch (part)
            {
                case 1: return tile.positiveX;
                case 2: return tile.negativeX;
                case 3: return tile.positiveY;
                case 4: return tile.negativeY;
                case 5: return tile.positiveZ;
                case 6: return tile.negativeZ;
                default: return tile.center;
            }
        }

        private static void SetTilePart(Tile tile, int part, TriangleMesh mesh)
        {
            switch (part)
            {
                case 1: tile.positiveX = mesh; break;
                case 2: tile.negativeX = mesh; break;
                case 3: tile.positiveY = mesh; break;
                case 4: tile.negativeY = mesh; break;
                case 5: tile.positiveZ = mesh; break;
                case 6: tile.negativeZ = mesh; break;
                default: tile.center = mesh; break;
            }
        }

        private static int GetLegacyBoundaryPart(Vector3 a, Vector3 b, Vector3 c, float threshold)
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
