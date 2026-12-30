using System;
using System.Collections.Generic;
using PiDev.WorldFlow.Core;
using PiDev.WorldFlow.Noise.Graph;
using UnityEngine;
using UnityEngine.Rendering;
using PiDev.TileVox.Meshing;
using DensityMode = PiDev.WorldFlow.Terrain.DensityFieldObject.MeshingMode;

namespace PiDev.WorldFlow.Terrain
{
    internal partial class TerrainMesher
    {
        const int FieldStride = sizeof(uint);
        const int DensityWords = 1, TintWords = 2, PaletteWords = 7, PositionWords = 3;
        int fieldWords;
        ComputeBuffer columnValues;
        TerrainBoundaryMode materialCuts, colorCuts;
        bool ExactCuts => materialCuts == TerrainBoundaryMode.Exact || colorCuts == TerrainBoundaryMode.Exact;
        bool CubicCuts => materialCuts == TerrainBoundaryMode.Cubic || colorCuts == TerrainBoundaryMode.Cubic;
        bool BoundaryPass => materialCuts != TerrainBoundaryMode.None || colorCuts != TerrainBoundaryMode.None;
        bool clipVolume;
        const int BlockStride = 13 * sizeof(int);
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
        const int PoolHeader = 3, RangeWords = 2, PageTableCopies = 2;
        Vector2[] paintData;
        // ClearOutput writes four uints per command through RWByteAddressBuffer.
        const int CommandWords = 4;
        uint[] countsReadback;
        bool fieldValid, checkingOverflow, overflowReported, disposed;
        float previousBand;
        Vector3Int previousSize;
        Vector3 previousMin;

        void ReleaseDensity()
        {
            disposed = true;
            field?.Dispose();
            mcOutput?.Dispose();
            mcVoxels?.Dispose();
            mcCubes?.Dispose();
            mcTable?.Dispose();
#if UNITY_EDITOR
            strokePick?.Dispose();
            layerCounts?.Dispose();
            layerRemap?.Dispose();
#endif
            foreach (var buffer in mcHashes) buffer?.Dispose();
            columnValues?.Dispose();
            probeOrigins?.Dispose();
            probes?.Dispose();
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
            hermiteEdges?.Dispose();
        }

        void SetTriple(string name, Vector3Int v)
        {
            triple[0] = v.x; triple[1] = v.y; triple[2] = v.z;
            shader.SetInts(name, triple);
        }

        void BindDensitySettings(TerrainFieldObject owner,bool deferTint)
        {
            shader.SetInt("_DeferPaintTint",deferTint ? 1 : 0);
            shader.SetInt("_PackedField",0);
            shader.SetInt("_MaterialBoundaryMode",(int)materialCuts);
            shader.SetInt("_ColorBoundaryMode",(int)colorCuts);
            SetTriple("_Grid",grid);
            shader.SetInt("_ChunkSide",n);
            shader.SetFloat("_Voxel",voxel);
            shader.SetFloat("_Band",owner.VolumeSettings.densityBand);
            shader.SetVector("_Origin",origin);
            shader.SetInt("_ClipVolume",clipVolume ? 1 : 0);
            shader.SetVector("_VolumeMin",bounds.min);
            shader.SetVector("_VolumeMax",bounds.max);
            shader.SetVector("_MinPosition",fieldMin);
            var mode=owner.commonSettings.materialMode;
            shader.SetInt("_FixedWeights",mode==MeshingMaterialMode.FixedChannelSplatting ||
                mode==MeshingMaterialMode.SingleMaterial ? 1 : 0);
        }

        void BindDensityWords()
        {
            shader.SetInt("_EdgeTags",tagged && baking ? 1 : 0);
            shader.SetInt("_FieldWords",fieldWords);
            shader.SetInt("_AttributeWords",Dual ? fieldWords-PositionWords : fieldWords);
        }

        // A shared base lattice gives adjacent jobs identical samples and gradients.
        // Filters compact selected chunks. Resident draws keep stable virtual ranges.
        void GenerateDensity(TerrainFieldObject owner, Vector3 localOrigin, List<Bounds> dirty)
        {
            using var generateTrace=new BakeTrace($"{owner.name} origin={localOrigin} dirty={dirty?.Count ?? 0}");
            scheduled=completed=0;
            densityRebuilt=0;
            strictEmptyMask=false;
            mcExcluded.Clear();
            densityOutput = true;
            batchOwner = null;
            DensityBatchCount = NonemptyChunks = 0;
            BatchDispatchCount = 0;
            BatchSubmitMs = 0;
            var settings = owner.VolumeSettings;
            var common = owner.commonSettings;
            origin = localOrigin;
            FullChunkBake = !deferred || dirty==null;
            bakeJobs.Clear();
            nodeRegions.Clear();
            indexCount = vertexCount = densityRebuilt = 0;
            if (!mask.Resolve(owner))
            {
                strictEmptyMask=true;
                if (dispatchTimes != null) BakeTrace.Warning("Strict inclusive clipping has no valid volume. No terrain generated.",owner);
                fieldValid = false;
                densityChunks.Clear();
                densityChunkCount = 0;
                generateTrace.Result("invalid clipping");
                return;
            }
            var requestedRegions=dirty;
            if (!deferred && !bounds.Equals(settings.terrainBounds)) dirty = null;
            if (!deferred && (materialCuts != settings.materialBoundaries || colorCuts != settings.colorBoundaries)) dirty = null;
            materialCuts = settings.materialBoundaries;
            colorCuts = settings.colorBoundaries;
            PlanDensity(owner);
            if (densityChunkCount == 0)
            {
                if (ChunkDebug.Enabled) ChunkDebug.Log(owner,"Volume request • 0 chunks in range");
                streamDensity=deferred;
                if (dispatchTimes != null) BakeTrace.Warning($"All chunks in {bounds} are outside Mesh Generation Radius around {origin}.",owner);
                fieldValid = false;
                generateTrace.Result("outside radius");
                return;
            }
            if (cellJobs > int.MaxValue / MaxCaseIndices)
                throw new ArgumentException("Reduce the density chunk window to fit 32-bit triangle offsets.");
            // LOD uses the requested origin. Clip and store in terrain-local space.
            origin = Vector3.zero;
            if (LegacyMcTest && ownsBakeShader) ReleaseBakeShader();
            if (shader == null) shader = Resources.Load<ComputeShader>("wfTerrain/Density");
            if (shader == null) throw new InvalidOperationException("Missing wfTerrain/Density.");
            if (!LegacyMcTest)
            {
                OwnBakeShader();
                BindDensitySettings(owner,chunkBake && owner.DirectPaint);
            }
            if (!LegacyMcTest && (contour == null || BoundaryPass) && cases == null)
            {
                var table = TransvoxelTables.Get();
                Reserve(ref cases,table.Length,sizeof(uint));
                cases.SetData(table);
            }

            bool partialUpdate = fieldValid && dirty != null && dirty.Count > 0 && !mask.Changed &&
                previousSize == grid && previousMin.Equals(fieldMin) && previousSpacing == voxel &&
                previousMatrix.Equals(owner.transform.localToWorldMatrix) && previousBand == settings.densityBand &&
                materialMode == common.materialMode && materialCount == common.materials.Count;
            fieldValid = false;
            if (LegacyMcTest)
            {
                FullChunkBake=requestedRegions==null;
                CollectTouchedSamples(requestedRegions);
            }
            else if (chunkBake || !baking || streamDensity)
            {
                if (!baking && previousCapacity != settings.residentTriangleCapacity) partialUpdate = false;
                partialUpdate = PlanChunkBake(owner, deferred || partialUpdate ? dirty : null);
                if (!baking)
                {
                    previousCapacity = settings.residentTriangleCapacity;
                    // The second half allows edits to append mappings without
                    // moving clean vertex data or reserving a pool per chunk.
                    virtualPages = checked(((previousCapacity-1)/TrianglesPerPage+1)*PageTableCopies);
                    if (virtualPages > int.MaxValue/PageVertices)
                        throw new ArgumentException("Reduce the density window to fit indirect vertex addresses.");
                    if (partialUpdate) indexCount = vertexCount = previousCapacity*Triangle;
                }
                if (!deferred && bakeJobs.Count == 0)
                {
                    if (ChunkDebug.Enabled) ChunkDebug.Log(owner,"Volume request • 0 affected chunks");
                    fieldValid = true;
                    generateTrace.Result("no affected chunks");
                    return;
                }
            }
            var jobs = chunkBake || !baking ? bakeJobs : densityChunks;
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
            int words = mask.brushes.Exists(b=>b.shape.paintColor) ? TintWords : DensityWords;
            tagged=false;
            foreach (var layer in densityLayers)
            {
                var resolved = layer is PaintDensityFieldLayer paintLayer ? paintLayer.paint :
                    layer is PaintHermiteLayer constraintLayer ? constraintLayer.paint : null;
                if (resolved!=null)
                {
                    if (resolved.HasColor) words=Math.Max(words,TintWords);
                    if (resolved.HasMaterials && materialMode!=MeshingMaterialMode.SingleMaterial) words=PaletteWords;
                }
                bool mapped = layer switch
                {
                    HeightmapDensityFieldLayer d => d.biomeMap!=null,
                    HeightFieldHermiteLayer image => image.biomeMap!=null,
                    NoiseGraphDensityFieldLayer g => g.biomeMap!=null,
                    NoiseGraphHermiteLayer graph => graph.biomeMap!=null,
                    _ => false
                };
                if (materialMode!=MeshingMaterialMode.SingleMaterial && (mapped || layer.materialId>=0))
                    words=PaletteWords;
                tagged |= TagChannel(layer)!=TerrainTagChannel.None;
                if (tagged || layer.surfaceTint != Color.white) words = Math.Max(words,TintWords);
                if (layer is HermiteLayerBase h && h.blendMode == DualContouringObject.LayerBlendMode.MergeConstraints)
                    words = PaletteWords;
            }
            if (LegacyMcTest) tagged=false;
            if (Dual) words += PositionWords;
            if (fieldWords != words)
            {
                fieldWords = words;
                partialUpdate = false;
                if (!LegacyMcTest && !deferred && !FullChunkBake)
                {
                    bakeJobs.Clear();
                    nodeRegions.Clear();
                    PlanChunkBake(owner,null);
                }
            }
            if (!LegacyMcTest) BindDensityWords();
            hasBiomes = false;
            densityRebuilt = streamDensity ? 0 : jobs.Count;
            if (streamDensity)
                for (int i=0; i<bakeJobs.Count; ++i)
                    if (i == 0 || ChunkKey(i) != ChunkKey(i-1)) ++densityRebuilt;
            if (!baking && partialUpdate)
            {
                Reserve(ref blocks,bakeJobs.Count,BlockStride);
                blocks.SetData(bakeJobs);
                int release = ResolveKernel("ReleaseResident");
                shader.SetInt("_BlocksCount",bakeJobs.Count);
                shader.SetInt("_ResidentChunks",densityChunks.Count);
                shader.SetBuffer(release,"_Blocks",blocks);
                shader.SetBuffer(release,"_Pool",pagePool);
                shader.SetBuffer(release,"_Indices",indices);
                Submit(shader,release,1);
            }
            if (streamDensity)
            {
                batchOwner = owner;
                if (LegacyMcTest)
                {
                    PlanMcTest();
                    generateTrace.Result($"Legacy McTest requested={scheduled} full={FullChunkBake}");
                    return;
                }
                if (deferred) densityRebuilt=densityChunkCount;
                scheduled = densityRebuilt;
                if (!baking) Finish(RunDensityBatches(null,null));
                generateTrace.Result($"streaming scheduled={scheduled} deferred={deferred}");
                return;
            }
            if (ChunkDebug.Enabled) ChunkDebug.Keys(owner,"Volume requested",DensityKeys(jobs),this);
            BindDensityStorage(Vector3Int.zero,grid,jobs);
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
            if (nodeRegions.Count == 0) nodeRegions.Add(new BoundsInt(Vector3Int.zero,grid));
            Finish(ExtractWindow(owner));
            if (dispatchTimes != null && vertexCount == 0) ExplainEmptyField(owner);
            fieldValid = true;
            generateTrace.Result($"cached vertices={vertexCount} indices={indexCount}");
        }

        IEnumerable<int> ExtractWindow(TerrainFieldObject owner)
        {
            using var windowTrace=new BakeTrace($"{owner.name} samples={samples} cells={cellJobs} dual={Dual} contour={contour!=null}");
            if (ChunkDebug.Enabled)
            {
                var active=streamDensity ? batchJobs : chunkBake || !baking ? bakeJobs : densityChunks;
                string stage=streamDensity ? $"Volume meshing batch {DensityBatchCount}" : "Volume meshing";
                if (deferred) stage+=$" • {completed} completed of ~{scheduled}";
                ChunkDebug.Keys(owner,stage,DensityKeys(active),this);
            }
            if (contour != null) BuildContour(owner);
            else
            {
                Reserve(ref links,Dual ? samples : 1,sizeof(uint));
                Reserve(ref gradients,Dual ? samples : 1,3*sizeof(float));
                if (Dual) BuildDual((DensityFieldObject)owner);
            }
            foreach (var wait in ExtractDensity()) yield return wait;
            windowTrace.Result($"vertices={vertexCount} retry={retrySmallerBatch}");
        }

        void ExplainEmptyField(TerrainFieldObject owner)
        {
            string message = $"Empty terrain in local bounds {bounds} with {densityLayers.Count} active layers. ";
            if (densityLayers.Count == 0)
            {
                BakeTrace.Warning(message + "Add an enabled child layer of the matching terrain type with Alpha above zero.",owner);
                return;
            }
            const uint solid = 1, air = 2, zero = 4, invalid = 8, crossing = 16;
            var flags = new uint[1];
            status.SetData(flags);
            // Contouring normally has no dual-grid link buffer. The shared
            // inspection kernel still requires a binding for its dual branch.
            if (contour != null) Reserve(ref links,1,sizeof(uint));
            int kernel = ResolveKernel("InspectDensity");
            shader.SetBuffer(kernel,"_Status",status);
            shader.SetBuffer(kernel,"_Blocks",blocks);
            shader.SetBuffer(kernel,"_Values",Dual ? dualField : field);
            shader.SetBuffer(kernel,"_Links",links);
            Run(kernel,cellJobs);
            status.GetData(flags);
            uint result = flags[0];
            string reason = result == 0 ? "The GPU returned no sample flags. Check compute shader errors." :
                (result & invalid) != 0 ? "The field contains NaN values." :
                (result & crossing) != 0 && clipVolume ? "Sampled cells cross zero, but no triangles survived inside Local Bounds. Check the surface location and LOD." :
                (result & crossing) != 0 ? "Samples cross zero but extraction emitted no triangles. Check the extraction kernel and LOD." :
                (result & solid) == 0 ? "No positive density. Check layer coverage, blend mode and elevation." :
                (result & (air|zero)) == 0 ? "All samples are solid. Volume noise needs values at or below zero as well as positive values." :
                "Solid and air samples occur in separate regions. No sampled cell crosses zero.";
            BakeTrace.Warning(message + reason,owner);
        }

        static TerrainTagChannel TagChannel(VolumeFieldLayer layer) => layer switch
        {
            NoiseGraphDensityFieldLayer d => d.tagChannel,
            NoiseGraphHermiteLayer h => h.tagChannel,
            _ => TerrainTagChannel.None
        };

        bool HasConstraintPaint(VolumeFieldLayer layer) => layer is PaintHermiteLayer h &&
            (h.paint.HasColor || (h.paint.HasMaterials && materialMode!=MeshingMaterialMode.SingleMaterial));

        void EvaluateDensity(TerrainFieldObject owner, ComputeBuffer target, Vector3Int low, Vector3Int size,
            HermiteLayerBase constraint = null)
        {
            bool merging = constraint != null;
            shader.SetInt("_ConstraintPass",merging ? 1 : 0);
            SetTriple("_RegionMin",low);
            SetTriple("_RegionSize",size);
            int total = Volume(size);
            Run(Kernel("InitField"),total);
            for (int i=densityLayers.Count-1; i>=-1; --i)
            {
                if (!merging && i+1<densityLayers.Count) ApplyShapes(densityLayers[i+1]);
                if (i<0)
                {
                    if (!merging) { ApplyShapes(owner); ApplyShapes(null); }
                    break;
                }
                var layer = densityLayers[i];
                bool surfaceOnly=!merging && layer is HermiteLayerBase h &&
                    h.blendMode == DualContouringObject.LayerBlendMode.MergeConstraints;
                if (merging ? layer != constraint : surfaceOnly && !HasConstraintPaint(layer)) continue;
                shader.SetInt("_TagChannel",(int)TagChannel(layer));
                shader.SetInt("_Blend",merging ? 0 : layer.Operation);
                shader.SetFloat("_Alpha",merging ? 1 : layer.alpha);
                Color32 tint = layer.surfaceTint;
                shader.SetInt("_LayerTint",tint.r | (tint.g << 8) | (tint.b << 16));
                shader.SetFloat("_Smoothness",layer.smoothness);
                if (merging) shader.SetInt("_HasPalette",0);
                switch (layer)
                {
                    case HeightmapDensityFieldLayer d: Image(d.heightmap,d.biomeMap,d.ProjectionBounds,d.imageMode,d.depth,d.threshold); break;
                    case HeightFieldHermiteLayer image: Image(image.heightmap,image.biomeMap,image.ProjectionBounds,image.imageMode,image.depth,image.threshold); break;
                    case NoiseGraphDensityFieldLayer g:
                        Noise(g.field,g.biomeMap,g.domain,g.frequency,g.amplitude,g.bias,g.dataOffset);
                        break;
                    case NoiseGraphHermiteLayer graph:
                        Noise(graph.field,graph.biomeMap,graph.domain,graph.frequency,graph.amplitude,graph.bias,graph.dataOffset);
                        break;
                    case PaintDensityFieldLayer sculpt: Paint(sculpt.edits,sculpt.paint); break;
                    case PaintHermiteLayer hermite: Paint(hermite.edits,hermite.paint); break;
                    default: throw new NotSupportedException($"Unsupported field layer {layer.name}.");
                }

                void Image(Texture heightmap, Texture biomeMap, Bounds box, VolumeImageMode mode, float depth, float threshold)
                {
                    if (heightmap == null || heightmap.dimension != TextureDimension.Tex2D ||
                        box.size.x <= 0 || box.size.z <= 0 ||
                        (biomeMap != null && biomeMap.dimension != TextureDimension.Tex2D))
                        throw new ArgumentException($"Check 2D textures and XZ bounds on {layer.name}.");
                    if (!merging) ConfigurePalette(owner,layer,biomeMap != null);
                    shader.SetInt("_ImageMode",(int)mode);
                    shader.SetFloat("_ExtrudeDepth",depth);
                    shader.SetFloat("_ImageThreshold",threshold);
                    int kernel = Kernel("ImageField");
                    SetImageProjection(owner.transform, layer.transform, box, false);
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
                    if (domain == NoiseGraphDensityFieldLayer.Domain.Heightmap && target != dualField)
                    {
                        int columns = checked(size.x*size.z);
                        Reserve(ref columnValues,columns,4*sizeof(float));
                        Project(source,"ApplyColumnHeight");
                        if (mapped) Project(biome,"ApplyColumnPalette");
                        void Project(NFLGraphNodeResult result,string apply)
                        {
                            int sample = ResolveKernel("SampleColumns");
                            shader.SetBuffer(sample,"_ColumnValues",columnValues);
                            Graph(result,sample,columns);
                            int k = Kernel(apply);
                            shader.SetBuffer(k,"_ColumnValues",columnValues);
                            Run(k,total);
                        }
                        return;
                    }
                    Graph(source,Kernel("GraphField"),total);
                    if (mapped) Graph(biome,Kernel("GraphPalette"),total);
                }

                void Paint(VolumeSculptData edits,SculptVolume resolved)
                {
                    if (!merging) ConfigurePalette(owner,layer,false);
                    if (!surfaceOnly && edits.HasData) UploadVoxels(edits);
                    shader.SetInt("_SculptSurfaceOnly",surfaceOnly ? 1 : 0);
                    // Dual samples can be relocated outside their source lattice cell.
                    Bounds? region = null;
                    if (target!=dualField)
                    {
                        Vector3 span=(Vector3)size*voxel;
                        region=new Bounds(fieldMin+(Vector3)low*voxel+span*.5f,span);
                    }
                    ApplyPaint(resolved,owner.transform,layer.transform,false,target,total,region);
                }

                void UploadVoxels(VolumeSculptData edits)
                {
                    if (paintData == null || paintData.Length < samples) paintData = new Vector2[samples];
                    var lattice = Matrix4x4.TRS(owner.VolumeSettings.chunkingOffset,Quaternion.identity,Vector3.one*voxel);
                    var toPaint = lattice.inverse*layer.transform.worldToLocalMatrix*owner.transform.localToWorldMatrix*lattice;
                    edits.CopyTo(paintData,firstVoxel+storageMin-Vector3Int.one,sampleSize,toPaint);
                    Reserve(ref paint,samples,sizeof(float)*2);
                    paint.SetData(paintData,0,0,samples);
                    int kernel = Kernel("PaintField");
                    shader.SetBuffer(kernel,"_Paint",paint);
                    Run(kernel,total);
                }
            }

            void ApplyShapes(CanvasElement layer)
            {
                if (mask.brushes.Count==0) return;
                shapeCode.Clear();
                Vector3 span=(Vector3)size*voxel;
                PackShapes(layer,new Bounds(fieldMin+(Vector3)low*voxel+span*.5f,span),false);
                if (shapeCode.Count==0) return;
                int k=Kernel("BrushField");
                BindShapes(k);
                Run(k,total);
            }

            int Kernel(string name)
            {
                int k = ResolveKernel(name);
                shader.SetBuffer(k,"_Values",target);
                return k;
            }

            void Graph(NFLGraphNodeResult graphResult, int kernel,int length)
            {
                int batch = BindTerrainSamples(graphResult,kernel,Math.Min(length,MaxDispatch),out int node);
                shader.SetInt("_Node",node);
                for (int first=0; first<length;)
                {
                    int count = Math.Min(batch,length-first);
                    shader.SetInt("_First",first);
                    shader.SetInt("_Count",count);
                    Submit(shader, kernel, (count+Threads-1)/Threads);
                    first += count;
                }
            }
        }

        void ConfigurePalette(TerrainFieldObject owner, VolumeFieldLayer layer, bool mapped)
        {
            int kind=PaletteSettings(owner,layer,mapped,out var ids);
            shader.SetInt("_HasPalette",kind==0 ? 0 : mapped ? 2 : 1);
            if (kind==0) return;
            shader.SetVector("_LayerIds",ids);
            shader.SetInt("_RedBlend",kind==PaletteRed ? 1 : 0);
        }

        const int PaletteConstant=1, PaletteRed=2, PaletteRgba=3;
        int PaletteSettings(TerrainFieldObject owner,VolumeFieldLayer layer,bool mapped,out Vector4 ids)
        {
            ids=default;
            if (materialMode==MeshingMaterialMode.SingleMaterial || (!mapped && layer.materialId<0)) return 0;
            hasBiomes = true;
            var channels = layer.biomeChannels;
            bool red = mapped && channels.encoding == HeightfieldLayerBase.BiomeEncoding.RedBlend;
            ids = mapped ? new Vector4(channels.red,channels.green,red ? 0 : channels.blue,red ? 0 : channels.alpha)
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
            return !mapped ? PaletteConstant : red ? PaletteRed : PaletteRgba;
        }

        int[] batchLevels;
        void UploadLevels()
        {
            // Dual leaves can refine inside a chunk. Upload one limit per
            // painted lattice block, keeping the chunk-only path for empty maps.
            int side=!HasLodMaps ? n : Math.Min(n,TerrainLodPaint.SampleStride<<baseLod);
            var low=storageMin/side;
            var size=(storageMin+storageSize-Vector3Int.one)/side-low+Vector3Int.one;
            int count=Volume(size);
            if (batchLevels==null || batchLevels.Length<count) batchLevels=new int[count];
            int i=0;
            var span=Vector3.one*(side*voxel);
            for (int z=0;z<size.z;z++)
            for (int y=0;y<size.y;y++)
            for (int x=0;x<size.x;x++)
            {
                var cell=(low+new Vector3Int(x,y,z))*side;
                var key=cell/n;
                int level=deferred ? WindowLevel(key) : lods[ChunkIndex(key)];
                if (level>=0 && HasLodMaps)
                {
                    var box=new Bounds(fieldMin+(Vector3)cell*voxel+span*.5f,span);
                    level=TerrainLodRange.Bias(level,LodBias(box),maxLevel);
                }
                batchLevels[i++]=level;
            }
            shader.SetInt("_LodSide",side);
            SetTriple("_LodMin",low);
            SetTriple("_LodSize",size);
            Reserve(ref levelsBuffer,count,sizeof(int));
            levelsBuffer.SetData(batchLevels,0,0,count);
        }

        void BuildDual(DensityFieldObject owner)
        {
            Reserve(ref dualField,checked(samples*fieldWords),FieldStride);
            Reserve(ref features,samples,4*sizeof(float));
            UploadLevels();
            int fit = ResolveKernel("FitNodes");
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
            int place = ResolveKernel("DualPoints");
            bool resample=owner.densityFieldSettings.highQualityDensity;
            shader.SetInt("_InterpolateDual",resample ? 0 : 1);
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
                if (resample) EvaluateDensity(owner,dualField,low,high-low);
            }
        }

        bool retrySmallerBatch;
        bool batchAppend;
        IEnumerable<int> ExtractDensity()
        {
            using var extraction=new BakeTrace($"cells={cellJobs} samples={samples} streaming={streamDensity}");
            var active = streamDensity ? batchJobs : bakeJobs;
            bool perBlock = baking && (chunkBake || streamDensity);
            int slots = perBlock ? active.Count : Slots ? materialCount : 1;
            int commands = baking ? slots : checked(slots*densityChunks.Count);
            int elements = baking ? checked(commands*CommandWords) : commands;
            if (drawArgs == null || drawArgs.count < elements)
            {
                drawArgs?.Dispose();
                drawArgs = baking
                    ? new GraphicsBuffer(GraphicsBuffer.Target.Raw,elements,sizeof(uint))
                    : new GraphicsBuffer(GraphicsBuffer.Target.Raw | GraphicsBuffer.Target.IndirectArguments,
                        commands,GraphicsBuffer.IndirectDrawArgs.size);
            }
            const int statusWords = 2; // current batch and accumulated overflow
            Reserve(ref status,statusWords,sizeof(uint));
            shader.SetInt("_BlocksCount",perBlock || !baking ? active.Count : densityChunks.Count);
            shader.SetInt("_ResidentChunks",baking ? 0 : densityChunks.Count);
            shader.SetInt("_PageVertices",PageVertices);
            shader.SetInt("_ChunkBake",perBlock ? 1 : 0);
            shader.SetInt("_Commands",slots);
            shader.SetInt("_Slots",perBlock ? 1 : slots);
            batchAppend=false;
            shader.SetInt("_BatchAppend",0);
            // Untagged bakes can carry the block index in position.w until welding.
            if (deferred && baking && perBlock && slots>1 && !tagged && !ExactCuts && FitsAppendStream &&
                (long)AppendCapacity*(VertexStride+sizeof(uint))<=TerrainGpuBudget-(long)samples*sampleBytes &&
                (long)AppendCapacity*VertexStride<=SystemInfo.maxGraphicsBufferSize)
            {
                if (countsReadback==null || countsReadback.Length<elements) countsReadback=new uint[elements];
                Array.Clear(countsReadback,0,elements);
                for (int i=1;i<elements;i+=CommandWords) countsReadback[i]=1;
                drawArgs.SetData(countsReadback,0,0,elements);
                status.SetData(countsReadback,0,0,1);
                programCapacity=AppendCapacity;
                Reserve(ref vertices,programCapacity,VertexStride);
                Reserve(ref indices,programCapacity,sizeof(uint));
                shader.SetInt("_Capacity",programCapacity);
                shader.SetInt("_BatchAppend",1);
                EmitGeometry();
                shader.SetInt("_BatchAppend",0);
                foreach (var wait in ReadCommands(countsReadback,elements)) yield return wait;
                if (countsReadback[3]<=programCapacity)
                {
                    batchAppend=true;
                    vertexCount=indexCount=(int)countsReadback[3];
                    extraction.Result($"append vertices={vertexCount}");
                    yield break;
                }
                if (ChunkDebug.Enabled) ChunkDebug.Log(batchOwner,"Append overflow • reusing field for counted extraction");
            }
            // A single output starts at zero. Append directly after the field or
            // tree passes, retrying with exact counts only on capacity overflow.
            if (deferred && baking && perBlock && slots==1 && !ExactCuts && FitsAppendStream &&
                (long)AppendCapacity*(VertexStride+sizeof(uint))<=TerrainGpuBudget-(long)samples*sampleBytes &&
                (long)AppendCapacity*VertexStride<=SystemInfo.maxGraphicsBufferSize)
            {
                BeginAppend(AppendCapacity);
                Reserve(ref indices,programCapacity,sizeof(uint));
                status.SetData(countsReadback,0,0,1);
                EmitGeometry();
                foreach (var wait in ReadCommands(countsReadback,CommandWords)) yield return wait;
                if (countsReadback[0]<=programCapacity)
                {
                    vertexCount=indexCount=(int)countsReadback[0];
                    extraction.Result($"append vertices={vertexCount}");
                    yield break;
                }
            }
            int reset = ResolveKernel(baking ? "ClearOutput" : "ClearResident");
            int pages = 0;
            if (!baking)
            {
                if (previousCapacity < 1) throw new ArgumentException("Resident triangle capacity must be positive.");
                pages = (previousCapacity-1)/TrianglesPerPage+1;
                Reserve(ref pagePool,checked(PoolHeader + RangeWords*densityChunks.Count + pages + virtualPages),sizeof(uint));
                shader.SetInt("_FullUpdate",FullChunkBake ? 1 : 0);
                shader.SetInt("_FirstBatch",!streamDensity || firstBatch ? 1 : 0);
                shader.SetInt("_ResetPool",FullChunkBake && (!streamDensity || firstBatch) ? 1 : 0);
                shader.SetInt("_PageCount",pages);
                shader.SetInt("_TablePages",virtualPages);
                shader.SetBuffer(reset,"_Blocks",blocks);
                shader.SetBuffer(reset,"_Pool",pagePool);
            }
            shader.SetBuffer(reset,"_Args",drawArgs);
            Run(reset,baking ? slots : active.Count);
            // Votes and projection never change topology. Only slot-partitioned
            // draws need their material decision before the emit pass.
            int count = ExtractionKernel(contour == null ? "Count" : "CountContour",
                ExactCuts || (slots > 1 && !perBlock && materialCuts != TerrainBoundaryMode.None));
            Run(count,cellJobs);
            bool readback = baking;
            int capacity = 0;
            if (readback)
            {
                if (countsReadback == null || countsReadback.Length < elements)
                    countsReadback = new uint[elements];
                foreach (var wait in ReadCommands(countsReadback,elements)) yield return wait;
                int limit = cellJobs*MaxCaseIndices;
                for (int i=0; i<slots; i++)
                {
                    int word = i*CommandWords;
                    uint verticesInCommand = countsReadback[word];
                    int remaining = ExactCuts || clipVolume ? int.MaxValue-capacity :
                        perBlock ? active[i].count*MaxCaseIndices : limit-capacity;
                    if (countsReadback[word+1] != 1 || verticesInCommand % Triangle != 0 || verticesInCommand > remaining)
                        throw new InvalidOperationException($"Invalid density GPU command {i} with {verticesInCommand} vertices. Check compute buffer and dispatch errors.");
                    capacity += (int)verticesInCommand;
                }
                if (capacity==0) { extraction.Result("empty"); yield break; }
                long outputBudget=TerrainGpuBudget-(long)samples*sampleBytes;
                long streamLimit=LimitMarchingStream ? Math.Min(SystemInfo.maxGraphicsBufferSize,ChunkMeshWorker.PendingBytes)
                    : SystemInfo.maxGraphicsBufferSize;
                if (streamDensity && active.Count>1 &&
                    ((long)capacity*(VertexStride+sizeof(uint))>outputBudget ||
                     (long)capacity*VertexStride>streamLimit))
                {
                    retrySmallerBatch=true;
                    extraction.Result($"retry capacity={capacity} outputBudget={outputBudget} streamLimit={streamLimit}");
                    yield break;
                }
            }
            else capacity = checked(pages*PageVertices);
            if (capacity < Triangle) throw new ArgumentException("Resident triangle capacity must be positive.");
            BakeTrace.Log($"ExtractDensity capacity={capacity} vertexBytes={(long)capacity*VertexStride}");
            Reserve(ref vertices,capacity,VertexStride);
            Reserve(ref indices,baking ? capacity : virtualPages,sizeof(uint));
            vertexCount = indexCount = capacity;
            shader.SetInt("_Capacity",capacity);
            int prefix = ResolveKernel(baking ? "Prefix" : "AllocateResident");
            if (!baking)
            {
                shader.SetBuffer(prefix,"_Blocks",blocks);
                shader.SetBuffer(prefix,"_Pool",pagePool);
                shader.SetBuffer(prefix,"_Indices",indices);
            }
            shader.SetBuffer(prefix,"_Args",drawArgs);
            shader.SetBuffer(prefix,"_Status",status);
            Submit(shader, prefix, 1);
            EmitGeometry();
            void EmitGeometry()
            {
                int emit = ExtractionKernel(contour == null ? "Emit" : "EmitContour",BoundaryPass);
                shader.SetBuffer(emit,"_Status",status);
                shader.SetBuffer(emit,"_Vertices",vertices);
                shader.SetBuffer(emit,"_Indices",indices);
                Run(emit,cellJobs);
            }
            if (!readback && (!streamDensity || lastBatch) && !checkingOverflow && SystemInfo.supportsAsyncGPUReadback)
            {
                checkingOverflow = true;
                AsyncGPUReadback.Request(status,OverflowResult);
            }

            extraction.Result($"vertices={vertexCount} indices={indexCount}");
            int ExtractionKernel(string name, bool boundaries)
            {
                int kernel = ResolveKernel(boundaries ? name+"Boundaries" : name);
                shader.SetBuffer(kernel,"_Values",Dual ? dualField : field);
                if (boundaries)
                {
                    if (!Dual) Reserve(ref dualField,1,FieldStride);
                    shader.SetBuffer(kernel,"_Primal",Dual ? field : dualField);
                    if (contour != null) shader.SetBuffer(kernel,"_Cases",cases);
                }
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
            bool overflow = request.GetData<uint>()[1] != 0;
            if (overflow && !overflowReported)
                BakeTrace.Error("Density page pool exhausted. Increase Resident Triangle Capacity and request a full rebuild.");
            overflowReported = overflow;
        }
    }
}
