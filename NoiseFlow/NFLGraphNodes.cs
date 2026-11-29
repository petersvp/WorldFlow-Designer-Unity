using System;
using PiDev.NodeGraph;
using UnityEngine;

namespace WorldFlow.Noise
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
        Voronoi = 1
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

    [GraphScope("NoiseFlow.Graph")]
    public class NFLGraphNodes
    {
        [Serializable]
        public abstract class NFLFloatUnaryNode
        {
            [Input("Value")] public float value;
            [Output("Value"), Result] public float result;
        }

        [Serializable]
        public abstract class NFLFloatBinaryNode
        {
            [Input("A")] public float a;
            [Input("B")] public float b;
            [Output("Value"), Result] public float result;
        }

        [Serializable]
        public abstract class NFLDomainTransformNode
        {
            [Input("Value")] public float value;
            [Output("Value"), Result] public float result;
        }

        [Serializable, GraphNode("Seed", Category = "Sources")]
        public class SeedNode
        {
            [Output("Seed")] public int seed;
        }

        [Serializable, GraphNode("Seeder", Category = "Sources")]
        public class SeederNode
        {
            [Input("Seed")] public int seed;
            [Input("Offset")] public int offset;
            [Output("Seed"), Result] public int result;
        }

        [Serializable]
        public abstract class NFLBasisNode
        {
            [Input("Seed")] public int seed;
            public float scale = 1f;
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
        public class BlendNode
        {
            [Input("Low")] public float low;
            [Input("High")] public float high = 1f;
            [Input("Control")] public float control = 0.5f;
            [Output("Value"), Result] public float result;
        }

        [Serializable, GraphNode("Select", Category = "Mixing")]
        public class SelectNode
        {
            [Input("Low")] public float low;
            [Input("High")] public float high = 1f;
            [Input("Control")] public float control;
            [Input("Threshold")] public float threshold = 0.5f;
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

        [Serializable, GraphNode("Clamp", Category = "Filters")]
        public class ClampNode
        {
            [Input("Value")] public float value;
            [Input("Low")] public float low;
            [Input("High")] public float high = 1f;
            [Output("Value"), Result] public float result;
        }

        [Serializable, GraphNode("Bias", Category = "Filters")]
        public class BiasNode
        {
            [Input("Value")] public float value;
            [Input("Bias")] public float bias = 0.5f;
            [Output("Value"), Result] public float result;
        }

        [Serializable, GraphNode("Gain", Category = "Filters")]
        public class GainNode
        {
            [Input("Value")] public float value;
            [Input("Gain")] public float gain = 0.5f;
            [Output("Value"), Result] public float result;
        }

        [Serializable, GraphNode("Tiers", Category = "Filters")]
        public class TiersNode
        {
            [Input("Value")] public float value;
            [Input("Tier Count")] public float tierCount = 4f;
            [Output("Value"), Result] public float result;
        }

        [Serializable, GraphNode("SmoothTiers", Category = "Filters")]
        public class SmoothTiersNode : TiersNode { }

        [Serializable, GraphNode("Sigmoid", Category = "Filters")]
        public class SigmoidNode
        {
            [Input("Value")] public float value;
            [Input("Center")] public float center = 0.5f;
            [Input("Ramp")] public float ramp = 0.25f;
            [Output("Value"), Result] public float result;
        }

        [Serializable, GraphNode("Radial", Category = "Filters")]
        public class RadialNode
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
        public abstract class NFLCoordinateNode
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
        public abstract class NFLDerivativeNode
        {
            [Input("Value")] public float value;
            [Input("Spacing")] public float spacing = 1f;
            [Output("Derivative"), Result] public float derivative;
        }

        [Serializable, GraphNode("Fractal", Category = "Fractal")]
        public class FractalNode
        {
            public NFLFractalType fractalType = NFLFractalType.Fbm;
            [Input("Seed")] public int seed;
            [Input("Octaves")] public int octaves = 4;
            [Input("Freq")] public float freq = 1f;
            [Input("Lacunarity")] public float lacunarity = 2f;
            [Input("Persistence")] public float persistence = 0.5f;
            public float scale = 1f;
            public NFLNoiseInterpolation interp = NFLNoiseInterpolation.Quintic;
            [Output("Value"), Result] public float value;
        }

        [Serializable, GraphNode("Randomize", Category = "Fractal")]
        public class RandomizeNode
        {
            [Input("Value")] public float value;
            [Input("Seed")] public int seed;
            [Output("Value"), Result] public float result;
        }

        [Serializable, GraphNode("Step", Category = "Fractal")]
        public class StepNode
        {
            [Input("Value")] public float value;
            [Input("Control")] public float control = 0.5f;
            [Output("Value"), Result] public float result;
        }

        [Serializable, GraphNode("LinearStep", Category = "Fractal")]
        public class LinearStepNode : NFLRangeFilterNode { }

        [Serializable, GraphNode("SmoothStep", Category = "Fractal")]
        public class SmoothStepNode : NFLRangeFilterNode { }

        [Serializable, GraphNode("SmootherStep", Category = "Fractal")]
        public class SmootherStepNode : NFLRangeFilterNode { }

        [Serializable]
        public abstract class NFLRangeFilterNode
        {
            [Input("Value")] public float value;
            [Input("Low")] public float low;
            [Input("High")] public float high = 1f;
            [Output("Value"), Result] public float result;
        }

        [Serializable, GraphNode("CurveSection", Category = "Fractal")]
        public class CurveSectionNode
        {
            [Input("Control")] public float control;
            [Input("T0")] public float t0;
            [Input("T1")] public float t1 = 1f;
            [Input("Value 0")] public float value0;
            [Input("Value 1")] public float value1 = 1f;
            [Output("Value"), Result] public float result;
        }

        [Serializable, GraphNode("HexTile", Category = "Fractal")]
        public class HexTileNode
        {
            [Input("Seed")] public int seed;
            [Output("Value"), Result] public float value;
        }

        [Serializable, GraphNode("HexBump", Category = "Fractal")]
        public class HexBumpNode
        {
            [Output("Value"), Result] public float value;
        }

        [Serializable, GraphNode("Color", Category = "Color")]
        public class ColorNode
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
        public abstract class NFLExtractColorChannelNode
        {
            [Input("Color")] public Color color = Color.white;
            [Output("Value"), Result] public float value;
        }

        [Serializable, GraphNode("Grayscale", Category = "Color")]
        public class GrayscaleNode
        {
            [Input("Value")] public float value;
            [Output("Color"), Result] public Color color;
        }

        [Serializable, GraphNode("CombineRGBA", Category = "Color")]
        public class CombineRGBANode
        {
            [Input("Red")] public float red;
            [Input("Green")] public float green;
            [Input("Blue")] public float blue;
            [Input("Alpha")] public float alpha = 1f;
            [Output("Color"), Result] public Color color;
        }

        [Serializable, GraphNode("CombineHSVA", Category = "Color")]
        public class CombineHSVANode
        {
            [Input("Hue")] public float hue;
            [Input("Saturation")] public float saturation;
            [Input("Value")] public float value;
            [Input("Alpha")] public float alpha = 1f;
            [Output("Color"), Result] public Color color;
        }
    }
}
