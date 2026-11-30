using System;
using PiDev.NodeGraph;
using UnityEngine;

namespace WorldFlow.Noise.Graph
{
    [CreateAssetMenu(fileName = "NoiseGraph", menuName = "WorldFlow/Noise Graph")]
    [GraphScope("NoiseFlow.Graph")]
    public class NFLGraph : SerializableGraphAsset
    {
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
        public class ConstantNode
        {
            [Output("Value")] public float value;
        }

        [Serializable, GraphNode("Add", Category = "Math")]
        public class AddNode
        {
            [Input("A", true)] public float a;
            [Input("B")] public float b;
            [Output("Value"), Result] public float value;

            [Evaluate]
            public void Evaluate() => value = a + b;
        }

    }
}
