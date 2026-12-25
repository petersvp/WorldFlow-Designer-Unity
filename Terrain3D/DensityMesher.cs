using System;
using System.Collections.Generic;
using PiDev.WorldFlow.Core;
using PiDev.WorldFlow.Noise.Graph;
using UnityEngine;
using UnityEngine.Rendering;
using DensityMode = PiDev.WorldFlow.Terrain.DensityFieldObject.MeshingMode;

namespace PiDev.WorldFlow.Terrain
{
    internal partial class TerrainMesher
    {
        const int FieldStride = 12 * sizeof(float);
        const int BlockStride = 12 * sizeof(int);
        const int MaxCaseIndices = 36;
        const int Triangle = 3;
        readonly List<VolumeFieldLayer> densityLayers = new();
        readonly int[] triple = new int[3];
        ComputeBuffer field, dualField, features, links, gradients, levelsBuffer;
        ComputeBuffer blocks, cases, status, paint;
        ComputeBuffer pagePool;
        int previousCapacity, virtualPages;
        const int TrianglesPerPage = 16;
        const int PageVertices = Triangle * TrianglesPerPage;
        const int PoolHeader = 2, RangeWords = 2;
        Vector2[] paintData;
        GraphicsBuffer.IndirectDrawArgs[] countsReadback;
        bool fieldValid, checkingOverflow, overflowReported, disposed;
        float previousBand;
        Vector3Int previousSize;
        Vector3 previousMin;

        void ReleaseDensity()
        {
            disposed = true;
            field?.Dispose();
            dualField?.Dispose();
            features?.Dispose();
            links?.Dispose();
            gradients?.Dispose();
            levelsBuffer?.Dispose();
            blocks?.Dispose();
            cases?.Dispose();
            status?.Dispose();
            pagePool?.Dispose();
            paint?.Dispose();
            contourNodes?.Dispose();
        }

        void SetTriple(string name, Vector3Int v)
        {
            triple[0] = v.x; triple[1] = v.y; triple[2] = v.z;
            shader.SetInts(name, triple);
        }

        // A shared base lattice gives adjacent jobs identical samples and gradients.
        // Filters compact selected chunks. Resident draws keep stable virtual ranges.
        void GenerateDensity(TerrainFieldObject owner, Vector3 localOrigin, List<Bounds> dirty)
        {
            densityOutput = true;
            var settings = owner.VolumeSettings;
            var common = owner.commonSettings;
            origin = localOrigin;
            FullChunkBake = true;
            bakeJobs.Clear();
            nodeRegions.Clear();
            indexCount = vertexCount = densityRebuilt = 0;
            if (!mask.Resolve(owner))
            {
                fieldValid = false;
                densityChunks.Clear();
                return;
            }
            PlanDensity(owner);
            // LOD uses the requested origin. Persistent vertices need a stable
            // coordinate system across partial updates even when the camera moves.
            if (!baking || (chunkBake && contour != null)) origin = Vector3.zero;
            if (cellJobs == 0) { fieldValid = false; return; }
            if (cellJobs > int.MaxValue / MaxCaseIndices)
                throw new ArgumentException("Reduce the density chunk window to fit 32-bit triangle offsets.");
            if (shader == null) shader = Resources.Load<ComputeShader>("wfTerrain/Density");
            if (shader == null) throw new InvalidOperationException("Missing wfTerrain/Density.");
            if (contour == null && cases == null)
            {
                var table = TransvoxelTables.Get();
                Reserve(ref cases,table.Length,sizeof(uint));
                cases.SetData(table);
            }
            Reserve(ref field,samples,FieldStride);
            SetTriple("_Grid",grid);
            shader.SetInt("_ChunkSide",n);
            shader.SetFloat("_Voxel",voxel);
            shader.SetFloat("_Band",settings.densityBand);
            shader.SetVector("_Origin",origin);
            shader.SetVector("_MinPosition",fieldMin);
            shader.SetMatrix("_TerrainToWorld",owner.transform.localToWorldMatrix);
            shader.SetInt("_FixedWeights",common.materialMode == MeshingMaterialMode.FixedChannelSplatting ||
                common.materialMode == MeshingMaterialMode.SingleMaterial ? 1 : 0);

            bool partialUpdate = fieldValid && dirty != null && dirty.Count > 0 && !mask.Changed &&
                previousSize == grid && previousMin.Equals(fieldMin) && previousSpacing == voxel &&
                previousMatrix.Equals(owner.transform.localToWorldMatrix) && previousBand == settings.densityBand &&
                materialMode == common.materialMode && materialCount == common.materials.Count;
            fieldValid = false;
            if (chunkBake || !baking)
            {
                if (!baking && previousCapacity != settings.residentTriangleCapacity) partialUpdate = false;
                int allJobs = cellJobs;
                partialUpdate = PlanChunkBake(owner, partialUpdate ? dirty : null);
                if (!baking)
                {
                    previousCapacity = settings.residentTriangleCapacity;
                    virtualPages = checked(allJobs*MaxCaseIndices/PageVertices + densityChunks.Count);
                    if (virtualPages > int.MaxValue/PageVertices)
                        throw new ArgumentException("Reduce the density window to fit indirect vertex addresses.");
                    if (partialUpdate) indexCount = vertexCount = previousCapacity*Triangle;
                }
                if (bakeJobs.Count == 0) { fieldValid = true; return; }
            }
            var jobs = chunkBake || !baking ? bakeJobs : densityChunks;
            Reserve(ref blocks,jobs.Count,BlockStride);
            blocks.SetData(jobs);
            previousSize = grid;
            previousMin = fieldMin;
            previousSpacing = voxel;
            previousBand = settings.densityBand;
            previousMatrix = owner.transform.localToWorldMatrix;
            materialMode = common.materialMode;
            materialCount = common.materials.Count;
            if (Slots && (materialCount < 1 || materialCount > TerrainCommonSettings.HeightfieldPaletteSize))
                throw new ArgumentException("Density MaterialSlots requires between one and sixteen materials.");

            owner.GetComponentsInChildren(false,densityLayers);
            for (int i = densityLayers.Count-1; i >= 0; --i)
            {
                var layer = densityLayers[i];
                if (!layer.isActiveAndEnabled || !layer.isEnabled || layer.alpha <= 0 ||
                    (layer is HermiteLayerBase) != (contour != null) ||
                    layer.GetComponentInParent<CanvasObject>() != owner)
                    densityLayers.RemoveAt(i);
            }
            hasBiomes = false;
            shader.SetInt("_DualPass",0);
            if (partialUpdate)
            {
                foreach (var region in dirty)
                {
                    DirtySamples(region, out var low, out var high);
                    var size = high-low+Vector3Int.one;
                    if (size.x > 0 && size.y > 0 && size.z > 0) EvaluateDensity(owner,field,low,size);
                }
            }
            else EvaluateDensity(owner,field,-Vector3Int.one,sampleSize);
            densityRebuilt = jobs.Count;
            if (nodeRegions.Count == 0) nodeRegions.Add(new BoundsInt(Vector3Int.zero,grid));

            if (contour != null) BuildContour(owner);
            else
            {
                Reserve(ref links,Dual ? samples : 1,sizeof(uint));
                Reserve(ref gradients,Dual ? samples : 1,3*sizeof(float));
                if (Dual) BuildDual((DensityFieldObject)owner);
            }
            ExtractDensity();
            fieldValid = true;
        }

        void EvaluateDensity(TerrainFieldObject owner, ComputeBuffer target, Vector3Int low, Vector3Int size,
            HermiteLayerBase constraint = null)
        {
            bool merging = constraint != null;
            shader.SetInt("_ConstraintPass",merging ? 1 : 0);
            SetTriple("_RegionMin",low);
            SetTriple("_RegionSize",size);
            int total = Volume(size);
            Run(Kernel("InitField"),total);
            for (int i=densityLayers.Count-1; i>=0; --i)
            {
                var layer = densityLayers[i];
                if (merging ? layer != constraint : layer is HermiteLayerBase h &&
                    h.blendMode == DualContouringObject.LayerBlendMode.MergeConstraints) continue;
                shader.SetInt("_Blend",merging ? 0 : layer.Operation);
                shader.SetFloat("_Alpha",merging ? 1 : layer.alpha);
                shader.SetFloat("_Smoothness",layer.smoothness);
                if (merging) shader.SetInt("_HasPalette",0);
                switch (layer)
                {
                    case HeightmapDensityFieldLayer d: Image(d.heightmap,d.biomeMap,d.imageBounds); break;
                    case HeightFieldHermiteLayer image: Image(image.heightmap,image.biomeMap,image.imageBounds); break;
                    case NoiseGraphDensityFieldLayer g:
                        Noise(g.field,g.biomeMap,g.domain,g.frequency,g.amplitude,g.bias,g.dataOffset);
                        break;
                    case NoiseGraphHermiteLayer graph:
                        Noise(graph.field,graph.biomeMap,graph.domain,graph.frequency,graph.amplitude,graph.bias,graph.dataOffset);
                        break;
                    case PaintDensityFieldLayer sculpt: Paint(sculpt.edits); break;
                    case PaintHermiteLayer hermite: Paint(hermite.edits); break;
                    default: throw new NotSupportedException($"Unsupported field layer {layer.name}.");
                }

                void Image(Texture heightmap, Texture biomeMap, Bounds box)
                {
                    if (heightmap == null || heightmap.dimension != TextureDimension.Tex2D ||
                        box.size.x <= 0 || box.size.z <= 0 ||
                        (biomeMap != null && biomeMap.dimension != TextureDimension.Tex2D))
                        throw new ArgumentException($"Check 2D textures and XZ bounds on {layer.name}.");
                    if (!merging) ConfigurePalette(owner,layer,biomeMap != null);
                    int kernel = Kernel("ImageField");
                    shader.SetVector("_ImageRect",new Vector4(box.min.x,box.min.z,box.size.x,box.size.z));
                    shader.SetVector("_ImageY",new Vector4(box.min.y,box.size.y));
                    shader.SetTexture(kernel,"_Image",heightmap);
                    shader.SetTexture(kernel,"_BiomeImage",biomeMap != null ? biomeMap : Texture2D.whiteTexture);
                    Run(kernel,total);
                }

                void Noise(NFLGraphNodeResult source, NFLGraphNodeResult biome, NoiseGraphDensityFieldLayer.Domain domain,
                    float frequency, float amplitude, float bias, Vector3 offset)
                {
                    if (source == null) throw new ArgumentException($"Assign a NoiseFlow result on {layer.name}.");
                    bool mapped = !merging && biome != null && materialMode != MeshingMaterialMode.SingleMaterial;
                    if (!merging) ConfigurePalette(owner,layer,mapped);
                    shader.SetInt("_Volume",domain == NoiseGraphDensityFieldLayer.Domain.Volume ? 1 : 0);
                    shader.SetFloat("_Frequency",frequency);
                    shader.SetFloat("_Amplitude",amplitude);
                    shader.SetFloat("_Bias",bias);
                    shader.SetVector("_Offset",offset);
                    Graph(source,Kernel("GraphField"));
                    if (mapped) Graph(biome,Kernel("GraphPalette"));
                }

                void Paint(VolumeSculptData edits)
                {
                    if (!merging) ConfigurePalette(owner,layer,false);
                    if (paintData == null || paintData.Length != samples) paintData = new Vector2[samples];
                    edits.CopyTo(paintData,firstVoxel-Vector3Int.one,sampleSize);
                    Reserve(ref paint,samples,sizeof(float)*2);
                    paint.SetData(paintData);
                    int kernel = Kernel("PaintField");
                    shader.SetBuffer(kernel,"_Paint",paint);
                    Run(kernel,total);
                }
            }

            int Kernel(string name)
            {
                int k = shader.FindKernel(name);
                shader.SetBuffer(k,"_Values",target);
                return k;
            }

            void Graph(NFLGraphNodeResult graphResult, int kernel)
            {
                int batch = graphResult.BindSamples(shader,kernel,Math.Min(total,MaxDispatch),out int node);
                shader.SetInt("_Node",node);
                for (int first=0; first<total;)
                {
                    int count = Math.Min(batch,total-first);
                    shader.SetInt("_First",first);
                    shader.SetInt("_Count",count);
                    shader.Dispatch(kernel,(count+Threads-1)/Threads,1,1);
                    first += count;
                }
            }
        }

        void ConfigurePalette(TerrainFieldObject owner, VolumeFieldLayer layer, bool mapped)
        {
            bool enabled = materialMode != MeshingMaterialMode.SingleMaterial && (mapped || layer.materialId >= 0);
            shader.SetInt("_HasPalette",enabled ? (mapped ? 2 : 1) : 0);
            if (!enabled) return;
            hasBiomes = true;
            var channels = layer.biomeChannels;
            bool red = mapped && channels.encoding == HeightfieldLayerBase.BiomeEncoding.RedBlend;
            var ids = mapped ? new Vector4(channels.red,channels.green,red ? 0 : channels.blue,red ? 0 : channels.alpha)
                : Vector4.one*layer.materialId;
            int capacity = Slots ? materialCount : materialMode == MeshingMaterialMode.FixedChannelSplatting
                ? TerrainCommonSettings.HeightfieldInfluences : TerrainCommonSettings.HeightfieldPaletteSize;
            var arrays = owner.commonSettings.texture2DArrays;
            const int standardArrays = 2;
            if (!Slots)
                for (int i=0; i<Math.Min(standardArrays,arrays.Count); i++)
                    if (arrays[i] != null) capacity = Math.Min(capacity,arrays[i].depth);
            for (int i=0; i<TerrainCommonSettings.HeightfieldInfluences; ++i)
                if (ids[i] < 0 || ids[i] >= capacity)
                    throw new ArgumentException($"Invalid density material ID {ids[i]} on {layer.name}.");
            shader.SetVector("_LayerIds",ids);
            shader.SetInt("_RedBlend",red ? 1 : 0);
        }

        void BuildDual(DensityFieldObject owner)
        {
            Reserve(ref dualField,samples,FieldStride);
            Reserve(ref features,samples,4*sizeof(float));
            Reserve(ref levelsBuffer,lods.Length,sizeof(int));
            levelsBuffer.SetData(lods);
            int fit = shader.FindKernel("FitNodes");
            shader.SetBuffer(fit,"_Values",field);
            shader.SetBuffer(fit,"_Features",features);
            shader.SetBuffer(fit,"_Lods",levelsBuffer);
            shader.SetFloat("_DualError",owner.densityFieldSettings.dualError);
            int side = 1 << maxLevel;
            for (int step=1; step<=side; step*=2)
            {
                shader.SetInt("_Size",step);
                RunNodes(fit,step);
            }
            int place = shader.FindKernel("DualPoints");
            shader.SetInt("_MaxSide",side);
            shader.SetBuffer(place,"_Features",features);
            shader.SetBuffer(place,"_Values",field);
            shader.SetBuffer(place,"_Links",links);
            shader.SetBuffer(place,"_DualNormals",gradients);
            shader.SetBuffer(place,"_DualValues",dualField);
            shader.SetInt("_DualPass",1);
            foreach (var r in nodeRegions)
            {
                var low = r.min;
                var high = r.max;
                for (int axis=0; axis<3; axis++)
                {
                    if (low[axis] == 0) low[axis]--;
                    if (high[axis] == grid[axis]) high[axis] += 2;
                }
                SetTriple("_RegionMin",low);
                SetTriple("_RegionSize",high-low);
                Run(place,Volume(high-low));
                EvaluateDensity(owner,dualField,low,high-low);
            }
        }

        void ExtractDensity()
        {
            int slots = chunkBake ? bakeJobs.Count : Slots ? materialCount : 1;
            int commands = baking ? slots : checked(slots*densityChunks.Count);
            if (drawArgs == null || drawArgs.count < commands)
            {
                drawArgs?.Dispose();
                drawArgs = new GraphicsBuffer(GraphicsBuffer.Target.Raw | GraphicsBuffer.Target.IndirectArguments,
                    commands,GraphicsBuffer.IndirectDrawArgs.size);
            }
            Reserve(ref status,1,sizeof(uint));
            shader.SetInt("_BlocksCount",chunkBake || !baking ? bakeJobs.Count : densityChunks.Count);
            shader.SetInt("_ResidentChunks",baking ? 0 : densityChunks.Count);
            shader.SetInt("_PageVertices",PageVertices);
            shader.SetInt("_ChunkBake",chunkBake ? 1 : 0);
            shader.SetInt("_Commands",slots);
            shader.SetInt("_Slots",chunkBake ? 1 : slots);
            int reset = shader.FindKernel(baking ? "ClearOutput" : "ClearResident");
            int pages = 0;
            if (!baking)
            {
                if (previousCapacity < 1) throw new ArgumentException("Resident triangle capacity must be positive.");
                pages = (previousCapacity-1)/TrianglesPerPage+1;
                Reserve(ref pagePool,checked(PoolHeader + RangeWords*densityChunks.Count + pages),sizeof(uint));
                shader.SetInt("_FullUpdate",FullChunkBake ? 1 : 0);
                shader.SetInt("_PageCount",pages);
                shader.SetInt("_MaxCaseIndices",MaxCaseIndices);
                shader.SetBuffer(reset,"_Blocks",blocks);
                shader.SetBuffer(reset,"_Pool",pagePool);
            }
            shader.SetBuffer(reset,"_Args",drawArgs);
            Run(reset,baking ? slots : bakeJobs.Count);
            int count = ExtractionKernel(contour == null ? "Count" : "CountContour");
            Run(count,cellJobs);
            bool readback = baking;
            int capacity = 0;
            if (readback)
            {
                if (countsReadback == null || countsReadback.Length < slots)
                    countsReadback = new GraphicsBuffer.IndirectDrawArgs[slots];
                drawArgs.GetData(countsReadback,0,0,slots);
                for (int i=0; i<slots; i++) capacity = checked(capacity+(int)countsReadback[i].vertexCountPerInstance);
                if (capacity == 0) return;
            }
            else capacity = checked(pages*PageVertices);
            if (capacity < Triangle) throw new ArgumentException("Resident triangle capacity must be positive.");
            Reserve(ref vertices,capacity,VertexStride);
            Reserve(ref indices,baking ? capacity : virtualPages,sizeof(uint));
            vertexCount = indexCount = capacity;
            shader.SetInt("_Capacity",capacity);
            int prefix = shader.FindKernel(baking ? "Prefix" : "AllocateResident");
            if (!baking)
            {
                shader.SetBuffer(prefix,"_Blocks",blocks);
                shader.SetBuffer(prefix,"_Pool",pagePool);
                shader.SetBuffer(prefix,"_Indices",indices);
            }
            shader.SetBuffer(prefix,"_Args",drawArgs);
            shader.SetBuffer(prefix,"_Status",status);
            shader.Dispatch(prefix,1,1,1);
            int emit = ExtractionKernel(contour == null ? "Emit" : "EmitContour");
            shader.SetBuffer(emit,"_Status",status);
            shader.SetBuffer(emit,"_Vertices",vertices);
            shader.SetBuffer(emit,"_Indices",indices);
            Run(emit,cellJobs);
            if (!readback && !checkingOverflow && SystemInfo.supportsAsyncGPUReadback)
            {
                checkingOverflow = true;
                AsyncGPUReadback.Request(status,OverflowResult);
            }

            int ExtractionKernel(string name)
            {
                int kernel = shader.FindKernel(name);
                shader.SetBuffer(kernel,"_Values",Dual ? dualField : field);
                shader.SetBuffer(kernel,"_Blocks",blocks);
                shader.SetBuffer(kernel,"_Args",drawArgs);
                if (contour != null)
                {
                    shader.SetBuffer(kernel,"_CellVertices",contourNodes);
                    return kernel;
                }
                shader.SetBuffer(kernel,"_Cases",cases);
                shader.SetBuffer(kernel,"_Links",links);
                shader.SetBuffer(kernel,"_DualNormals",gradients);
                return kernel;
            }
        }

        // Read a single diagnostic flag, never geometry, draw counts or dispatch arguments.
        void OverflowResult(AsyncGPUReadbackRequest request)
        {
            checkingOverflow = false;
            if (disposed || request.hasError) return;
            bool overflow = request.GetData<uint>()[0] != 0;
            if (overflow && !overflowReported)
                Debug.LogError("Density page pool exhausted. Increase Resident Triangle Capacity and request a full rebuild.");
            overflowReported = overflow;
        }
    }
}
