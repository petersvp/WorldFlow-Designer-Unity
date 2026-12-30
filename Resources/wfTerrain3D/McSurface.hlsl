#include "../../Terrain3D/TerrainClipMask.hlsl"

RWByteAddressBuffer _StrokeVertices, _StrokeIndices;
RWStructuredBuffer<uint2> _LayerCounts;
uint _LayerSlot, _VertexCapacity, _SlotCount, _SlotStride;
int _FixedChannels;
float4 _BaseStep;

void StoreSurfaceVertex(uint index, Vertex v)
{
    uint address=index*92;
    float3 t=float3(1,0,0)-v.normal*v.normal.x;
    t=dot(t,t)>MC_NORMAL_EPSILON_SQUARED ? normalize(t) : float3(0,0,1);
    uint color=v.color|0xff000000u;
    float4 ids=float4(v.material,0,0,0);
    float4 weights=float4(1,0,0,0);
    if (_FixedChannels!=0)
    {
        ids=float4(0,1,2,3);
        weights=1-saturate(abs(ids-(float)(v.material&3u)));
    }
    _StrokeVertices.Store3(address,asuint(v.position));
    _StrokeVertices.Store3(address+12,asuint(v.normal));
    _StrokeVertices.Store4(address+24,asuint(float4(t,-1)));
    _StrokeVertices.Store(address+40,color);
    _StrokeVertices.Store4(address+44,asuint(float4(v.position.xz,color&65535u,(color>>16)&255u)));
    _StrokeVertices.Store4(address+60,asuint(weights));
    _StrokeVertices.Store4(address+76,asuint(ids));
}

void StoreSurface(Vertex a,Vertex b,Vertex c)
{
    uint slot=a.material<_SlotCount ? a.material : 0;
    uint first,offset;
    InterlockedAdd(_LayerCounts[_LayerSlot].x,3u,first);
    InterlockedAdd(_LayerCounts[_LayerSlot+slot].y,3u,offset);
    if (first+3>_VertexCapacity || offset+3>_SlotStride) return;
    StoreSurfaceVertex(first,a);
    StoreSurfaceVertex(first+1,b);
    StoreSurfaceVertex(first+2,c);
    _StrokeIndices.Store3((slot*_SlotStride+offset)*4,first+uint3(0,1,2));
}

// A fragment carries barycentric coordinates in the original material triangle.
// Outside pieces continue at the next hull. Inside pieces test the remaining
// planes, so intersections of inclusive hulls are emitted only once.
struct ClipPiece
{
    float2 a,b,c;
    uint hull,header,planeIndex;
};

float3 Bary(float2 uv) { return float3(1-uv.x-uv.y,uv); }

Vertex SurfacePoint(Vertex a,Vertex b,Vertex c,float2 uv)
{
    return InterpolateSurfaceVertex(a,b,c,Bary(uv),a.material,a.color,a.material,a.color);
}

// Incremental feasibility in the triangle's two barycentric dimensions.
// A violated constraint must intersect the previously feasible polygon.
bool TouchesHull(ClipPiece f,Vertex a,Vertex b,Vertex c,float3 center,uint end)
{
    float3 origin=a.position-center;
    float3 ab=b.position-a.position,ac=c.position-a.position;
    float3 p=origin+ab*f.a.x+ac*f.a.y;
    float3 u=ab*(f.b.x-f.a.x)+ac*(f.b.y-f.a.y);
    float3 v=ab*(f.c.x-f.a.x)+ac*(f.c.y-f.a.y);
    float2 candidate=0;
    [loop] for (uint i=f.header+2;i<end;i++)
    {
        float4 eq=_WfHulls[i];
        float2 n=float2(dot(u,eq.xyz),dot(v,eq.xyz));
        float w=eq.w-dot(p,eq.xyz);
        if (dot(n,candidate)<=w) continue;
        if (dot(n,n)==0) return false;
        float2 basePoint=n*(w/dot(n,n)),dir=float2(-n.y,n.x);
        float lo=-1e30,hi=1e30;
        [loop] for (uint j=0;j<3+i-(f.header+2);j++)
        {
            float3 lineEq=j==0 ? float3(-1,0,0) : j==1 ? float3(0,-1,0) : float3(1,1,1);
            if (j>=3)
            {
                float4 prev=_WfHulls[f.header+2+j-3];
                lineEq=float3(dot(u,prev.xyz),dot(v,prev.xyz),prev.w-dot(p,prev.xyz));
            }
            float denom=dot(lineEq.xy,dir),rhs=lineEq.z-dot(lineEq.xy,basePoint);
            if (denom>0) hi=min(hi,rhs/denom);
            else if (denom<0) lo=max(lo,rhs/denom);
            else if (rhs<0) return false;
        }
        if (lo>hi) return false;
        candidate=basePoint+dir*clamp(0.0,lo,hi);
    }
    return true;
}

static const uint ClipStack=24;
static const uint CullInsideMode=2, CullTouchingMode=3;

void WriteOutputTriangle(Vertex a,Vertex b,Vertex c)
{
    a.position=_BaseStep.xyz+a.position*_BaseStep.w;
    b.position=_BaseStep.xyz+b.position*_BaseStep.w;
    c.position=_BaseStep.xyz+c.position*_BaseStep.w;
    if (_WfHullCount==0) { StoreSurface(a,b,c); return; }
    ClipPiece stack[ClipStack];
    ClipPiece root;
    root.a=float2(0,0); root.b=float2(1,0); root.c=float2(0,1);
    root.hull=0; root.header=0; root.planeIndex=2;
    stack[0]=root;
    uint count=1;
    [loop] while (count>0)
    {
        count--;
        ClipPiece f=stack[count];
        bool inside=false,split=false;
        [loop] while (f.hull<_WfHullCount)
        {
            float4 header=_WfHulls[f.header];
            uint end=f.header+2+(uint)header.w;
            uint mode=(uint)_WfHulls[f.header+1].w;
            inside=true;
            [loop] while (f.planeIndex<end)
            {
                float4 eq=_WfHulls[f.planeIndex++];
                float3 dist=float3(dot(a.position-header.xyz,eq.xyz),
                    dot(b.position-header.xyz,eq.xyz),dot(c.position-header.xyz,eq.xyz))-eq.w;
                float3 d=float3(dot(Bary(f.a),dist),dot(Bary(f.b),dist),dot(Bary(f.c),dist));
                if (all(d<=0)) continue;
                if (all(d>0) || mode==CullInsideMode) { inside=false; break; }
                if (mode==CullTouchingMode)
                {
                    if (!TouchesHull(f,a,b,c,header.xyz,end)) inside=false;
                    break;
                }
                if (all(d>=0)) { inside=false; break; }
                // Rotate so x is alone on one side, preserving winding.
                if ((d.x>0)==(d.y>0))
                {
                    float2 tmp=f.c; f.c=f.b; f.b=f.a; f.a=tmp; d=d.zxy;
                }
                else if ((d.x>0)==(d.z>0))
                {
                    float2 tmp=f.a; f.a=f.b; f.b=f.c; f.c=tmp; d=d.yzx;
                }
                float2 u=lerp(f.a,f.b,d.x/(d.x-d.y));
                float2 v=lerp(f.a,f.c,d.x/(d.x-d.z));
                ClipPiece lone=f,quad=f;
                if (d.x>0) { lone.hull++; lone.header=end; lone.planeIndex=end+2; }
                else { quad.hull++; quad.header=end; quad.planeIndex=end+2; }
                if (count+3>ClipStack)
                {
                    InterlockedOr(_LayerCounts[_LayerSlot].x,0x40000000u);
                    return;
                }
                lone.b=u; lone.c=v;
                stack[count]=lone;
                count++;
                quad.a=u;
                if (d.y!=0) { stack[count]=quad; count++; }
                quad.b=f.c; quad.c=v;
                if (d.z!=0) { stack[count]=quad; count++; }
                split=true;
                break;
            }
            if (inside || split) break;
            f.hull++; f.header=end; f.planeIndex=end+2;
        }
        if (split || inside!=(_WfInclusive!=0)) continue;
        Vertex x=SurfacePoint(a,b,c,f.a);
        Vertex y=SurfacePoint(a,b,c,f.b);
        Vertex z=SurfacePoint(a,b,c,f.c);
        if (HasTriangleArea(x,y,z)) StoreSurface(x,y,z);
    }
}
