using System;
using PiDev.NodeGraph;
using UnityEngine;
using PiDev.WorldFlow.Noise.Graph;

namespace PiDev.WorldFlow.Noise
{
    public enum NFLNoiseInterpolation
    {
        None = 0,
        Linear = 1,
        Hermite = 2,
        Quintic = 3
    }

    public enum NFLCellularMode
    {
        Distance = 0,
        Voronoi = 1,
        DistanceToEdge = 2
    }

    public enum NFLCellularDistance
    {
        Euclidean = 0,
        Manhattan = 1,
        LeastAxis = 2,
        GreatestAxis = 3
    }

    public enum NFLFractalType
    {
        Fbm = 0,
        RidgedMulti = 1,
        Billow = 2,
        Multi = 3,
        HybridMulti = 4
    }

    public enum NFLFractalBasis
    {
        Value = 0,
        Gradient = 1,
        Simplex = 2,
        GradVal = 3
    }

    [GraphScope("NoiseFlow.Graph")]
    public class NFLGraphNodes
    {
        [Serializable]
        public abstract class NFLGraphNode
        {
            [HideInInspector] public string nodeId = Guid.NewGuid().ToString("N");
            public bool exposeResult;
        }

        [Serializable]
        public abstract class NFLFloatUnaryNode : NFLGraphNode
        {
            [Input("Value", true)] public float value;
            [Output("Value"), Result] public float result;
        }

        [Serializable]
        public abstract class NFLFloatBinaryNode : NFLGraphNode
        {
            [Input("A", true)] public float a;
            [Input("B")] public float b;
            [Output("Value"), Result] public float result;
        }

        [Serializable, GraphNode("Formula", Category = "Math"), NodeSize(240f, 0f)]
        public class FormulaNode : NFLGraphNode, INodeCustomPropertySource
        {
            [Serializable]
            public class VariableDefault
            {
                public string name;
                public float value;
            }

            [SerializeField, TextArea(1, 3), NodeHideLabel] public string expression = "x*1";
            [SerializeField, HideInInspector] public System.Collections.Generic.List<VariableDefault> variableDefaults =
                new System.Collections.Generic.List<VariableDefault>();
            [Output("Value"), Result] public float result;

            public float GetVariableDefault(string name)
            {
                if (variableDefaults != null)
                    foreach (VariableDefault entry in variableDefaults)
                        if (entry != null && string.Equals(entry.name, name, StringComparison.OrdinalIgnoreCase))
                            return entry.value;
                return 0f;
            }

            private void SetVariableDefault(string name, float value)
            {
                if (variableDefaults == null) variableDefaults = new System.Collections.Generic.List<VariableDefault>();
                foreach (VariableDefault entry in variableDefaults)
                    if (entry != null && string.Equals(entry.name, name, StringComparison.OrdinalIgnoreCase))
                    {
                        entry.value = value;
                        return;
                    }
                variableDefaults.Add(new VariableDefault { name = name, value = value });
            }

            public void GetCustomProperties(System.Collections.Generic.List<NodeCustomProperty> properties)
            {
                NFLFormulaParseResult parsed = NFLFormulaParser.Parse(expression);
                bool hasX = false;
                foreach (string variable in parsed.Variables)
                {
                    bool isX = string.Equals(variable, "x", StringComparison.OrdinalIgnoreCase);
                    hasX |= isX;
                    AddVariableProperty(properties, variable);
                }
                if (!hasX) AddVariableProperty(properties, "x");
            }

            private void AddVariableProperty(System.Collections.Generic.List<NodeCustomProperty> properties,
                string name)
            {
                properties.Add(new NodeCustomProperty(name, typeof(float), GetVariableDefault(name),
                    value => SetVariableDefault(name, (float)value), portName: name,
                    portDirection: PortDirection.Input));
            }

            [NodePorts]
            public void GetPorts(System.Collections.Generic.List<Port> ports)
            {
                NFLFormulaParseResult parsed = NFLFormulaParser.Parse(expression);
                bool hasX = false;
                foreach (string variable in parsed.Variables)
                {
                    bool isX = string.Equals(variable, "x", StringComparison.OrdinalIgnoreCase);
                    hasX |= isX;
                    ports.Add(new Port(variable, PortDirection.Input, "float",
                        defaultConnection: isX));
                }
                if (!hasX) ports.Add(new Port("x", PortDirection.Input, "float", defaultConnection: true));
            }
        }

        [Serializable]
        public abstract class NFLDomainTransformNode : NFLGraphNode
        {
            [Input("Value", true)] public float value;
            [Output("Value"), Result] public float result;
        }

        [Serializable, GraphNode("Variable", Category = "Sources")]
        public class VariableNode
        {
            [SerializeField, NodeHideLabel] public string variableName = string.Empty;
            [Output("Value"), Result] public float value;
        }

        [Serializable]
        public abstract class NFLBasisNode : NFLGraphNode
        {
            [Input("Seed")] public int seed;
            [Input("Scale")] public float scale = 1f;
            public NFLNoiseInterpolation interp = NFLNoiseInterpolation.Quintic;
            [Output("Value"), Result] public float value;
        }

        [Serializable, GraphNode("ValueBasis", Category = "Sources")]
        public class ValueBasisNode : NFLBasisNode { }

        [Serializable, GraphNode("GradientBasis", Category = "Sources")]
        public class GradientBasisNode : NFLBasisNode { }

        [Serializable, GraphNode("GradValBasis", Category = "Sources")]
        public class GradValBasisNode : NFLBasisNode { }

        [Serializable, GraphNode("SimplexBasis", Category = "Sources")]
        public class SimplexBasisNode : NFLBasisNode { }

        [Serializable, GraphNode("CellularBasis", Category = "Sources")]
        public class CellularBasisNode : NFLBasisNode
        {
            public NFLCellularMode mode;
            public NFLCellularDistance dist;
        }

        [Serializable, GraphNode("Subtract", Category = "Math")]
        public class SubtractNode : NFLFloatBinaryNode { }

        [Serializable, GraphNode("Multiply", Category = "Math")]
        public class MultiplyNode : NFLFloatBinaryNode { }

        [Serializable, GraphNode("Divide", Category = "Math")]
        public class DivideNode : NFLFloatBinaryNode { }

        [Serializable, GraphNode("Min", Category = "Math")]
        public class MinNode : NFLFloatBinaryNode { }

        [Serializable, GraphNode("Max", Category = "Math")]
        public class MaxNode : NFLFloatBinaryNode { }

        [Serializable, GraphNode("Modulus", Category = "Math")]
        public class ModulusNode : NFLGraphNode
        {
            [Input("Value", true)] public float value;
            [Input("Modulus")] public float modulus = 1f;
            [Output("Value"), Result] public float result;
        }

        [Serializable, GraphNode("Abs", Category = "Math")]
        public class AbsNode : NFLFloatUnaryNode { }

        [Serializable, GraphNode("Pow", Category = "Math")]
        public class PowNode : NFLFloatBinaryNode { }

        [Serializable, GraphNode("Sin", Category = "Math")]
        public class SinNode : NFLFloatUnaryNode { }

        [Serializable, GraphNode("Cos", Category = "Math")]
        public class CosNode : NFLFloatUnaryNode { }

        [Serializable, GraphNode("Tan", Category = "Math")]
        public class TanNode : NFLFloatUnaryNode { }

        [Serializable, GraphNode("ASin", Category = "Math")]
        public class ASinNode : NFLFloatUnaryNode { }

        [Serializable, GraphNode("ACos", Category = "Math")]
        public class ACosNode : NFLFloatUnaryNode { }

        [Serializable, GraphNode("ATan", Category = "Math")]
        public class ATanNode : NFLFloatUnaryNode { }

        [Serializable, GraphNode("Blend", Category = "Mixing")]
        public class BlendNode : NFLGraphNode
        {
            [Input("Low", true)] public float low;
            [Input("High")] public float high = 1f;
            [Input("Control")] public float control = 0.5f;
            [Output("Value"), Result] public float result;
        }

        [Serializable, GraphNode("Select", Category = "Mixing")]
        public class SelectNode : NFLGraphNode
        {
            [Input("Low", true)] public float low = -1f;
            [Input("High")] public float high = 1f;
            [Input("Control")] public float control;
            [Input("Threshold")] public float threshold;
            [Input("Falloff")] public float falloff;
            [Output("Value"), Result] public float result;
        }

        [Serializable, GraphNode("ScaleDomain", Category = "Mixing")]
        public class ScaleDomainNode : NFLDomainTransformNode
        {
            [Input("Scale")] public float scale = 1f;
        }

        [Serializable, GraphNode("ScaleX", Category = "Mixing")]
        public class ScaleXNode : NFLDomainTransformNode
        {
            [Input("Scale")] public float scale = 1f;
        }

        [Serializable, GraphNode("ScaleY", Category = "Mixing")]
        public class ScaleYNode : NFLDomainTransformNode
        {
            [Input("Scale")] public float scale = 1f;
        }

        [Serializable, GraphNode("ScaleZ", Category = "Mixing")]
        public class ScaleZNode : NFLDomainTransformNode
        {
            [Input("Scale")] public float scale = 1f;
        }

        [Serializable, GraphNode("TranslateDomain", Category = "Mixing")]
        public class TranslateDomainNode : NFLDomainTransformNode
        {
            [Input("Offset")] public Vector3 offset;
        }

        [Serializable, GraphNode("TranslateX", Category = "Mixing")]
        public class TranslateXNode : NFLDomainTransformNode
        {
            [Input("Offset")] public float offset;
        }

        [Serializable, GraphNode("TranslateY", Category = "Mixing")]
        public class TranslateYNode : NFLDomainTransformNode
        {
            [Input("Offset")] public float offset;
        }

        [Serializable, GraphNode("TranslateZ", Category = "Mixing")]
        public class TranslateZNode : NFLDomainTransformNode
        {
            [Input("Offset")] public float offset;
        }

        [Serializable, GraphNode("RotateDomain", Category = "Mixing")]
        public class RotateDomainNode : NFLDomainTransformNode
        {
            [Input("Angle")] public float angle;
            [Input("Axis")] public Vector3 axis = Vector3.up;
        }

        [Serializable, GraphNode("ScaleOffset", Category = "Filters")]
        public class ScaleOffsetNode : NFLGraphNode
        {
            [Input("Value", true)] public float value;
            [Input("Scale")] public float scale = 1f;
            [Input("Offset")] public float offset;
            [Output("Value"), Result] public float result;
        }

        [Serializable, GraphNode("Clamp", Category = "Filters")]
        public class ClampNode : NFLGraphNode
        {
            [Input("Value", true)] public float value;
            [Input("Low")] public float low = -1f;
            [Input("High")] public float high = 1f;
            [Output("Value"), Result] public float result;
        }

        [Serializable, GraphNode("Bias", Category = "Filters")]
        public class BiasNode : NFLGraphNode
        {
            [Input("Value", true)] public float value;
            [Input("Bias")] public float bias = 0.5f;
            [Output("Value"), Result] public float result;
        }

        [Serializable, GraphNode("Gain", Category = "Filters")]
        public class GainNode : NFLGraphNode
        {
            [Input("Value", true)] public float value;
            [Input("Gain")] public float gain = 0.5f;
            [Output("Value"), Result] public float result;
        }

        [Serializable, GraphNode("Tiers", Category = "Filters")]
        public class TiersNode : NFLGraphNode
        {
            [Input("Value", true)] public float value;
            [Input("Tiers")] public float tierCount = 4f;
            [Output("Value"), Result] public float result;
        }

        [Serializable, GraphNode("SmoothTiers", Category = "Filters")]
        public class SmoothTiersNode : TiersNode { }

        [Serializable, GraphNode("Terracing", Category = "Filters")]
        public class TerracingNode : NFLGraphNode
        {
            [Input("Value", true)] public float value;
            [Input("Modulus")] public float modulus = 1f;
            [Input("Offset")] public float offset;
            [Input("Strength")] public float strength = 1f;
            [Output("Value"), Result] public float result;
        }

        [Serializable, GraphNode("Sigmoid", Category = "Filters")]
        public class SigmoidNode : NFLGraphNode
        {
            [Input("Value", true)] public float value;
            [Input("Center")] public float center;
            [Input("Ramp")] public float ramp = 0.25f;
            [Output("Value"), Result] public float result;
        }

        [Serializable, GraphNode("Radial", Category = "Filters")]
        public class RadialNode : NFLGraphNode
        {
            [Output("Value"), Result] public float result;
        }

        [Serializable, GraphNode("X", Category = "Filters")]
        public class XNode : NFLCoordinateNode { }

        [Serializable, GraphNode("Y", Category = "Filters")]
        public class YNode : NFLCoordinateNode { }

        [Serializable, GraphNode("Z", Category = "Filters")]
        public class ZNode : NFLCoordinateNode { }

        [Serializable]
        public abstract class NFLCoordinateNode : NFLGraphNode
        {
            [Output("Value"), Result] public float value;
        }

        [Serializable, GraphNode("DX", Category = "Filters")]
        public class DXNode : NFLDerivativeNode { }

        [Serializable, GraphNode("DY", Category = "Filters")]
        public class DYNode : NFLDerivativeNode { }

        [Serializable, GraphNode("DZ", Category = "Filters")]
        public class DZNode : NFLDerivativeNode { }

        [Serializable]
        public abstract class NFLDerivativeNode : NFLGraphNode
        {
            [Input("Value", true)] public float value;
            [Input("Spacing")] public float spacing = 1f;
            [Output("Derivative"), Result] public float derivative;
        }

        [Serializable, GraphNode("Fractal", Category = "Fractal")]
        public class FractalNode : NFLGraphNode
        {
            public NFLFractalType fractal = NFLFractalType.Fbm;
            public NFLFractalBasis basis = NFLFractalBasis.Gradient;
            [Input("Seed")] public int seed;
            [Range(0, 64), Input("Octaves")] public int octaves = 4;
            [Input("Lacunarity")] public float lacunarity = 2f;
            [Input("Persistence")] public float persistence = 0.5f;
            [Input("Scale")] public float scale = 1f;
            public NFLNoiseInterpolation interp = NFLNoiseInterpolation.Quintic;
            [Output("Value"), Result] public float value;
        }

        [Serializable, GraphNode("Randomize", Category = "Filters")]
        public class RandomizeNode : NFLGraphNode
        {
            [Input("Value", true)] public float value;
            [Input("Seed")] public int seed;
            [Output("Value"), Result] public float result;
        }

        [Serializable, GraphNode("Step", Category = "Filters")]
        public class StepNode : NFLGraphNode
        {
            [Input("Value", true)] public float value;
            [Input("Control")] public float control;
            [Output("Value"), Result] public float result;
        }

        [Serializable, GraphNode("LinearStep", Category = "Filters")]
        public class LinearStepNode : NFLRangeFilterNode { }

        [Serializable, GraphNode("SmoothStep", Category = "Filters")]
        public class SmoothStepNode : NFLRangeFilterNode { }

        [Serializable, GraphNode("SmootherStep", Category = "Filters")]
        public class SmootherStepNode : NFLRangeFilterNode { }

        [Serializable]
        public abstract class NFLRangeFilterNode : NFLGraphNode
        {
            [Input("Value", true)] public float value;
            [Input("Low")] public float low = -1f;
            [Input("High")] public float high = 1f;
            [Output("Value"), Result] public float result;
        }

        [Serializable, GraphNode("CurveSection", Category = "Filters")]
        public class CurveSectionNode : NFLGraphNode
        {
            [Input("Control", true)] public float control;
            [Input("T0")] public float t0 = -1f;
            [Input("T1")] public float t1 = 1f;
            [Input("Value 0")] public float value0;
            [Input("Value 1")] public float value1 = 1f;
            [Output("Value"), Result] public float result;
        }

        [Serializable, GraphNode("HexTile", Category = "Fractal")]
        public class HexTileNode : NFLGraphNode
        {
            [Input("Seed")] public int seed;
            [Input("Scale")] public float scale = 1f;
            [Output("Value"), Result] public float value;
        }

        [Serializable, GraphNode("HexBump", Category = "Fractal")]
        public class HexBumpNode : NFLGraphNode
        {
            [Input("Scale")] public float scale = 1f;
            [Output("Value"), Result] public float value;
        }

        [Serializable, GraphNode("Color", Category = "Color")]
        public class ColorNode : NFLGraphNode
        {
            [Output("Color")] public Color color = Color.white;
        }

        [Serializable, GraphNode("ExtractRed", Category = "Color")]
        public class ExtractRedNode : NFLExtractColorChannelNode { }

        [Serializable, GraphNode("ExtractGreen", Category = "Color")]
        public class ExtractGreenNode : NFLExtractColorChannelNode { }

        [Serializable, GraphNode("ExtractBlue", Category = "Color")]
        public class ExtractBlueNode : NFLExtractColorChannelNode { }

        [Serializable, GraphNode("ExtractAlpha", Category = "Color")]
        public class ExtractAlphaNode : NFLExtractColorChannelNode { }

        [Serializable]
        public abstract class NFLExtractColorChannelNode : NFLGraphNode
        {
            [Input("Color", true)] public Color color = Color.white;
            [Output("Value"), Result] public float value;
        }

        [Serializable, GraphNode("Grayscale", Category = "Color")]
        public class GrayscaleNode : NFLGraphNode
        {
            [Input("Value", true)] public float value;
            [Output("Color"), Result] public Color color;
        }

        [Serializable, GraphNode("CombineRGBA", Category = "Color")]
        public class CombineRGBANode : NFLGraphNode
        {
            [Input("Red")] public float red;
            [Input("Green")] public float green;
            [Input("Blue")] public float blue;
            [Input("Alpha")] public float alpha = 1f;
            [Output("Color"), Result] public Color color;
        }

        [Serializable, GraphNode("CombineHSVA", Category = "Color")]
        public class CombineHSVANode : NFLGraphNode
        {
            [Input("Hue")] public float hue;
            [Input("Saturation")] public float saturation;
            [Input("Value", true)] public float value;
            [Input("Alpha")] public float alpha = 1f;
            [Output("Color"), Result] public Color color;
        }
    }
}
