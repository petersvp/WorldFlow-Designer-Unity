uint _Blend, _Node, _Volume, _RedBlend, _HasPalette;
uint _ConstraintPass, _SculptSurfaceOnly;
uint _LayerTint, _TagChannel;
float _Alpha, _Smoothness, _Frequency, _Amplitude, _Bias;
float3 _Offset;
float4 _LayerIds, _ImageRect;
float2 _ImageY;
float4x4 _TerrainToImage;
Texture2D<float4> _Image, _BiomeImage;
SamplerState sampler_linear_clamp;
StructuredBuffer<float2> _Paint;

// A corner probe affects scheduling only. Thin or enclosed surfaces can be missed.
StructuredBuffer<int3> _ProbeOrigins;
RWStructuredBuffer<float> _Probes;
[numthreads(THREADS,1,1)]
void ProbeVolume(uint id : SV_DispatchThreadID)
{
    if (id>=_Count) return;
    uint i=_First+id;
    int3 p=_ProbeOrigins[i/8]+Corner(i%8)*_ChunkSide;
    _Probes[i]=EvaluateRegisterProgram(_Node,Local(p)*_Frequency+_Offset,3,id).x*_Amplitude+_Bias;
}
uint FieldIndex(uint id)
{
    return Address(_RegionMin + Coord3(_First+id,_RegionSize));
}

[numthreads(THREADS,1,1)]
void InitField(uint id : SV_DispatchThreadID)
{
    if (id >= _Count) return;
    int3 p = _RegionMin + Coord3(_First+id,_RegionSize);
    uint index = Address(p);
    Field f;
    float3 pos = p;
    if (_DualPass != 0) pos = ReadField(index).pointValue.xyz;
    f.pointValue = float4(pos,-1);
    f.tag = 0;
    f.tint = 0xffffffu;
    f.weights = float4(_ConstraintPass == 0 ? 1 : 0,0,0,0);
    f.ids = float4(0,1,2,3);
    WriteField(index,f);
}

float SmoothUnion(float a, float b,float smoothing)
{
    if (smoothing <= 0) return max(a,b);
    float t = saturate(1-abs(a-b)/smoothing);
    return max(a,b) + 0.25*smoothing*t*t;
}

// Positive is solid. Arithmetic happens before final saturation so partial additive
// edits still contribute near the endpoints. Alpha blends toward full-strength CSG.
void ComposeLayer(inout Field f,float value,float coverage,uint operation,float alpha,float smoothing,uint tint)
{
    float a = f.pointValue.w, b = clamp(value,-1,1), result = b;
    if (_ConstraintPass != 0)
    {
        // Constraint-only layers use weight X as support. Missing samples must
        // not create a new clipping surface at the edge of a map or brush stroke.
        f.pointValue.w = b;
        f.weights.x = saturate(coverage);
        return;
    }
    switch (operation)
    {
        case 1: result = max(a,b); break;
        case 2: result = min(a,b); break;
        case 3: result = min(a,-b); break;
        case 4: result = max(min(a,-b),min(-a,b)); break;
        case 5: result = SmoothUnion(a,b,smoothing); break;
        case 6: result = -SmoothUnion(-a,-b,smoothing); break;
        case 7: result = -SmoothUnion(-a,b,smoothing); break;
        case 8: result = a+b; break;
        case 9: result = a-b; break;
        case 10: result = a*b; break;
    }
    float opacity = saturate(coverage*alpha);
    f.pointValue.w = clamp(lerp(a,result,opacity),-1,1);
    if (opacity > 0 && (operation == 0 || result != a)) f.tint = opacity >= 1 ? tint :
        PackTint(lerp(TintRGB(f.tint),TintRGB(tint),opacity));
}

void ComposeDensity(inout Field f,float value,float coverage)
{
    ComposeLayer(f,value,coverage,_Blend,_Alpha,_Smoothness,_LayerTint);
}

void ColorField(inout Field f, float4 map, float coverage)
{
    Vertex v = (Vertex)0;
    v.weights = f.weights;
    v.ids = f.ids;
    BlendPalette(v,map,coverage,_LayerIds,_RedBlend,_FixedWeights,_Alpha);
    f.weights = v.weights;
    f.ids = v.ids;
}

#include "TerrainBrush.hlsl"

[numthreads(THREADS,1,1)]
void SculptVolume(uint id : SV_DispatchThreadID)
{
    if (id >= _Count) return;
    uint index = FieldIndex(id);
    Field f = ReadField(index);
    if (f.pointValue.x < -1) return;
    SculptResult edit=SampleSculpt(Local(f.pointValue.xyz),true,true);
    if (_SculptSurfaceOnly==0 && edit.shape.y>0)
    {
        ComposeDensity(f,edit.shape.x/edit.shape.y,edit.shape.y);
        if (_HasPalette!=0) ColorField(f,float4(1,0,0,0),edit.shape.y);
    }
    if (_ConstraintPass==0)
    {
        Vertex v=(Vertex)0;
        v.weights=f.weights;
        v.ids=f.ids;
        float3 tint=TintRGB(f.tint);
        ApplySurface(v,tint,edit);
        f.tint=PackTint(tint);
        f.weights=v.weights;
        f.ids=v.ids;
    }
    WriteField(index,f);
}

uint _ImageMode;
float _ExtrudeDepth, _ImageThreshold;
[numthreads(THREADS,1,1)]
void ImageField(uint id : SV_DispatchThreadID)
{
    if (id >= _Count) return;
    uint index = FieldIndex(id);
    Field f = ReadField(index);
    if (f.pointValue.x < -1) return;
    float3 imagePoint = mul(_TerrainToImage,float4(Local(f.pointValue.xyz),1)).xyz;
    float2 uv = (imagePoint.xz-_ImageRect.xy)/_ImageRect.zw;
    if (any(uv<0) || any(uv>1)) return;
    float4 height = _Image.SampleLevel(sampler_linear_clamp,uv,0);
    float distanceY = _ImageY.x+height.r*_ImageY.y-imagePoint.y;
    float coverage = height.a;
    if (_ImageMode != 0)
    {
        float mask = _ImageMode == 1 ? height.a : dot(height.rgb,float3(.2126,.7152,.0722));
        float slab = _ExtrudeDepth*.5-abs(imagePoint.y-(_ImageY.x+.5*_ImageY.y));
        distanceY = min(slab,(mask-_ImageThreshold)*min(_ImageRect.z,_ImageRect.w));
        coverage = 1;
    }
    ComposeDensity(f,distanceY/(_Band*length(_TerrainToImage[1].xyz)),coverage);
    if (_HasPalette != 0) ColorField(f,_BiomeImage.SampleLevel(sampler_linear_clamp,uv,0),coverage);
    WriteField(index,f);
}

RWStructuredBuffer<float4> _ColumnValues;

[numthreads(THREADS,1,1)]
void SampleColumns(uint id : SV_DispatchThreadID)
{
    if (id >= _Count) return;
    uint i = _First+id;
    int3 p = _RegionMin+int3(i%_RegionSize.x,0,i/_RegionSize.x);
    float3 pos = Local(p)*_Frequency+_Offset;
    _ColumnValues[i] = EvaluateRegisterProgram(_Node,float3(pos.xz,_Offset.y),2,id);
}

float4 Column(uint id)
{
    int3 p = Coord3(_First+id,_RegionSize);
    return _ColumnValues[p.x+p.z*_RegionSize.x];
}

[numthreads(THREADS,1,1)]
void ApplyColumnHeight(uint id : SV_DispatchThreadID)
{
    if (id >= _Count) return;
    uint index = FieldIndex(id);
    Field f = ReadField(index);
    float4 graph = Column(id);
    if (_TagChannel!=0) f.tag=(uint)round(saturate(graph[_TagChannel])*255);
    float h = graph.x*_Amplitude+_Bias;
    ComposeDensity(f,(h-Local(f.pointValue.xyz).y)/_Band,1);
    if (_HasPalette == 1) ColorField(f,float4(1,0,0,0),1);
    WriteField(index,f);
}

[numthreads(THREADS,1,1)]
void ApplyColumnPalette(uint id : SV_DispatchThreadID)
{
    if (id >= _Count) return;
    uint index = FieldIndex(id);
    Field f = ReadField(index);
    ColorField(f,Column(id),1);
    WriteField(index,f);
}

float4 GraphValue(Field f, uint id)
{
    float3 pos = Local(f.pointValue.xyz)*_Frequency + _Offset;
    return EvaluateRegisterProgram(_Node,_Volume != 0 ? pos : float3(pos.xz,_Offset.y),_Volume != 0 ? 3 : 2,id);
}

[numthreads(THREADS,1,1)]
void GraphField(uint id : SV_DispatchThreadID)
{
    if (id >= _Count) return;
    uint index = FieldIndex(id);
    Field f = ReadField(index);
    if (f.pointValue.x < -1) return;
    float4 graph = GraphValue(f,id);
    if (_TagChannel!=0) f.tag=(uint)round(saturate(graph[_TagChannel])*255);
    float v = graph.x*_Amplitude+_Bias;
    ComposeDensity(f,_Volume != 0 ? v : (v-Local(f.pointValue.xyz).y)/_Band,1);
    if (_HasPalette == 1) ColorField(f,float4(1,0,0,0),1);
    WriteField(index,f);
}

[numthreads(THREADS,1,1)]
void GraphPalette(uint id : SV_DispatchThreadID)
{
    if (id >= _Count) return;
    uint index = FieldIndex(id);
    Field f = ReadField(index);
    if (f.pointValue.x < -1) return;
    ColorField(f,GraphValue(f,id),1);
    WriteField(index,f);
}

[numthreads(THREADS,1,1)]
void PaintField(uint id : SV_DispatchThreadID)
{
    if (id >= _Count) return;
    uint index = FieldIndex(id);
    Field f = ReadField(index);
    if (f.pointValue.x < -1) return;
    int3 low = floor(f.pointValue.xyz);
    float3 t = frac(f.pointValue.xyz);
    float2 edit = 0;
    [unroll] for (uint k=0; k<8; ++k)
    {
        int3 offset = Corner(k);
        float3 w = lerp(1-t,t,float3(offset));
        float2 s = _Paint[Address(min(low+offset,_StorageMin+_StorageSize+1))];
        edit += float2(s.x*s.y,s.y)*w.x*w.y*w.z;
    }
    if (edit.y <= 0) return;
    ComposeDensity(f,edit.x/edit.y,edit.y);
    if (_HasPalette != 0) ColorField(f,float4(1,0,0,0),edit.y);
    WriteField(index,f);
}
