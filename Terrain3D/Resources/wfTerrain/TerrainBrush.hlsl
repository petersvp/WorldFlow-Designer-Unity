// Raw 32-byte cells match SculptVolume.Cell. Missing pages are the identity edit.
struct SculptCell
{
    float bias, coverage;
    uint attenuation, tint, ids, weights;
    float influence;
    uint ceilingLoss;
};
StructuredBuffer<SculptCell> _SculptCells;
StructuredBuffer<int4> _SculptPages;
float4x4 _SculptGrid;
uint _SculptHashMask, _SculptPalette;
int _SculptSide, _SculptTileSize;
int _DeferPaintTint;
int3 _SculptTile;

float4 SculptBytes(uint v)
{
    return float4(v&255u,(v>>8)&255u,(v>>16)&255u,v>>24);
}

int SculptAddress(int3 p,int2 cells)
{
    int3 key=(int3)floor(float3(p)/_SculptSide);
    uint3 u=asuint(key);
    uint slot=(u.x*73856093u ^ u.y*19349663u ^ u.z*83492791u)&_SculptHashMask;
    [loop] for (uint n=0;n<=_SculptHashMask;n++)
    {
        int4 entry=_SculptPages[slot];
        if (entry.w==0) break;
        if (entry.w>cells.x && entry.w<=cells.y && all(entry.xyz==key))
        {
            int3 q=p-key*_SculptSide;
            return entry.w-1+q.x+_SculptSide*(q.z+_SculptSide*q.y);
        }
        slot=(slot+1)&_SculptHashMask;
    }
    return -1;
}

#ifndef WF_PAGE_LOOKUP_ONLY
struct SculptResult
{
    float2 shape;
    float3 attenuation, tint, ceilingLoss;
    float influence;
    float4 weights, ids;
};

SculptResult SampleSculptGrid(float3 pos,bool volume,bool surface,int2 cells)
{
    SculptResult result=(SculptResult)0;
    int3 low=(int3)floor(pos);
    if (_SculptTileSize!=0 && (any(low<_SculptTile) || any(low>=_SculptTile+_SculptTileSize))) return result;
    float3 t=frac(pos);
    [loop] for (uint i=0;i<(volume ? 8u : 4u);i++)
    {
        int3 offset=int3(i&1u,i>>2,(i>>1)&1u);
        float3 w=lerp(1-t,t,float3(offset));
        float a=w.x*w.y*w.z;
        if (a<=0) continue;
        int address=SculptAddress(low+offset,cells);
        if (address<0) continue;
        SculptCell s=_SculptCells[address];
        result.shape+=a*float2(s.bias,s.coverage);
        if (!surface) continue;
        if (!_DeferPaintTint)
        {
            result.attenuation+=a*SculptBytes(s.attenuation).rgb/255;
            result.tint+=a*SculptBytes(s.tint).rgb/255;
            result.ceilingLoss+=a*SculptBytes(s.ceilingLoss).rgb/255;
        }
        if (_SculptPalette!=0 && s.influence>0)
        {
            float amount=a*s.influence;
            Vertex v=(Vertex)0;
            v.ids=result.ids;
            v.weights=result.weights;
            result.influence+=amount;
            BlendPalette(v,SculptBytes(s.weights),amount/result.influence,SculptBytes(s.ids),0,_FixedWeights,1);
            result.ids=_FixedWeights!=0 ? float4(0,1,2,3) : v.ids;
            result.weights=v.weights;
        }
    }
    return result;
}

SculptResult SampleSculpt(float3 p,bool volume,bool surface)
{
    return SampleSculptGrid(mul(_SculptGrid,float4(p,1)).xyz,volume,surface,int2(0,2147483647));
}

void ApplySurface(inout Vertex v,inout float3 tint,SculptResult s)
{
    tint=lerp(tint,min(1-s.ceilingLoss,tint*(1-s.attenuation)+s.tint),_Alpha);
    if (s.influence>0) BlendPalette(v,s.weights,s.influence,s.ids,0,_FixedWeights,_Alpha);
}
#endif
