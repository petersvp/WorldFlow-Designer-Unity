using System;
using UnityEngine;
using Mode = PiDev.WorldFlow.Terrain.HeightfieldObject.MeshingMode;

namespace PiDev.WorldFlow.Terrain
{
    internal partial class TerrainMesher
    {
        const int WordBits = 32;
        const int MaxGroups = 65535;
        bool Adaptive => mode == Mode.QuadTree || mode == Mode.ConcurrentBinaryTrees;
        ComputeBuffer state, leaves, reduction;
        GraphicsBuffer drawArgs;

        void ReleaseAdaptive()
        {
            state?.Dispose();
            leaves?.Dispose();
            reduction?.Dispose();
            drawArgs?.Dispose();
            state = leaves = reduction = null;
            drawArgs = null;
        }

        // Per-chunk indirect commands persist across localized edits. A job may only write
        // inside its original full-resolution index range. Both refinements cover disjoint
        // lattice triangles of area >= 1/2, so the dense grid is also the capacity bound.
        void EnsureDrawArgs()
        {
            int commands = chunkBake ? work.Count : chunks.Count;
            int elements = baking ? checked(commands*CommandWords) : commands;
            if (drawArgs == null || drawArgs.count < elements)
            {
                drawArgs?.Dispose();
                drawArgs = baking ? new GraphicsBuffer(GraphicsBuffer.Target.Raw,elements,sizeof(uint)) :
                    new GraphicsBuffer(GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.Raw,
                        commands, GraphicsBuffer.IndirectDrawArgs.size);
            }
        }

        void BuildAdaptive()
        {
            EnsureDrawArgs();
            shader.SetInt("_HasBiomes", hasBiomes ? 1 : 0);
            shader.SetFloat("_BiomeError", biomeError);
            Reserve(ref state, sampleCount, sizeof(uint));
            shader.SetFloat("_Error", errorLimit);
            shader.SetFloat("_Distance", lodDistance);
            shader.SetInt("_Jobs", work.Count);
            int width = fieldPitch - 2 * halo - 1;
            int depth = fieldArea / fieldPitch - 2 * halo - 1;
            int side = Math.Min(1 << levels, Mathf.NextPowerOfTwo(Math.Max(width, depth)));
            shader.SetInt("_Side", side);
            shader.SetInt("_Samples", sampleCount);
            int columns = (width + side - 1) / side;
            int rows = (depth + side - 1) / side;
            int perJob = checked(columns * rows * 2 * side * side);
            int bits = checked(perJob * work.Count);
            int words = Mathf.NextPowerOfTwo((bits - 1) / WordBits + 1);
            if (mode == Mode.QuadTree) Reserve(ref leaves, checked(sampleCount * 2 + 1), sizeof(uint));
            else Reserve(ref leaves, words, sizeof(uint));
            shader.SetInt("_Quad", mode == Mode.QuadTree ? 1 : 0);
            int reset = ResolveKernel("ResetAdaptive");
            shader.SetBuffer(reset, "_Leaves", leaves);
            shader.SetBuffer(reset, "_Draw", drawArgs);
            shader.SetBuffer(reset, "_Chunks", descriptors);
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
                int mark = ResolveKernel("MarkQuad");
                shader.SetBuffer(mark, "_State", state);
                shader.SetBuffer(mark, "_Chunks", descriptors);
                shader.SetBuffer(mark, "_Leaves", leaves);
                Run(mark, sampleCount);
                Emit("EmitQuad", false, checked(width * depth * work.Count));
                return;
            }

            // Each square has two binary roots. One bit at the leftmost descendant encodes
            // a leaf. Word sums form a complete binary heap for rank-to-leaf selection.

            shader.SetInt("_Columns", columns);
            shader.SetInt("_PerJob", perJob);
            shader.SetInt("_Words", words);
            int clearBits = ResolveKernel("ClearBits");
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
            int update = ResolveKernel("UpdateBits");
            shader.SetBuffer(update, "_Chunks", descriptors);
            shader.SetBuffer(update, "_State", state);
            shader.SetBuffer(update, "_Leaves", leaves);
            Run(update, bits);
            if (baking)
            {
                // Bake dispatch already covers every potential leaf. No need to
                // build an indirect rank tree just to find the occupied bits.
                Emit("EmitBinaryBake",false,bits);
                return;
            }
            Reserve(ref reduction,checked(words*2),sizeof(uint));
            int count = ResolveKernel("CountBits");
            shader.SetBuffer(count, "_Leaves", leaves);
            shader.SetBuffer(count, "_Tree", reduction);
            Run(count, words);
            int sum = ResolveKernel("SumTree");
            shader.SetBuffer(sum, "_Tree", reduction);
            for (int n = words / 2; n > 0; n /= 2)
            {
                shader.SetInt("_Size", n);
                Run(sum, n);
            }
            Emit("EmitBinary", true, bits);
        }

        int FieldKernel(string name)
        {
            int kernel = ResolveKernel(name);
            shader.SetBuffer(kernel, "_State", state);
            shader.SetBuffer(kernel, "_Chunks", descriptors);
            shader.SetTexture(kernel,"_LodMap",heightLodMap != null ? heightLodMap : Texture2D.blackTexture);
            shader.SetInt("_LodLevels",levels);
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
                Submit(shader, kernel, (count + Threads - 1) / Threads);
                first += count;
            }
        }

        void Emit(string name, bool binary, int capacity)
        {
            int kernel = ResolveKernel(name);
            shader.SetBuffer(kernel, "_Chunks", descriptors);
            shader.SetBuffer(kernel, "_State", state);
            shader.SetBuffer(kernel, "_Leaves", leaves);
            shader.SetBuffer(kernel, "_Indices", indices);
            shader.SetBuffer(kernel, "_Draw", drawArgs);
            if (binary) shader.SetBuffer(kernel, "_Tree", reduction);
            // Bound dispatches on the CPU. The GPU rejects ranks beyond the compact leaf count.
            Run(kernel, capacity);
        }

        int[] ReadIndices()
        {
            var result = new int[indexCount];
            indices.GetData(result, 0, 0, indexCount);
            if (!Adaptive) return result;
            var commands = new uint[chunks.Count*CommandWords];
            drawArgs.GetData(commands,0,0,commands.Length);
            int used = 0;
            foreach (var chunk in chunks)
            {
                int count = (int)commands[(chunk.slot)*CommandWords];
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
