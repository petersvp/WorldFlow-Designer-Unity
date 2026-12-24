using System;
using System.Collections.Generic;
using PiDev.NodeGraph;
using UnityEngine;
using PiDev.WorldFlow.Noise;

namespace PiDev.WorldFlow.Noise.Graph
{
    [Serializable]
    public class NFLGraphVariable
    {
        public string name = "Variable";
        public float value;
    }

    [CreateAssetMenu(fileName = "NoiseGraph", menuName = "WorldFlow/Noise Graph")]
    [GraphScope("NoiseFlow.Graph")]
    public class NFLGraph : SerializableGraphAsset
    {
        public int seed;
        public float scale = 1f;
        [SerializeField, HideInInspector] public List<NFLGraphVariable> variables =
            new List<NFLGraphVariable>();
        [SerializeField, HideInInspector] public List<NFLGraphNodeResult> exposedResults =
            new List<NFLGraphNodeResult>();

        public bool useBackgroundPreview = true;
        [Range(0f, 1f)] public float backgroundPreviewRenderScale = 1f;
        [Range(0f, 1f)] public float backgroundOpacity = 1f;
        [Range(0f, 1f)] public float gridOpacity = 1f;
        public Color gridColor = new Color(0.45f, 0.45f, 0.45f, 0.16f);
        public Color gridMajorColor = new Color(0.45f, 0.45f, 0.45f, 0.3f);
        [Min(1f)] public float gridSpacing = 32f;
        [Min(0.1f)] public float gridLineWidth = 1f;
        [Min(1)] public int gridMajorEvery = 4;
        public bool useGradientLUT = true;
        public Gradient gradientLut = CreateDefaultGradient();
        public bool showOutOfBounds;
        public Color outOfBoundsNegative = new Color(0.05f, 0.12f, 0.85f, 1f);
        public Color outOfBoundsPositive = new Color(0.9f, 0.12f, 0.04f, 1f);

        public override bool CanConvertPortType(string outputType, string inputType) =>
            outputType == "float" && inputType == nameof(Vector3);

        public override bool TryConvertPortValue(object value, Type inputType, out object convertedValue)
        {
            if (inputType == typeof(Vector3) && value is float scalar)
            {
                convertedValue = new Vector3(scalar, scalar, scalar);
                return true;
            }
            convertedValue = null;
            return false;
        }

        public float GetVariableValue(string variableName)
        {
            if (variables != null)
                foreach (NFLGraphVariable variable in variables)
                    if (variable != null && string.Equals(variable.name, variableName,
                        StringComparison.OrdinalIgnoreCase)) return variable.value;
            return 0f;
        }

        public int FindNodeIndex(string nodeId)
        {
            if (string.IsNullOrEmpty(nodeId)) return -1;
            for (int i = 0; i < NodeCount; i++)
            {
                NFLGraphNodes.NFLGraphNode model = GetNode(i)?.model as NFLGraphNodes.NFLGraphNode;
                if (model != null && string.Equals(model.nodeId, nodeId, StringComparison.Ordinal))
                    return i;
            }
            return -1;
        }

        public NFLGraphNodeResult GetExposedResult(string nodeId)
        {
            if (exposedResults == null) return null;
            foreach (NFLGraphNodeResult result in exposedResults)
                if (result != null && string.Equals(result.NodeId, nodeId, StringComparison.Ordinal))
                    return result;
            return null;
        }

        public NFLGraphNodeResult GetExposedResult(int nodeIndex)
        {
            if (nodeIndex < 0 || nodeIndex >= NodeCount) return null;
            NFLGraphNodes.NFLGraphNode model = GetNode(nodeIndex)?.model as NFLGraphNodes.NFLGraphNode;
            return model == null ? null : GetExposedResult(model.nodeId);
        }

        public string EnsureNodeId(int nodeIndex)
        {
            if (nodeIndex < 0 || nodeIndex >= NodeCount) return null;
            NFLGraphNodes.NFLGraphNode model = GetNode(nodeIndex)?.model as NFLGraphNodes.NFLGraphNode;
            if (model == null) return null;
            if (string.IsNullOrEmpty(model.nodeId)) model.nodeId = Guid.NewGuid().ToString("N");
            return model.nodeId;
        }

        public void InvalidateExposedResultPrograms()
        {
            if (exposedResults == null) return;
            foreach (NFLGraphNodeResult result in exposedResults)
                if (result != null) result.InvalidateProgram();
        }

        public bool SynchronizeVariablesFromNodes()
        {
            var existingValues = new Dictionary<string, float>(StringComparer.OrdinalIgnoreCase);
            if (variables != null)
                foreach (NFLGraphVariable variable in variables)
                    if (variable != null && !string.IsNullOrWhiteSpace(variable.name) &&
                        !existingValues.ContainsKey(variable.name))
                        existingValues.Add(variable.name, variable.value);

            var updated = new List<NFLGraphVariable>();
            var definedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < NodeCount; i++)
            {
                NFLGraphNodes.VariableNode variableNode = GetNode(i)?.model as NFLGraphNodes.VariableNode;
                string variableName = variableNode == null ? null : variableNode.variableName;
                if (string.IsNullOrWhiteSpace(variableName) || !definedNames.Add(variableName)) continue;
                float value = existingValues.TryGetValue(variableName, out float existingValue)
                    ? existingValue : 0f;
                updated.Add(new NFLGraphVariable { name = variableName, value = value });
            }

            bool changed = variables == null || variables.Count != updated.Count;
            if (!changed)
                for (int i = 0; i < updated.Count; i++)
                    if (variables[i] == null ||
                        !string.Equals(variables[i].name, updated[i].name, StringComparison.Ordinal) ||
                        !Mathf.Approximately(variables[i].value, updated[i].value))
                    {
                        changed = true;
                        break;
                    }
            if (changed) variables = updated;
            return changed;
        }

        public override void CreateNode(string typeName, Vector2 position)
        {
            base.CreateNode(typeName, position);
            SynchronizeVariablesFromNodes();
            InvalidateExposedResultPrograms();
        }

        public override void DeleteNodes(IReadOnlyCollection<int> nodeIndices)
        {
            base.DeleteNodes(nodeIndices);
            SynchronizeVariablesFromNodes();
            InvalidateExposedResultPrograms();
        }

        public override void DuplicateNodes(IReadOnlyCollection<int> nodeIndices, Vector2 offset)
        {
            base.DuplicateNodes(nodeIndices, offset);
            EnsureUniqueNodeIds();
            SynchronizeVariablesFromNodes();
            InvalidateExposedResultPrograms();
        }

        private void EnsureUniqueNodeIds()
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < NodeCount; i++)
            {
                NFLGraphNodes.NFLGraphNode model = GetNode(i)?.model as NFLGraphNodes.NFLGraphNode;
                if (model == null) continue;
                if (string.IsNullOrEmpty(model.nodeId) || !ids.Add(model.nodeId))
                {
                    model.nodeId = Guid.NewGuid().ToString("N");
                    ids.Add(model.nodeId);
                }
            }
        }

        private static Gradient CreateDefaultGradient()
        {
            var gradient = new Gradient();
            gradient.SetKeys(new[]
            {
                new GradientColorKey(new Color(0.015f, 0.045f, 0.19f), 0f),
                new GradientColorKey(new Color(0.035294104f, 0.20478235f, 0.47843137f), 0.2f),
                new GradientColorKey(new Color(0.06763971f, 0.58839703f, 0.75471699f), 0.37f),
                new GradientColorKey(new Color(0.86792451f, 0.81246579f, 0.56906372f), 0.51f),
                new GradientColorKey(new Color(0.68f, 0.82f, 0.48f), 0.64f),
                new GradientColorKey(new Color(0.20808117f, 0.59433961f, 0.15979885f), 0.77f),
                new GradientColorKey(new Color(0.24f, 0.31f, 0.2f), 0.87f),
                new GradientColorKey(new Color(1f, 0.99f, 0.9f), 1f)
            }, new[]
            {
                new GradientAlphaKey(1f, 0f),
                new GradientAlphaKey(1f, 1f)
            });
            return gradient;
        }

        [Serializable, GraphNode("Constant", Category = "Sources")]
        public class ConstantNode : NFLGraphNodes.NFLGraphNode
        {
            [Output("Value")] public float value;
        }

        [Serializable, GraphNode("Add", Category = "Math")]
        public class AddNode : NFLGraphNodes.NFLGraphNode
        {
            [Input("A", true)] public float a;
            [Input("B")] public float b;
            [Output("Value"), Result] public float value;

            [Evaluate]
            public void Evaluate() => value = a + b;
        }

    }
}
