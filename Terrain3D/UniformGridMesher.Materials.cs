using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using static PiDev.WorldFlow.Terrain.TerrainCommonSettings;

namespace PiDev.WorldFlow.Terrain
{
    internal partial class TerrainMesher
    {
        ComputeBuffer slotIndices, winners;
        GraphicsBuffer slotArgs;
        readonly List<DrawGroup> groups = new();

        class DrawGroup
        {
            public Material material;
            public readonly MaterialPropertyBlock block = new();
        }

        bool Slots => materialMode == MeshingMaterialMode.MaterialSlots;

        static Vector4 BiomeIds(HeightfieldLayerBase layer,int capacity,out bool red,ref int highest)
        {
            var channels=layer.biomeChannels;
            red=channels.encoding==HeightfieldLayerBase.BiomeEncoding.RedBlend;
            Vector4 ids=new(channels.red,channels.green,red ? 0 : channels.blue,red ? 0 : channels.alpha);
            for (int j=0;j<HeightfieldInfluences;++j)
            {
                if (ids[j]<0 || ids[j]>=capacity)
                    throw new ArgumentException($"Biome ID {ids[j]} on {layer.name} exceeds the {capacity}-entry palette.");
                highest=Math.Max(highest,(int)ids[j]);
            }
            return ids;
        }

        void EvaluateBiomes(HeightfieldObject layersOwner)
        {
            var settings = layersOwner.commonSettings;
            hasBiomes = false;
            if (materialMode == MeshingMaterialMode.SingleMaterial) return;
            bool fixedChannels = materialMode == MeshingMaterialMode.FixedChannelSplatting;
            if (Slots && (materialCount < 1 || materialCount > HeightfieldPaletteSize))
                throw new ArgumentException($"MaterialSlots requires 1–{HeightfieldPaletteSize} materials.");
            int capacity = Slots ? materialCount : fixedChannels ? HeightfieldInfluences : HeightfieldPaletteSize;
            int highest = 0;
            shader.SetInt("_FixedWeights", fixedChannels ? 1 : 0);
            for (int i = layers.Count - 1; i >= 0; --i)
            {
                var layer = layers[i];
                if (!layer.isActiveAndEnabled || !layer.isEnabled || layer.alpha <= 0 ||
                    layer.GetComponentInParent<Core.CanvasObject>() != layersOwner) continue;
                int kernel, batch = MaxDispatch;
                if (layer is NoiseGraphHeightfieldLayer graph && graph.useBiomeMaps)
                {
                    if (graph.biomeMap == null) throw new ArgumentException($"Assign a biome result on {layer.name}.");
                    kernel = noiseBiome;
                    batch = BindTerrainSamples(graph.biomeMap,kernel, Math.Min(sampleCount, MaxDispatch), out int node);
                    shader.SetInt("_Node", node);
                    shader.SetFloat("_Frequency", graph.planeScale * graph.biomeMap.Graph.scale);
                    shader.SetVector("_Offset", graph.dataOffset);
                }
                else if (layer is ImageHeightfieldLayer imageLayer && imageLayer.biomeMap != null)
                {
                    if (imageLayer.biomeMap.dimension != TextureDimension.Tex2D)
                        throw new ArgumentException($"Expected a 2D biome map on {layer.name}.");
                    kernel = imageBiome;
                    shader.SetInt("_ImageAlpha",imageLayer.channel == ImageHeightfieldLayer.Channel.Alpha ? 1 : 0);
                    SetImageProjection(layersOwner.transform, imageLayer.transform, imageLayer.imageBounds, true);
                    shader.SetTexture(kernel, "_Image", imageLayer.heightmap);
                    shader.SetTexture(kernel, "_BiomeImage", imageLayer.biomeMap);
                }
                else continue;

                var ids=BiomeIds(layer,capacity,out bool red,ref highest);
                shader.SetInt("_RedBlend", red ? 1 : 0);
                shader.SetVector("_LayerIds", ids);
                shader.SetFloat("_Alpha", layer.alpha);
                shader.SetBuffer(kernel, "_Vertices", vertices);
                Dispatch(kernel, batch);
                hasBiomes = true;
            }
            if (!Slots)
            {
                const int standardArrays = 2;
                for (int i = 0; i < Math.Min(settings.texture2DArrays.Count, standardArrays); i++)
                {
                    var array = settings.texture2DArrays[i];
                    if (array != null && array.depth <= highest)
                        throw new ArgumentException($"Texture array {i} needs at least {highest + 1} slices.");
                }
            }
        }

        void PartitionSlots()
        {
            int commands = checked(chunks.Count * materialCount);
            EnsureDrawArgs();
            if (slotArgs == null || slotArgs.count < commands)
            {
                slotArgs?.Dispose();
                slotArgs = new GraphicsBuffer(GraphicsBuffer.Target.Raw | GraphicsBuffer.Target.IndirectArguments,
                    commands, GraphicsBuffer.IndirectDrawArgs.size);
            }
            Reserve(ref slotIndices, indexCount, sizeof(uint));
            Reserve(ref winners, indexCount / 3, sizeof(uint));
            shader.SetInt("_Slots", materialCount);
            shader.SetInt("_Adaptive", Adaptive ? 1 : 0);
            shader.SetInt("_ChunkCount", chunks.Count);
            Run(SlotKernel("ClearSlots"), work.Count);
            int count = SlotKernel("CountSlots", true);
            shader.SetBuffer(count, "_Vertices", vertices);
            Run(count, sampleCount);
            Run(SlotKernel("PrefixSlots"), work.Count);
            int scatter = SlotKernel("ScatterSlots", true);
            shader.SetBuffer(scatter, "_SlotIndices", slotIndices);
            Run(scatter, sampleCount);
        }

        int SlotKernel(string name, bool triangles = false)
        {
            int k = ResolveKernel(name);
            shader.SetBuffer(k, "_Chunks", descriptors);
            shader.SetBuffer(k, "_SlotArgs", slotArgs);
            if (triangles)
            {
                shader.SetBuffer(k, "_Winners", winners);
                shader.SetBuffer(k, "_Indices", indices);
                shader.SetBuffer(k, "_Draw", drawArgs);
            }
            return k;
        }

        static float Weight(Vertex v, int id)
        {
            float sum = 0;
            for (int i = 0; i < HeightfieldInfluences; ++i)
                if (v.ids[i] == id) sum += v.weights[i];
            return sum;
        }

        // Never interpolate IDs at cutter intersections. Merge the two palettes first.
        void InterpolateBiome(ref Vertex cut, Vertex a, Vertex b, float t)
        {
            if (materialMode == MeshingMaterialMode.FixedChannelSplatting || !hasBiomes)
            {
                cut.ids = a.ids;
                cut.weights = Vector4.LerpUnclamped(a.weights, b.weights, t);
                return;
            }
            for (int id = 0; id < HeightfieldPaletteSize; ++id)
            {
                float value = Mathf.LerpUnclamped(Weight(a,id), Weight(b,id), t);
                float key = id;
                for (int i = 0; i < HeightfieldInfluences && value > 0; ++i)
                {
                    if (value < cut.weights[i] || (value == cut.weights[i] && key >= cut.ids[i])) continue;
                    float prior = cut.weights[i], old = cut.ids[i];
                    cut.weights[i] = value;
                    cut.ids[i] = key;
                    value = prior;
                    key = old;
                }
            }
            cut.weights /= Vector4.Dot(cut.weights, Vector4.one);
        }

        int DominantSlot(Vertex a, Vertex b, Vertex c)
        {
            int winner = 0;
            float best = -1;
            for (int s = 0; s < materialCount; ++s)
            {
                float sum = Weight(a,s) + Weight(b,s) + Weight(c,s);
                if (sum > best) { best = sum; winner = s; }
            }
            return winner;
        }

        void SetSubmeshes(Mesh mesh, Vertex[] data, int[] indices, int used, List<int> clippedSlots)
        {
            if (!Slots)
            {
                mesh.SetTriangles(indices, 0, used, 0);
                return;
            }
            var parts = new List<int>[materialCount];
            for (int s = 0; s < parts.Length; ++s) parts[s] = new();
            for (int i = 0; i < used; i += 3)
            {
                int a = indices[i], b = indices[i+1], c = indices[i+2];
                int winner = clippedSlots == null ? DominantSlot(data[a], data[b], data[c]) : clippedSlots[i / 3];
                parts[winner].Add(a);
                parts[winner].Add(b);
                parts[winner].Add(c);
            }
            mesh.subMeshCount = materialCount;
            for (int s = 0; s < parts.Length; ++s) mesh.SetTriangles(parts[s], s, false);
            mesh.RecalculateBounds();
        }

        internal static void BindArrays(TerrainCommonSettings settings, MaterialPropertyBlock block, int slot)
        {
            var arrays = settings.texture2DArrays;
            bool slots = settings.materialMode == MeshingMaterialMode.MaterialSlots;
            block.SetInteger("_WfMode", (int)settings.materialMode);
            block.SetInteger("_WfSlot", slot);
            int first = slots ? slot : 0;
            block.SetInteger("_WfAlbedo", arrays.Count > first && arrays[first] != null ? 1 : 0);
            block.SetInteger("_WfNormals", !slots && arrays.Count > 1 && arrays[1] != null ? 1 : 0);
            for (int i = first; i < arrays.Count && (!slots || i == first); ++i)
                if (arrays[i] != null) block.SetTexture("_WfTextureArray" + (i-first), arrays[i]);
        }

        public static void BindBaked(MeshRenderer renderer, TerrainCommonSettings settings, Texture2D displacement = null)
        {
            var block = new MaterialPropertyBlock();
            int count = settings.materialMode == MeshingMaterialMode.MaterialSlots ? settings.materials.Count : 1;
            count = Math.Min(count, renderer.sharedMaterials.Length);
            var terrain = renderer.GetComponentInParent<TerrainFieldObject>();
            bool volume = terrain != null && terrain.VolumeSettings != null;
            for (int i = 0; i < count; ++i)
            {
                renderer.GetPropertyBlock(block, i);
                block.SetInteger("_WfHeightWidth",displacement != null ? displacement.width : 0);
                block.SetTexture("_WfHeightNormal",displacement != null ? displacement : Texture2D.blackTexture);
                block.SetInteger("_WfVolume", volume ? 1 : 0);
                BindArrays(settings, block, i);
                renderer.SetPropertyBlock(block, i);
            }
        }

        void TrimGroups(int keep)
        {
            while (groups.Count > keep)
            {
                int i = groups.Count - 1;
                var material = groups[i].material;
                groups.RemoveAt(i);
                if (material == null) continue;
                if (Application.isPlaying) UnityEngine.Object.Destroy(material);
                else UnityEngine.Object.DestroyImmediate(material);
            }
        }
    }
}
