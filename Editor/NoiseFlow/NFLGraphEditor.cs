using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Callbacks;
using UnityEngine;
using UnityEngine.UIElements;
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
            previews = new NoisePreviewCache();
            var drawers = new NoiseGraphDrawerFactory(previews);
            return new GraphEditorWidget(nodeDrawers: drawers);
        }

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

    internal class NoiseGraphDrawerFactory : InspectorNodeDrawerFactory
    {
        internal const int PreviewSize = 144;
        private readonly NoisePreviewCache previews;

        public NoiseGraphDrawerFactory(NoisePreviewCache previews) { this.previews = previews; }

        public override INodeDrawer Create(NodeGraphView owner, IGraphNodeData node, int index,
            IReadOnlyList<PortState> ports, IGraphViewVisuals visuals)
        {
            InspectorNodeDrawer drawer = node.model is NFLGraphNodes.FractalNode
                ? new FractalNodeDrawer(owner, node, index, ports, visuals, Settings, previews)
                : new NoiseGraphNodeDrawer(owner, node, index, ports, visuals, Settings, previews);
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

    internal class FractalNodeDrawer : NoiseGraphNodeDrawer
    {
        private static readonly string[] FractalLabels =
        {
            "fBm", "Ridged Multi", "Billow", "Multi", "Hybrid Multi"
        };

        private static readonly string[] FractalMenuLabels =
        {
            "fBm (Fractal Brownian Motion)",
            "Ridged Multi (Ridged Multifractal)",
            "Billow (Billow Fractal)",
            "Multi (Multiplicative Fractal)",
            "Hybrid Multi (Hybrid Multifractal)"
        };

        private readonly NodeGraphView owner;

        public FractalNodeDrawer(NodeGraphView owner, IGraphNodeData node, int index,
            IReadOnlyList<PortState> ports, IGraphViewVisuals visuals, NodeDrawerSettings settings,
            NoisePreviewCache previews)
            : base(owner, node, index, ports, visuals, settings, previews)
        {
            this.owner = owner;
            SetPropertyDrawer("fractalType", DrawFractalType);
        }

        private void DrawFractalType(Rect rect, SerializedProperty property)
        {
            int selected = Mathf.Clamp(property.intValue, 0, FractalLabels.Length - 1);
            Vector2 mouseScreenPosition = GUIUtility.GUIToScreenPoint(Event.current.mousePosition);
            if (!GUI.Button(rect, FractalLabels[selected], EditorStyles.popup)) return;

            SerializedObject serializedObject = property.serializedObject;
            string propertyPath = property.propertyPath;
            var menu = new GenericMenu();
            for (int i = 0; i < FractalLabels.Length; i++)
            {
                int value = i;
                menu.AddItem(new GUIContent(FractalMenuLabels[i]), selected == i, () =>
                {
                    serializedObject.Update();
                    SerializedProperty target = serializedObject.FindProperty(propertyPath);
                    if (target == null) return;
                    target.intValue = value;
                    serializedObject.ApplyModifiedProperties();
                    InvalidateGraphPreview();
                    EditorWindow window = EditorWindow.focusedWindow;
                    if (window != null) window.Repaint();
                });
            }
            owner.QueuePopupAtScreenPosition?.Invoke(menu, mouseScreenPosition);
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
        private RenderTexture[] previewTextures;
        private bool[] previewDirty;
        private NFLGraphRegisterGpuProgram program;
        private ComputeShader previewShader;
        private int outputCount;
        private NFLGraph pendingGraph;

        public void Dispose()
        {
            pendingGraph = null;
            program?.Dispose();
            program = null;
            ReleasePreviewTextures();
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
            if (graph == null) return;

            NFLGraphRegisterBytecode bytecode = NFLGraphRegisterCompiler.Compile(graph);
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
            if (pendingGraph != null) Prepare(pendingGraph);
            if (outputIndex < 0 || outputIndex >= outputCount || previewTextures == null ||
                !SystemInfo.supportsComputeShaders) return;
            if (previewShader == null)
                previewShader = Resources.Load<ComputeShader>("wfNoiseFlow/NoiseFlowRegisterPreview");
            if (previewShader == null) return;
            RenderTexture texture = previewTextures[outputIndex];
            if (texture == null)
            {
                texture = new RenderTexture(PreviewSize, PreviewSize, 0,
                    RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear)
                {
                    enableRandomWrite = true,
                    wrapMode = TextureWrapMode.Clamp,
                    hideFlags = HideFlags.HideAndDontSave,
                    name = "NoiseFlow Node Preview " + outputIndex
                };
                texture.Create();
                previewTextures[outputIndex] = texture;
            }
            if (previewDirty[outputIndex]) DispatchPreview(outputIndex);
            GUI.DrawTexture(rect, texture, ScaleMode.ScaleToFit, false);
        }

        private void DispatchPreview(int outputIndex)
        {
            int kernel = previewShader.FindKernel("PreviewGraph");
            program.Bind(previewShader, kernel, PreviewSize * PreviewSize);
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
    public class NFLGraphAssetInspector : UnityEditor.Editor
    {
        public override VisualElement CreateInspectorGUI() =>
            new Button(() => NFLGraphWindow.Open((NFLGraph)target)) { text = "Open Noise Graph" };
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
