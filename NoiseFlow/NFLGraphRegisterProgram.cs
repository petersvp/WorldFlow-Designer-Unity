using System;
using System.Collections.Generic;
using System.Reflection;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;
using PiDev.NodeGraph;
using PiDev.NodeGraph.Views;
using PiDev.WorldFlow.Noise.Graph;

namespace PiDev.WorldFlow.Noise
{
    public enum NFLRegisterOpcode
    {
        Constant = 1,
        Add = 10, Subtract = 11, Multiply = 12, Divide = 13, Min = 14, Max = 15,
        Abs = 16, Pow = 17, Sin = 18, Cos = 19, Tan = 20, ASin = 21, ACos = 22, ATan = 23,
        Blend = 30, Select = 31,
        Clamp = 50, Bias = 51, Gain = 52, Tiers = 53, SmoothTiers = 54, Sigmoid = 55,
        Radial = 56, CoordinateX = 57, CoordinateY = 58, CoordinateZ = 59,
        DerivativeX = 60, DerivativeY = 61, DerivativeZ = 62,
        BasisValue = 70, BasisGradient = 71, BasisSimplex = 72, BasisCellular = 73,
        Noise3D = 74, Fractal = 75, Randomize = 76, Step = 77, LinearStep = 78,
        SmoothStep = 79, SmootherStep = 80, CurveSection = 81, HexTile = 82,
        HexBump = 83, Color = 90, ExtractRed = 91, ExtractGreen = 92,
        ExtractBlue = 93, ExtractAlpha = 94, Grayscale = 95, CombineRGBA = 96,
        CombineHSVA = 97, BasisGradVal = 98,
        Position = 100, ScaleDomainPosition = 101, ScaleXPosition = 102,
        ScaleYPosition = 103, ScaleZPosition = 104, TranslateDomainPosition = 105,
        TranslateXPosition = 106, TranslateYPosition = 107, TranslateZPosition = 108,
        RotateDomainPosition = 109, Modulus = 110, Terracing = 111, BroadcastVector3 = 112
    }

    public enum NFLRegisterValueType
    {
        Float = 0,
        Vector3 = 1,
        Color = 2,
        Integer = 3
    }

    public class NFLGraphRegisterBytecode
    {
        public Vector4[] Instructions { get; }
        public Vector4[] Parameters { get; }
        public uint[] Operands { get; }
        public Vector4[] Programs { get; }
        public string[] Errors { get; }
        public int RegisterCount { get; }
        public int ProgramCount => Programs.Length;

        internal NFLGraphRegisterBytecode(Vector4[] instructions, Vector4[] parameters,
            uint[] operands, Vector4[] programs, string[] errors, int registerCount)
        {
            Instructions = instructions;
            Parameters = parameters;
            Operands = operands;
            Programs = programs;
            Errors = errors;
            RegisterCount = registerCount;
        }
    }

    /// <summary>Compiles graph dependencies into input-first register programs.</summary>
    public static class NFLGraphRegisterCompiler
    {
        private class CompileState
        {
            public readonly List<Vector4> instructions = new List<Vector4>();
            public readonly List<Vector4> parameters = new List<Vector4>();
            public readonly List<uint> operands = new List<uint>();
            public readonly List<Vector4> programs = new List<Vector4>();
            public readonly List<string> errors = new List<string>();
            public readonly Dictionary<CompileKey, uint> cachedNodes = new Dictionary<CompileKey, uint>();
            public readonly HashSet<int> activeNodes = new HashSet<int>();
            public uint nextRegister;
            public int maxRegisterCount;
        }

        private struct CompileKey : IEquatable<CompileKey>
        {
            public int node;
            public string output;
            public uint position;

            public bool Equals(CompileKey other) => node == other.node && position == other.position &&
                string.Equals(output, other.output, StringComparison.OrdinalIgnoreCase);
            public override bool Equals(object obj) => obj is CompileKey other && Equals(other);
            public override int GetHashCode() => (node * 397) ^ (int)position ^
                StringComparer.OrdinalIgnoreCase.GetHashCode(output ?? string.Empty);
        }

        public static NFLGraphRegisterBytecode Compile(NFLGraph graph) => CompilePrograms(graph,null);

        // A terrain batch can consume named outputs from several graphs.
        // Each entry starts a fresh register file and shares the instruction buffers.
        internal static NFLGraphRegisterBytecode CompileOutputs(IReadOnlyList<Graph.NFLGraphNodeResult> outputs)
            => CompilePrograms(null,outputs);

        static NFLGraphRegisterBytecode CompilePrograms(NFLGraph graph,IReadOnlyList<Graph.NFLGraphNodeResult> outputs)
        {
            var state = new CompileState();
            if (outputs==null && graph == null)
                return new NFLGraphRegisterBytecode(Array.Empty<Vector4>(), Array.Empty<Vector4>(),
                    Array.Empty<uint>(), Array.Empty<Vector4>(), new[] { "Graph is null." }, 1);

            var ports = new List<Port>();
            int count=outputs==null ? graph.NodeCount : outputs.Count;
            for (int programIndex=0;programIndex<count;programIndex++)
            {
                int nodeIndex=programIndex;
                if (outputs!=null)
                {
                    var result=outputs[programIndex];
                    graph=result.Graph;
                    nodeIndex=graph.FindNodeIndex(result.NodeId);
                    if (nodeIndex<0) throw new ArgumentException($"Missing NoiseFlow output on {result.name}.");
                }
                int instructionStart = state.instructions.Count;
                int operandStart = state.operands.Count;
                state.nextRegister = 0u;
                state.cachedNodes.Clear();
                state.activeNodes.Clear();
                ports.Clear();
                object model = graph.GetNode(nodeIndex)?.model;
                if (model == null)
                {
                    AddInvalidProgram(state, instructionStart, operandStart,
                        "Node " + nodeIndex + " has no model.");
                    continue;
                }

                AttributePortSource.GetPorts(model, ports);
                Port output = FindOutputPort(ports);
                if (output == null)
                {
                    AddInvalidProgram(state, instructionStart, operandStart,
                        "Node " + nodeIndex + " has no output port.");
                    continue;
                }

                uint position = Emit(state, NFLRegisterOpcode.Position, Array.Empty<uint>(), Vector4.zero);
                uint graphScale = EmitConstant(state, graph.scale);
                position = Emit(state, NFLRegisterOpcode.ScaleDomainPosition,
                    new[] { position, graphScale }, Vector4.zero);
                if (!TryCompileNode(state, graph, nodeIndex, output.name, position,
                    out uint outputRegister))
                {
                    AddInvalidProgram(state, instructionStart, operandStart, "Node " + nodeIndex +
                        " (" + model.GetType().Name + ") is unsupported or has an invalid connection.");
                    continue;
                }

                state.maxRegisterCount = Mathf.Max(state.maxRegisterCount, (int)state.nextRegister);
                NFLRegisterValueType outputType = GetValueType(output.typeName);
                state.programs.Add(new Vector4(instructionStart,
                    state.instructions.Count - instructionStart, outputRegister, (float)outputType));
            }

            return new NFLGraphRegisterBytecode(state.instructions.ToArray(),
                state.parameters.ToArray(), state.operands.ToArray(), state.programs.ToArray(),
                state.errors.ToArray(), Mathf.Max(1, state.maxRegisterCount));
        }

        private static bool TryCompileNode(CompileState state, NFLGraph graph, int nodeIndex,
            string outputName, uint position, out uint result)
        {
            result = 0u;
            CompileKey key = new CompileKey { node = nodeIndex, output = outputName, position = position };
            if (state.cachedNodes.TryGetValue(key, out result)) return true;
            if (nodeIndex < 0 || nodeIndex >= graph.NodeCount || !state.activeNodes.Add(nodeIndex))
                return false;

            try
            {
                object model = graph.GetNode(nodeIndex)?.model;
                if (model == null) return false;
                MemberInfo outputMember = GetPortMember(model.GetType(), outputName, PortDirection.Output);
                if (outputMember == null) return false;

                if (!IsResult(outputMember))
                {
                    result = EmitConstant(state, ReadMember(outputMember, model));
                    state.cachedNodes[key] = result;
                    return true;
                }

                string type = model.GetType().Name;
                if (type == "VariableNode")
                {
                    result = EmitConstant(state, graph.GetVariableValue(
                        ((NFLGraphNodes.VariableNode)model).variableName));
                    state.cachedNodes[key] = result;
                    return true;
                }
                if (type == "FormulaNode") return CompileFormula(state, graph, nodeIndex, position, key, out result);
                if (type == "AddNode") return CompileBinary(state, graph, nodeIndex, position, "A", "B", NFLRegisterOpcode.Add, key, out result);
                if (type == "SubtractNode") return CompileBinary(state, graph, nodeIndex, position, "A", "B", NFLRegisterOpcode.Subtract, key, out result);
                if (type == "MultiplyNode") return CompileBinary(state, graph, nodeIndex, position, "A", "B", NFLRegisterOpcode.Multiply, key, out result);
                if (type == "DivideNode") return CompileBinary(state, graph, nodeIndex, position, "A", "B", NFLRegisterOpcode.Divide, key, out result);
                if (type == "MinNode") return CompileBinary(state, graph, nodeIndex, position, "A", "B", NFLRegisterOpcode.Min, key, out result);
                if (type == "MaxNode") return CompileBinary(state, graph, nodeIndex, position, "A", "B", NFLRegisterOpcode.Max, key, out result);
                if (type == "PowNode") return CompileBinary(state, graph, nodeIndex, position, "A", "B", NFLRegisterOpcode.Pow, key, out result);
                if (type == "ModulusNode") return CompileInputs(state, graph, nodeIndex, position,
                    new[] { "Value", "Modulus" }, NFLRegisterOpcode.Modulus, Vector4.zero, key, out result);
                if (type == "AbsNode") return CompileUnary(state, graph, nodeIndex, position, "Value", NFLRegisterOpcode.Abs, key, out result);
                if (type == "SinNode") return CompileUnary(state, graph, nodeIndex, position, "Value", NFLRegisterOpcode.Sin, key, out result);
                if (type == "CosNode") return CompileUnary(state, graph, nodeIndex, position, "Value", NFLRegisterOpcode.Cos, key, out result);
                if (type == "TanNode") return CompileUnary(state, graph, nodeIndex, position, "Value", NFLRegisterOpcode.Tan, key, out result);
                if (type == "ASinNode") return CompileUnary(state, graph, nodeIndex, position, "Value", NFLRegisterOpcode.ASin, key, out result);
                if (type == "ACosNode") return CompileUnary(state, graph, nodeIndex, position, "Value", NFLRegisterOpcode.ACos, key, out result);
                if (type == "ATanNode") return CompileUnary(state, graph, nodeIndex, position, "Value", NFLRegisterOpcode.ATan, key, out result);
                if (type == "ScaleOffsetNode") return CompileScaleOffset(state, graph, nodeIndex, position, key, out result);

                if (type == "ValueBasisNode") return CompileBasis(state, graph, nodeIndex, position, NFLRegisterOpcode.BasisValue, key, out result);
                if (type == "GradientBasisNode") return CompileBasis(state, graph, nodeIndex, position, NFLRegisterOpcode.BasisGradient, key, out result);
                if (type == "GradValBasisNode") return CompileBasis(state, graph, nodeIndex, position, NFLRegisterOpcode.BasisGradVal, key, out result);
                if (type == "SimplexBasisNode") return CompileBasis(state, graph, nodeIndex, position, NFLRegisterOpcode.BasisSimplex, key, out result);
                if (type == "CellularBasisNode") return CompileCellular(state, graph, nodeIndex, position, key, out result);
                if (type == "FractalNode") return CompileFractal(state, graph, nodeIndex, position, key, out result);

                if (type == "ScaleDomainNode") return CompileDomainTransform(state, graph, nodeIndex, outputName, position, "Scale", NFLRegisterOpcode.ScaleDomainPosition, key, out result);
                if (type == "ScaleXNode") return CompileDomainTransform(state, graph, nodeIndex, outputName, position, "Scale", NFLRegisterOpcode.ScaleXPosition, key, out result);
                if (type == "ScaleYNode") return CompileDomainTransform(state, graph, nodeIndex, outputName, position, "Scale", NFLRegisterOpcode.ScaleYPosition, key, out result);
                if (type == "ScaleZNode") return CompileDomainTransform(state, graph, nodeIndex, outputName, position, "Scale", NFLRegisterOpcode.ScaleZPosition, key, out result);
                if (type == "TranslateDomainNode") return CompileDomainTransform(state, graph, nodeIndex, outputName, position, "Offset", NFLRegisterOpcode.TranslateDomainPosition, key, out result);
                if (type == "TranslateXNode") return CompileDomainTransform(state, graph, nodeIndex, outputName, position, "Offset", NFLRegisterOpcode.TranslateXPosition, key, out result);
                if (type == "TranslateYNode") return CompileDomainTransform(state, graph, nodeIndex, outputName, position, "Offset", NFLRegisterOpcode.TranslateYPosition, key, out result);
                if (type == "TranslateZNode") return CompileDomainTransform(state, graph, nodeIndex, outputName, position, "Offset", NFLRegisterOpcode.TranslateZPosition, key, out result);
                if (type == "RotateDomainNode") return CompileRotateDomain(state, graph, nodeIndex, outputName, position, key, out result);

                if (type == "BlendNode") return CompileInputs(state, graph, nodeIndex, position, new[] { "Low", "High", "Control" }, NFLRegisterOpcode.Blend, Vector4.zero, key, out result);
                if (type == "SelectNode") return CompileInputs(state, graph, nodeIndex, position, new[] { "Low", "High", "Control", "Threshold", "Falloff" }, NFLRegisterOpcode.Select, Vector4.zero, key, out result);
                if (type == "ClampNode") return CompileInputs(state, graph, nodeIndex, position, new[] { "Value", "Low", "High" }, NFLRegisterOpcode.Clamp, Vector4.zero, key, out result);
                if (type == "BiasNode") return CompileInputs(state, graph, nodeIndex, position, new[] { "Value", "Bias" }, NFLRegisterOpcode.Bias, Vector4.zero, key, out result);
                if (type == "GainNode") return CompileInputs(state, graph, nodeIndex, position, new[] { "Value", "Gain" }, NFLRegisterOpcode.Gain, Vector4.zero, key, out result);
                if (type == "TiersNode") return CompileInputs(state, graph, nodeIndex, position, new[] { "Value", "Tier Count" }, NFLRegisterOpcode.Tiers, Vector4.zero, key, out result);
                if (type == "SmoothTiersNode") return CompileInputs(state, graph, nodeIndex, position, new[] { "Value", "Tier Count" }, NFLRegisterOpcode.SmoothTiers, Vector4.zero, key, out result);
                if (type == "TerracingNode") return CompileInputs(state, graph, nodeIndex, position,
                    new[] { "Value", "Modulus", "Offset", "Strength" }, NFLRegisterOpcode.Terracing, Vector4.zero, key, out result);
                if (type == "SigmoidNode") return CompileInputs(state, graph, nodeIndex, position, new[] { "Value", "Center", "Ramp" }, NFLRegisterOpcode.Sigmoid, Vector4.zero, key, out result);
                if (type == "RadialNode") return EmitCached(state, NFLRegisterOpcode.Radial, new[] { position }, Vector4.zero, key, out result);
                if (type == "XNode") return EmitCached(state, NFLRegisterOpcode.CoordinateX, new[] { position }, Vector4.zero, key, out result);
                if (type == "YNode") return EmitCached(state, NFLRegisterOpcode.CoordinateY, new[] { position }, Vector4.zero, key, out result);
                if (type == "ZNode") return EmitCached(state, NFLRegisterOpcode.CoordinateZ, new[] { position }, Vector4.zero, key, out result);
                if (type == "DXNode") return CompileDerivative(state, graph, nodeIndex, position, NFLRegisterOpcode.DerivativeX, key, out result);
                if (type == "DYNode") return CompileDerivative(state, graph, nodeIndex, position, NFLRegisterOpcode.DerivativeY, key, out result);
                if (type == "DZNode") return CompileDerivative(state, graph, nodeIndex, position, NFLRegisterOpcode.DerivativeZ, key, out result);
                if (type == "RandomizeNode") return CompileInputs(state, graph, nodeIndex, position, new[] { "Value", "Seed" }, NFLRegisterOpcode.Randomize, Vector4.zero, key, out result);
                if (type == "StepNode") return CompileInputs(state, graph, nodeIndex, position, new[] { "Value", "Control" }, NFLRegisterOpcode.Step, Vector4.zero, key, out result);
                if (type == "LinearStepNode") return CompileInputs(state, graph, nodeIndex, position, new[] { "Value", "Low", "High" }, NFLRegisterOpcode.LinearStep, Vector4.zero, key, out result);
                if (type == "SmoothStepNode") return CompileInputs(state, graph, nodeIndex, position, new[] { "Value", "Low", "High" }, NFLRegisterOpcode.SmoothStep, Vector4.zero, key, out result);
                if (type == "SmootherStepNode") return CompileInputs(state, graph, nodeIndex, position, new[] { "Value", "Low", "High" }, NFLRegisterOpcode.SmootherStep, Vector4.zero, key, out result);
                if (type == "CurveSectionNode") return CompileInputs(state, graph, nodeIndex, position, new[] { "Control", "T0", "T1", "Value 0", "Value 1" }, NFLRegisterOpcode.CurveSection, Vector4.zero, key, out result);
                if (type == "HexTileNode") return CompileHexTile(state, graph, nodeIndex, position, key, out result);
                if (type == "HexBumpNode") return CompileHexBump(state, graph, nodeIndex, position, key, out result);
                if (type == "ExtractRedNode") return CompileUnary(state, graph, nodeIndex, position, "Color", NFLRegisterOpcode.ExtractRed, key, out result);
                if (type == "ExtractGreenNode") return CompileUnary(state, graph, nodeIndex, position, "Color", NFLRegisterOpcode.ExtractGreen, key, out result);
                if (type == "ExtractBlueNode") return CompileUnary(state, graph, nodeIndex, position, "Color", NFLRegisterOpcode.ExtractBlue, key, out result);
                if (type == "ExtractAlphaNode") return CompileUnary(state, graph, nodeIndex, position, "Color", NFLRegisterOpcode.ExtractAlpha, key, out result);
                if (type == "GrayscaleNode") return CompileUnary(state, graph, nodeIndex, position, "Value", NFLRegisterOpcode.Grayscale, key, out result);
                if (type == "CombineRGBANode") return CompileInputs(state, graph, nodeIndex, position, new[] { "Red", "Green", "Blue", "Alpha" }, NFLRegisterOpcode.CombineRGBA, Vector4.zero, key, out result);
                if (type == "CombineHSVANode") return CompileInputs(state, graph, nodeIndex, position, new[] { "Hue", "Saturation", "Value", "Alpha" }, NFLRegisterOpcode.CombineHSVA, Vector4.zero, key, out result);

                return false;
            }
            finally { state.activeNodes.Remove(nodeIndex); }
        }

        private static bool CompileBinary(CompileState state, NFLGraph graph, int node, uint position,
            string a, string b, NFLRegisterOpcode opcode, CompileKey key, out uint result) =>
            CompileInputs(state, graph, node, position, new[] { a, b }, opcode, Vector4.zero, key, out result);

        private static bool CompileScaleOffset(CompileState state, NFLGraph graph, int node,
            uint position, CompileKey key, out uint result)
        {
            if (!TryCompileInput(state, graph, node, "Value", position, out uint value) ||
                !TryCompileInput(state, graph, node, "Scale", position, out uint scale) ||
                !TryCompileInput(state, graph, node, "Offset", position, out uint offset))
            {
                result = 0u;
                return false;
            }

            uint scaledValue = Emit(state, NFLRegisterOpcode.Multiply,
                new[] { value, scale }, Vector4.zero);
            result = EmitCached(state, NFLRegisterOpcode.Add,
                new[] { scaledValue, offset }, Vector4.zero, key);
            return true;
        }

        private static bool CompileFormula(CompileState state, NFLGraph graph, int node,
            uint position, CompileKey key, out uint result)
        {
            NFLGraphNodes.FormulaNode formula = (NFLGraphNodes.FormulaNode)graph.GetNode(node).model;
            NFLFormulaParseResult parsed = NFLFormulaParser.Parse(formula.expression);
            if (!string.IsNullOrEmpty(parsed.Error))
                state.errors.Add("Node " + node + " (Formula): " + parsed.Error);

            NFLFormulaExpression expression = parsed.Expression;
            if (expression == null) expression = new NFLFormulaVariable("x");
            if (!CompileFormulaExpression(state, graph, node, position, expression, out result)) return false;
            state.cachedNodes[key] = result;
            return true;
        }

        private static bool CompileFormulaExpression(CompileState state, NFLGraph graph, int node,
            uint position, NFLFormulaExpression expression, out uint result)
        {
            if (expression is NFLFormulaConstant constant)
            {
                result = EmitConstant(state, constant.Value);
                return true;
            }
            if (expression is NFLFormulaVariable variable)
                return TryCompileInput(state, graph, node, variable.Name, position, out result);
            if (expression is NFLFormulaOperation operation)
            {
                if (!CompileFormulaExpression(state, graph, node, position, operation.Left, out uint left))
                {
                    result = 0u;
                    return false;
                }
                if (operation.Right == null)
                {
                    result = Emit(state, operation.Opcode, new[] { left }, Vector4.zero);
                    return true;
                }
                if (!CompileFormulaExpression(state, graph, node, position, operation.Right, out uint right))
                {
                    result = 0u;
                    return false;
                }
                if (operation.Third != null)
                {
                    if (!CompileFormulaExpression(state, graph, node, position, operation.Third, out uint third))
                    {
                        result = 0u;
                        return false;
                    }
                    result = Emit(state, operation.Opcode, new[] { left, right, third }, Vector4.zero);
                    return true;
                }
                result = Emit(state, operation.Opcode, new[] { left, right }, Vector4.zero);
                return true;
            }
            result = 0u;
            return false;
        }

        private static bool CompileUnary(CompileState state, NFLGraph graph, int node, uint position,
            string input, NFLRegisterOpcode opcode, CompileKey key, out uint result) =>
            CompileInputs(state, graph, node, position, new[] { input }, opcode, Vector4.zero, key, out result);

        private static bool CompileInputs(CompileState state, NFLGraph graph, int node, uint position,
            string[] inputs, NFLRegisterOpcode opcode, Vector4 parameters, CompileKey key, out uint result,
            uint[] prefixOperands = null)
        {
            int prefixCount = prefixOperands == null ? 0 : prefixOperands.Length;
            var registers = new uint[prefixCount + inputs.Length];
            if (prefixOperands != null) Array.Copy(prefixOperands, registers, prefixCount);
            for (int i = 0; i < inputs.Length; i++)
            {
                if (!TryCompileInput(state, graph, node, inputs[i], position,
                    out registers[prefixCount + i]))
                {
                    result = 0u;
                    return false;
                }
            }
            result = EmitCached(state, opcode, registers, parameters, key);
            return true;
        }

        private static bool CompileBasis(CompileState state, NFLGraph graph, int node, uint position,
            NFLRegisterOpcode opcode, CompileKey key, out uint result)
        {
            if (!TryCompileInput(state, graph, node, "Seed", position, out uint seed) ||
                !TryCompileInput(state, graph, node, "Scale", position, out uint scale))
            {
                result = 0u;
                return false;
            }
            NFLGraphNodes.NFLBasisNode basis = (NFLGraphNodes.NFLBasisNode)graph.GetNode(node).model;
            return EmitNodeInputs(state, graph, node, position, new[] { position, seed, scale }, opcode,
                new Vector4((float)basis.interp, 0f, 0f, 0f), key, out result);
        }

        private static bool CompileCellular(CompileState state, NFLGraph graph, int node, uint position,
            CompileKey key, out uint result)
        {
            if (!TryCompileInput(state, graph, node, "Seed", position, out uint seed) ||
                !TryCompileInput(state, graph, node, "Scale", position, out uint scale))
            {
                result = 0u;
                return false;
            }
            NFLGraphNodes.CellularBasisNode basis = (NFLGraphNodes.CellularBasisNode)graph.GetNode(node).model;
            return EmitNodeInputs(state, graph, node, position, new[] { position, seed, scale },
                NFLRegisterOpcode.BasisCellular,
                new Vector4(0f, (float)basis.mode, (float)basis.dist, 0f), key, out result);
        }

        private static bool CompileHexTile(CompileState state, NFLGraph graph, int node, uint position,
            CompileKey key, out uint result)
        {
            if (!TryCompileInput(state, graph, node, "Seed", position, out uint seed))
            {
                result = 0u;
                return false;
            }
            if (!TryCompileInput(state, graph, node, "Scale", position, out uint scale))
            {
                result = 0u;
                return false;
            }
            uint scaledPosition = Emit(state, NFLRegisterOpcode.ScaleDomainPosition,
                new[] { position, scale }, Vector4.zero);
            return EmitNodeInputs(state, graph, node, position, new[] { scaledPosition, seed },
                NFLRegisterOpcode.HexTile, Vector4.zero, key, out result);
        }

        private static bool CompileHexBump(CompileState state, NFLGraph graph, int node, uint position,
            CompileKey key, out uint result)
        {
            if (!TryCompileInput(state, graph, node, "Scale", position, out uint scale))
            {
                result = 0u;
                return false;
            }
            uint scaledPosition = Emit(state, NFLRegisterOpcode.ScaleDomainPosition,
                new[] { position, scale }, Vector4.zero);
            return EmitNodeInputs(state, graph, node, position, new[] { scaledPosition },
                NFLRegisterOpcode.HexBump, Vector4.zero, key, out result);
        }

        private static bool CompileFractal(CompileState state, NFLGraph graph, int node, uint position,
            CompileKey key, out uint result)
        {
            NFLGraphNodes.FractalNode fractal = (NFLGraphNodes.FractalNode)graph.GetNode(node).model;
            return CompileInputs(state, graph, node, position,
                new[] { "Seed", "Octaves", "Lacunarity", "Persistence", "Scale" },
                NFLRegisterOpcode.Fractal,
                new Vector4((float)fractal.fractal, (float)fractal.basis,
                    (float)fractal.interp, 0f), key, out result,
                prefixOperands: new[] { position });
        }

        private static bool CompileDomainTransform(CompileState state, NFLGraph graph, int node,
            string outputName, uint position, string parameterName, NFLRegisterOpcode opcode,
            CompileKey key, out uint result)
        {
            if (!TryCompileInput(state, graph, node, parameterName, position, out uint parameter))
            {
                result = 0u;
                return false;
            }
            uint transformedPosition = Emit(state, opcode, new[] { position, parameter }, Vector4.zero);
            if (!TryCompileInput(state, graph, node, "Value", transformedPosition, out result)) return false;
            state.cachedNodes[key] = result;
            return true;
        }

        private static bool CompileRotateDomain(CompileState state, NFLGraph graph, int node,
            string outputName, uint position, CompileKey key, out uint result)
        {
            if (!TryCompileInput(state, graph, node, "Angle", position, out uint angle) ||
                !TryCompileInput(state, graph, node, "Axis", position, out uint axis))
            {
                result = 0u;
                return false;
            }
            uint transformedPosition = Emit(state, NFLRegisterOpcode.RotateDomainPosition,
                new[] { position, angle, axis }, Vector4.zero);
            if (!TryCompileInput(state, graph, node, "Value", transformedPosition, out result)) return false;
            state.cachedNodes[key] = result;
            return true;
        }

        private static bool CompileDerivative(CompileState state, NFLGraph graph, int node,
            uint position, NFLRegisterOpcode opcode, CompileKey key, out uint result)
        {
            if (!TryCompileInput(state, graph, node, "Spacing", position, out uint spacing) ||
                !TryCompileInput(state, graph, node, "Value", position, out uint original))
            {
                result = 0u;
                return false;
            }
            NFLRegisterOpcode coordinateOpcode = opcode == NFLRegisterOpcode.DerivativeX
                ? NFLRegisterOpcode.TranslateXPosition : opcode == NFLRegisterOpcode.DerivativeY
                    ? NFLRegisterOpcode.TranslateYPosition : NFLRegisterOpcode.TranslateZPosition;
            uint shiftedPosition = Emit(state, coordinateOpcode, new[] { position, spacing }, Vector4.zero);
            if (!TryCompileInput(state, graph, node, "Value", shiftedPosition, out uint shifted))
            {
                result = 0u;
                return false;
            }
            result = EmitCached(state, opcode, new[] { original, shifted, spacing }, Vector4.zero, key);
            return true;
        }

        private static bool TryCompileInput(CompileState state, NFLGraph graph, int targetNode,
            string inputName, uint position, out uint result)
        {
            result = 0u;
            object model = graph.GetNode(targetNode)?.model;
            MemberInfo inputMember = GetPortMember(model?.GetType(), inputName, PortDirection.Input);
            for (int i = 0; i < graph.Connections.Count; i++)
            {
                GraphConnection connection = graph.Connections[i];
                if (connection.targetNode != targetNode || !string.Equals(connection.inputName,
                    inputName, StringComparison.OrdinalIgnoreCase)) continue;
                if (!TryCompileNode(state, graph, connection.sourceNode, connection.outputName,
                    position, out result)) return false;
                if (inputMember != null && GetMemberType(inputMember) == typeof(Vector3))
                {
                    object sourceModel = graph.GetNode(connection.sourceNode)?.model;
                    MemberInfo outputMember = GetPortMember(sourceModel?.GetType(),
                        connection.outputName, PortDirection.Output);
                    if (outputMember != null && GetMemberType(outputMember) == typeof(float))
                        result = Emit(state, NFLRegisterOpcode.BroadcastVector3,
                            new[] { result }, Vector4.zero);
                }
                result = AddGraphSeed(state, graph, inputName, inputMember, result);
                return true;
            }
            if (inputMember != null)
            {
                result = EmitConstant(state, ReadMember(inputMember, model));
                result = AddGraphSeed(state, graph, inputName, inputMember, result);
                return true;
            }
            if (model is NFLGraphNodes.FormulaNode)
            {
                result = EmitConstant(state,
                    ((NFLGraphNodes.FormulaNode)model).GetVariableDefault(inputName));
                return true;
            }
            return false;
        }

        private static uint AddGraphSeed(CompileState state, NFLGraph graph, string inputName,
            MemberInfo inputMember, uint seed)
        {
            if (graph.seed == 0 || inputMember == null || GetMemberType(inputMember) != typeof(int) ||
                !string.Equals(inputName, "Seed", StringComparison.OrdinalIgnoreCase)) return seed;
            uint graphSeed = EmitConstant(state, graph.seed);
            return Emit(state, NFLRegisterOpcode.Add, new[] { seed, graphSeed }, Vector4.zero);
        }

        private static bool EmitNodeInputs(CompileState state, NFLGraph graph, int node, uint position,
            uint[] registers, NFLRegisterOpcode opcode, Vector4 parameters, CompileKey key,
            out uint result)
        {
            result = EmitCached(state, opcode, registers, parameters, key);
            return true;
        }

        private static uint EmitCached(CompileState state, NFLRegisterOpcode opcode, uint[] registers,
            Vector4 parameters, CompileKey key)
        {
            uint result = Emit(state, opcode, registers, parameters);
            state.cachedNodes[key] = result;
            return result;
        }

        private static bool EmitCached(CompileState state, NFLRegisterOpcode opcode, uint[] registers,
            Vector4 parameters, CompileKey key, out uint result)
        {
            result = EmitCached(state, opcode, registers, parameters, key);
            return true;
        }

        private static uint EmitConstant(CompileState state, object value)
        {
            Vector4 parameter = Vector4.zero;
            if (value is Vector3 vector) parameter = new Vector4(vector.x, vector.y, vector.z, 0f);
            else if (value is Color color) parameter = new Vector4(color.r, color.g, color.b, color.a);
            else if (value is bool boolean) parameter.x = boolean ? 1f : 0f;
            else if (value is int integer) parameter.x = integer;
            else if (value is float number) parameter.x = number;
            return Emit(state, NFLRegisterOpcode.Constant, Array.Empty<uint>(), parameter);
        }

        private static uint Emit(CompileState state, NFLRegisterOpcode opcode, uint[] operands,
            Vector4 parameters)
        {
            uint destination = state.nextRegister++;
            uint operandStart = (uint)state.operands.Count;
            state.operands.AddRange(operands);
            state.instructions.Add(new Vector4((float)opcode, destination, operandStart, operands.Length));
            state.parameters.Add(parameters);
            return destination;
        }

        private static void AddInvalidProgram(CompileState state, int instructionStart,
            int operandStart, string error)
        {
            state.instructions.RemoveRange(instructionStart, state.instructions.Count - instructionStart);
            state.parameters.RemoveRange(instructionStart, state.parameters.Count - instructionStart);
            state.operands.RemoveRange(operandStart, state.operands.Count - operandStart);
            state.programs.Add(new Vector4(instructionStart, 0f, 0f, 0f));
            state.errors.Add(error);
        }

        private static Port FindOutputPort(List<Port> ports)
        {
            for (int i = 0; i < ports.Count; i++)
                if (ports[i] != null && ports[i].direction == PortDirection.Output && ports[i].isResult)
                    return ports[i];
            for (int i = 0; i < ports.Count; i++)
                if (ports[i] != null && ports[i].direction == PortDirection.Output) return ports[i];
            return null;
        }

        private static MemberInfo GetPortMember(Type type, string portName, PortDirection direction)
        {
            MemberInfo member = AttributePortSource.GetMember(type, portName, direction);
            if (member != null || type == null) return member;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            for (Type current = type; current != null; current = current.BaseType)
                foreach (MemberInfo candidate in current.GetMembers(flags | BindingFlags.DeclaredOnly))
                {
                    PortAttribute attribute = candidate.GetCustomAttribute<PortAttribute>(true);
                    string name = attribute?.Name ?? candidate.Name;
                    if (attribute != null && attribute.Direction == direction &&
                        string.Equals(name, portName, StringComparison.OrdinalIgnoreCase)) return candidate;
                }
            return null;
        }

        private static object ReadMember(MemberInfo member, object model) => member is FieldInfo field
            ? field.GetValue(model) : member is PropertyInfo property ? property.GetValue(model) : null;

        private static Type GetMemberType(MemberInfo member) => member is FieldInfo field
            ? field.FieldType : member is PropertyInfo property ? property.PropertyType : null;

        private static bool IsResult(MemberInfo member) => member.IsDefined(typeof(ResultAttribute), true);

        private static NFLRegisterValueType GetValueType(string typeName)
        {
            if (typeName == "Vector3" || typeName == typeof(Vector3).FullName) return NFLRegisterValueType.Vector3;
            if (typeName == "Color" || typeName == typeof(Color).FullName) return NFLRegisterValueType.Color;
            if (typeName == "int" || typeName == "bool") return NFLRegisterValueType.Integer;
            return NFLRegisterValueType.Float;
        }

    }

    public class NFLGraphRegisterGpuProgram : IDisposable
    {
        private const int Vector4Stride = sizeof(float) * 4;
        private const int Vector3Stride = sizeof(float) * 3;
        private const int PointThreadsPerGroup = 64;
        private readonly ComputeBuffer instructions;
        private readonly ComputeBuffer parameters;
        private readonly ComputeBuffer operands;
        private readonly ComputeBuffer programs;
        private ComputeBuffer registerValues;
        private readonly int registerCount;
        private bool disposed;

        public int ProgramCount { get; }
        public int RegisterCount => registerCount;
        public string[] Errors { get; }

        public NFLGraphRegisterGpuProgram(NFLGraphRegisterBytecode bytecode)
        {
            ProgramCount = bytecode.Programs.Length;
            Errors = bytecode.Errors;
            registerCount = Mathf.Max(1, bytecode.RegisterCount);
            instructions = CreateBuffer(bytecode.Instructions);
            parameters = CreateBuffer(bytecode.Parameters);
            programs = CreateBuffer(bytecode.Programs);
            int operandCount = Mathf.Max(1, bytecode.Operands.Length);
            operands = new ComputeBuffer(operandCount, sizeof(uint), ComputeBufferType.Structured);
            if (bytecode.Operands.Length == 0) operands.SetData(new uint[] { 0u });
            else operands.SetData(bytecode.Operands);
        }

        public void Bind(ComputeShader shader, int kernel, int invocationCount)
        {
            if (disposed) throw new ObjectDisposedException(nameof(NFLGraphRegisterGpuProgram));
            if (shader == null) throw new ArgumentNullException(nameof(shader));
            int requiredCount = Mathf.Max(1, invocationCount * registerCount);
            if (registerValues == null || registerValues.count < requiredCount)
            {
                if (registerValues != null)
                {
                    registerValues.Dispose();
                    registerValues = null;
                }
                registerValues = new ComputeBuffer(requiredCount, Vector4Stride, ComputeBufferType.Structured);
            }
            shader.SetBuffer(kernel, "_RegisterInstructions", instructions);
            shader.SetBuffer(kernel, "_RegisterParameters", parameters);
            shader.SetBuffer(kernel, "_RegisterOperands", operands);
            shader.SetBuffer(kernel, "_RegisterPrograms", programs);
            shader.SetBuffer(kernel, "_RegisterValues", registerValues);
            shader.SetInt("_RegisterStride", registerCount);
        }

        public void DispatchPoints(ComputeShader shader, ComputeBuffer inputPoints,
            ComputeBuffer outputValues, int outputProgram, int pointCount, int dimension)
        {
            DispatchPoints(shader, inputPoints, outputValues, outputProgram, pointCount, dimension, 1f);
        }

        public void DispatchPoints(ComputeShader shader, ComputeBuffer inputPoints,
            ComputeBuffer outputValues, int outputProgram, int pointCount, int dimension, float positionScale)
        {
            if (shader == null) throw new ArgumentNullException(nameof(shader));
            if (inputPoints == null) throw new ArgumentNullException(nameof(inputPoints));
            if (outputValues == null) throw new ArgumentNullException(nameof(outputValues));
            if (pointCount <= 0) return;
            ValidatePointDispatch(outputProgram, dimension);
            int kernel = shader.FindKernel("EvaluatePoints");
            Bind(shader, kernel, pointCount);
            shader.SetBuffer(kernel, "_InputPoints", inputPoints);
            shader.SetBuffer(kernel, "_PointResults", outputValues);
            SetPointDispatch(shader, kernel, outputProgram, pointCount, dimension, positionScale);
        }

        public void DispatchPoints(ComputeShader shader, Vector3[] inputPoints,
            ComputeBuffer outputValues, int outputProgram, int dimension, float positionScale = 1f)
        {
            if (shader == null) throw new ArgumentNullException(nameof(shader));
            if (inputPoints == null) throw new ArgumentNullException(nameof(inputPoints));
            DispatchVector3Array(shader, inputPoints, inputPoints.Length, outputValues, outputProgram, dimension, positionScale);
        }

        public void DispatchPoints(ComputeShader shader, NativeArray<Vector3> inputPoints,
            ComputeBuffer outputValues, int outputProgram, int dimension, float positionScale = 1f)
        {
            if (shader == null) throw new ArgumentNullException(nameof(shader));
            if (!inputPoints.IsCreated) throw new ArgumentException("The input point array is not created.", nameof(inputPoints));
            if (outputValues == null) throw new ArgumentNullException(nameof(outputValues));
            int pointCount = inputPoints.Length;
            if (pointCount <= 0) return;
            ValidatePointDispatch(outputProgram, dimension);
            var pointBuffer = new ComputeBuffer(pointCount, Vector3Stride, ComputeBufferType.Structured);
            try
            {
                pointBuffer.SetData(inputPoints);
                DispatchVector3Buffer(shader, pointBuffer, pointCount, outputValues,
                    outputProgram, dimension, positionScale);
            }
            finally
            {
                pointBuffer.Dispose();
            }
        }

        public void DispatchMeshVertices(ComputeShader shader, Mesh mesh, int vertexStream,
            ComputeBuffer outputValues, int outputProgram, int dimension, float positionScale = 1f)
        {
            if (shader == null) throw new ArgumentNullException(nameof(shader));
            if (mesh == null) throw new ArgumentNullException(nameof(mesh));
            if (outputValues == null) throw new ArgumentNullException(nameof(outputValues));
            int pointCount = mesh.vertexCount;
            if (pointCount <= 0) return;
            ValidatePointDispatch(outputProgram, dimension);

            int positionStream = mesh.GetVertexAttributeStream(VertexAttribute.Position);
            if (positionStream != vertexStream)
                throw new ArgumentException("The selected stream does not contain the mesh position attribute.", nameof(vertexStream));
            if (mesh.GetVertexAttributeFormat(VertexAttribute.Position) != VertexAttributeFormat.Float32)
                throw new NotSupportedException("Mesh stream evaluation currently requires Float32 positions.");
            int positionDimension = mesh.GetVertexAttributeDimension(VertexAttribute.Position);
            if (positionDimension < 2 || positionDimension > 3)
                throw new NotSupportedException("Mesh stream evaluation supports Vector2 or Vector3 positions.");

            mesh.vertexBufferTarget |= GraphicsBuffer.Target.Raw;
            GraphicsBuffer vertexBuffer = mesh.GetVertexBuffer(vertexStream);
            try
            {
                int kernel = shader.FindKernel("EvaluateMeshVertices");
                Bind(shader, kernel, pointCount);
                shader.SetBuffer(kernel, "_MeshVertexStream", vertexBuffer);
                shader.SetBuffer(kernel, "_PointResults", outputValues);
                shader.SetInt("_MeshVertexStrideBytes", mesh.GetVertexBufferStride(vertexStream));
                shader.SetInt("_MeshPositionOffsetBytes", mesh.GetVertexAttributeOffset(VertexAttribute.Position));
                shader.SetInt("_MeshPositionDimension", positionDimension);
                SetPointDispatch(shader, kernel, outputProgram, pointCount, dimension, positionScale);
            }
            finally
            {
                vertexBuffer.Dispose();
            }
        }

        private void DispatchVector3Array(ComputeShader shader, Vector3[] inputPoints, int pointCount,
            ComputeBuffer outputValues, int outputProgram, int dimension, float positionScale)
        {
            if (outputValues == null) throw new ArgumentNullException(nameof(outputValues));
            if (pointCount <= 0) return;
            ValidatePointDispatch(outputProgram, dimension);

            var pointBuffer = new ComputeBuffer(pointCount, Vector3Stride, ComputeBufferType.Structured);
            try
            {
                pointBuffer.SetData(inputPoints);
                DispatchVector3Buffer(shader, pointBuffer, pointCount, outputValues,
                    outputProgram, dimension, positionScale);
            }
            finally
            {
                pointBuffer.Dispose();
            }
        }

        private void DispatchVector3Buffer(ComputeShader shader, ComputeBuffer inputPoints,
            int pointCount, ComputeBuffer outputValues, int outputProgram, int dimension, float positionScale)
        {
            int kernel = shader.FindKernel("EvaluateVector3Points");
            Bind(shader, kernel, pointCount);
            shader.SetBuffer(kernel, "_InputVector3Points", inputPoints);
            shader.SetBuffer(kernel, "_PointResults", outputValues);
            SetPointDispatch(shader, kernel, outputProgram, pointCount, dimension, positionScale);
        }

        private void ValidatePointDispatch(int outputProgram, int dimension)
        {
            if (outputProgram < 0 || outputProgram >= ProgramCount)
                throw new ArgumentOutOfRangeException(nameof(outputProgram));
            if (dimension != 2 && dimension != 3)
                throw new ArgumentOutOfRangeException(nameof(dimension));
        }

        private static void SetPointDispatch(ComputeShader shader, int kernel, int outputProgram,
            int pointCount, int dimension, float positionScale)
        {
            shader.SetInt("_ProgramIndex", outputProgram);
            shader.SetInt("_PointCount", pointCount);
            shader.SetInt("_CoordinateDimension", dimension);
            shader.SetFloat("_PositionScale", positionScale);
            shader.Dispatch(kernel, (pointCount + PointThreadsPerGroup - 1) / PointThreadsPerGroup, 1, 1);
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            instructions.Dispose();
            parameters.Dispose();
            operands.Dispose();
            programs.Dispose();
            registerValues?.Dispose();
            registerValues = null;
        }

        private static ComputeBuffer CreateBuffer(Vector4[] values)
        {
            int count = Mathf.Max(1, values.Length);
            var buffer = new ComputeBuffer(count, Vector4Stride, ComputeBufferType.Structured);
            if (values.Length == 0) buffer.SetData(new[] { Vector4.zero });
            else buffer.SetData(values);
            return buffer;
        }
    }
}
