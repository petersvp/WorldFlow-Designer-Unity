using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Callbacks;
using UnityEngine;
using PiDev.NodeGraph;
using PiDev.NodeGraph.Editor;
using PiDev.NodeGraph.Editor.Views;
using PiDev.NodeGraph.Views;
using WorldFlow.Noise;
using WorldFlow.Noise.Graph;

namespace WorldFlow.Noise.Graph.Editor
{
    public class NFLGraphWindow : SerializableGraphWindow
    {
        private NoisePreviewCache previews;

        protected override Type GraphAssetType => typeof(NFLGraph);
        protected override string WindowTitle => "Noise Graph";
        protected override bool ShowAssetControls => false;

        protected override GraphEditorWidget CreateWidget()
        {
            previews?.Dispose();
            previews = new NoisePreviewCache(Repaint);
            var drawers = new NoiseGraphDrawerFactory(previews);
            var view = new NodeGraphView();
            view.ConnectionDrawer.Settings.Width = 4f;
            return new GraphEditorWidget(view, new NFLNodeMenu(), drawers);
        }

        protected override IGraphViewVisuals CreateVisuals(INodeGraph graph, NodeGraphView view) =>
            new NoiseGraphVisuals(base.CreateVisuals(graph, view), view, previews, graph as NFLGraph);

        [MenuItem("Window/WorldFlow/Noise Graph")]
        public static void OpenWindow() => GetWindow<NFLGraphWindow>(typeof(SceneView)).Show();

        public static void Open(NFLGraph asset) =>
            GetWindow<NFLGraphWindow>(typeof(SceneView)).OpenGraph(asset);

        protected new void OnDisable()
        {
            previews?.Dispose();
            previews = null;
            base.OnDisable();
        }
    }

    internal class NFLNodeMenu : INodeMenu
    {
        private static readonly string[] CategoryOrder =
            { "Fractal", "Sources", "Filters", "Mixing", "Math" };

        public void Open(GraphEditorWidget host, Vector2 viewPosition, IReadOnlyList<GraphNodeType> types)
        {
            var ordered = new List<GraphNodeType>(types.Count);
            foreach (string category in CategoryOrder)
            {
                if (category == "Math")
                    for (int i = 0; i < types.Count; i++)
                        if (types[i].category == category &&
                            string.Equals(types[i].label, "Formula", StringComparison.OrdinalIgnoreCase))
                            ordered.Add(Copy(types[i]));

                for (int i = 0; i < types.Count; i++)
                {
                    GraphNodeType entry = Copy(types[i]);
                    if (entry.category != category || category == "Math" &&
                        string.Equals(entry.label, "Formula", StringComparison.OrdinalIgnoreCase)) continue;
                    if (category == "Fractal") entry.category = "Fractals";
                    else if (category == "Sources") entry.category = "Basis Sources";
                    entry.label = GetDisplayLabel(entry.label);
                    ordered.Add(entry);
                }
            }
            host.OpenPopupAtMouse(new NFLNodePickerPopup(ordered,
                type => host.CreateNode(type, viewPosition), host.CancelNodeCreation));
        }

        private static GraphNodeType Copy(GraphNodeType entry) => new GraphNodeType
        {
            typeName = entry.typeName,
            label = entry.label,
            category = entry.category
        };

        private static string GetDisplayLabel(string label)
        {
            switch (label)
            {
                case "ValueBasis": return "Value";
                case "GradientBasis": return "Gradient";
                case "GradValBasis": return "Gradient Value";
                case "SimplexBasis": return "Simplex";
                case "CellularBasis": return "Cellular";
                default: return label;
            }
        }
    }

    internal class NFLNodePickerPopup : PopupWindowContent
    {
        private readonly IReadOnlyList<GraphNodeType> entries;
        private readonly List<GraphNodeType> matches = new List<GraphNodeType>();
        private readonly Action<GraphNodeType> choose;
        private readonly Action cancel;
        private string query = string.Empty;
        private Vector2 scroll;
        private int selected;
        private bool focusSearch = true;
        private bool chosen;

        public NFLNodePickerPopup(IReadOnlyList<GraphNodeType> entries,
            Action<GraphNodeType> choose, Action cancel)
        {
            this.entries = entries;
            this.choose = choose;
            this.cancel = cancel;
        }

        public override Vector2 GetWindowSize() => new Vector2(390f, 460f);

        public override void OnGUI(Rect rect)
        {
            Event evt = Event.current;
            if (evt.type == EventType.KeyDown && evt.keyCode == KeyCode.Escape)
            {
                evt.Use();
                editorWindow.Close();
                return;
            }

            GUILayout.BeginHorizontal(EditorStyles.toolbar);
            GUI.SetNextControlName("NFLNodeSearch");
            EditorGUI.BeginChangeCheck();
            query = GUILayout.TextField(query, EditorStyles.toolbarSearchField);
            if (EditorGUI.EndChangeCheck()) { selected = 0; scroll = Vector2.zero; }
            GUILayout.EndHorizontal();
            if (focusSearch && evt.type == EventType.Repaint)
            {
                GUI.FocusControl("NFLNodeSearch");
                focusSearch = false;
            }

            matches.Clear();
            foreach (GraphNodeType entry in entries)
            {
                string text = entry.category + "/" + (entry.label ?? entry.typeName);
                if (text.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                    matches.Add(entry);
            }

            bool searching = !string.IsNullOrEmpty(query);
            if (searching && evt.type == EventType.KeyDown)
            {
                if (matches.Count > 0 && (evt.keyCode == KeyCode.DownArrow || evt.keyCode == KeyCode.UpArrow))
                {
                    selected = (selected + (evt.keyCode == KeyCode.DownArrow ? 1 : matches.Count - 1)) % matches.Count;
                    scroll.y = Mathf.Max(0f, selected * 24f - 240f);
                    evt.Use();
                }
                else if (matches.Count > 0 && evt.keyCode == KeyCode.Return)
                {
                    Select(matches[selected]);
                    evt.Use();
                    return;
                }
            }

            scroll = EditorGUILayout.BeginScrollView(scroll);
            if (searching)
            {
                for (int i = 0; i < matches.Count; i++)
                {
                    GraphNodeType entry = matches[i];
                    Rect row = GUILayoutUtility.GetRect(0f, 24f, GUILayout.ExpandWidth(true));
                    if (i == selected) EditorGUI.DrawRect(row, GUI.skin.settings.selectionColor);
                    string label = string.IsNullOrEmpty(entry.category) ? entry.label :
                        entry.category + "/" + entry.label;
                    GUI.Label(new Rect(row.x + 8f, row.y, row.width - 16f, row.height), label ?? entry.typeName);
                    if (evt.type == EventType.MouseMove && row.Contains(evt.mousePosition)) selected = i;
                    if (evt.type == EventType.MouseDown && evt.button == 0 && row.Contains(evt.mousePosition))
                    {
                        Select(entry);
                        evt.Use();
                        break;
                    }
                }
                if (matches.Count == 0)
                    GUILayout.Label("No matching nodes", EditorStyles.centeredGreyMiniLabel);
                if (evt.type == EventType.MouseMove || evt.type == EventType.KeyDown) editorWindow.Repaint();
            }
            else DrawCategoryGrid();
            EditorGUILayout.EndScrollView();
        }

        private void DrawCategoryGrid()
        {
            int index = 0;
            while (index < entries.Count)
            {
                string category = entries[index].category;
                EditorGUILayout.LabelField(category, EditorStyles.boldLabel);
                while (index < entries.Count && entries[index].category == category)
                {
                    EditorGUILayout.BeginHorizontal();
                    for (int column = 0; column < 3; column++)
                    {
                        if (index < entries.Count && entries[index].category == category)
                        {
                            GraphNodeType entry = entries[index++];
                            if (GUILayout.Button(entry.label, GUILayout.Height(22f)))
                            {
                                Select(entry);
                                Event.current.Use();
                                break;
                            }
                        }
                        else GUILayout.Label(string.Empty, GUILayout.ExpandWidth(true));
                    }
                    EditorGUILayout.EndHorizontal();
                    if (chosen) return;
                }
                EditorGUILayout.Space(2f);
            }
        }

        private void Select(GraphNodeType entry)
        {
            chosen = true;
            choose?.Invoke(entry);
            editorWindow.Close();
        }

        public override void OnClose()
        {
            if (!chosen) cancel?.Invoke();
        }
    }

    internal class NoiseGraphVisuals : IGraphViewVisuals, IGraphBodyPortLayout,
        IInspectorNodePropertySource, IDisposable
    {
        private readonly IGraphViewVisuals inner;
        private readonly NodeGraphView view;
        private readonly NoisePreviewCache previews;
        private readonly NFLGraph graph;
        private int lastBackgroundNode = -1;

        public NoiseGraphVisuals(IGraphViewVisuals inner, NodeGraphView view,
            NoisePreviewCache previews, NFLGraph graph)
        {
            this.inner = inner;
            this.view = view;
            this.previews = previews;
            this.graph = graph;
            view.NodeDoubleClicked += ActivateBackgroundNode;
        }

        private void ActivateBackgroundNode(int index)
        {
            if (graph == null || index < 0 || index >= graph.NodeCount) return;
            lastBackgroundNode = index;
        }

        public void DrawBackground(Rect canvas)
        {
            inner.DrawBackground(canvas);
            if (graph == null) return;
            Color minorGrid = graph.gridColor;
            Color majorGrid = graph.gridMajorColor;
            minorGrid.a *= graph.gridOpacity;
            majorGrid.a *= graph.gridOpacity;
            view.GridColor = minorGrid;
            view.GridMajorColor = majorGrid;
            view.GridSpacing = graph.gridSpacing;
            view.GridLineWidth = graph.gridLineWidth;
            view.GridMajorEvery = graph.gridMajorEvery;

            if (Event.current.type != EventType.Repaint) return;
            previews.SyncGradientLut(graph);
            if (!graph.useBackgroundPreview || lastBackgroundNode < 0) return;
            previews.DrawBackgroundPreview(lastBackgroundNode, canvas, view, graph);
        }

        public float GetNodeBodyHeight(IGraphNodeData node, int index) =>
            inner.GetNodeBodyHeight(node, index);

        public void DrawNodeBody(IGraphNodeData node, int index, Rect bodyRect) =>
            inner.DrawNodeBody(node, index, bodyRect);

        public Color GetConnectionColor(GraphConnection connection, bool unresolved) =>
            inner.GetConnectionColor(connection, unresolved);

        public bool TryGetPortRow(IGraphNodeData node, int index, Port port, out float offsetY)
        {
            if (inner is IGraphBodyPortLayout layout)
                return layout.TryGetPortRow(node, index, port, out offsetY);
            offsetY = 0f;
            return false;
        }

        public SerializedProperty GetNodeBodyRoot(int index) =>
            ((IInspectorNodePropertySource)inner).GetNodeBodyRoot(index);

        public void DrawNodeProperty(Rect rect, SerializedProperty property, IGraphNodeData node,
            int index) => ((IInspectorNodePropertySource)inner).DrawNodeProperty(rect, property, node, index);

        public void CommitNodeBody(int index) =>
            ((IInspectorNodePropertySource)inner).CommitNodeBody(index);

        public void Dispose()
        {
            view.NodeDoubleClicked -= ActivateBackgroundNode;
            (inner as IDisposable)?.Dispose();
        }
    }

    internal class NoiseGraphDrawerFactory : InspectorNodeDrawerFactory
    {
        internal const int PreviewSize = 144;
        private readonly NoisePreviewCache previews;

        public NoiseGraphDrawerFactory(NoisePreviewCache previews)
        {
            this.previews = previews;
            Settings.Width = 160f;
        }

        public override INodeDrawer Create(NodeGraphView owner, IGraphNodeData node, int index,
            IReadOnlyList<PortState> ports, IGraphViewVisuals visuals)
        {
            InspectorNodeDrawer drawer = new NoiseGraphNodeDrawer(owner, node, index, ports,
                visuals, Settings, previews);
            if (index == 0) previews.Prepare(owner.Graph as NFLGraph);
            drawer.BeforePropertiesHeight = PreviewSize;
            ConfigureDrawer?.Invoke(drawer);
            return drawer;
        }
    }

    internal class NoiseGraphNodeDrawer : InspectorNodeDrawer
    {
        private readonly NoisePreviewCache previews;
        private readonly NodeGraphView owner;
        private readonly int nodeIndex;

        public NoiseGraphNodeDrawer(NodeGraphView owner, IGraphNodeData node, int index,
            IReadOnlyList<PortState> ports, IGraphViewVisuals visuals, NodeDrawerSettings settings,
            NoisePreviewCache previews)
            : base(owner, node, index, ports, visuals, settings)
        {
            this.previews = previews;
            this.owner = owner;
            this.nodeIndex = index;
            BeforePropertiesHeight = NoiseGraphDrawerFactory.PreviewSize;
            if (node.model is NFLGraphNodes.CellularBasisNode) HideProperty("interp");
            NodeBodyChanged = InvalidateGraphPreview;
        }

        protected override void DrawBody(NodeGraphView graph, IGraphViewVisuals visuals, Rect body)
        {
            base.DrawBody(graph, visuals, body);
            if (Event.current.type != EventType.Repaint) return;
            bool previousEnabled = GUI.enabled;
            Color previousColor = GUI.color;
            try
            {
                GUI.enabled = true;
                GUI.color = Color.white;
                previews.DrawPreview(nodeIndex, new Rect(body.x, body.y, body.width,
                    NoiseGraphDrawerFactory.PreviewSize));
            }
            finally
            {
                GUI.enabled = previousEnabled;
                GUI.color = previousColor;
            }
        }

        protected void InvalidateGraphPreview()
        {
            previews.Invalidate(owner.Graph as NFLGraph);
            owner.InvalidateNodeBodyCaptures();
        }
    }

    internal class NoisePreviewCache : IDisposable
    {
        private const int PreviewSize = 144;
        private const int PreviewThreadsX = 8;
        private const int PreviewThreadsY = 8;
        private const int PreviewDimension = 3;
        private const float PreviewScale = 4f;
        private const float PreviewSlice = 0f;
        private const int GradientLutSize = 512;
        private RenderTexture[] previewTextures;
        private RenderTexture backgroundTexture;
        private bool[] previewDirty;
        private NFLGraphRegisterGpuProgram program;
        private NFLGraph preparedGraph;
        private ComputeShader previewShader;
        private Texture2D gradientLutTexture;
        private readonly Action requestRepaint;
        private int outputCount;
        private NFLGraph pendingGraph;
        private bool startupRefreshScheduled;
        private bool backgroundStateCached;
        private int backgroundProgramIndex;
        private int backgroundWidth;
        private int backgroundHeight;
        private int backgroundGradientHash;
        private int gradientLutHash = int.MinValue;
        private Vector2 backgroundViewportSize;
        private Vector2 backgroundPan;
        private float backgroundZoom;
        private float backgroundRenderScale;
        private float backgroundOpacity;

        public NoisePreviewCache(Action requestRepaint)
        {
            this.requestRepaint = requestRepaint;
        }

        public void Dispose()
        {
            EditorApplication.delayCall -= RefreshAfterStartupDraw;
            pendingGraph = null;
            program?.Dispose();
            program = null;
            preparedGraph = null;
            ReleasePreviewTextures();
            ReleaseBackgroundTexture();
            if (gradientLutTexture != null)
            {
                UnityEngine.Object.DestroyImmediate(gradientLutTexture);
                gradientLutTexture = null;
            }
        }

        private void ReleasePreviewTextures()
        {
            if (previewTextures != null)
            {
                foreach (RenderTexture texture in previewTextures)
                {
                    if (texture == null) continue;
                    texture.Release();
                    UnityEngine.Object.DestroyImmediate(texture);
                }
                previewTextures = null;
            }
            previewDirty = null;
        }

        public void Prepare(NFLGraph graph)
        {
            pendingGraph = null;
            program?.Dispose();
            program = null;
            outputCount = 0;
            ReleasePreviewTextures();
            backgroundStateCached = false;
            if (graph == null) return;

            NFLGraphRegisterBytecode bytecode = NFLGraphRegisterCompiler.Compile(graph);
            preparedGraph = graph;
            outputCount = bytecode.ProgramCount;
            if (outputCount == 0) return;
            program = new NFLGraphRegisterGpuProgram(bytecode);
            previewTextures = new RenderTexture[outputCount];
            previewDirty = new bool[outputCount];
            for (int i = 0; i < outputCount; i++) previewDirty[i] = true;
        }

        public void Invalidate(NFLGraph graph) => pendingGraph = graph;

        public void DrawPreview(int outputIndex, Rect rect)
        {
            RenderTexture texture = GetPreviewTexture(outputIndex);
            if (texture == null) return;
            GUI.DrawTexture(rect, texture, ScaleMode.ScaleToFit, false);
        }

        public void DrawBackgroundPreview(int outputIndex, Rect viewport, NodeGraphView view,
            NFLGraph graph)
        {
            if (graph == null || !EnsureReady() || outputIndex < 0 || outputIndex >= outputCount) return;
            float pixelsPerPoint = EditorGUIUtility.pixelsPerPoint;
            float renderScale = Mathf.Clamp01(graph.backgroundPreviewRenderScale);
            int width = Mathf.Clamp(Mathf.RoundToInt(viewport.width * pixelsPerPoint * renderScale),
                1, SystemInfo.maxTextureSize);
            int height = Mathf.Clamp(Mathf.RoundToInt(viewport.height * pixelsPerPoint * renderScale),
                1, SystemInfo.maxTextureSize);
            EnsureBackgroundTexture(width, height);
            if (backgroundTexture == null || !backgroundTexture.IsCreated()) return;

            int lutHash = UpdateGradientLut(graph);
            bool changed = !backgroundStateCached || backgroundProgramIndex != outputIndex ||
                backgroundWidth != width || backgroundHeight != height ||
                backgroundViewportSize.x != viewport.width || backgroundViewportSize.y != viewport.height ||
                backgroundPan.x != view.Pan.x || backgroundPan.y != view.Pan.y ||
                backgroundZoom != view.Zoom || backgroundRenderScale != renderScale ||
                backgroundOpacity != graph.backgroundOpacity || backgroundGradientHash != lutHash;
            if (changed)
            {
                DispatchBackground(outputIndex, width, height, viewport.size, view, graph);
                backgroundProgramIndex = outputIndex;
                backgroundWidth = width;
                backgroundHeight = height;
                backgroundViewportSize = viewport.size;
                backgroundPan = view.Pan;
                backgroundZoom = view.Zoom;
                backgroundRenderScale = renderScale;
                backgroundOpacity = graph.backgroundOpacity;
                backgroundGradientHash = lutHash;
                backgroundStateCached = true;
            }
            GUI.DrawTexture(viewport, backgroundTexture, ScaleMode.StretchToFill, true);
        }

        private RenderTexture GetPreviewTexture(int outputIndex)
        {
            if (!EnsureReady() || outputIndex < 0 || outputIndex >= outputCount || previewTextures == null)
                return null;
            RenderTexture texture = previewTextures[outputIndex];
            if (texture == null)
            {
                texture = new RenderTexture(PreviewSize, PreviewSize, 0,
                    RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear)
                {
                    enableRandomWrite = true,
                    wrapMode = TextureWrapMode.Repeat,
                    hideFlags = HideFlags.HideAndDontSave,
                    name = "NoiseFlow Node Preview " + outputIndex
                };
                previewTextures[outputIndex] = texture;
            }
            if (!texture.IsCreated() && !texture.Create()) return null;
            if (previewDirty[outputIndex]) DispatchPreview(outputIndex);
            return texture;
        }

        private bool EnsureReady()
        {
            if (!startupRefreshScheduled)
            {
                startupRefreshScheduled = true;
                EditorApplication.delayCall += RefreshAfterStartupDraw;
            }
            if (pendingGraph != null) Prepare(pendingGraph);
            if (program == null || outputCount == 0 || !SystemInfo.supportsComputeShaders) return false;
            if (previewShader == null)
                previewShader = Resources.Load<ComputeShader>("wfNoiseFlow/NoiseFlowRegisterPreview");
            return previewShader != null;
        }

        private void EnsureBackgroundTexture(int width, int height)
        {
            if (backgroundTexture != null && backgroundTexture.width == width &&
                backgroundTexture.height == height && backgroundTexture.IsCreated()) return;
            ReleaseBackgroundTexture();
            backgroundTexture = new RenderTexture(width, height, 0,
                RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear)
            {
                enableRandomWrite = true,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave,
                name = "NoiseFlow Graph Background"
            };
            backgroundTexture.Create();
            backgroundStateCached = false;
        }

        private void ReleaseBackgroundTexture()
        {
            if (backgroundTexture == null) return;
            backgroundTexture.Release();
            UnityEngine.Object.DestroyImmediate(backgroundTexture);
            backgroundTexture = null;
        }

        private int UpdateGradientLut(NFLGraph graph)
        {
            int hash = GradientSettingsHash(graph);
            if (gradientLutTexture == null)
            {
                gradientLutTexture = new Texture2D(GradientLutSize, 1, TextureFormat.RGBA32,
                    false, true)
                {
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp,
                    hideFlags = HideFlags.HideAndDontSave,
                    name = "NoiseFlow Gradient LUT"
                };
                gradientLutHash = int.MinValue;
            }
            if (gradientLutHash == hash) return hash;

            var pixels = new Color[GradientLutSize];
            for (int i = 0; i < pixels.Length; i++)
            {
                float t = i / (float)(pixels.Length - 1);
                pixels[i] = graph.useGradientLUT && graph.gradientLut != null
                    ? graph.gradientLut.Evaluate(t) : new Color(t, t, t, 1f);
            }
            if (graph.showOutOfBounds)
            {
                pixels[0] = graph.outOfBoundsNegative;
                pixels[pixels.Length - 1] = graph.outOfBoundsPositive;
            }
            gradientLutTexture.SetPixels(pixels);
            gradientLutTexture.Apply(false, false);
            gradientLutHash = hash;
            backgroundStateCached = false;
            if (previewDirty != null)
                for (int i = 0; i < previewDirty.Length; i++) previewDirty[i] = true;
            return hash;
        }

        public void SyncGradientLut(NFLGraph graph)
        {
            if (graph != null) UpdateGradientLut(graph);
        }

        private static int GradientSettingsHash(NFLGraph graph)
        {
            unchecked
            {
                int hash = graph.useGradientLUT ? 1 : 0;
                hash = hash * 397 ^ (graph.showOutOfBounds ? 1 : 0);
                hash = hash * 397 ^ graph.outOfBoundsNegative.GetHashCode();
                hash = hash * 397 ^ graph.outOfBoundsPositive.GetHashCode();
                if (graph.gradientLut == null) return hash;
                GradientColorKey[] colorKeys = graph.gradientLut.colorKeys;
                for (int i = 0; i < colorKeys.Length; i++)
                {
                    hash = hash * 397 ^ colorKeys[i].color.GetHashCode();
                    hash = hash * 397 ^ colorKeys[i].time.GetHashCode();
                }
                GradientAlphaKey[] alphaKeys = graph.gradientLut.alphaKeys;
                for (int i = 0; i < alphaKeys.Length; i++)
                {
                    hash = hash * 397 ^ alphaKeys[i].alpha.GetHashCode();
                    hash = hash * 397 ^ alphaKeys[i].time.GetHashCode();
                }
                return hash;
            }
        }

        private void DispatchBackground(int outputIndex, int width, int height,
            Vector2 viewportSize, NodeGraphView view, NFLGraph graph)
        {
            int kernel = previewShader.FindKernel("PreviewBackground");
            program.Bind(previewShader, kernel, width * height);
            previewShader.SetTexture(kernel, "_BackgroundTexture", backgroundTexture);
            previewShader.SetTexture(kernel, "_GradientLUT", gradientLutTexture);
            previewShader.SetInt("_ProgramIndex", outputIndex);
            previewShader.SetInt("_BackgroundWidth", width);
            previewShader.SetInt("_BackgroundHeight", height);
            previewShader.SetVector("_BackgroundViewportSize",
                new Vector4(viewportSize.x, viewportSize.y, 0f, 0f));
            previewShader.SetVector("_BackgroundPan", new Vector4(view.Pan.x, view.Pan.y, 0f, 0f));
            previewShader.SetFloat("_BackgroundZoom", view.Zoom);
            previewShader.SetFloat("_BackgroundDomainScale", PreviewScale * 2f / PreviewSize);
            previewShader.SetFloat("_BackgroundOpacity", graph.backgroundOpacity);
            previewShader.SetFloat("_PreviewSlice", PreviewSlice);
            previewShader.SetInt("_CoordinateDimension", PreviewDimension);
            previewShader.Dispatch(kernel,
                (width + PreviewThreadsX - 1) / PreviewThreadsX,
                (height + PreviewThreadsY - 1) / PreviewThreadsY, 1);
        }

        private void RefreshAfterStartupDraw()
        {
            backgroundStateCached = false;
            if (previewDirty == null) return;
            for (int i = 0; i < previewDirty.Length; i++) previewDirty[i] = true;
            requestRepaint?.Invoke();
        }

        private void DispatchPreview(int outputIndex)
        {
            if (previewTextures[outputIndex] == null || !previewTextures[outputIndex].IsCreated()) return;
            if (preparedGraph != null) UpdateGradientLut(preparedGraph);
            int kernel = previewShader.FindKernel("PreviewGraph");
            program.Bind(previewShader, kernel, PreviewSize * PreviewSize);
            previewShader.SetTexture(kernel, "_GradientLUT", gradientLutTexture);
            previewShader.SetInt("_ProgramIndex", outputIndex);
            previewShader.SetInt("_PreviewSize", PreviewSize);
            previewShader.SetInt("_CoordinateDimension", PreviewDimension);
            previewShader.SetFloat("_PreviewScale", PreviewScale);
            previewShader.SetFloat("_PreviewSlice", PreviewSlice);
            previewShader.SetTexture(kernel, "_PreviewTexture", previewTextures[outputIndex]);
            previewShader.Dispatch(kernel,
                (PreviewSize + PreviewThreadsX - 1) / PreviewThreadsX,
                (PreviewSize + PreviewThreadsY - 1) / PreviewThreadsY, 1);
            previewDirty[outputIndex] = false;
        }
    }

    [CustomEditor(typeof(NFLGraph))]
    public class NFLGraphAssetInspector : SerializableGraphAssetInspector
    {
        protected override string EditGraphButtonText => "Open Noise Graph";

        protected override void OpenGraph()
        {
            if (target is NFLGraph graph && graph != null) NFLGraphWindow.Open(graph);
        }
    }

    public static class NFLGraphAssetOpen
    {
        [OnOpenAsset]
        public static bool OpenAsset(int instanceID, int line)
        {
            var asset = EditorUtility.InstanceIDToObject(instanceID) as NFLGraph;
            if (asset == null) return false;
            NFLGraphWindow.Open(asset);
            return true;
        }
    }
}
