// During extraction uv.zw hold two losslessly represented RGB24 labels and
// normal.w their mixing fraction. At output these lanes hold the final RGB.
float3 SurfaceTint(Vertex v)
{
    return lerp(TintRGB((uint)v.uv.z),TintRGB((uint)v.uv.w),v.normal.w);
}

void SetTint(inout Vertex v, float3 rgb)
{
    v.uv.zw = rgb.xy;
    v.normal.w = rgb.z;
}

uint _BatchAppend;
void WriteSurface(Block block, Vertex a, Vertex b, Vertex c)
{
    uint slot = CommandIndex(block,a,b,c);
    uint dst;
    _Args.InterlockedAdd(slot*16,3,dst);
#if !defined(WF_COUNT_ONLY) && !defined(WF_CONTOUR_COUNT)
#ifndef WF_TILE
    if (_BatchAppend!=0)
    {
        // The fourth word of the first bake command is the shared append cursor.
        // Per-block counts remain available for the worker and overflow retry.
        _Args.InterlockedAdd(12,3,dst);
        a.position.w=float(slot);
    }
    else dst = PhysicalVertex(dst+_Args.Load(slot*16+8));
#endif
    if (dst+2 >= _Capacity) return;
    _Vertices[dst] = a; _Vertices[dst+1] = b; _Vertices[dst+2] = c;
    #ifndef WF_TILE
    if (_ResidentChunks == 0)
    {
        _Indices[dst] = dst; _Indices[dst+1] = dst+1; _Indices[dst+2] = dst+2;
    }
    #endif
#endif
}

#include "DensityDomain.hlsl"

#ifdef WF_BOUNDARIES
// Four palette entries per vertex and two tint endpoints per vertex.
// A convex triangle gains at most one corner per clipping half-plane.
#define MC_MAX_SURFACE_LABELS 12
#define MC_CLIPPED_POLYGON_CAPACITY 19
#include "Packages/com.pidev.worldflow/Resources/wfTerrain3D/SurfaceLabelClipping.hlsl"

static const uint FastBoundary = 1, ExactBoundary = 2, CubicBoundary = 3;

uint DominantLabel(float4 weights, float4 ids)
{
    uint label = (uint)ids.x;
    float best = weights.x;
    [unroll] for (int i=1; i<4; ++i)
    {
        if (weights[i]>best || (weights[i]==best && ids[i]<label))
        {
            label = (uint)ids[i];
            best = weights[i];
        }
    }
    return label;
}

#include "DensityCubic.hlsl"

uint Vote(uint a, uint b, uint c)
{
    return a == b || a == c ? a : b == c ? b : min(a,min(b,c));
}

void HardMaterial(inout Vertex v, uint label)
{
    if (_FixedWeights != 0)
    {
        v.ids = float4(0,1,2,3);
        v.weights = float4(v.ids == label);
    }
    else
    {
        v.ids = float4(label,0,0,0);
        v.weights = float4(1,0,0,0);
    }
}

void AddCornerLabels(inout SurfaceField materials[MC_MAX_SURFACE_LABELS], inout uint nm,
    inout SurfaceField colors[MC_MAX_SURFACE_LABELS], inout uint nc, Vertex v, uint corner)
{
    if (_MaterialBoundaryMode == ExactBoundary)
    {
        [unroll] for (int j=0; j<4; ++j)
            AddFieldWeight(materials,nm,(uint)v.ids[j],corner,v.weights[j]);
    }
    if (_ColorBoundaryMode == ExactBoundary)
        AddBoundarySample(colors,nc,(uint)v.uv.z,(uint)v.uv.w,v.normal.w,corner);
}

Vertex CutVertex(Vertex a, Vertex b, Vertex c, float3 w, uint material, uint tint)
{
    Vertex v = a;
    v.position = a.position*w.x+b.position*w.y+c.position*w.z;
    if (_EdgeTags!=0) v.position.w = w.x>=max(w.y,w.z) ? a.position.w : w.y>=w.z ? b.position.w : c.position.w;
    v.uv.xy = a.uv.xy*w.x+b.uv.xy*w.y+c.uv.xy*w.z;
    float3 n = a.normal.xyz*w.x+b.normal.xyz*w.y+c.normal.xyz*w.z;
    v.normal.xyz = dot(n,n)>MC_MIN_TRIANGLE_AREA_SQUARED ? normalize(n) : a.normal.xyz;
    float3 tangent = a.tangent.xyz*w.x+b.tangent.xyz*w.y+c.tangent.xyz*w.z;
    tangent -= v.normal.xyz*dot(tangent,v.normal.xyz);
    v.tangent.xyz = dot(tangent,tangent)>MC_MIN_TRIANGLE_AREA_SQUARED ? normalize(tangent) : a.tangent.xyz;
    if (_MaterialBoundaryMode != 0) HardMaterial(v,material);
    else if (_FixedWeights != 0) v.weights = a.weights*w.x+b.weights*w.y+c.weights*w.z;
    else
    {
        if (w.y>0) BlendPalette(v,b.weights,1,b.ids,0,0,w.y/(w.x+w.y));
        if (w.z>0) BlendPalette(v,c.weights,1,c.ids,0,0,w.z);
    }
    float3 rgb = _ColorBoundaryMode == 0 ?
        SurfaceTint(a)*w.x+SurfaceTint(b)*w.y+SurfaceTint(c)*w.z : TintRGB(tint);
    SetTint(v,rgb);
    return v;
}

void PartitionSurface(Block block, Vertex a, Vertex b, Vertex c, uint2 projected)
{
    uint material = _MaterialBoundaryMode == CubicBoundary ? projected.x :
        Vote(DominantLabel(a.weights,a.ids),DominantLabel(b.weights,b.ids),DominantLabel(c.weights,c.ids));
    uint tint = _ColorBoundaryMode == CubicBoundary ? projected.y :
        Vote((uint)a.uv.z,(uint)b.uv.z,(uint)c.uv.z);
    bool splitM = _MaterialBoundaryMode == ExactBoundary;
    bool splitC = _ColorBoundaryMode == ExactBoundary;
    if ((!splitM || (all(a.ids==b.ids) && all(a.ids==c.ids) && all(a.weights==b.weights) && all(a.weights==c.weights))) &&
        (!splitC || (all(a.uv.zw==a.uv.zz) && all(b.uv.zw==a.uv.zz) && all(c.uv.zw==a.uv.zz))))
    {
        if (_MaterialBoundaryMode != 0)
        {
            HardMaterial(a,material); HardMaterial(b,material); HardMaterial(c,material);
        }
        float3 rgb = TintRGB(tint);
        SetTint(a,_ColorBoundaryMode == 0 ? SurfaceTint(a) : rgb);
        SetTint(b,_ColorBoundaryMode == 0 ? SurfaceTint(b) : rgb);
        SetTint(c,_ColorBoundaryMode == 0 ? SurfaceTint(c) : rgb);
        OutputSurface(block,a,b,c);
        return;
    }

    SurfaceField materials[MC_MAX_SURFACE_LABELS], colors[MC_MAX_SURFACE_LABELS];
    [unroll] for (uint j=0; j<MC_MAX_SURFACE_LABELS; ++j)
    {
        materials[j] = (SurfaceField)0;
        colors[j] = (SurfaceField)0;
    }
    uint nm = 0, nc = 0;
    AddCornerLabels(materials,nm,colors,nc,a,0);
    AddCornerLabels(materials,nm,colors,nc,b,1);
    AddCornerLabels(materials,nm,colors,nc,c,2);
    if (nm == 0) { materials[0].label = material; nm = 1; }
    if (nc == 0) { colors[0].label = tint; nc = 1; }
    float3 poly[MC_CLIPPED_POLYGON_CAPACITY], region[MC_CLIPPED_POLYGON_CAPACITY], scratch[MC_CLIPPED_POLYGON_CAPACITY];
    [loop] for (uint m=0; m<nm; ++m)
    {
        poly[0] = float3(1,0,0); poly[1] = float3(0,1,0); poly[2] = float3(0,0,1);
        uint size = ClipToWinner(poly,scratch,3,materials,nm,m);
        if (size<3) continue;
        [loop] for (uint col=0; col<nc; ++col)
        {
            [loop] for (uint k=0; k<size; ++k) region[k] = poly[k];
            uint count = ClipToWinner(region,scratch,size,colors,nc,col);
            if (count<3 || abs(PolygonArea(region,count))<MC_MIN_POLYGON_AREA) continue;
            uint key = materials[m].label, color = colors[col].label;
            Vertex first = CutVertex(a,b,c,region[0],key,color);
            Vertex second = CutVertex(a,b,c,region[1],key,color);
            [loop] for (uint i=2; i<count; ++i)
            {
                Vertex third = CutVertex(a,b,c,region[i],key,color);
                float3 area = cross(second.position.xyz-first.position.xyz,third.position.xyz-first.position.xyz);
                if (dot(area,area)>MC_MIN_TRIANGLE_AREA_SQUARED) OutputSurface(block,first,second,third);
                second = third;
            }
        }
    }
}
#endif
