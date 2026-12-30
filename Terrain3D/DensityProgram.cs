using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using PiDev.WorldFlow.Core;
using PiDev.WorldFlow.Noise.Graph;
using PiDev.WorldFlow.Noise;

namespace PiDev.WorldFlow.Terrain
{
    internal partial class TerrainMesher
    {
        // Keep offsets and opcodes in sync with DensityProgram.hlsl.
        const int LayerStride=9, ProgramLimit=16, ImageSlots=8, ProgramTile=8, PaletteTile=7;
        enum LayerOp { Image=1, Paint, Graph, Shapes }
        readonly Vector4[] layerCode=new Vector4[LayerStride*ProgramLimit];
        readonly Texture[] programImages=new Texture[ImageSlots];
        static readonly int[] imageBindings={
            Shader.PropertyToID("_LayerImage0"),Shader.PropertyToID("_LayerImage1"),
            Shader.PropertyToID("_LayerImage2"),Shader.PropertyToID("_LayerImage3"),
            Shader.PropertyToID("_LayerImage4"),Shader.PropertyToID("_LayerImage5"),
            Shader.PropertyToID("_LayerImage6"),Shader.PropertyToID("_LayerImage7")
        };

        readonly List<SculptVolume.Page> programPages=new();
        int programPageSize;
        bool programPalette;

        bool AddProgramPaint(int i,SculptVolume data,Matrix4x4 grid,Bounds region)
        {
            if (data.IsEmpty) return true;
            SelectSculptPages(data,grid,region);
            if (visiblePages.Count==0) return true;
            if (programPages.Count+visiblePages.Count>MaxBrushPages ||
                (programPages.Count>0 && programPageSize!=data.PageSize)) return false;
            programPageSize=data.PageSize;
            programPalette|=data.HasMaterials && materialMode!=MeshingMaterialMode.SingleMaterial;
            layerCode[i].x=(int)LayerOp.Paint;
            for (int row=0;row<3;row++) layerCode[i+2+row]=grid.GetRow(row);
            // Hash collisions may include identical coordinates from another
            // layer. Limit the lookup to this operation's cell range.
            layerCode[i+5]=new Vector4(programPages.Count*programPageSize,
                (programPages.Count+visiblePages.Count)*programPageSize,0,0);
            programPages.AddRange(visiblePages);
            return true;
        }

        // Compile in compositing order. Only reject a layer if the entire padded
        // sample region misses its support. Reject unsupported stacks as a unit.
        bool BindLayerProgram(TerrainFieldObject owner,bool mesh,int lanes,out int kernel)
        {
            kernel=-1;
            int ops=0,images=0;
            graphOutputs.Clear();
            programPages.Clear();
            programPalette=false;
            var span=(Vector3)(sampleSize-Vector3Int.one)*voxel;
            var region=new Bounds(fieldMin+(Vector3)(storageMin-Vector3Int.one)*voxel+span*.5f,span);
            shapeCode.Clear();
            for (int j=densityLayers.Count-1;j>=-1;--j)
            {
                if (j+1<densityLayers.Count && !ShapeInstruction(densityLayers[j+1],region,false,ref ops)) return false;
                if (j<0) break;
                var layer=densityLayers[j];
                bool surfaceOnly=layer is HermiteLayerBase constraint &&
                    constraint.blendMode==DualContouringObject.LayerBlendMode.MergeConstraints;
                if (surfaceOnly && !HasConstraintPaint(layer)) continue;
                if (ops==ProgramLimit) return false;
                int i=ops*LayerStride;
                Color32 tint=layer.surfaceTint;
                layerCode[i]=new Vector4(0,layer.Operation,layer.alpha,layer.smoothness);
                layerCode[i+1]=new Vector4(tint.r|(tint.g<<8)|(tint.b<<16),0,0,0);
                switch (layer)
                {
                    case HeightmapDensityFieldLayer d:
                        if (!Image(d.heightmap,d.ProjectionBounds,d.imageMode,d.depth,d.threshold)) return false;
                        break;
                    case HeightFieldHermiteLayer h:
                        if (!Image(h.heightmap,h.ProjectionBounds,h.imageMode,h.depth,h.threshold)) return false;
                        break;
                    case PaintDensityFieldLayer p:
                        if (p.edits.HasData || !Paint(p.paint)) return false;
                        break;
                    case PaintHermiteLayer a:
                        if ((!surfaceOnly && a.edits.HasData) || !Paint(a.paint)) return false;
                        layerCode[i+1].z=surfaceOnly ? 1 : 0;
                        break;
                    case NoiseGraphDensityFieldLayer n:
                        if (!Noise(n.field,n.domain,n.frequency,n.amplitude,n.bias,n.dataOffset)) return false;
                        break;
                    case NoiseGraphHermiteLayer g:
                        if (!Noise(g.field,g.domain,g.frequency,g.amplitude,g.bias,g.dataOffset)) return false;
                        break;
                    default: return false;
                }
                if (layerCode[i].x==0) continue;
                Texture biome=layer switch
                {
                    HeightmapDensityFieldLayer map=>map.biomeMap,
                    HeightFieldHermiteLayer stamp=>stamp.biomeMap,
                    _=>null
                };
                NFLGraphNodeResult biomeGraph=layer switch
                {
                    NoiseGraphDensityFieldLayer noiseLayer=>noiseLayer.biomeMap,
                    NoiseGraphHermiteLayer resultLayer=>resultLayer.biomeMap,
                    _=>null
                };
                int kind=PaletteSettings(owner,layer,biome!=null || biomeGraph!=null,out var ids);
                layerCode[i+1].w=kind;
                layerCode[i+7]=ids;
                if (kind>=PaletteRed)
                {
                    if (biome!=null)
                    {
                        if (biome.dimension!=TextureDimension.Tex2D || images==ImageSlots) return false;
                        layerCode[i+8].x=images;
                        programImages[images++]=biome;
                    }
                    else
                    {
                        if (!ProgramNode(biomeGraph,out int output)) return false;
                        layerCode[i+8].x=output;
                    }
                }
                ++ops;

                bool Image(Texture image,Bounds box,VolumeImageMode mode,float depth,float threshold)
                {
                    var m=layer.transform.worldToLocalMatrix*owner.transform.localToWorldMatrix;
                    if (image==null || image.dimension!=TextureDimension.Tex2D || m.determinant==0 ||
                        box.size.x<=0 || box.size.z<=0) return false;
                    var center=m.MultiplyPoint3x4(region.center)-box.center;
                    var ext=region.extents;
                    for (int axis=0;axis<3;axis+=2)
                    {
                        float reach=Mathf.Abs(m[axis,0])*ext.x+Mathf.Abs(m[axis,1])*ext.y+Mathf.Abs(m[axis,2])*ext.z;
                        if (Mathf.Abs(center[axis])>box.extents[axis]+reach) return true;
                    }
                    if (images>=ImageSlots) return false;
                    layerCode[i].x=(int)LayerOp.Image;
                    layerCode[i+1].y=images;
                    layerCode[i+1].z=(int)mode;
                    programImages[images++]=image;
                    for (int row=0;row<3;row++) layerCode[i+2+row]=m.GetRow(row);
                    layerCode[i+5]=new Vector4(box.min.x,box.min.z,box.size.x,box.size.z);
                    layerCode[i+6]=new Vector4(box.min.y,box.size.y,depth,threshold);
                    return true;
                }

                bool Paint(SculptVolume data)=>data.IsEmpty || AddProgramPaint(i,data,
                    data.ToGrid*layer.transform.worldToLocalMatrix*owner.transform.localToWorldMatrix,region);

                bool Noise(NFLGraphNodeResult result,NoiseGraphDensityFieldLayer.Domain domain,
                    float frequency,float amplitude,float bias,Vector3 offset)
                {
                    if (!ProgramNode(result,out int output)) return false;
                    layerCode[i+8].y=output;
                    layerCode[i].x=(int)LayerOp.Graph;
                    layerCode[i+1].y=domain==NoiseGraphDensityFieldLayer.Domain.Volume ? 1 : 0;
                    layerCode[i+1].z=(int)TagChannel(layer);
                    layerCode[i+2]=new Vector4(frequency,amplitude,bias,0);
                    layerCode[i+3]=offset;
                    return true;
                }
            }

            if (!ShapeInstruction(owner,region,false,ref ops) || !ShapeInstruction(null,region,false,ref ops)) return false;
            if (mesh && graphOutputs.Count!=0) return false;
            string name=LegacyMcTest ? (graphOutputs.Count!=0 ? "GraphMcTestField" : "McTestField") :
                mesh && BoundaryPass ? (graphOutputs.Count!=0 ? "GraphBoundaryMesh" : "BoundaryMesh") :
                mesh && fieldWords==PaletteWords ? (graphOutputs.Count!=0 ? "GraphPaletteMesh" : "PaletteMesh") :
                mesh ? (graphOutputs.Count!=0 ? "GraphProgramMesh" : "ProgramMesh") :
                (graphOutputs.Count!=0 ? "GraphProgramField" : "ProgramField");
            return BindProgram(owner,name,ops,images,lanes,out kernel);
        }

        readonly List<NFLGraphNodeResult> graphOutputs=new();
        readonly List<(NFLGraphNodeResult result,int revision)> boundOutputs=new();
        NFLGraphRegisterGpuProgram layerProgram;

        bool ProgramNode(NFLGraphNodeResult result,out int node)
        {
            node=-1;
            if (result==null || result.Graph==null) return false;
            node=graphOutputs.IndexOf(result);
            if (node>=0) return true;
            node=graphOutputs.Count;
            graphOutputs.Add(result);
            return true;
        }

        int programLaneLimit;
        bool BindOutputs(int kernel,int lanes)
        {
            bool reuse=layerProgram!=null && graphOutputs.Count==boundOutputs.Count;
            for (int i=0;reuse && i<graphOutputs.Count;i++)
                reuse=graphOutputs[i]==boundOutputs[i].result && graphOutputs[i].Revision==boundOutputs[i].revision;
            if (!reuse)
            {
                var code=NFLGraphRegisterCompiler.CompileOutputs(graphOutputs);
                foreach (var output in code.Programs)
                    if (output.y<=0) return false;
                layerProgram?.Dispose();
                layerProgram=null;
                boundOutputs.Clear();
                layerProgram=new NFLGraphRegisterGpuProgram(code);
                foreach (var output in graphOutputs) boundOutputs.Add((output,output.Revision));
            }
            const int RegisterBytes=4*sizeof(float);
            int scratchLanes=NFLGraphNodeResult.MaxRegisterBufferBytes/RegisterBytes/layerProgram.RegisterCount;
            programLaneLimit=Math.Min(MaxDispatch,scratchLanes/Threads*Threads);
            if (programLaneLimit<Threads) return false;
            layerProgram.Bind(shader,kernel,Math.Min(lanes,programLaneLimit));
            return true;
        }

        bool BindProgram(TerrainFieldObject owner,string name,int ops,int images,
            int lanes,out int kernel)
        {
            // Fused programs are optional. The caller still owns the ordered layer path.
            kernel=shader.HasKernel(name) ? shader.FindKernel(name) : -1;
            if (kernel<0 || !shader.IsSupported(kernel))
            {
                if (ChunkDebug.Enabled) ChunkDebug.Log(owner,$"{name} unavailable • using staged layer evaluation");
                return false;
            }
#if UNITY_EDITOR
            if (chunkBake) (kernelNames ??= new())[kernel]=name;
#endif
            programLaneLimit=MaxDispatch;
            if (graphOutputs.Count!=0 && !BindOutputs(kernel,lanes)) return false;
            if (densityOutput) shader.SetInt("_ConstraintPass",0);
            shader.SetInt("_LayerCount",ops);
            BindShapes(kernel);
            shader.SetVectorArray("_LayerCode",layerCode);
            for (int j=0;j<ImageSlots;j++)
                shader.SetTexture(kernel,imageBindings[j],j<images ? programImages[j] : Texture2D.blackTexture);
            if (programPages.Count>0)
            {
                visiblePages.Clear();
                visiblePages.AddRange(programPages);
                UploadPages(programPageSize);
                shader.SetInt("_SculptHashMask",pageTable.Length-1);
                shader.SetInt("_SculptSide",SculptVolume.Side);
                shader.SetInt("_SculptTileSize",0);
                shader.SetInt("_SculptPalette",programPalette ? 1 : 0);
                if (programPalette) hasBiomes=true;
            }
            else
            {
                // All resources referenced by a compiled kernel need bindings.
                Reserve(ref brushBuffer,1,SculptVolume.CellBytes);
                Reserve(ref brushTable,1,PageStride);
            }
            shader.SetBuffer(kernel,"_SculptPages",brushTable);
            shader.SetBuffer(kernel,"_SculptCells",brushBuffer);
            if (ChunkDebug.Enabled) ChunkDebug.Log(owner,$"{name} • {ops} instructions, {images} images");
            return true;
        }

        // Keep the entire layer program when a large job needs multiple
        // launches. Scratch registers are lane-local to each launch.
        void SubmitProgramTiles(int kernel,int groups)
        {
            int limit=programLaneLimit/Threads;
            for (int first=0;first<groups;first+=limit)
            {
                shader.SetInt("_ProgramFirstGroup",first);
                Submit(shader,kernel,Math.Min(groups-first,limit));
            }
        }

        bool TryHeightProgram(HeightfieldObject owner,Bounds region,bool topology)
        {
            if (restoreSamples || work.Count==0) return false;
            const int PatchSide=8;
            int columns=(fieldPitch-2*halo+PatchSide-1)/PatchSide;
            int rows=(fieldArea/fieldPitch-2*halo+PatchSide-1)/PatchSide;
            int patches=columns*rows;
            if ((long)patches*work.Count>int.MaxValue/Threads) return false;
            int groups=patches*work.Count;
            bool materials=materialMode!=MeshingMaterialMode.SingleMaterial;
            bool fixedChannels=materialMode==MeshingMaterialMode.FixedChannelSplatting;
            int capacity=Slots ? materialCount : fixedChannels ? TerrainCommonSettings.HeightfieldInfluences : TerrainCommonSettings.HeightfieldPaletteSize;
            if (Slots && (materialCount<1 || materialCount>TerrainCommonSettings.HeightfieldPaletteSize)) return false;
            const int StandardArrays=2;
            if (!Slots)
            {
                var arrays=owner.commonSettings.texture2DArrays;
                for (int a=0;a<Math.Min(arrays.Count,StandardArrays);a++)
                    if (arrays[a]!=null) capacity=Math.Min(capacity,arrays[a].depth);
            }
            int highest=0;
            bool biomes=false,tint=false,tags=false;
            int ops=0,images=0;
            graphOutputs.Clear();
            programPages.Clear();
            programPalette=false;
            shapeCode.Clear();
            shapeTint=false;
            for (int j=layers.Count-1;j>=-1;j--)
            {
                if (j+1<layers.Count && !ShapeInstruction(layers[j+1],region,true,ref ops)) return false;
                if (j<0) break;
                var layer=layers[j];
                if (!layer.isActiveAndEnabled || !layer.isEnabled || layer.alpha<=0 ||
                    layer.GetComponentInParent<CanvasObject>()!=owner) continue;
                if (ops==ProgramLimit) return false;
                int i=ops*LayerStride;
                layerCode[i]=new Vector4(0,(int)layer.blendMode,layer.alpha,layer.smoothness);
                layerCode[i+1]=default;
                layerCode[i+8]=default;
                bool mapped=false;
                if (layer is ImageHeightfieldLayer map)
                {
                    var box=map.imageBounds;
                    var m=map.transform.worldToLocalMatrix*owner.transform.localToWorldMatrix;
                    const float MinAlignment=1e-5f;
                    if (map.heightmap==null || map.heightmap.dimension!=TextureDimension.Tex2D ||
                        box.size.x<=0 || box.size.z<=0 || m.determinant==0 ||
                        Mathf.Abs(m.m11)<=MinAlignment*((Vector3)m.GetRow(1)).magnitude) return false;
                    // Project the whole padded batch onto the image's center plane.
                    var center=m.MultiplyPoint3x4(region.center);
                    bool outside=false;
                    for (int axis=0;axis<3;axis+=2)
                    {
                        float factor=m[axis,1]/m.m11;
                        float delta=center[axis]+factor*(box.center.y-center.y)-box.center[axis];
                        float extent=Mathf.Abs(m[axis,0]-factor*m.m10)*region.extents.x+
                            Mathf.Abs(m[axis,2]-factor*m.m12)*region.extents.z;
                        if (Mathf.Abs(delta)>box.extents[axis]+extent) outside=true;
                    }
                    if (outside) continue;
                    if (images==ImageSlots) return false;
                    layerCode[i].x=(int)LayerOp.Image;
                    layerCode[i+1].y=images;
                    layerCode[i+1].z=map.channel==ImageHeightfieldLayer.Channel.Alpha ? 1 : 0;
                    programImages[images++]=map.heightmap;
                    for (int row=0;row<3;row++) layerCode[i+2+row]=m.GetRow(row);
                    layerCode[i+5]=new Vector4(box.min.x,box.min.z,box.size.x,box.size.z);
                    layerCode[i+6]=new Vector4(box.min.y,box.size.y,map.elevation,0);
                    if (materials && map.biomeMap!=null)
                    {
                        if (map.biomeMap.dimension!=TextureDimension.Tex2D || images==ImageSlots) return false;
                        layerCode[i+8].x=images;
                        programImages[images++]=map.biomeMap;
                        mapped=true;
                    }
                }
                else if (layer is HeightfieldPaintLayer paintLayer)
                {
                    var data=paintLayer.paint;
                    if (data.IsEmpty || !(data.HasShape || data.HasColor || (materials && data.HasMaterials))) continue;
                    tint|=data.HasColor;
                    biomes|=materials && data.HasMaterials;
                    var grid=data.ToGrid*layer.transform.worldToLocalMatrix*owner.transform.localToWorldMatrix;
                    grid.SetRow(1,Vector4.zero);
                    if (!AddProgramPaint(i,data,grid,region)) return false;
                    if (layerCode[i].x==0) continue;
                    layerCode[i+8].w=data.HasColor || (materials && data.HasMaterials) ? 1 : 0;
                }
                else if (layer is NoiseGraphHeightfieldLayer noiseLayer)
                {
                    if (!ProgramNode(noiseLayer.heightMap,out int output)) return false;
                    layerCode[i+8].y=output;
                    if (materials && noiseLayer.useBiomeMaps)
                    {
                        if (!ProgramNode(noiseLayer.biomeMap,out int biome)) return false;
                        layerCode[i+8].x=biome;
                        mapped=true;
                    }
                    if (baking && noiseLayer.tagChannel!=TerrainTagChannel.None)
                    {
                        tags=true;
                        layerCode[i+8].z=(int)noiseLayer.tagChannel;
                    }
                    layerCode[i].x=(int)LayerOp.Graph;
                    layerCode[i+2]=new Vector4(noiseLayer.planeScale*noiseLayer.heightMap.Graph.scale,noiseLayer.heightScale,0,0);
                    layerCode[i+3]=noiseLayer.dataOffset;
                }
                else return false;
                if (mapped)
                {
                    layerCode[i+7]=BiomeIds(layer,capacity,out bool red,ref highest);
                    layerCode[i+1].w=red ? PaletteRed : PaletteRgba;
                    biomes=true;
                }
                ++ops;
            }
            if (!ShapeInstruction(owner,region,true,ref ops) || !ShapeInstruction(null,region,true,ref ops)) return false;
            tint|=shapeTint;
            string name=graphOutputs.Count==0 ? "HeightProgram" : "GraphHeightProgram";
            if (!BindProgram(owner,name,ops,images,groups*Threads,out int kernel)) return false;
            paintedTint=tint;
            tagged=tags;
            hasBiomes=biomes;
            shader.SetInt("_FixedWeights",fixedChannels ? 1 : 0);
            shader.SetInt("_SurfaceProgram",biomes || tint || tags ? 1 : 0);
            bool write=topology && !Adaptive && mode!=HeightfieldObject.MeshingMode.AdaptiveDelaunayTriangulation;
            if (indices==null) Reserve(ref indices,1,sizeof(uint));
            shader.SetInt("_WriteGridIndices",write ? 1 : 0);
            shader.SetInt("_PatchColumns",columns);
            shader.SetInt("_PatchesPerJob",patches);
            shader.SetBuffer(kernel,"_Chunks",descriptors);
            shader.SetBuffer(kernel,"_Vertices",vertices);
            shader.SetBuffer(kernel,"_Heights",heights);
            shader.SetBuffer(kernel,"_Indices",indices);
            SubmitProgramTiles(kernel,groups);
            return true;
        }

        int programCapacity;
        bool TryProgramMesh(TerrainFieldObject owner)
        {
            using var programTrace=new BakeTrace($"jobs={batchJobs.Count} cells={cellJobs}");
            programTrace.Result("false incompatible mode or job count");
            if (!deferred || !baking || contour!=null || Dual || CubicCuts || batchJobs.Count!=1) return false;
            var block=batchJobs[0];
            programTrace.Result($"false faces={block.faces} stride={block.stride}");
            if (block.faces!=0 || block.stride!=1) return false;
            int side=BoundaryPass || fieldWords==PaletteWords ? PaletteTile : ProgramTile;
            var tiles=(block.size+Vector3Int.one*(side-1))/side;
            int groups=Volume(tiles);
            // Reserve a small append range. The atomic count includes discarded
            // overflow triangles so the caller can retry with counted extraction.
            if (!FitsAppendStream) { programTrace.Result("false count before reserving large stream"); return false; }
            int capacity=AppendCapacity;
            programTrace.Result($"false capacity={capacity} groups={groups} budget or program unavailable");
            if ((long)capacity*VertexStride>Math.Min(SystemInfo.maxGraphicsBufferSize,TerrainGpuBudget-(long)samples*sampleBytes)
                || groups>MaxGroups || !BindLayerProgram(owner,true,groups*Threads,out int kernel)) return false;

            BeginAppend(capacity);
            SetTriple("_TileCount",tiles);
            shader.SetInt("_ChunkBake",1);
            shader.SetInt("_Slots",1);
            shader.SetBuffer(kernel,"_Blocks",blocks);
            shader.SetBuffer(kernel,"_Args",drawArgs);
            shader.SetBuffer(kernel,"_Cases",cases);
            shader.SetBuffer(kernel,"_Vertices",vertices);
            SubmitProgramTiles(kernel,groups);
            programTrace.Result($"true capacity={capacity} groups={groups}");
            return true;
        }

        int AppendCapacity=>cellJobs*Triangle;
        // Large regular MC windows count triangles first. Keep direct append for small edits.
        bool LimitMarchingStream => deferred && chunkBake && contour==null &&
            densityMode==DensityFieldObject.MeshingMode.MarchingCubes;
        bool FitsAppendStream => !LimitMarchingStream || (long)AppendCapacity*VertexStride<=ChunkMeshWorker.PendingBytes;
        void BeginAppend(int capacity)
        {
            programCapacity=capacity;
            if (drawArgs==null) drawArgs=new GraphicsBuffer(GraphicsBuffer.Target.Raw,CommandWords,sizeof(uint));
            if (countsReadback==null || countsReadback.Length<CommandWords) countsReadback=new uint[CommandWords];
            Array.Clear(countsReadback,0,CommandWords);
            countsReadback[1]=1;
            drawArgs.SetData(countsReadback,0,0,CommandWords);
            Reserve(ref vertices,capacity,VertexStride);
            shader.SetInt("_Capacity",capacity);
        }

        bool EvaluateBatch(TerrainFieldObject owner)
        {
            using var evaluation=new BakeTrace($"jobs={batchJobs.Count} samples={samples} packed={packedField}");
            int initialDispatches=DispatchCount;
            var low=storageMin-Vector3Int.one;
            if (deferred && BindLayerProgram(owner,false,samples,out int kernel))
            {
                shader.SetBuffer(kernel,"_Blocks",blocks);
                shader.SetInt("_BlocksCount",batchJobs.Count);
                if (packedField && ChunkDebug.Enabled)
                    ChunkDebug.Log(owner,$"Packed field • {batchJobs.Count} tiles • {samples} samples vs {(long)sampleSize.x*sampleSize.y*sampleSize.z} dense");
                SetTriple("_RegionMin",low);
                SetTriple("_RegionSize",sampleSize);
                shader.SetBuffer(kernel,"_Values",field);
                for (int first=0;first<samples;first+=programLaneLimit)
                {
                    int count=Math.Min(samples-first,programLaneLimit);
                    shader.SetInt("_First",first);
                    shader.SetInt("_Count",count);
                    Submit(shader,kernel,(count+Threads-1)/Threads,firstSample:first,sampleCount:count,laneLimit:programLaneLimit);
                }
            }
            else
            {
                if (packedField)
                {
                    if (!FitsStorage(storageSize)) { evaluation.Result($"false dense field exceeds budget size={storageSize}"); return false; }
                    packedField=false;
                    shader.SetInt("_PackedField",0);
                    samples=Volume(sampleSize);
                    Reserve(ref field,checked(samples*fieldWords),FieldStride);
                }
                EvaluateDensity(owner,field,low,sampleSize);
            }
            evaluation.Result($"true samples={samples} packed={packedField} dispatches={DispatchCount-initialDispatches}");
            return true;
        }
    }
}
