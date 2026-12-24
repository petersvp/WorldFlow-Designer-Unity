using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Callbacks;
using UnityEngine;
using PiDev.NodeGraph;
using PiDev.NodeGraph.Editor;
using PiDev.NodeGraph.Editor.Views;
using PiDev.NodeGraph.Views;
using PiDev.WorldFlow.Noise;
using PiDev.WorldFlow.Noise.Graph;

namespace PiDev.WorldFlow.Noise.Graph.Editor
{
    public class NFLGraphWindow : SerializableGraphWindow
    {
        private NoisePreviewCache previews;
        private NFLGraph activeGraph;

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
            CreateNoiseVisuals(graph, view);

        protected override NodeInspectorBinding GetNodeInspectorBinding(INodeGraph graph, int index)
        {
            NodeInspectorBinding binding = base.GetNodeInspectorBinding(graph, index);
            NFLGraph noiseGraph = graph as NFLGraph;
            if (binding == null || noiseGraph == null ||
                !(graph.GetNode(index)?.model is NFLGraphNodes.NFLGraphNode model)) return binding;

            bool wasExposed = model.exposeResult;
            Action existingChanged = binding.Changed;
            binding.Changed = () =>
            {
                existingChanged?.Invoke();
                if (model.exposeResult == wasExposed) return;
                wasExposed = model.exposeResult;
                NFLGraphResultAssetSync.Synchronize(noiseGraph);
            };
            return binding;
        }

        private IGraphViewVisuals CreateNoiseVisuals(INodeGraph graph, NodeGraphView view)
        {
            activeGraph = graph as NFLGraph;
            return new NoiseGraphVisuals(base.CreateVisuals(graph, view), view, previews, activeGraph);
        }

        [MenuItem("Window/WorldFlow/Noise Graph")]
        public static void OpenWindow() => GetWindow<NFLGraphWindow>(typeof(SceneView)).Show();

        public static void Open(NFLGraph asset) =>
            GetWindow<NFLGraphWindow>(typeof(SceneView)).OpenGraph(asset);

        public static void InvalidatePreviews(NFLGraph graph)
        {
            if (graph == null) return;
            graph.InvalidateExposedResultPrograms();
            foreach (NFLGraphWindow window in Resources.FindObjectsOfTypeAll<NFLGraphWindow>())
            {
                if (window == null || window.activeGraph != graph || window.previews == null) continue;
                window.previews.InvalidateAll(graph, "Graph asset inspector changed");
                window.Repaint();
            }
        }

        protected new void OnDisable()
        {
            previews?.Dispose();
            previews = null;
            activeGraph = null;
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
            if (index == 0)
            {
                NFLGraph graph = owner.Graph as NFLGraph;
                if (graph != null)
                {
                    if (graph.SynchronizeVariablesFromNodes()) EditorUtility.SetDirty(graph);
                }
                previews.Prepare(graph);
            }
            drawer.BeforePropertiesHeight = node.model is NFLGraphNodes.VariableNode ? 0f : PreviewSize;
            ConfigureDrawer?.Invoke(drawer);
            return drawer;
        }
    }

    internal class NoiseGraphNodeDrawer : InspectorNodeDrawer
    {
        private readonly NoisePreviewCache previews;
        private readonly NodeGraphView owner;
        private readonly int nodeIndex;
        private readonly bool drawNodePreview;

        public NoiseGraphNodeDrawer(NodeGraphView owner, IGraphNodeData node, int index,
            IReadOnlyList<PortState> ports, IGraphViewVisuals visuals, NodeDrawerSettings settings,
            NoisePreviewCache previews)
            : base(owner, node, index, ports, visuals, settings)
        {
            this.previews = previews;
            this.owner = owner;
            this.nodeIndex = index;
            drawNodePreview = !(node.model is NFLGraphNodes.VariableNode);
            HideProperty("exposeResult");
            if (node.model is NFLGraphNodes.CellularBasisNode) HideProperty("interp");
            if (node.model is NFLGraphNodes.VariableNode)
            {
                SetPropertyDrawer("variableName", DrawVariableName,
                    _ => EditorGUIUtility.singleLineHeight * 2f + 2f);
            }
            NodeBodyChanged = InvalidateGraphPreview;
        }

        protected override void DrawBody(NodeGraphView graph, IGraphViewVisuals visuals, Rect body)
        {
            base.DrawBody(graph, visuals, body);
            if (Event.current.type != EventType.Repaint || !drawNodePreview) return;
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
            NFLGraph graph = owner.Graph as NFLGraph;
            if (graph == null) return;
            bool variablesChanged = owner.Graph.GetNode(nodeIndex)?.model is NFLGraphNodes.VariableNode &&
                graph.SynchronizeVariablesFromNodes();
            if (variablesChanged) EditorUtility.SetDirty(graph);
            if (variablesChanged)
            {
                graph.InvalidateExposedResultPrograms();
                previews.InvalidateAll(graph, "Variable definitions changed");
            }
            else
            {
                graph.InvalidateExposedResultPrograms();
                previews.InvalidateNode(graph, nodeIndex, "Node properties changed");
            }
        }

        private void DrawVariableName(Rect rect, SerializedProperty property)
        {
            NFLGraph graph = owner.Graph as NFLGraph;
            var names = new List<string>();
            if (graph != null && graph.variables != null)
                foreach (NFLGraphVariable variable in graph.variables)
                    if (variable != null && !string.IsNullOrWhiteSpace(variable.name) &&
                        !names.Exists(name => string.Equals(name, variable.name,
                            StringComparison.OrdinalIgnoreCase))) names.Add(variable.name);
            names.Sort(StringComparer.OrdinalIgnoreCase);
            int selected = names.FindIndex(name => string.Equals(name, property.stringValue,
                StringComparison.OrdinalIgnoreCase));
            float lineHeight = EditorGUIUtility.singleLineHeight;
            Rect popupRect = new Rect(rect.x, rect.y, rect.width, lineHeight);
            Rect nameRect = new Rect(rect.x, rect.y + lineHeight + 2f, rect.width, lineHeight);
            string selectedName = selected >= 0 ? names[selected] : "Select variable";
            using (new EditorGUI.DisabledScope(names.Count == 0))
            {
                if (EditorGUI.DropdownButton(popupRect, new GUIContent(selectedName),
                    FocusType.Keyboard, EditorStyles.popup))
                {
                    Vector2 mouseScreenPosition = owner.MouseScreenPosition;
                    SerializedObject serializedObject = property.serializedObject;
                    string propertyPath = property.propertyPath;
                    var menu = new GenericMenu();
                    foreach (string name in names)
                    {
                        string variableName = name;
                        bool isSelected = string.Equals(variableName, property.stringValue,
                            StringComparison.OrdinalIgnoreCase);
                        menu.AddItem(new GUIContent(variableName), isSelected, () =>
                        {
                            serializedObject.Update();
                            SerializedProperty target = serializedObject.FindProperty(propertyPath);
                            if (target == null) return;
                            target.stringValue = variableName;
                            serializedObject.ApplyModifiedProperties();
                            InvalidateGraphPreview();
                            owner.RefreshNodeAndDownstream(nodeIndex);
                            EditorWindow focused = EditorWindow.focusedWindow;
                            if (focused != null) focused.Repaint();
                        });
                    }
                    owner.QueuePopupAtScreenPosition?.Invoke(menu, mouseScreenPosition);
                }
            }
            GUI.SetNextControlName("NFLVariableName_" + nodeIndex);
            property.stringValue = EditorGUI.DelayedTextField(nameRect, property.stringValue);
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
        private string[] previewDirtyReasons;
        private NFLGraphRegisterGpuProgram program;
        private NFLGraph preparedGraph;
        private ComputeShader previewShader;
        private Texture2D gradientLutTexture;
        private readonly Action requestRepaint;
        private int outputCount;
        private int preparedStructureSignature;
        private NFLGraph pendingGraph;
        private readonly HashSet<int> pendingDirtyOutputs = new HashSet<int>();
        private bool pendingInvalidateAll;
        private string pendingInvalidationReason;
        private int lastBackgroundProgramIndex = -1;
        private bool startupRefreshScheduled;
        private bool backgroundStateCached;
        private bool backgroundReducedForDrag;
        private bool backgroundDispatchFailed;
        private double lastFullBackgroundRenderMilliseconds;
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
            pendingDirtyOutputs.Clear();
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
            previewDirtyReasons = null;
        }

        public void Prepare(NFLGraph graph)
        {
            if (graph != null && preparedGraph == graph &&
                preparedStructureSignature == GetGraphStructureSignature(graph))
            {
                Debug.Log($"[NoiseFlow Preview] Skipped graph rebuild for '{graph.name}'; " +
                    "node and connection structure is unchanged.", graph);
                return;
            }
            pendingGraph = null;
            pendingDirtyOutputs.Clear();
            pendingInvalidateAll = false;
            pendingInvalidationReason = null;
            Prepare(graph, true, null, "Graph view rebuilt");
        }

        private void Prepare(NFLGraph graph, bool invalidateAll, ICollection<int> dirtyOutputs,
            string reason)
        {
            double compileStart = EditorApplication.timeSinceStartup;
            if (graph == null)
            {
                program?.Dispose();
                program = null;
                preparedGraph = null;
                outputCount = 0;
                ReleasePreviewTextures();
                backgroundStateCached = false;
                return;
            }
            bool canReusePreviews = preparedGraph == graph && previewTextures != null;
            NFLGraphRegisterBytecode bytecode = NFLGraphRegisterCompiler.Compile(graph);
            if (canReusePreviews)
                canReusePreviews = previewTextures.Length == bytecode.ProgramCount;
            program?.Dispose();
            program = null;
            preparedGraph = graph;
            outputCount = bytecode.ProgramCount;
            preparedStructureSignature = GetGraphStructureSignature(graph);

            if (!canReusePreviews)
            {
                ReleasePreviewTextures();
                previewTextures = new RenderTexture[outputCount];
                previewDirty = new bool[outputCount];
                previewDirtyReasons = new string[outputCount];
                invalidateAll = true;
            }
            if (previewDirtyReasons == null || previewDirtyReasons.Length != outputCount)
                previewDirtyReasons = new string[outputCount];

            if (invalidateAll)
            {
                for (int i = 0; i < outputCount; i++)
                {
                    previewDirty[i] = true;
                    previewDirtyReasons[i] = reason;
                }
                backgroundStateCached = false;
            }
            else if (dirtyOutputs != null)
            {
                foreach (int outputIndex in dirtyOutputs)
                {
                    if (outputIndex < 0 || outputIndex >= outputCount) continue;
                    previewDirty[outputIndex] = true;
                    previewDirtyReasons[outputIndex] = reason;
                    if (outputIndex == lastBackgroundProgramIndex) backgroundStateCached = false;
                }
            }
            if (outputCount == 0)
            {
                Debug.Log($"[NoiseFlow Preview] Compiled 0 outputs for '{graph.name}' " +
                    $"in {(EditorApplication.timeSinceStartup - compileStart) * 1000.0:F2} ms.", graph);
                return;
            }
            program = new NFLGraphRegisterGpuProgram(bytecode);
            Debug.Log($"[NoiseFlow Preview] Recompiled {graph.NodeCount} graph nodes into {outputCount} " +
                $"output programs in {(EditorApplication.timeSinceStartup - compileStart) * 1000.0:F2} ms; " +
                $"preview outputs scheduled: {FormatNodeIndices(previewDirty)}; background " +
                $"{(backgroundStateCached ? "kept" : "invalidated")}. Reason: {reason}.", graph);
        }

        public void Invalidate(NFLGraph graph) => InvalidateAll(graph, "Unspecified graph invalidation");

        public void InvalidateAll(NFLGraph graph, string reason)
        {
            if (graph == null) return;
            pendingGraph = graph;
            pendingInvalidateAll = true;
            pendingDirtyOutputs.Clear();
            pendingInvalidationReason = reason;
            Debug.Log($"[NoiseFlow Preview] Invalidation scheduled for all {graph.NodeCount} outputs; " +
                $"background will refresh. Reason: {reason}.", graph);
        }

        public void InvalidateNode(NFLGraph graph, int changedNodeIndex, string reason,
            bool invalidateAll = false)
        {
            if (graph == null) return;
            if (invalidateAll)
            {
                InvalidateAll(graph, reason);
                return;
            }
            if (pendingGraph != null && pendingGraph != graph)
            {
                InvalidateAll(graph, "Graph target changed before pending invalidation was processed");
                return;
            }
            pendingGraph = graph;
            if (pendingInvalidateAll) return;

            var downstreamByNode = new Dictionary<int, List<int>>();
            IList<GraphConnection> connections = graph.Connections;
            if (connections != null)
                foreach (GraphConnection connection in connections)
                {
                    if (connection == null || connection.sourceNode < 0 ||
                        connection.sourceNode >= graph.NodeCount || connection.targetNode < 0 ||
                        connection.targetNode >= graph.NodeCount) continue;
                    if (!downstreamByNode.TryGetValue(connection.sourceNode, out List<int> targets))
                    {
                        targets = new List<int>();
                        downstreamByNode.Add(connection.sourceNode, targets);
                    }
                    targets.Add(connection.targetNode);
                }

            var affected = new HashSet<int>();
            var queue = new Queue<int>();
            if (changedNodeIndex >= 0 && changedNodeIndex < graph.NodeCount)
                queue.Enqueue(changedNodeIndex);
            while (queue.Count > 0)
            {
                int current = queue.Dequeue();
                if (!affected.Add(current)) continue;
                if (!downstreamByNode.TryGetValue(current, out List<int> targets)) continue;
                foreach (int target in targets)
                    if (!affected.Contains(target)) queue.Enqueue(target);
            }
            foreach (int outputIndex in affected) pendingDirtyOutputs.Add(outputIndex);
            pendingInvalidationReason = $"Node {FormatNodeLabel(graph, changedNodeIndex)} changed: {reason}";
            Debug.Log($"[NoiseFlow Preview] Invalidation scheduled from node " +
                $"{FormatNodeLabel(graph, changedNodeIndex)}; affected output programs: " +
                $"{FormatNodeIndices(affected, graph)}; background " +
                $"{(affected.Contains(lastBackgroundProgramIndex) ? "will refresh" : "will be kept")}. " +
                $"Reason: {reason}.", graph);
        }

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
            lastBackgroundProgramIndex = outputIndex;
            float pixelsPerPoint = EditorGUIUtility.pixelsPerPoint;
            float renderScale = Mathf.Clamp01(graph.backgroundPreviewRenderScale);
            int width = Mathf.Clamp(Mathf.RoundToInt(viewport.width * pixelsPerPoint * renderScale),
                1, SystemInfo.maxTextureSize);
            int height = Mathf.Clamp(Mathf.RoundToInt(viewport.height * pixelsPerPoint * renderScale),
                1, SystemInfo.maxTextureSize);
            bool reducedForDrag = GUIUtility.hotControl != 0 &&
                lastFullBackgroundRenderMilliseconds > 16.0;
            if (reducedForDrag)
            {
                width = Mathf.Max(1, width / 2);
                height = Mathf.Max(1, height / 2);
            }

            int lutHash = UpdateGradientLut(graph);
            bool changed = !backgroundStateCached || backgroundProgramIndex != outputIndex ||
                backgroundTexture == null || !backgroundTexture.IsCreated() ||
                backgroundWidth != width || backgroundHeight != height ||
                backgroundViewportSize.x != viewport.width || backgroundViewportSize.y != viewport.height ||
                backgroundPan.x != view.Pan.x || backgroundPan.y != view.Pan.y ||
                backgroundZoom != view.Zoom || backgroundRenderScale != renderScale ||
                backgroundOpacity != graph.backgroundOpacity || backgroundGradientHash != lutHash ||
                backgroundReducedForDrag != reducedForDrag;
            if (!changed)
            {
                if (backgroundDispatchFailed) return;
                GUI.DrawTexture(viewport, backgroundTexture, ScaleMode.StretchToFill, true);
                return;
            }

            backgroundDispatchFailed = false;
            EnsureBackgroundTexture(width, height);
            if (backgroundTexture == null || !backgroundTexture.IsCreated()) return;
            double startTime = EditorApplication.timeSinceStartup;
            try
            {
                DispatchBackground(outputIndex, width, height, viewport.size, view, graph);
                if (!reducedForDrag)
                    lastFullBackgroundRenderMilliseconds =
                        (EditorApplication.timeSinceStartup - startTime) * 1000.0;
            }
            catch (ArgumentException exception)
            {
                Debug.LogWarning($"[NoiseFlow Preview] Background program " +
                    $"{FormatNodeLabel(graph, outputIndex)} failed at {width}x{height}: " +
                    $"{exception.Message} Retrying once at 50%.", graph);
                int retryWidth = Mathf.Max(1, width / 2);
                int retryHeight = Mathf.Max(1, height / 2);
                EnsureBackgroundTexture(retryWidth, retryHeight);
                if (backgroundTexture == null || !backgroundTexture.IsCreated())
                {
                    CacheBackgroundState(outputIndex, width, height, viewport, view,
                        renderScale, reducedForDrag, lutHash, graph.backgroundOpacity);
                    backgroundDispatchFailed = true;
                    return;
                }
                try
                {
                    DispatchBackground(outputIndex, retryWidth, retryHeight, viewport.size, view, graph);
                }
                catch (ArgumentException retryException)
                {
                    Debug.LogError($"[NoiseFlow Preview] Background program " +
                        $"{FormatNodeLabel(graph, outputIndex)} failed its 50% retry at " +
                        $"{retryWidth}x{retryHeight}: {retryException.Message} Background rendering " +
                        "is suppressed until the request changes.", graph);
                    CacheBackgroundState(outputIndex, width, height, viewport, view,
                        renderScale, reducedForDrag, lutHash, graph.backgroundOpacity);
                    backgroundDispatchFailed = true;
                    return;
                }
            }
            CacheBackgroundState(outputIndex, width, height, viewport, view,
                renderScale, reducedForDrag, lutHash, graph.backgroundOpacity);
            GUI.DrawTexture(viewport, backgroundTexture, ScaleMode.StretchToFill, true);
        }

        private void CacheBackgroundState(int outputIndex, int width, int height, Rect viewport,
            NodeGraphView view, float renderScale, bool reducedForDrag, int lutHash, float opacity)
        {
            backgroundProgramIndex = outputIndex;
            backgroundWidth = width;
            backgroundHeight = height;
            backgroundViewportSize = viewport.size;
            backgroundPan = view.Pan;
            backgroundZoom = view.Zoom;
            backgroundRenderScale = renderScale;
            backgroundOpacity = opacity;
            backgroundGradientHash = lutHash;
            backgroundReducedForDrag = reducedForDrag;
            backgroundStateCached = true;
        }

        private string FormatNodeIndices(bool[] dirty)
        {
            var labels = new List<string>();
            if (preparedGraph != null && dirty != null)
                for (int i = 0; i < dirty.Length; i++)
                    if (dirty[i]) labels.Add(FormatNodeLabel(preparedGraph, i));
            return labels.Count == 0 ? "none" : string.Join(", ", labels.ToArray());
        }

        private static string FormatNodeIndices(IEnumerable<int> indices, NFLGraph graph)
        {
            var labels = new List<string>();
            foreach (int index in indices) labels.Add(FormatNodeLabel(graph, index));
            labels.Sort(StringComparer.Ordinal);
            return labels.Count == 0 ? "none" : string.Join(", ", labels.ToArray());
        }

        private static string FormatNodeLabel(NFLGraph graph, int index)
        {
            if (graph == null || index < 0 || index >= graph.NodeCount) return index + ": <invalid>";
            object model = graph.GetNode(index)?.model;
            return index + ": " + (model == null ? "<missing>" : model.GetType().Name);
        }

        private static int GetGraphStructureSignature(NFLGraph graph)
        {
            unchecked
            {
                int hash = graph.NodeCount;
                for (int i = 0; i < graph.NodeCount; i++)
                {
                    object model = graph.GetNode(i)?.model;
                    hash = hash * 397 ^ (model == null ? 0 : model.GetType().GetHashCode());
                }
                IList<GraphConnection> connections = graph.Connections;
                if (connections == null) return hash;
                hash = hash * 397 ^ connections.Count;
                foreach (GraphConnection connection in connections)
                {
                    if (connection == null)
                    {
                        hash = hash * 397;
                        continue;
                    }
                    hash = hash * 397 ^ connection.sourceNode;
                    hash = hash * 397 ^ connection.targetNode;
                    hash = hash * 397 ^ StringComparer.Ordinal.GetHashCode(connection.outputName ?? string.Empty);
                    hash = hash * 397 ^ StringComparer.Ordinal.GetHashCode(connection.inputName ?? string.Empty);
                }
                return hash;
            }
        }

        private RenderTexture GetPreviewTexture(int outputIndex)
        {
            if (!EnsureReady() || outputIndex < 0 || outputIndex >= outputCount || previewTextures == null)
                return null;
            RenderTexture texture = previewTextures[outputIndex];
            if (texture == null)
            {
                texture = new RenderTexture(PreviewSize, PreviewSize, 0,
                    RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear)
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
            if (pendingGraph != null)
            {
                NFLGraph graph = pendingGraph;
                bool invalidateAll = pendingInvalidateAll;
                var dirtyOutputs = new List<int>(pendingDirtyOutputs);
                string reason = pendingInvalidationReason ?? "Graph changed";
                pendingGraph = null;
                pendingInvalidateAll = false;
                pendingDirtyOutputs.Clear();
                pendingInvalidationReason = null;
                Prepare(graph, invalidateAll, dirtyOutputs, reason);
            }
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
                RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear)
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
                for (int i = 0; i < previewDirty.Length; i++)
                {
                    previewDirty[i] = true;
                    previewDirtyReasons[i] = "Gradient LUT changed";
                }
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
            double dispatchStart = EditorApplication.timeSinceStartup;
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
            Debug.Log($"[NoiseFlow Preview] Background dispatched for " +
                $"{FormatNodeLabel(graph, outputIndex)} at {width}x{height} in " +
                $"{(EditorApplication.timeSinceStartup - dispatchStart) * 1000.0:F2} ms.", graph);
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
            double dispatchStart = EditorApplication.timeSinceStartup;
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
            Debug.Log($"[NoiseFlow Preview] Node preview dispatched for " +
                $"{FormatNodeLabel(preparedGraph, outputIndex)} in " +
                $"{(EditorApplication.timeSinceStartup - dispatchStart) * 1000.0:F2} ms. " +
                $"Reason: {previewDirtyReasons[outputIndex] ?? "unspecified"}.", preparedGraph);
        }
    }

    [CustomEditor(typeof(NFLGraph))]
    public class NFLGraphAssetInspector : SerializableGraphAssetInspector
    {
        protected override string EditGraphButtonText => "Open Noise Graph";

        public override void OnInspectorGUI()
        {
            EditorGUI.BeginChangeCheck();
            base.OnInspectorGUI();
            if (EditorGUI.EndChangeCheck() && target is NFLGraph graph && graph != null)
                NFLGraphWindow.InvalidatePreviews(graph);
        }

        protected override void DrawBeforeDefaultInspector()
        {
            SerializedProperty variables = serializedObject.FindProperty("variables");
            if (variables != null && variables.isArray)
            {
                EditorGUILayout.LabelField("Variables", EditorStyles.boldLabel);
                if (variables.arraySize == 0)
                    EditorGUILayout.LabelField("Add a Variable node to define graph variables.", EditorStyles.miniLabel);
                for (int i = 0; i < variables.arraySize; i++)
                {
                    SerializedProperty entry = variables.GetArrayElementAtIndex(i);
                    SerializedProperty name = entry.FindPropertyRelative("name");
                    SerializedProperty value = entry.FindPropertyRelative("value");
                    EditorGUILayout.PropertyField(value, new GUIContent(name.stringValue));
                }
                EditorGUILayout.Space();
            }

            NFLGraph graph = target as NFLGraph;
            if (graph == null) return;
            EditorGUILayout.LabelField("Exposed Node Results", EditorStyles.boldLabel);
            bool foundExposedResult = false;
            if (graph.exposedResults != null)
            {
                foreach (NFLGraphNodeResult result in graph.exposedResults)
                {
                    if (result == null) continue;
                    int nodeIndex = graph.FindNodeIndex(result.NodeId);
                    NFLGraphNodes.NFLGraphNode model = nodeIndex >= 0
                        ? graph.GetNode(nodeIndex)?.model as NFLGraphNodes.NFLGraphNode
                        : null;
                    if (model == null || !model.exposeResult) continue;
                    foundExposedResult = true;
                    using (new EditorGUI.DisabledScope(true))
                        EditorGUILayout.ObjectField(result.name, result, typeof(NFLGraphNodeResult), false);
                }
            }
            if (!foundExposedResult)
                EditorGUILayout.LabelField("Expose a node from its selection Inspector.",
                    EditorStyles.miniLabel);
            EditorGUILayout.Space();
        }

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
