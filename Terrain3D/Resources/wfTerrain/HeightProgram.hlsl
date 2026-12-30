#include "TerrainProgram.hlsl"

uint _PatchColumns, _PatchesPerJob, _WriteGridIndices;
float EvaluateHeight(float2 xz,uint lane)
{
    float h=0;
    [loop] for (uint op=0;op<_LayerCount;op++)
    {
        uint i=op*PROGRAM_STRIDE;
        float4 header=_LayerCode[i],args=_LayerCode[i+1];
        if (header.x==OP_SHAPES) { float3 tint=1; BrushColumn(args.xy,xz,h,tint,false); continue; }
        float value=0,coverage=1;
        if (header.x==OP_IMAGE)
        {
            float4 pos=float4(xz.x,0,xz.y,1);
            float3 q=float3(dot(_LayerCode[i+2],pos),dot(_LayerCode[i+3],pos),dot(_LayerCode[i+4],pos));
            float4 rect=_LayerCode[i+5],range=_LayerCode[i+6];
            float slope=_LayerCode[i+3].y;
            float t=(range.x+.5*range.y-q.y)/slope;
            float2 uv=(q.xz+t*float2(_LayerCode[i+2].y,_LayerCode[i+4].y)-rect.xy)/rect.zw;
            if (any(uv<0) || any(uv>1)) continue;
            float4 texel=ProgramImage((uint)args.y,uv);
            value=(range.x+(args.z!=0 ? texel.a : texel.r)*range.y+range.z-q.y)/slope;
            coverage=args.z!=0 ? 1 : texel.a;
        }
        else if (header.x==OP_PAINT)
        {
            float2 edit=ProgramSculpt(i,float3(xz.x,0,xz.y),false,false).shape;
            if (header.y==0)
            {
                h+=header.z*(edit.x-h*edit.y);
                continue;
            }
            if (edit.x==0 && edit.y<=0) continue;
            coverage=edit.y>0 ? edit.y : 1;
            value=edit.x/coverage;
        }
#ifdef WF_GRAPH_PROGRAM
        else if (header.x==OP_GRAPH)
        {
            float3 domain=float3(xz*_LayerCode[i+2].x,0)+_LayerCode[i+3].xzy;
            value=EvaluateRegisterProgram((uint)_LayerCode[i+8].y,domain,2,lane).x*_LayerCode[i+2].y;
        }
#endif
        else continue;
        h=BlendHeight(h,value,coverage,(uint)header.y,header.z,header.w);
    }
    return h;
}

// Sample the final morphed position, just as the separate biome kernels do.
// Paint is composited after every biome operation, regardless of layer order.
uint _SurfaceProgram;
void ProgramSurface(inout Vertex v,uint lane)
{
    float2 xz=v.uv.xy;
    [loop] for (uint op=0;op<_LayerCount;op++)
    {
        uint i=op*PROGRAM_STRIDE;
        float4 header=_LayerCode[i],args=_LayerCode[i+1],sources=_LayerCode[i+8];
        if (header.x==OP_SHAPES) { BrushVertex(args.xy,v); continue; }
        if (header.x==OP_PAINT) continue;
        float4 map=0;
        float coverage=1;
        if (header.x==OP_IMAGE && args.w!=0)
        {
            float4 pos=float4(xz.x,0,xz.y,1);
            float3 q=float3(dot(_LayerCode[i+2],pos),dot(_LayerCode[i+3],pos),dot(_LayerCode[i+4],pos));
            float4 rect=_LayerCode[i+5],range=_LayerCode[i+6];
            float t=(range.x+.5*range.y-q.y)/_LayerCode[i+3].y;
            float2 uv=(q.xz+t*float2(_LayerCode[i+2].y,_LayerCode[i+4].y)-rect.xy)/rect.zw;
            if (any(uv<0) || any(uv>1)) continue;
            map=ProgramImage((uint)sources.x,uv);
            if (args.z==0) coverage=ProgramImage((uint)args.y,uv).a;
        }
#ifdef WF_GRAPH_PROGRAM
        else if (header.x==OP_GRAPH)
        {
            float3 domain=float3(xz*_LayerCode[i+2].x,0)+_LayerCode[i+3].xzy;
            if (args.w!=0) map=EvaluateRegisterProgram((uint)sources.x,domain,2,lane);
            if (sources.z!=0)
            {
                float4 tag=EvaluateRegisterProgram((uint)sources.y,domain,2,lane);
                v.position.w=round(saturate(tag[(uint)sources.z])*255);
            }
        }
#endif
        if (args.w!=0) BlendPalette(v,map,coverage,_LayerCode[i+7],args.w==2 ? 1u : 0u,_FixedWeights,header.z);
    }
    [loop] for (uint paint=0;paint<_LayerCount;paint++)
    {
        uint i=paint*PROGRAM_STRIDE;
        if (_LayerCode[i].x!=OP_PAINT || _LayerCode[i+8].w==0) continue;
        float paintAlpha=_LayerCode[i].z;
        SculptResult edit=ProgramSculpt(i,float3(xz.x,0,xz.y),false,true);
        float3 tint=float3(v.uv.zw,v.normal.w);
        tint=lerp(tint,min(1-edit.ceilingLoss,tint*(1-edit.attenuation)+edit.tint),paintAlpha);
        if (edit.influence>0) BlendPalette(v,edit.weights,edit.influence,edit.ids,0,_FixedWeights,paintAlpha);
        v.uv.zw=tint.xy;
        v.normal.w=tint.z;
    }
}

#ifdef WF_GRAPH_PROGRAM
#define HEIGHT_ENTRY GraphHeightProgram
#else
#define HEIGHT_ENTRY HeightProgram
#endif

// One writer per sample and vertex. Overlapping gradient and ring morph
// stencils are evaluated locally, never read from another group's UAV.
[numthreads(GRID_THREADS,1,1)]
void HEIGHT_ENTRY(uint3 groupID : SV_GroupID,uint lane : SV_GroupIndex)
{
    uint patchIndex=groupID.x+_ProgramFirstGroup;
    uint job=patchIndex/_PatchesPerJob;
    uint tile=patchIndex%_PatchesPerJob;
    Chunk c=_Chunks[job];
    int2 first=int2(tile%_PatchColumns,tile/_PatchColumns)*PATCH_SIDE;
    int side=PATCH_SIDE+2*_Halo;
    [loop] for (uint i=lane;i<side*side;i+=GRID_THREADS)
    {
        int2 delta=int2(i%side,i/side)-_Halo;
        int2 p=first+delta;
        if (any(p>int2(c.cells)+_Halo)) continue;
        float h=EvaluateHeight(GridXZ((c.start+p)*c.scale),groupID.x*GRID_THREADS+lane);
        patchHeight[(delta.y+_Halo)*PATCH_PITCH+delta.x+_Halo]=h;
        int2 ownerTile=min(max(p,0),int2(c.cells))/PATCH_SIDE;
        if (all(ownerTile*PATCH_SIDE==first)) _Heights[job*_TileArea+(p.y+_Halo)*_Pitch+p.x+_Halo]=h;
    }
    GroupMemoryBarrierWithGroupSync();
    int2 xy=int2(lane%PATCH_SIDE,lane/PATCH_SIDE);
    int2 local=first+xy;
    if (any(local>int2(c.cells))) return;
    Vertex v=GridVertex((xy.y+_Halo)*PATCH_PITCH+xy.x+_Halo,c,local);
    if (_SurfaceProgram!=0) ProgramSurface(v,groupID.x*GRID_THREADS+lane);
    _Vertices[c.vertexBase+local.y*(c.cells.x+1)+local.x]=v;
    if (_WriteGridIndices!=0 && all(local<int2(c.cells))) WriteGridIndices(c,local);
}
