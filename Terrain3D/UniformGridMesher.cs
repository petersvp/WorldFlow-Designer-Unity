using System;
using System.Collections.Generic;
using Stopwatch = System.Diagnostics.Stopwatch;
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
        public int RebuiltCount => densityOutput ? densityRebuilt : chunkBake ? scheduled : work.Count;
        public int ChunkCount => densityOutput ? densityChunkCount : chunks.Count;
        Mode mode;
        int halo, levels, ringRadius, morphWidth;
        Vector2Int snapped;
        Vector4 previousFootprint;
        Matrix4x4 previousMatrix;
        float errorLimit, lodDistance, biomeError;
        MeshingMaterialMode materialMode;
        int materialCount;
        bool hasBiomes, tagged;
        readonly List<HeightfieldLayerBase> layers = new();
        readonly TerrainClipMask mask = new();
        ComputeBuffer descriptors, heights, vertices, indices;
        ComputeShader shader;
        int clear, image, noise, buildVertices, buildIndices, restoreField, imageBiome, noiseBiome;
        readonly bool baking;
        public bool scenePreview;
        const long TerrainGpuBudget=1L<<30;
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
            if (buffer != null && buffer.count >= count)
            {
                BakeTrace.Log($"Reserve reused count={count} capacity={buffer.count} stride={stride}");
                return;
            }
            BakeTrace.Log($"Reserve count={count} stride={stride} bytes={(long)count*stride} replacing={buffer?.count ?? 0}");
            if ((long)count * stride > SystemInfo.maxGraphicsBufferSize)
                throw new InvalidOperationException("Terrain exceeds the GPU buffer limit. Reduce the region or increase sample spacing.");
            buffer?.Dispose();
            buffer = null;
            buffer = new ComputeBuffer(count, stride);
            BakeTrace.Log($"Reserved bytes={(long)count*stride}");
        }
       

        Dictionary<int,string> kernelNames;

        int ResolveKernel(string name)
        {
            int kernel = shader.FindKernel(name);
#if UNITY_EDITOR
            if (chunkBake && (kernel < 0 || !shader.IsSupported(kernel)))
                throw new InvalidOperationException($"Terrain bake stopped. {shader.name} kernel {name} is unavailable. Check shader errors.");
            if (chunkBake) (kernelNames ??= new())[kernel] = name;
#endif
            return kernel;
        }

        void Prepare()
        {
            if (shader != null) return;
            shader = Resources.Load<ComputeShader>("wfTerrain/UniformGrid");
            if (shader == null) throw new InvalidOperationException("Missing wfTerrain/UniformGrid compute shader.");
            OwnBakeShader();
            clear = ResolveKernel("ClearField");
            restoreField = ResolveKernel("RestoreField");
            imageBiome = ResolveKernel("ImageBiome");
            noiseBiome = ResolveKernel("NoiseBiome");
            image = ResolveKernel("BlendImage");
            noise = ResolveKernel("BlendNoise");
            buildVertices = ResolveKernel("BuildVertices");
            buildIndices = ResolveKernel("BuildIndices");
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
                        if (chunkBake) continue;
                        vertexCount += (cells.x + 1) * (cells.y + 1);
                        indexCount += cells.x * cells.y * IndicesPerCell;
                        if (scenePreview && (long)vertexCount*VertexStride+(long)indexCount*sizeof(int)>TerrainGpuBudget)
                            throw new InvalidOperationException("Live terrain exceeds the preview budget. Using chunk bakes.");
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
            if (chunkBake) return;
            AllocateHeight(chunks);
        }

        void AllocateHeight(List<Chunk> patches)
        {
            int width = 0, depth = 0;
            foreach (var chunk in patches)
            {
                width = Math.Max(width, chunk.cells.x);
                depth = Math.Max(depth, chunk.cells.y);
            }
            checked
            {
                int pitch = width + 2 * halo + 1;
                int tileArea = pitch * (depth + 2 * halo + 1);
                sampleCount = tileArea * patches.Count;
                if (scenePreview && (long)sampleCount*sizeof(float)*2+(long)vertexCount*VertexStride+
                    (long)indexCount*sizeof(int)>TerrainGpuBudget)
                    throw new InvalidOperationException("Live terrain exceeds the preview budget. Using chunk bakes.");
                Reserve(ref descriptors, patches.Count, ChunkStride);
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
                Submit(shader, kernel, (count + Threads - 1) / Threads);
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
            if (chunkBake) return;
            sampleCount = checked(fieldArea * work.Count);
            if (work.Count > 0 && !restoreSamples) descriptors.SetData(work);
        }

        public void Generate(TerrainFieldObject target, Vector3 localOrigin, List<Bounds> dirty, bool scroll = false)
        {
            if (ChunkDebug.Enabled)
            {
                string algorithm=target switch
                {
                    HeightfieldObject h => h.heightfieldSettings.meshingMode.ToString(),
                    DensityFieldObject d => d.densityFieldSettings.meshingMode.ToString(),
                    DualContouringObject dc => dc.dualContouringSettings.meshingMode.ToString(),
                    _ => target.GetType().Name
                };
                string path=chunkBake ? "chunk bake" : baking ? "mesh bake" : scenePreview ? "preview" : "resident";
                string scope=scroll ? "scroll" : dirty==null ? "full" : $"{dirty.Count} dirty regions";
                ChunkDebug.Log(target,$"Mesher start • {algorithm} • {path} • {scope}");
            }
            DispatchCount=0;
            completed = scheduled = 0;
            if (target.VolumeSettings != null)
            {
                GenerateDensity(target, localOrigin, dirty);
                return;
            }
            var owner = (HeightfieldObject)target;
            FullChunkBake = !deferred || dirty==null;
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
            baseLod=0;
            if (settings.meshingMode!=Mode.UniformGrid)
                step=settings.lodRange.Finest(step,out baseLod);
            Vector2 anchor = settings.chunkingOffset;
            bool moved = !origin.Equals(localOrigin);
            origin = localOrigin;
            bool quad = settings.domainType == Domain.Quad;
            bool sphere = settings.domainType == Domain.Sphere;
            Vector3 center = quad ? settings.terrainBounds.center : sphere ? settings.sphereCenter : origin;
            float radius = sphere ? settings.sphereRadius : owner.commonSettings.meshGenerationRadius;
            Vector3 extent = quad ? settings.terrainBounds.extents : Vector3.one * radius;
            if (!(step > 0 && settings.chunkSize > 0 && extent.x > 0 && extent.z > 0 && extent.y > 0))
                throw new ArgumentException("UniformGrid needs positive spacing, chunk size and footprint.");
            Vector2 low = new(center.x - extent.x, center.z - extent.z);
            Vector2 high = new(center.x + extent.x, center.z + extent.z);
            var first = Vector2Int.FloorToInt((low - anchor) / step);
            var last = Vector2Int.CeilToInt((high - anchor) / step);
            var grid = new RectInt(first, last - first);
            if (grid.width <= 0 || grid.height <= 0 || (!chunkBake && settings.meshingMode != Mode.GeometryClipmaps &&
                (long)grid.width * grid.height > int.MaxValue / IndicesPerCell))
                throw new ArgumentException("UniformGrid footprint exceeds the addressable cell range.");
            Vector4 circle = quad ? Vector4.zero : new Vector4(center.x, center.z, radius * radius, 1);
            float ratio = settings.chunkSize / step;
            Subdivision = 1;
            if (chunkBake)
            {
                while (ratio > HeightTileSide) { ratio *= 0.5f; Subdivision *= 2; }
            }
            Prepare();
            shader.SetInt("_DeferPaintTint",chunkBake && owner.DirectPaint ? 1 : 0);
            bool clipmap = settings.meshingMode == Mode.GeometryClipmaps;
            float pitch=owner.LodMapPitch;
            var paint=owner.CanPaintLod ? owner.lodPaint : null;
            int revision=paint!=null ? System.HashCode.Combine(paint.Revision,owner.LodMapOrigin) : 0;
            if (heightPaint!=paint || heightRevision!=revision || heightPitch!=pitch)
            {
                ReleaseLodTexture();
                heightPaint=paint;
                heightRevision=revision;
                heightPitch=pitch;
                lodRect=new Vector4(0,0,1,1);
                heightLodMap=paint!=null ? paint.PlanarTexture(pitch,owner.LodMapOrigin,out lodRect) : null;
            }
            shader.SetVector("_LodRect",lodRect);
            shader.SetInt("_BaseLod",baseLod);
            int lod = settings.meshingMode == Mode.UniformGrid
                ? 0 : settings.lodRange.Levels(step,baseLod,owner.commonSettings.maxLOD);
            if (lod < 0 || lod > MaxLevels)
                throw new ArgumentOutOfRangeException(nameof(owner.commonSettings.maxLOD), $"Heightfield LOD must be 0–{MaxLevels}.");
            var snap = Vector2Int.FloorToInt((new Vector2(origin.x, origin.z) - anchor) / (step * 2)) * 2;
            int radiusSamples = settings.clipmapHalfExtent;
            if (clipmap && lod>0 && heightLodMap!=null && heightLodMap.isReadable)
                radiusSamples = ClipmapDetailRadius(radiusSamples,snap,step,anchor,lod);
            bool changed = !topologyValid || !grid.Equals(previousGrid) || ratio != previousChunkRatio || (restrictView && dirty == null) ||
                mode != settings.meshingMode || levels != lod ||
                (clipmap && (snapped != snap || ringRadius != radiusSamples));
            if (!chunkBake && scroll && clipmap && mode == Mode.GeometryClipmaps && topologyValid && levels == lod &&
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
            ringRadius = radiusSamples;
            halo = clipmap && levels > 0 ? MorphHalo : NormalHalo;
            Vector4 footprint = new(low.x, low.y, high.x, high.y);
            bool topology = changed || !circle.Equals(previousCircle) || step != previousSpacing ||
                !anchor.Equals(previousAnchor) || !footprint.Equals(previousFootprint);
            var common = owner.commonSettings;
            // A fresh editor mesher needs new descriptors, not new output for clean chunks.
            if (!deferred && (topology || mask.Changed || (moved && !(quad && mode==Mode.UniformGrid)) || (quad && (bounds.center.y != center.y || bounds.extents.y != extent.y)) ||
                !previousMatrix.Equals(owner.transform.localToWorldMatrix) ||
                previousChannels != Channels(common) ||
                materialMode != common.materialMode || materialCount != common.materials.Count ||
                biomeError != settings.maxBiomeError ||
                errorLimit != settings.maxGeometricError || lodDistance != (owner.lodMode==TerrainLodMode.Manual ? float.MaxValue : settings.lodBaseDistance) ||
                (clipmap && morphWidth != settings.clipmapMorphWidth)))
                dirty = null;
            previousChannels = Channels(common);
            FullChunkBake = dirty == null;
            morphWidth = settings.clipmapMorphWidth;
            materialMode = common.materialMode;
            materialCount = common.materials.Count;
            biomeError = settings.maxBiomeError;
            errorLimit = settings.maxGeometricError;
            lodDistance = owner.lodMode==TerrainLodMode.Manual ? float.MaxValue : settings.lodBaseDistance;
            previousMatrix = owner.transform.localToWorldMatrix;
            previousFootprint = footprint;
            if (changed)
            {
                topologyValid = false;
                Layout(grid, ratio);
            }
            Schedule(dirty, anchor, step);
            scheduled = work.Count;
            if (restoreSamples) MapStrips(ratio);
            bounds = new Bounds(center, extent * 2);
            if (work.Count == 0)
            {
                if (ChunkDebug.Enabled) ChunkDebug.Log(owner,"Height request • 0 chunks");
                return;
            }
            if (chunkBake)
            {
                previousGrid = grid;
                previousChunkRatio = ratio;
                previousCircle = circle;
                previousSpacing = step;
                previousAnchor = anchor;
                topologyValid = true;
                heightOwner = owner;
                if (ChunkDebug.Enabled) ChunkDebug.Keys(owner,"Height requested",HeightKeys(),this);
                return;
            }
            DispatchHeight(owner,topology,grid,ratio,step,anchor,footprint,circle);
        }

        void DispatchHeight(HeightfieldObject owner,bool topology,RectInt grid,float ratio,float step,
            Vector2 anchor,Vector4 footprint,Vector4 circle)
        {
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
                previousGrid = grid;
                previousChunkRatio = ratio;
                previousCircle = circle;
                previousSpacing = step;
                previousAnchor = anchor;
                topologyValid = true;
            }
            if (ChunkDebug.Enabled)
                ChunkDebug.Keys(owner,chunkBake ? $"Height meshing • {completed}/{scheduled} completed" :
                    "Height requested and meshing",HeightKeys(),this);
            // Restrict paint uploads to this dispatch, including the derivative halo.
            var lo=new Vector2(float.PositiveInfinity,float.PositiveInfinity);
            var hi=new Vector2(float.NegativeInfinity,float.NegativeInfinity);
            foreach (var c in work)
            {
                float spacing=step*c.scale;
                lo=Vector2.Min(lo,anchor+(Vector2)(c.start-Vector2Int.one*halo)*spacing);
                hi=Vector2.Max(hi,anchor+(Vector2)(c.start+c.cells+Vector2Int.one*halo)*spacing);
            }
            if (circle.w<=0)
            {
                Vector2 minXZ=new(footprint.x,footprint.y),maxXZ=new(footprint.z,footprint.w);
                lo=Vector2.Max(minXZ,Vector2.Min(maxXZ,lo));
                hi=Vector2.Max(minXZ,Vector2.Min(maxXZ,hi));
            }
            var paintRegion=new Bounds();
            paintRegion.SetMinMax(new Vector3(lo.x,0,lo.y),new Vector3(hi.x,0,hi.y));
            owner.GetComponentsInChildren(false,layers);
            if (!TryHeightProgram(owner,paintRegion,topology))
            {
                if (topology && !Adaptive && mode!=Mode.AdaptiveDelaunayTriangulation)
                {
                    shader.SetBuffer(buildIndices,"_Indices",indices);
                    Dispatch(buildIndices);
                }
                Evaluate(owner,paintRegion);
                shader.SetBuffer(buildVertices,"_Vertices",vertices);
                Dispatch(buildVertices);
                EvaluateBiomes(owner);
                paintedTint = false;
                for (int i=layers.Count-1;i>=0;--i)
                {
                    if (layers[i] is not HeightfieldPaintLayer paintLayer || !paintLayer.isActiveAndEnabled ||
                        !paintLayer.isEnabled || paintLayer.alpha<=0 || paintLayer.GetComponentInParent<CanvasObject>()!=owner) continue;
                    shader.SetFloat("_Alpha",paintLayer.alpha);
                    ApplyPaint(paintLayer.paint,owner.transform,paintLayer.transform,true,region:paintRegion);
                }
                HeightShapes(null,paintRegion,true);
                tagged=false;
                if (baking)
                {
                    foreach (var layer in layers)
                    {
                        if (layer is not NoiseGraphHeightfieldLayer g || g.tagChannel==TerrainTagChannel.None ||
                            !g.isActiveAndEnabled || !g.isEnabled || g.alpha<=0 || g.GetComponentInParent<CanvasObject>()!=owner) continue;
                        int k=ResolveKernel("NoiseTags");
                        int batch=BindTerrainSamples(g.heightMap,k,Math.Min(sampleCount,MaxDispatch),out int node);
                        shader.SetBuffer(k,"_Vertices",vertices);
                        shader.SetInt("_TagChannel",(int)g.tagChannel);
                        shader.SetInt("_Node",node);
                        shader.SetFloat("_Frequency",g.planeScale*g.heightMap.Graph.scale);
                        shader.SetVector("_Offset",g.dataOffset);
                        Dispatch(k,batch);
                        tagged=true;
                        break;
                    }
                }
            }
            if (Adaptive) BuildAdaptive();
            if (materialMode == MeshingMaterialMode.MaterialSlots && !baking && mode != Mode.AdaptiveDelaunayTriangulation)
                PartitionSlots();
        }

        public List<(ComputeShader program, string kernel, int groups, double ms)> dispatchTimes;
        public int DispatchCount { get; private set; }
        internal ChunkDebug.DispatchLog dispatchLog;

        void Submit(ComputeShader program, int kernel, int groups, string kernelName = null,
            int firstSample=0,int sampleCount=0,int laneLimit=0)
        {
            const double millisecondsPerSecond = 1000;
            long start = dispatchTimes != null ? Stopwatch.GetTimestamp() : 0;
            program.Dispatch(kernel, groups, 1, 1);
            ++DispatchCount;
            if (dispatchLog!=null)
            {
                if (kernelName==null && (kernelNames==null || !kernelNames.TryGetValue(kernel,out kernelName)))
                    kernelName="kernel #"+kernel;
                dispatchLog.Record(program,kernelName,groups,firstSample,sampleCount,laneLimit);
            }
            if (dispatchTimes == null) return;
            double ms = (Stopwatch.GetTimestamp() - start) * millisecondsPerSecond / Stopwatch.Frequency;
            const int MaxRecordedCalls = 128;
            if (streamDensity || dispatchTimes.Count >= MaxRecordedCalls)
            {
                ++BatchDispatchCount;
                BatchSubmitMs += ms;
                return;
            }
            dispatchTimes.Add((program, kernelName ?? kernelNames[kernel], groups, ms));
        }

        void SetImageProjection(Transform terrain, Transform layer, Bounds box, bool heightfield)
        {
            Matrix4x4 projection = layer.worldToLocalMatrix * terrain.localToWorldMatrix;
            Vector3 normal = projection.GetRow(1);
            const float minVerticalAlignment = 1e-5f;
            if (projection.determinant == 0 || (heightfield &&
                Mathf.Abs(projection.m11) <= minVerticalAlignment * normal.magnitude))
                throw new ArgumentException($"Check scale and image orientation on {layer.name}.");
            shader.SetMatrix("_TerrainToImage", projection);
            shader.SetVector("_ImageRect", new Vector4(box.min.x, box.min.z, box.size.x, box.size.z));
            shader.SetVector("_ImageY", new Vector4(box.min.y, box.size.y));
        }

        void Evaluate(HeightfieldObject owner,Bounds paintRegion)
        {
            if (restoreSamples)
            {
                shader.SetBuffer(restoreField, "_PreviousField", previousField);
                Dispatch(restoreField);
            }
            else Dispatch(clear);
            for (int i = layers.Count - 1; i >= -1; --i)
            {
                if (i+1<layers.Count) HeightShapes(layers[i+1],paintRegion,false);
                if (i<0)
                {
                    HeightShapes(owner,paintRegion,false);
                    HeightShapes(null,paintRegion,false);
                    break;
                }
                var layer = layers[i];
                if (!layer.isActiveAndEnabled || !layer.isEnabled || layer.alpha <= 0 ||
                    layer.GetComponentInParent<CanvasObject>() != owner) continue;
                shader.SetInt("_Blend", (int)layer.blendMode);
                shader.SetFloat("_Alpha", layer.alpha);
                shader.SetFloat("_Smoothness", layer.smoothness);
                if (layer is NoiseGraphHeightfieldLayer graph)
                {
                    if (graph.heightMap == null) throw new ArgumentException($"Assign a noise result on {layer.name}.");
                    int batch = BindTerrainSamples(graph.heightMap,noise, Math.Min(sampleCount, MaxDispatch), out int node);
                    shader.SetInt("_Node", node);
                    shader.SetFloat("_Frequency", graph.planeScale * graph.heightMap.Graph.scale);
                    shader.SetFloat("_Amplitude", graph.heightScale);
                    shader.SetVector("_Offset", graph.dataOffset);
                    Dispatch(noise, batch);
                }
                else if (layer is HeightfieldPaintLayer paintLayer)
                {
                    ApplyPaint(paintLayer.paint,owner.transform,layer.transform,false,region:paintRegion);
                }
                else if (layer is ImageHeightfieldLayer map)
                {
                    shader.SetInt("_ImageAlpha",map.channel == ImageHeightfieldLayer.Channel.Alpha ? 1 : 0);
                    shader.SetFloat("_Elevation",map.elevation);
                    var box = map.imageBounds;
                    if (map.heightmap == null || map.heightmap.dimension != TextureDimension.Tex2D ||
                        box.size.x <= 0 || box.size.z <= 0)
                        throw new ArgumentException($"Check 2D heightmap, local XZ bounds on {layer.name}.");
                    shader.SetTexture(image, "_Image", map.heightmap);
                    SetImageProjection(owner.transform, map.transform, box, true);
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
                properties.SetVector("_WfHeightLimits", !densityOutput && previousDomain == Domain.Quad
                    ? new Vector4(bounds.min.y,bounds.max.y,1,0) : Vector4.zero);
                properties.SetInteger("_WfVolume", densityOutput ? 1 : 0);
                properties.SetInteger("_WfPageVertices", densityOutput ? PageVertices : 1);
                mask.Bind(group.material, properties);
                properties.SetInteger("_WfChannels", (int)channels);
                BindArrays(settings, properties, i);
            }
        }

        public void Draw(TerrainFieldObject owner,Camera camera=null)
        {
            if (indexCount == 0) return;
            Matrix4x4 matrix = owner.transform.localToWorldMatrix;
            var toWorld = matrix * Matrix4x4.Translate(origin);
            var normalMatrix = owner.transform.worldToLocalMatrix.transpose;
            Vector3 e = bounds.extents;
            // Noise amplitudes aren't bounded by the footprint. Reserve a conservative vertical span.
            if (owner is HeightfieldObject heightfield && previousDomain != Domain.Quad)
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
                    camera = camera,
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
            if (densityOutput && LegacyMcTest)
            {
                if (batchOwner==null || scheduled==0) return new Mesh { name="Empty Terrain" };
                var legacy=new List<Vertex>();
                Finish(RunMcTest(null,legacy));
                return BuildTriangleStream(settings,legacy.ToArray());
            }
            if (densityOutput && streamDensity && bakeJobs.Count > 0)
            {
                var combined = new List<Vertex>();
                Finish(RunDensityBatches(null,combined));
                return BuildTriangleStream(settings,combined.ToArray());
            }
            if (indexCount == 0) return new Mesh { name = "Empty Terrain" };
            var data = new Vertex[vertexCount];
            vertices.GetData(data, 0, 0, vertexCount);
            int[] triangles = mode == Mode.AdaptiveDelaunayTriangulation ? Triangulate(data, chunks) : ReadIndices();
            return BuildMesh(settings, data, triangles);
        }

        // Shared by synchronous exports and the editor worker. Only managed data
        // and the resolved clipping planes are accessed during this step.
        int PrepareSurface(ref Vertex[] data,ref int[] triangles,bool preserveGrid,bool edgeTags,out List<int> clippedSlots)
        {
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
            clippedSlots = null;
            bool cutHeight = false;
            if (!densityOutput && previousDomain == Domain.Quad)
            {
                float min = bounds.min.y, max = bounds.max.y;
                foreach (var vertex in data)
                {
                    float y = vertex.position.y + origin.y;
                    if (y < min || y > max) { cutHeight = true; break; }
                }
            }
            bool cutVolume=false;
            if (densityOutput && LegacyMcTest && clipVolume)
            {
                foreach (var vertex in data)
                    if (!bounds.Contains((Vector3)vertex.position+origin)) { cutVolume=true; break; }
            }
            if (restrictView || mask.Count > 0 || cutHeight || cutVolume)
            {
                if (Slots) clippedSlots = new();
                ClipBake(ref data, ref triangles, used, clippedSlots,cutHeight,edgeTags);
                used = triangles.Length;
            }
            if (used == 0) return 0;
            if (!restrictView && !preserveGrid && mask.Count == 0 && !cutHeight && mode != Mode.UniformGrid)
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
            return used;
        }

        Mesh BuildMesh(TerrainCommonSettings settings, Vertex[] data, int[] triangles)
        {
            var channels = Channels(settings);
            int used=PrepareSurface(ref data,ref triangles,fixedSurface,tagged,out var clippedSlots);
            if (used==0) return new Mesh { name = "Empty Terrain" };
            int outputCount = data.Length;
            var positions = new Vector3[outputCount];
            var normals = (channels & MeshingVertexChannels.Normal) != 0 ? new Vector3[outputCount] : null;
            var tangents = (channels & MeshingVertexChannels.Tangent) != 0 ? new Vector4[outputCount] : null;
            var colors = paintedTint || densityOutput || (channels & MeshingVertexChannels.Color) != 0 ? new Color32[outputCount] : null;
            for (int i = 0; i < outputCount; i++)
            {
                positions[i] = (Vector3)data[i].position + origin;
                if (normals != null) normals[i] = data[i].normal;
                if (tangents != null) tangents[i] = data[i].tangent;
                if (colors != null) colors[i] = new Color(data[i].uv.z,data[i].uv.w,data[i].normal.w);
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
            if (tagged)
            {
                const int tagChannel=3;
                for (int i=0;i<outputCount;i++)
                {
                    int packed=(int)data[i].position.w;
                    uv[i]=new Vector4(packed&255,packed>>8,0,0);
                }
                mesh.SetUVs(tagChannel,uv);
            }
            SetSubmeshes(mesh, data, triangles, used, clippedSlots);
            return mesh;
        }

        public void Dispose()
        {
            if (ownedPrograms!=null)
            {
                foreach (var pair in ownedPrograms)
                    if (pair.Key!=null) pair.Key.ReleaseIfCurrent(pair.Value);
                ownedPrograms.Clear();
            }
            layerProgram?.Dispose();
            shapeBuffer?.Dispose();
            layerProgram=null;
            ReleaseLodTexture();
            ReleaseBakeShader();
            mask.Dispose();
            ReleaseDensity();
            ReleaseAdaptive();
            descriptors?.Dispose();
            brushTable?.Dispose();
            brushBuffer?.Dispose();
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
