using System;
using UnityEngine;
using Mode = PiDev.WorldFlow.Terrain.HeightfieldObject.MeshingMode;

namespace PiDev.WorldFlow.Terrain
{
    internal partial class TerrainMesher
    {
        const int WordBits = 32;
        const int DispatchWords = 3;
        const int MaxGroups = 65535;
        bool Adaptive => mode == Mode.QuadTree || mode == Mode.ConcurrentBinaryTrees;
        ComputeBuffer state, leaves, reduction;
        GraphicsBuffer drawArgs, dispatchArgs;

        void ReleaseAdaptive()
        {
            state?.Dispose();
            leaves?.Dispose();
            reduction?.Dispose();
            dispatchArgs?.Dispose();
            drawArgs?.Dispose();
            state = leaves = reduction = null;
            drawArgs = dispatchArgs = null;
        }

        // Per-chunk indirect commands persist across localized edits. A job may only write
        // inside its original full-resolution index range. Both refinements cover disjoint
        // lattice triangles of area >= 1/2, so the dense grid is also the capacity bound.
        void EnsureDrawArgs()
        {
            if (drawArgs == null || drawArgs.count < chunks.Count)
            {
                drawArgs?.Dispose();
                drawArgs = new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.Raw,
                    chunks.Count, GraphicsBuffer.IndirectDrawArgs.size);
            }
        }

        void BuildAdaptive()
        {
            EnsureDrawArgs();
            shader.SetInt("_HasBiomes", hasBiomes ? 1 : 0);
            shader.SetFloat("_BiomeError", biomeError);
            dispatchArgs ??= new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.Raw,
                DispatchWords, sizeof(uint));
            Reserve(ref state, sampleCount, sizeof(uint));
            shader.SetFloat("_Error", errorLimit);
            shader.SetFloat("_Distance", lodDistance);
            shader.SetInt("_Jobs", work.Count);
            int width = fieldPitch - 2 * halo - 1;
            int depth = fieldArea / fieldPitch - 2 * halo - 1;
            int side = Math.Min(1 << levels, Mathf.NextPowerOfTwo(Math.Max(width, depth)));
            shader.SetInt("_Side", side);
            shader.SetInt("_MaxGroups", MaxGroups);
            shader.SetInt("_Samples", sampleCount);
            if (mode == Mode.QuadTree) Reserve(ref leaves, checked(sampleCount * 2 + 1), sizeof(uint));
            else Reserve(ref leaves, 1, sizeof(uint));
            shader.SetInt("_Quad", mode == Mode.QuadTree ? 1 : 0);
            int reset = shader.FindKernel("ResetAdaptive");
            shader.SetBuffer(reset, "_Leaves", leaves);
            shader.SetBuffer(reset, "_Draw", drawArgs);
            shader.SetBuffer(reset, "_Chunks", descriptors);
            shader.SetBuffer(reset, "_Dispatch", dispatchArgs);
            shader.SetBuffer(reset, "_State", state);
            Run(reset, sampleCount);

            if (mode == Mode.QuadTree)
            {
                int reduce = FieldKernel("ReduceQuad");
                for (int size = 2; size <= side; size *= 2)
                {
                    int columnsAtLevel = width / size;
                    int perChunk = columnsAtLevel * (depth / size);
                    if (perChunk == 0) break;
                    shader.SetInt("_Columns", columnsAtLevel);
                    shader.SetInt("_PerJob", perChunk);
                    shader.SetInt("_Size", size);
                    Run(reduce, perChunk * work.Count);
                }
                int mark = shader.FindKernel("MarkQuad");
                shader.SetBuffer(mark, "_State", state);
                shader.SetBuffer(mark, "_Chunks", descriptors);
                shader.SetBuffer(mark, "_Leaves", leaves);
                shader.SetBuffer(mark, "_Dispatch", dispatchArgs);
                Run(mark, sampleCount);
                int prepare = shader.FindKernel("QuadDispatch");
                shader.SetBuffer(prepare, "_Leaves", leaves);
                shader.SetBuffer(prepare, "_Dispatch", dispatchArgs);
                shader.Dispatch(prepare, 1, 1, 1);
                Emit("EmitQuad", false);
                return;
            }

            // Each square has two binary roots. One bit at the leftmost descendant encodes
            // a leaf. Word sums form a complete binary heap for rank-to-leaf selection.
            int columns = (width + side - 1) / side;
            int rows = (depth + side - 1) / side;
            int perJob = checked(columns * rows * 2 * side * side);
            int bits = checked(perJob * work.Count);
            int words = Mathf.NextPowerOfTwo((bits - 1) / WordBits + 1);
            Reserve(ref leaves, words, sizeof(uint));
            Reserve(ref reduction, checked(words * 2), sizeof(uint));
            shader.SetInt("_Columns", columns);
            shader.SetInt("_PerJob", perJob);
            shader.SetInt("_Words", words);
            int clearBits = shader.FindKernel("ClearBits");
            shader.SetBuffer(clearBits, "_Leaves", leaves);
            Run(clearBits, words);
            int diamonds = FieldKernel("ReduceDiamonds");
            int maxDepth = 0;
            for (int size = side; size > 1; size >>= 1) maxDepth += 2;
            shader.SetInt("_Depth", maxDepth);
            for (int level = maxDepth - 1; level >= 0; level--)
            {
                shader.SetInt("_Level", level);
                Run(diamonds, bits >> (maxDepth - level));
            }
            int update = shader.FindKernel("UpdateBits");
            shader.SetBuffer(update, "_Chunks", descriptors);
            shader.SetBuffer(update, "_State", state);
            shader.SetBuffer(update, "_Leaves", leaves);
            Run(update, bits);
            int count = shader.FindKernel("CountBits");
            shader.SetBuffer(count, "_Leaves", leaves);
            shader.SetBuffer(count, "_Tree", reduction);
            Run(count, words);
            int sum = shader.FindKernel("SumTree");
            shader.SetBuffer(sum, "_Tree", reduction);
            for (int n = words / 2; n > 0; n /= 2)
            {
                shader.SetInt("_Size", n);
                Run(sum, n);
            }
            int args = shader.FindKernel("TreeDispatch");
            shader.SetBuffer(args, "_Tree", reduction);
            shader.SetBuffer(args, "_Dispatch", dispatchArgs);
            shader.Dispatch(args, 1, 1, 1);
            Emit("EmitBinary", true);
        }

        int FieldKernel(string name)
        {
            int kernel = shader.FindKernel(name);
            shader.SetBuffer(kernel, "_State", state);
            shader.SetBuffer(kernel, "_Chunks", descriptors);
            shader.SetBuffer(kernel, "_Heights", heights);
            shader.SetBuffer(kernel, "_Vertices", vertices);
            return kernel;
        }

        void Run(int kernel, int total)
        {
            for (int first = 0; first < total;)
            {
                int count = Math.Min(MaxDispatch, total - first);
                shader.SetInt("_First", first);
                shader.SetInt("_Count", count);
                shader.Dispatch(kernel, (count + Threads - 1) / Threads, 1, 1);
                first += count;
            }
        }

        void Emit(string name, bool binary)
        {
            int kernel = shader.FindKernel(name);
            shader.SetBuffer(kernel, "_Chunks", descriptors);
            shader.SetBuffer(kernel, "_State", state);
            shader.SetBuffer(kernel, "_Leaves", leaves);
            shader.SetBuffer(kernel, "_Indices", indices);
            shader.SetBuffer(kernel, "_Draw", drawArgs);
            if (binary) shader.SetBuffer(kernel, "_Tree", reduction);
            shader.DispatchIndirect(kernel, dispatchArgs, 0);
        }

        int[] ReadIndices()
        {
            var result = new int[indexCount];
            indices.GetData(result, 0, 0, indexCount);
            if (!Adaptive) return result;
            var commands = new GraphicsBuffer.IndirectDrawArgs[chunks.Count];
            drawArgs.GetData(commands, 0, 0, chunks.Count);
            int used = 0;
            foreach (var chunk in chunks)
            {
                int count = (int)commands[chunk.slot].vertexCountPerInstance;
                if (count > chunk.cells.x * chunk.cells.y * IndicesPerCell)
                    throw new InvalidOperationException("Adaptive heightfield exceeded its chunk capacity.");
                Array.Copy(result, chunk.indexBase, result, used, count);
                used += count;
            }
            Array.Resize(ref result, used);
            return result;
        }
    }
}
