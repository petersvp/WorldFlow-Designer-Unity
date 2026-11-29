using System;
using PiDev.NodeGraph;
using UnityEngine;

namespace WorldFlow.Noise.Graph
{
    [CreateAssetMenu(fileName = "NoiseGraph", menuName = "WorldFlow/Noise Graph")]
    [GraphScope("NoiseFlow.Graph")]
    public class NFLGraph : SerializableGraphAsset
    {
        [Serializable, GraphNode("Constant", Category = "Sources")]
        public class ConstantNode
        {
            [Output("Value")] public float value;
        }

        [Serializable, GraphNode("Add", Category = "Math")]
        public class AddNode
        {
            [Input("A")] public float a;
            [Input("B")] public float b;
            [Output("Value"), Result] public float value;

            [Evaluate]
            public void Evaluate() => value = a + b;
        }

        [Serializable, GraphNode("Noise3D", Category = "Noise")]
        public class Noise3DNode
        {
            [Input("Freq")] public float freq = 1f;
            [Input] public int seed;
            [Output, Result] public float value;
        }
    }
}
