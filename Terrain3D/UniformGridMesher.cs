using System;
using System.Collections.Generic;
using PiDev.WorldFlow.Core;
using UnityEngine;
using UnityEngine.Rendering;
using Domain = PiDev.WorldFlow.Terrain.HeightfieldObject.HeightfieldDomainType;
using Mode = PiDev.WorldFlow.Terrain.HeightfieldObject.MeshingMode;

namespace PiDev.WorldFlow.Terrain
{
    /// <summary>
    /// Shared terrain output and heightfield scheduling. Density scheduling lives in DensityLayout.
    /// Heightfield chunks own half-open cell rectangles and duplicate
    /// their edge vertices. A cell belongs to the chunk containing its lower lattice corner. Chunk
    /// boundaries snap up to a sample when chunkSize isn't a multiple of spacing.
    /// </summary>
    internal partial class TerrainMesher : IDisposable
    {
        const int Threads = 64;
        const int MaxDispatch = Threads * 65535;
        const int NormalHalo = 1, MorphHalo = 3;
        const int IndicesPerCell = 6;
        const int ChunkStride = 20 * sizeof(int);
        const int VertexStride = 6 * 4 * sizeof(float);

        struct Chunk
        {
            public Vector2Int start, cells;
            public int vertexBase, indexBase;
            public int scale, slot;
            public int left, bottom, right, top;
            public int oldLeft, oldBottom, oldRight, oldTop;
            public int oldBase, oldPitch, reserved0, reserved1;
        }

        // Mirrors UniformGrid.compute. Positions are relative to the captured terrain-local origin.
        struct Vertex
        {
            public Vector4 position, normal, tangent, uv, weights, ids;
        }

        readonly List<Chunk> chunks = new();
        readonly List<Chunk> work = new();
        public int RebuiltCount => densityOutput ? densityRebuilt : work.Count;
        public int ChunkCount => densityOutput ? densityChunks.Count : chunks.Count;
        Mode mode;
        int halo, levels, ringRadius, morphWidth;
        Vector2Int snapped;
        Vector4 previousFootprint;
        Matrix4x4 previousMatrix;
        float errorLimit, lodDistance, biomeError;
        MeshingMaterialMode materialMode;
        int materialCount;
        bool hasBiomes;
        readonly List<HeightfieldLayerBase> layers = new();
        readonly TerrainClipMask mask = new();
        ComputeBuffer descriptors, heights, vertices, indices;
        ComputeShader shader;
        int clear, image, noise, buildVertices, buildIndices, restoreField, imageBiome, noiseBiome;
        readonly bool baking;
        public TerrainMesher(bool baking = false, bool chunkBake = false)
        {
            this.baking = baking;
            this.chunkBake = chunkBake;
        }
        int sampleCount, vertexCount, indexCount, fieldPitch, fieldArea;
        Vector3 origin;
        Vector4 previousCircle;
        RectInt previousGrid;
        float previousChunkRatio, previousSpacing;
        Vector2 previousAnchor;
        bool topologyValid;
        Bounds bounds;

        static void Reserve(ref ComputeBuffer buffer, int count, int stride)
        {
            if (buffer != null && buffer.count >= count) return;
            if ((long)count * stride > SystemInfo.maxGraphicsBufferSize)
                throw new InvalidOperationException("Terrain exceeds the GPU buffer limit. Reduce the region or increase sample spacing.");
            buffer?.Dispose();
            buffer = null;
            buffer = new ComputeBuffer(count, stride);
        }

        void Prepare()
        {
            if (shader != null) return;
            shader = Resources.Load<ComputeShader>("wfTerrain/UniformGrid");
            if (shader == null) throw new InvalidOperationException("Missing wfTerrain/UniformGrid compute shader.");
            clear = shader.FindKernel("ClearField");
            restoreField = shader.FindKernel("RestoreField");
            imageBiome = shader.FindKernel("ImageBiome");
            noiseBiome = shader.FindKernel("NoiseBiome");
            image = shader.FindKernel("BlendImage");
            noise = shader.FindKernel("BlendNoise");
            buildVertices = shader.FindKernel("BuildVertices");
            buildIndices = shader.FindKernel("BuildIndices");
        }

        static int NextBoundary(int cell, float ratio)
        {
            double next = (Math.Floor(cell / (double)ratio) + 1) * ratio;
            return (int)Math.Min(int.MaxValue, Math.Max(cell + 1d, Math.Ceiling(next)));
        }

        void AddRegion(RectInt grid, float ratio, int scale, RectInt ring)
        {
            if (grid.width <= 0 || grid.height <= 0) return;
            checked
            {
                for (int z = grid.yMin, endZ; z < grid.yMax; z = endZ)
                {
                    endZ = Math.Min(grid.yMax, NextBoundary(z, ratio));
                    for (int x = grid.xMin, endX; x < grid.xMax; x = endX)
                    {
                        endX = Math.Min(grid.xMax, NextBoundary(x, ratio));
                        var cells = new Vector2Int(endX - x, endZ - z);
                        chunks.Add(new Chunk
                        {
                            start = new Vector2Int(x, z), cells = cells,
                            scale = scale, slot = chunks.Count,
                            left = ring.xMin, bottom = ring.yMin, right = ring.xMax, top = ring.yMax,
                            vertexBase = vertexCount, indexBase = indexCount
                        });
                        vertexCount += (cells.x + 1) * (cells.y + 1);
                        indexCount += cells.x * cells.y * IndicesPerCell;
                    }
                }
            }
        }

        void Layout(RectInt grid, float ratio)
        {
            chunks.Clear();
            vertexCount = indexCount = 0;
            if (mode == Mode.GeometryClipmaps) AddRings(grid, ratio);
            else AddRegion(grid, ratio, 1, default);
            int width = 0, depth = 0;
            foreach (var chunk in chunks)
            {
                width = Math.Max(width, chunk.cells.x);
                depth = Math.Max(depth, chunk.cells.y);
            }
            checked
            {
                int pitch = width + 2 * halo + 1;
                int tileArea = pitch * (depth + 2 * halo + 1);
                sampleCount = tileArea * chunks.Count;
                Reserve(ref descriptors, chunks.Count, ChunkStride);
                Reserve(ref heights, sampleCount, sizeof(float));
                Reserve(ref vertices, vertexCount, VertexStride);
                if (mode != Mode.AdaptiveDelaunayTriangulation)
                    Reserve(ref indices, indexCount, sizeof(int));
                fieldPitch = pitch;
                fieldArea = tileArea;
            }
        }

        void Dispatch(int kernel, int limit = MaxDispatch)
        {
            if (kernel != clear) shader.SetBuffer(kernel, "_Chunks", descriptors);
            if (kernel == clear || kernel == buildVertices || kernel == noise || kernel == image || kernel == restoreField)
                shader.SetBuffer(kernel, "_Heights", heights);
            for (int first = 0; first < sampleCount;)
            {
                int count = Math.Min(limit, sampleCount - first);
                shader.SetInt("_First", first);
                shader.SetInt("_Count", count);
                shader.Dispatch(kernel, (count + Threads - 1) / Threads, 1, 1);
                first += count;
            }
        }

        // Scratch samples are packed by job. Persistent vertex/index ranges stay keyed by slot.
        // Expand each dependency footprint by the stencil radius at its own LOD.
        void Schedule(List<Bounds> dirty, Vector2 anchor, float step)
        {
            work.Clear();
            if (dirty == null) work.AddRange(chunks);
            else foreach (var c in chunks)
            {
                float spacing = step * c.scale;
                Vector2 min = anchor + (Vector2)(c.start - Vector2Int.one * halo) * spacing;
                Vector2 max = anchor + (Vector2)(c.start + c.cells + Vector2Int.one * halo) * spacing;
                foreach (var region in dirty)
                {
                    if (region.max.x < min.x || region.min.x > max.x ||
                        region.max.z < min.y || region.min.z > max.y) continue;
                    work.Add(c);
                    break;
                }
            }
            sampleCount = checked(fieldArea * work.Count);
            if (work.Count > 0 && !restoreSamples) descriptors.SetData(work);
        }

        public void Generate(TerrainFieldObject target, Vector3 localOrigin, List<Bounds> dirty, bool scroll = false)
        {
            if (target.VolumeSettings != null)
            {
                GenerateDensity(target, localOrigin, dirty);
                return;
            }
            var owner = (HeightfieldObject)target;
            FullChunkBake = true;
            var settings = owner.heightfieldSettings;
            restoreSamples = false;
            if (!mask.Resolve(owner))
            {
                work.Clear();
                chunks.Clear();
                topologyValid = false;
                indexCount = vertexCount = 0;
                return;
            }

            float step = settings.meshSampleSpacing;
            Vector2 anchor = settings.chunkingOffset;
            bool moved = !origin.Equals(localOrigin);
            origin = localOrigin;
            bool quad = settings.domainType == Domain.Quad;
            bool sphere = settings.domainType == Domain.Sphere;
            Vector3 center = quad ? settings.terrainBounds.center : sphere ? settings.sphereCenter : origin;
            float radius = sphere ? settings.sphereRadius : owner.commonSettings.meshGenerationRadius;
            Vector3 extent = quad ? settings.terrainBounds.extents : Vector3.one * radius;
            if (!(step > 0 && settings.chunkSize > 0 && extent.x > 0 && extent.z > 0))
                throw new ArgumentException("UniformGrid needs positive spacing, chunk size and footprint.");
            Vector2 low = new(center.x - extent.x, center.z - extent.z);
            Vector2 high = new(center.x + extent.x, center.z + extent.z);
            var first = Vector2Int.FloorToInt((low - anchor) / step);
            var last = Vector2Int.CeilToInt((high - anchor) / step);
            var grid = new RectInt(first, last - first);
            if (grid.width <= 0 || grid.height <= 0 || (settings.meshingMode != Mode.GeometryClipmaps &&
                (long)grid.width * grid.height > int.MaxValue / IndicesPerCell))
                throw new ArgumentException("UniformGrid footprint exceeds the addressable cell range.");
            Vector4 circle = quad ? Vector4.zero : new Vector4(center.x, center.z, radius * radius, 1);
            float ratio = settings.chunkSize / step;
            Prepare();
            bool clipmap = settings.meshingMode == Mode.GeometryClipmaps;
            int lod = settings.meshingMode == Mode.UniformGrid || settings.meshingMode == Mode.AdaptiveDelaunayTriangulation
                ? 0 : owner.commonSettings.maxLOD;
            if (lod < 0 || lod > MaxLevels)
                throw new ArgumentOutOfRangeException(nameof(owner.commonSettings.maxLOD), $"Heightfield LOD must be 0–{MaxLevels}.");
            var snap = Vector2Int.FloorToInt((new Vector2(origin.x, origin.z) - anchor) / (step * 2)) * 2;
            bool changed = !topologyValid || !grid.Equals(previousGrid) || ratio != previousChunkRatio ||
                mode != settings.meshingMode || levels != lod ||
                (clipmap && (snapped != snap || ringRadius != settings.clipmapHalfExtent));
            if (scroll && clipmap && mode == Mode.GeometryClipmaps && topologyValid && levels == lod &&
                step == previousSpacing && ratio == previousChunkRatio && anchor.Equals(previousAnchor) &&
                previousMatrix.Equals(owner.transform.localToWorldMatrix) && previousDomain == settings.domainType &&
                (!quad || previousFootprint.Equals(new Vector4(low.x, low.y, high.x, high.y))) &&
                StaticClipmap(owner))
                CaptureStrips(ratio);
            previousDomain = settings.domainType;
            if (mode != settings.meshingMode)
            {
                if (Adaptive) ReleaseAdaptive();
                previousField?.Dispose();
                previousField = null;
            }
            mode = settings.meshingMode;
            levels = lod;
            snapped = snap;
            ringRadius = settings.clipmapHalfExtent;
            halo = clipmap && levels > 0 ? MorphHalo : NormalHalo;
            Vector4 footprint = new(low.x, low.y, high.x, high.y);
            bool topology = changed || !circle.Equals(previousCircle) || step != previousSpacing ||
                !anchor.Equals(previousAnchor) || !footprint.Equals(previousFootprint);
            var common = owner.commonSettings;
            if (topology || mask.Changed || moved || !previousMatrix.Equals(owner.transform.localToWorldMatrix) ||
                previousChannels != Channels(common) ||
                materialMode != common.materialMode || materialCount != common.materials.Count ||
                biomeError != settings.maxBiomeError ||
                errorLimit != settings.maxGeometricError || lodDistance != settings.lodBaseDistance ||
                (clipmap && morphWidth != settings.clipmapMorphWidth))
                dirty = null;
            previousChannels = Channels(common);
            FullChunkBake = dirty == null;
            morphWidth = settings.clipmapMorphWidth;
            materialMode = common.materialMode;
            materialCount = common.materials.Count;
            biomeError = settings.maxBiomeError;
            errorLimit = settings.maxGeometricError;
            lodDistance = settings.lodBaseDistance;
            previousMatrix = owner.transform.localToWorldMatrix;
            previousFootprint = footprint;
            if (changed)
            {
                topologyValid = false;
                Layout(grid, ratio);
            }
            Schedule(dirty, anchor, step);
            if (restoreSamples) MapStrips(ratio);
            bounds = new Bounds(center, extent * 2);
            if (work.Count == 0) return;
            shader.SetInt("_Halo", halo);
            shader.SetInt("_Coarsest", 1 << levels);
            // Leave the inner edge of every hollow ring at native spacing, even when
            // the snapped inner footprint is shifted one coarse sample off center.
            shader.SetFloat("_MorphWidth", Mathf.Clamp(morphWidth, 1, Math.Max(1, ringRadius / 2 - 1)));
            shader.SetInt("_Pitch", fieldPitch);
            shader.SetInt("_TileArea", fieldArea);
            shader.SetFloat("_Spacing", step);
            shader.SetVector("_Anchor", new Vector4(anchor.x, anchor.y));
            shader.SetVector("_Footprint", footprint);
            shader.SetVector("_Circle", circle);
            shader.SetVector("_Origin", origin);
            if (topology)
            {
                if (!Adaptive && mode != Mode.AdaptiveDelaunayTriangulation)
                {
                    shader.SetBuffer(buildIndices, "_Indices", indices);
                    Dispatch(buildIndices);
                }
                previousGrid = grid;
                previousChunkRatio = ratio;
                previousCircle = circle;
                previousSpacing = step;
                previousAnchor = anchor;
                topologyValid = true;
            }
            Evaluate(owner);
            shader.SetBuffer(buildVertices, "_Vertices", vertices);
            Dispatch(buildVertices);
            EvaluateBiomes(owner);
            if (Adaptive) BuildAdaptive();
            if (materialMode == MeshingMaterialMode.MaterialSlots && !baking && mode != Mode.AdaptiveDelaunayTriangulation)
                PartitionSlots();
        }

        void Evaluate(HeightfieldObject owner)
        {
            if (restoreSamples)
            {
                shader.SetBuffer(restoreField, "_PreviousField", previousField);
                Dispatch(restoreField);
            }
            else Dispatch(clear);
            owner.GetComponentsInChildren(false, layers);
            var matrix = owner.transform.localToWorldMatrix;
            shader.SetMatrix("_TerrainToWorld", matrix);
            for (int i = layers.Count - 1; i >= 0; --i)
            {
                var layer = layers[i];
                if (!layer.isActiveAndEnabled || !layer.isEnabled || layer.alpha <= 0 ||
                    layer.GetComponentInParent<CanvasObject>() != owner) continue;
                shader.SetInt("_Blend", (int)layer.blendMode);
                shader.SetFloat("_Alpha", layer.alpha);
                shader.SetFloat("_Smoothness", layer.smoothness);
                if (layer is NoiseGraphHeightfieldLayer graph)
                {
                    if (graph.heightMap == null) throw new ArgumentException($"Assign a noise result on {layer.name}.");
                    int batch = graph.heightMap.BindSamples(shader, noise, Math.Min(sampleCount, MaxDispatch), out int node);
                    shader.SetInt("_Node", node);
                    shader.SetFloat("_Frequency", graph.planeScale);
                    shader.SetFloat("_Amplitude", graph.heightScale);
                    shader.SetVector("_Offset", graph.dataOffset);
                    Dispatch(noise, batch);
                }
                else if (layer is ImageHeightfieldLayer map)
                {
                    var box = map.imageBounds;
                    if (map.heightmap == null || map.heightmap.dimension != TextureDimension.Tex2D ||
                        box.size.x <= 0 || box.size.z <= 0 || Mathf.Approximately(matrix.m11, 0))
                        throw new ArgumentException($"Check 2D heightmap, world XZ bounds and vertical axis on {layer.name}.");
                    shader.SetTexture(image, "_Image", map.heightmap);
                    shader.SetVector("_ImageRect", new Vector4(box.min.x, box.min.z, box.size.x, box.size.z));
                    shader.SetVector("_ImageY", new Vector4(box.min.y, box.size.y));
                    Dispatch(image);
                }
                else throw new NotSupportedException($"Unsupported heightfield layer on {layer.name}.");
            }
        }

        static MeshingVertexChannels Channels(TerrainCommonSettings settings)
        {
            var channels = settings.vertexChannels;
            if (settings.materialMode != MeshingMaterialMode.MaterialSlots &&
                settings.texture2DArrays.Count > 1 && settings.texture2DArrays[1] != null)
                channels |= MeshingVertexChannels.Normal | MeshingVertexChannels.Tangent | MeshingVertexChannels.TexCoord0;
            switch (settings.materialMode)
            {
                case MeshingMaterialMode.FixedChannelSplatting:
                    channels |= MeshingVertexChannels.TexCoord0 | MeshingVertexChannels.TexCoord1;
                    break;
                case MeshingMaterialMode.IndexedMaterialBlending:
                    channels |= MeshingVertexChannels.TexCoord0 | MeshingVertexChannels.TexCoord1 | MeshingVertexChannels.TexCoord2;
                    break;
            }
            return channels;
        }

        public void PrepareDraw(TerrainCommonSettings settings)
        {
            if (indexCount == 0) return;
            var channels = Channels(settings);
            int count = Slots ? materialCount : 1;
            TrimGroups(count);
            for (int i = 0; i < count; ++i)
            {
                if (settings.materials.Count <= i || settings.materials[i] == null ||
                    !settings.materials[i].HasProperty("_WfResident"))
                    throw new ArgumentException($"Assign a WorldFlow/Uniform Grid compatible material in slot {i}.");
                var source = settings.materials[i];
                if (i == groups.Count) groups.Add(new DrawGroup());
                var group = groups[i];
                if (group.material == null)
                    group.material = new Material(source) { hideFlags = HideFlags.HideAndDontSave };
                else
                {
                    if (group.material.shader != source.shader) group.material.shader = source.shader;
                    group.material.CopyPropertiesFromMaterial(source);
                }
                group.material.EnableKeyword("WF_RESIDENT");
                if (Adaptive || Slots || densityOutput) group.material.EnableKeyword("WF_INDIRECT");
                else group.material.DisableKeyword("WF_INDIRECT");
                var properties = group.block;
                properties.Clear();
                properties.SetBuffer("_WfVertices", vertices);
                properties.SetBuffer("_WfIndices", Slots && !densityOutput ? slotIndices : indices);
                properties.SetFloat("_WfOriginY", origin.y);
                properties.SetInteger("_WfVolume", densityOutput ? 1 : 0);
                properties.SetInteger("_WfPageVertices", densityOutput ? PageVertices : 1);
                mask.Bind(group.material, properties);
                properties.SetInteger("_WfChannels", (int)channels);
                BindArrays(settings, properties, i);
            }
        }

        public void Draw(TerrainFieldObject owner)
        {
            if (indexCount == 0) return;
            Matrix4x4 matrix = owner.transform.localToWorldMatrix;
            var toWorld = matrix * Matrix4x4.Translate(origin);
            var normalMatrix = owner.transform.worldToLocalMatrix.transpose;
            Vector3 e = bounds.extents;
            // Noise amplitudes aren't bounded by the footprint. Reserve a conservative vertical span.
            if (owner is HeightfieldObject heightfield)
                e.y = Mathf.Max(e.y, heightfield.heightfieldSettings.residentVerticalExtent);
            Vector3 worldExtent = Vector3.zero;
            for (int axis = 0; axis < 3; axis++)
                worldExtent[axis] = Mathf.Abs(matrix[axis, 0]) * e.x + Mathf.Abs(matrix[axis, 1]) * e.y +
                    Mathf.Abs(matrix[axis, 2]) * e.z;
            for (int i = 0; i < groups.Count; ++i)
            {
                var group = groups[i];
                if (group.material == null) continue;
                group.block.SetMatrix("_WfToWorld", toWorld);
                group.block.SetMatrix("_WfNormalMatrix", normalMatrix);
                var parameters = new RenderParams(group.material)
                {
                    layer = owner.gameObject.layer,
                    worldBounds = new Bounds(matrix.MultiplyPoint3x4(bounds.center), worldExtent * 2),
                    matProps = group.block,
                    shadowCastingMode = ShadowCastingMode.Off
                };
                if (densityOutput) Graphics.RenderPrimitivesIndirect(parameters, MeshTopology.Triangles,
                    drawArgs, densityChunks.Count, i*densityChunks.Count);
                else if (Slots || Adaptive) Graphics.RenderPrimitivesIndirect(parameters, MeshTopology.Triangles,
                    Slots ? slotArgs : drawArgs, chunks.Count, i * chunks.Count);
                else Graphics.RenderPrimitives(parameters, MeshTopology.Triangles, indexCount);
            }
        }

        /// <summary>CPU-facing output only. Caller owns the returned mesh.</summary>
        public Mesh ReadMesh(TerrainCommonSettings settings)
        {
            if (indexCount == 0) return new Mesh { name = "Empty Terrain" };
            var data = new Vertex[vertexCount];
            vertices.GetData(data, 0, 0, vertexCount);
            int[] triangles = mode == Mode.AdaptiveDelaunayTriangulation ? Triangulate(data, chunks) : ReadIndices();
            return BuildMesh(settings, data, triangles);
        }

        Mesh BuildMesh(TerrainCommonSettings settings, Vertex[] data, int[] triangles)
        {
            var channels = Channels(settings);
            int used = 0;
            const int triangleSize = 3;
            for (int i = 0; i < triangles.Length; i += triangleSize)
            {
                if (triangles[i] == triangles[i + 1] || triangles[i] == triangles[i + 2] ||
                    triangles[i + 1] == triangles[i + 2]) continue;
                if (mode == Mode.GeometryClipmaps)
                {
                    Vector4 a = data[triangles[i]].uv;
                    Vector4 b = data[triangles[i+1]].uv;
                    Vector4 c = data[triangles[i+2]].uv;
                    if ((b.y-a.y)*(c.x-a.x) <= (b.x-a.x)*(c.y-a.y)) continue;
                }
                if (used != i) Array.Copy(triangles, i, triangles, used, triangleSize);
                used += triangleSize;
            }
            List<int> clippedSlots = null;
            if (mask.Count > 0)
            {
                if (Slots) clippedSlots = new();
                ClipBake(ref data, ref triangles, used, clippedSlots);
                used = triangles.Length;
            }
            if (used == 0) return new Mesh { name = "Empty Terrain" };
            if (mask.Count == 0 && mode != Mode.UniformGrid)
            {
                // Discard unreferenced samples after adaptive simplification. Compact in
                // ascending order so source entries are never overwritten before use.
                var remap = new int[data.Length];
                for (int i = 0; i < used; i++) remap[triangles[i]] = 1;
                int count = 0;
                for (int i = 0; i < remap.Length; i++)
                {
                    if (remap[i] == 0) continue;
                    remap[i] = count;
                    data[count++] = data[i];
                }
                for (int i = 0; i < used; i++) triangles[i] = remap[triangles[i]];
                Array.Resize(ref data, count);
            }
            int outputCount = data.Length;
            var positions = new Vector3[outputCount];
            var normals = (channels & MeshingVertexChannels.Normal) != 0 ? new Vector3[outputCount] : null;
            var tangents = (channels & MeshingVertexChannels.Tangent) != 0 ? new Vector4[outputCount] : null;
            var colors = (channels & MeshingVertexChannels.Color) != 0 ? new Color32[outputCount] : null;
            for (int i = 0; i < outputCount; i++)
            {
                positions[i] = (Vector3)data[i].position + origin;
                if (normals != null) normals[i] = data[i].normal;
                if (tangents != null) tangents[i] = data[i].tangent;
                if (colors != null) colors[i] = Color.white;
            }
            var mesh = new Mesh { name = contour != null ? contour.meshingMode.ToString() :
                densityOutput ? densityMode.ToString() : mode.ToString(), indexFormat = IndexFormat.UInt32 };
            mesh.vertices = positions;
            if (normals != null) mesh.normals = normals;
            if (tangents != null) mesh.tangents = tangents;
            if (colors != null) mesh.colors32 = colors;
            const int uvCount = 8;
            var uv = new Vector4[outputCount];
            for (int channel = 0; channel < uvCount; channel++)
            {
                if (((int)channels & ((int)MeshingVertexChannels.TexCoord0 << channel)) == 0) continue;
                for (int i = 0; i < outputCount; i++)
                    uv[i] = channel == 0 ? data[i].uv :
                        channel == 1 && (materialMode == MeshingMaterialMode.FixedChannelSplatting ||
                            materialMode == MeshingMaterialMode.IndexedMaterialBlending) ? data[i].weights :
                        channel == 2 && materialMode == MeshingMaterialMode.IndexedMaterialBlending ?
                            data[i].ids : Vector4.zero;
                mesh.SetUVs(channel, uv);
            }
            SetSubmeshes(mesh, data, triangles, used, clippedSlots);
            return mesh;
        }

        public void Dispose()
        {
            mask.Dispose();
            ReleaseDensity();
            ReleaseAdaptive();
            descriptors?.Dispose();
            heights?.Dispose();
            previousField?.Dispose();
            vertices?.Dispose();
            indices?.Dispose();
            TrimGroups(0);
            slotIndices?.Dispose();
            winners?.Dispose();
            slotArgs?.Dispose();
        }
    }
}
