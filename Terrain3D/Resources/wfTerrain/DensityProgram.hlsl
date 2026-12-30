// DensityProgram.cs emits nine float4s per operation. Add a sampler here
// and its operand writer there. All samplers use terrain-local coordinates.
// Missing resources or operations use the ordered multipass evaluator.
#include "TerrainProgram.hlsl"

void ProgramPalette(inout Field f,uint i,float4 map,float coverage)
{
    float kind=_LayerCode[i+1].w;
    if (kind==0) return;
    Vertex v=(Vertex)0;
    v.weights=f.weights;
    v.ids=f.ids;
    BlendPalette(v,map,coverage,_LayerCode[i+7],kind==2 ? 1u : 0u,_FixedWeights,_LayerCode[i].z);
    f.weights=v.weights;
    f.ids=v.ids;
}

Field EvaluateLayers(int3 p,uint lane)
{
    Field f=(Field)0;
    f.pointValue=float4(p,-1);
    f.tint=0xffffffu;
    f.weights=float4(1,0,0,0);
    f.ids=float4(0,1,2,3);
    float3 pos=Local(p);
    [loop] for (uint op=0;op<_LayerCount;op++)
    {
        uint i=op*PROGRAM_STRIDE;
        float4 header=_LayerCode[i],args=_LayerCode[i+1];
        if (header.x==OP_SHAPES) { ComposeBrushes(args.xy,pos,f); continue; }
        float value=0,coverage=1;
        float4 palette=float4(1,0,0,0);
        if (header.x==OP_IMAGE)
        {
            float4 local=float4(pos,1);
            float3 q=float3(dot(_LayerCode[i+2],local),dot(_LayerCode[i+3],local),dot(_LayerCode[i+4],local));
            float4 rect=_LayerCode[i+5],range=_LayerCode[i+6];
            float2 uv=(q.xz-rect.xy)/rect.zw;
            if (any(uv<0) || any(uv>1)) continue;
            float4 texel=ProgramImage((uint)args.y,uv);
            if (args.w>=2) palette=ProgramImage((uint)_LayerCode[i+8].x,uv);
            else palette=1;
            float d=range.x+texel.r*range.y-q.y;
            coverage=texel.a;
            if (args.z!=0)
            {
                float mask=args.z==1 ? texel.a : dot(texel.rgb,float3(.2126,.7152,.0722));
                float slab=range.z*.5-abs(q.y-(range.x+.5*range.y));
                d=min(slab,(mask-range.w)*min(rect.z,rect.w));
                coverage=1;
            }
            value=d/(_Band*length(_LayerCode[i+3].xyz));
        }
        else if (header.x==OP_PAINT)
        {
            SculptResult edit=ProgramSculpt(i,pos,true,true);
            // MergeConstraints contributes shape only in the separate Hermite pass.
            if (args.z!=0) edit.shape=0;
            if (edit.shape.y>0)
                ComposeLayer(f,edit.shape.x/edit.shape.y,edit.shape.y,(uint)header.y,header.z,header.w,(uint)args.x);
            if (edit.shape.y>0) ProgramPalette(f,i,palette,edit.shape.y);
            if (edit.influence>0)
            {
                Vertex v=(Vertex)0;
                v.weights=f.weights;
                v.ids=f.ids;
                BlendPalette(v,edit.weights,edit.influence,edit.ids,0,_FixedWeights,header.z);
                f.weights=v.weights;
                f.ids=v.ids;
            }
            float3 tint=TintRGB(f.tint);
            f.tint=PackTint(lerp(tint,min(1-edit.ceilingLoss,tint*(1-edit.attenuation)+edit.tint),header.z));
            continue;
        }
#ifdef WF_GRAPH_PROGRAM
        else if (header.x==OP_GRAPH)
        {
            float4 parameters=_LayerCode[i+2];
            float3 offset=_LayerCode[i+3].xyz;
            float3 samplePos=pos*parameters.x+offset;
            bool volume=args.y!=0;
            float3 domain=volume ? samplePos : float3(samplePos.xz,offset.y);
            uint node=(uint)_LayerCode[i+8].y;
            float4 result=EvaluateRegisterProgram(node,domain,volume ? 3 : 2,lane);
            if (args.w>=2)
            {
                uint biome=(uint)_LayerCode[i+8].x;
                if (biome==node) palette=result;
                else palette=EvaluateRegisterProgram(biome,domain,volume ? 3 : 2,lane);
            }
            if (args.z!=0) f.tag=(uint)round(saturate(result[(uint)args.z])*255);
            value=result.x*parameters.y+parameters.z;
            if (!volume) value=(value-pos.y)/_Band;
        }
#endif
        else continue;
        ComposeLayer(f,value,coverage,(uint)header.y,header.z,header.w,(uint)args.x);
        ProgramPalette(f,i,palette,coverage);
    }
    return f;
}

#ifdef WF_TILE
int3 _TileCount;
#if defined(WF_BOUNDARIES) && defined(WF_GRAPH_PROGRAM)
#define MESH_ENTRY GraphBoundaryMesh
#elif defined(WF_BOUNDARIES)
#define MESH_ENTRY BoundaryMesh
#elif defined(WF_TILE_PALETTE) && defined(WF_GRAPH_PROGRAM)
#define MESH_ENTRY GraphPaletteMesh
#elif defined(WF_TILE_PALETTE)
#define MESH_ENTRY PaletteMesh
#elif defined(WF_GRAPH_PROGRAM)
#define MESH_ENTRY GraphProgramMesh
#else
#define MESH_ENTRY ProgramMesh
#endif
[numthreads(THREADS,1,1)]
void MESH_ENTRY(uint3 groupID : SV_GroupID,uint lane : SV_GroupIndex)
{
    uint group=groupID.x;
    Block block=_Blocks[0];
    int3 start=block.start+Coord3(group+_ProgramFirstGroup,_TileCount)*TILE_SIDE;
    if (lane==0) tileMin=start-1;
    [loop] for (uint i=lane;i<TILE_SAMPLES;i+=THREADS)
    {
        int3 p=start-1+Coord3(i,uint3(TILE_PITCH,TILE_PITCH,TILE_PITCH));
        if (any(p>block.start+block.size+1)) continue;
        Field f=EvaluateLayers(p,group*THREADS+lane);
#ifdef WF_TILE_PALETTE
        uint4 ids=uint4(f.ids);
        tileIds[i]=ids.x|(ids.y<<8)|(ids.z<<16)|(ids.w<<24);
        tileWeights[i]=f.weights;
#endif
        tileValues[i]=uint2(asuint(f.pointValue.w),f.tint|(f.tag<<24));
    }
    GroupMemoryBarrierWithGroupSync();
    [loop] for (uint cell=lane;cell<TILE_SIDE*TILE_SIDE*TILE_SIDE;cell+=THREADS)
    {
        int3 p=start+Coord3(cell,uint3(TILE_SIDE,TILE_SIDE,TILE_SIDE));
        if (all(p<block.start+block.size)) EmitCell(block,p,Regular);
    }
}
#else
#ifdef WF_MCTEST
#include "Packages/com.pidev.worldflow/Resources/wfTerrain3D/VoxelLayout.hlsl"
RWStructuredBuffer<Voxel> _McVoxels;
uint _McPages, _McSamples;
#ifdef WF_GRAPH_PROGRAM
#define FIELD_ENTRY GraphMcTestField
#else
#define FIELD_ENTRY McTestField
#endif
#elif defined(WF_GRAPH_PROGRAM)
#define FIELD_ENTRY GraphProgramField
#else
#define FIELD_ENTRY ProgramField
#endif
[numthreads(THREADS,1,1)]
void FIELD_ENTRY(uint id : SV_DispatchThreadID)
{
    if (id>=_Count) return;
    uint sampleIndex=_First+id;
#ifdef WF_MCTEST
    // The sample stream is dense per job. Only the destination uses padded hash pages.
    uint job=sampleIndex/_McSamples;
    Block block=_Blocks[job];
    int3 local=Coord3(sampleIndex%_McSamples,block.size+3)-1;
    Field f=EvaluateLayers(block.start+local,id);
    uint3 page=(uint3)((local>>(int)GPU_CHUNK_COORD_BITS)+1);
    uint slot=page.x+_McPages*(page.y+_McPages*(page.z+_McPages*job));
    Voxel v=(Voxel)0;
    v.density=f.pointValue.w;
    v.color=f.tint | 0xff000000u;
    uint best=0;
    [unroll] for (uint k=1;k<4;k++)
        if (f.weights[k]>f.weights[best]) best=k;
    v.material=_AttributeWords>2 ? (uint)f.ids[best] : 0;
    _McVoxels[ChunkVoxelIndex(slot,ChunkLocalIndex((uint3)local & GPU_CHUNK_COORD_MASK))]=v;
#else
    int3 p;
    if (_PackedField!=0)
    {
        uint lo=0,hi=_BlocksCount;
        while (lo+1<hi)
        {
            uint mid=(lo+hi)/2;
            if (_Blocks[mid].sampleFirst<=sampleIndex) lo=mid;
            else hi=mid;
        }
        Block b=_Blocks[lo];
        int scale=b.faces==0 ? 1 : 2;
        p=b.start+(Coord3(sampleIndex-b.sampleFirst,b.size*scale+3)-1)*(b.stride/scale);
    }
    else p=_RegionMin+Coord3(sampleIndex,_RegionSize);
    WriteField(sampleIndex,EvaluateLayers(p,id));
#endif
}
#endif
