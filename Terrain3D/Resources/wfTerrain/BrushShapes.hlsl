// Shape records share one buffer between the program, staged and QEF paths.
StructuredBuffer<float4> _BrushShapes;
float4 _BrushRange;
#define OP_SHAPES 4

#ifdef WF_BRUSH_HEIGHT
// Use the highest occupied interval. A cutter only lowers a surface it contains.
void BrushColumn(float2 range,float2 xz,inout float h,inout float3 tint,bool surface)
{
    [loop] for (uint s=(uint)range.x;s<(uint)range.y;)
    {
        float4 header=_BrushShapes[s],color=_BrushShapes[s+1];
        uint end=(uint)header.x;
        float top=-1e30,cut=h;
        [loop] for (uint j=s+2;j<end;)
        {
            float4 center=_BrushShapes[j];
            float2 q=xz-center.xz;
            uint first=j+2;
            j=first+(uint)center.w;
            if (any(abs(q)>_BrushShapes[first-1].xz)) continue;
            float lo=-1e30,hi=1e30;
            [loop] for (uint k=first;k<j;k++)
            {
                float4 p=_BrushShapes[k];
                float d=p.w-dot(p.xz,q);
                if (abs(p.y)<1e-7) { if (d<0) { hi=-1e30; break; } }
                else if (p.y>0) hi=min(hi,d/p.y);
                else lo=max(lo,d/p.y);
            }
            if (hi<lo || hi<=-1e30) continue;
            lo+=center.y;
            hi+=center.y;
            top=max(top,hi);
            if (h>=lo && h<=hi) cut=min(cut,lo);
        }
        if (top>-1e30)
        {
            if (surface) tint=lerp(tint,color.rgb,color.a);
            else if (header.z!=0) h=header.y==9 ? cut : BlendHeight(h,top,1,(uint)header.y,1,header.w);
        }
        s=end;
    }
}

[numthreads(GRID_THREADS,1,1)]
void BrushHeight(uint id : SV_DispatchThreadID)
{
    if (id>=_Count) return;
    uint address; Chunk c; int2 p;
    if (!Locate(id,address,c,p) || Cached(c,p)) return;
    float h=_Heights[address];
    float3 tint=1;
    BrushColumn(_BrushRange.xy,GridXZ((c.start+p)*c.scale),h,tint,false);
    _Heights[address]=h;
}

void BrushVertex(float2 range,inout Vertex v)
{
    float h=v.position.y;
    float3 tint=float3(v.uv.zw,v.normal.w);
    BrushColumn(range,v.uv.xy,h,tint,true);
    v.uv.zw=tint.xy;
    v.normal.w=tint.z;
}

[numthreads(GRID_THREADS,1,1)]
void BrushSurface(uint id : SV_DispatchThreadID)
{
    if (id>=_Count) return;
    uint address; Chunk c; int2 p;
    if (!Locate(id,address,c,p) || any(p<0) || any(p>int2(c.cells))) return;
    uint index=VertexAt(c,p);
    Vertex v=_Vertices[index];
    BrushVertex(_BrushRange.xy,v);
    _Vertices[index]=v;
}
#else
float BrushDistance(uint first,uint end,float3 pos,float bevel)
{
    float result=-1e30;
    [loop] for (uint j=first;j<end;)
    {
        float4 center=_BrushShapes[j];
        float3 q=pos-center.xyz;
        uint basePlane=j+2;
        j=basePlane+(uint)center.w;
        float4 extent=_BrushShapes[basePlane-1];
        if (any(abs(q)>extent.xyz+_Voxel)) continue;
        uint exposed=basePlane+(uint)extent.w;
        float d=1e30;
        [loop] for (uint k=basePlane;k<exposed;k++)
        {
            float4 p=_BrushShapes[k];
            float next=p.w-dot(p.xyz,q);
            d=bevel>0 ? -SmoothUnion(-d,-next,bevel) : min(d,next);
        }
        float partition=1e30;
        [loop] for (uint k=exposed;k<j;k++)
        {
            float4 p=_BrushShapes[k];
            partition=min(partition,p.w-dot(p.xyz,q));
        }
        if (partition < -_Voxel*1e-5) d=min(d,partition);
        result=max(result,d);
    }
    return result;
}

void ComposeBrushes(float2 range,float3 pos,inout Field f)
{
    [loop] for (uint s=(uint)range.x;s<(uint)range.y;)
    {
        float4 header=_BrushShapes[s],color=_BrushShapes[s+1];
        uint end=(uint)header.x;
        float d=BrushDistance(s+2,end,pos,header.w);
        float value=d/_Voxel;
        if (header.z!=0 && value>=-1)
            ComposeLayer(f,value,1,(uint)header.y,1,header.w/_Voxel,f.tint);
        if (color.a>0) f.tint=PackTint(lerp(TintRGB(f.tint),color.rgb,saturate(value+.5)*color.a));
        s=end;
    }
}

[numthreads(THREADS,1,1)]
void BrushField(uint id : SV_DispatchThreadID)
{
    if (id>=_Count) return;
    uint index=FieldIndex(id);
    Field f=ReadField(index);
    if (f.pointValue.x < -1) return;
    ComposeBrushes(_BrushRange.xy,Local(f.pointValue.xyz),f);
    WriteField(index,f);
}

// Use the active plane at an exposed crossing. Reject internal partitions and
// crossings whose endpoint signs disagree with the final composed field.
void BrushCrossing(float3 pos,float3 delta,float a,float b,inout float t,inout float3 normal)
{
    float best=2, estimate=t;
    [loop] for (uint s=0;s<(uint)_BrushRange.y;)
    {
        float4 header=_BrushShapes[s];
        uint end=(uint)header.x;
        uint first=s+2;
        s=end;
        if (header.z==0 || header.w>0 || header.y>3) continue;
        float signValue=header.y==3 ? -1 : 1;
        float da=signValue*BrushDistance(first,end,pos,0);
        float db=signValue*BrushDistance(first,end,pos+delta,0);
        if ((da>0)!=(a>0) || (db>0)!=(b>0)) continue;
        [loop] for (uint j=first;j<end;)
        {
            float4 center=_BrushShapes[j];
            uint start=j+2;
            j=start+(uint)center.w;
            uint exposed=start+(uint)_BrushShapes[start-1].w;
            [loop] for (uint k=start;k<exposed;k++)
            {
                float4 p=_BrushShapes[k];
                float slope=dot(p.xyz,delta);
                if (abs(slope)<1e-8 || (slope*signValue>0)!=(a>0)) continue;
                float u=(p.w-dot(p.xyz,pos-center.xyz))/slope;
                if (u<0 || u>1 || abs(u-estimate)>=best) continue;
                float3 local=pos+u*delta-center.xyz;
                if (any(abs(local)>_BrushShapes[start-1].xyz+_Voxel*1e-5)) continue;
                bool onFace=true;
                [loop] for (uint l=start;l<j;l++)
                {
                    float4 limit=_BrushShapes[l];
                    if (dot(limit.xyz,local)>limit.w+_Voxel*1e-5) { onFace=false; break; }
                }
                if (!onFace) continue;
                if (abs(BrushDistance(first,end,pos+u*delta,0))>_Voxel*1e-5) continue;
                best=abs(u-estimate);
                normal=p.xyz*signValue;
                t=u;
            }
        }
    }
}
#endif
