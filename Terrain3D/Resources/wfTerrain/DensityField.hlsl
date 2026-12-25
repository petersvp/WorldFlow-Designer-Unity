uint _Blend, _Node, _Volume, _RedBlend, _HasPalette;
uint _ConstraintPass;
float _Alpha, _Smoothness, _Frequency, _Amplitude, _Bias;
float3 _Offset;
float4 _LayerIds, _ImageRect;
float2 _ImageY;
float4x4 _TerrainToWorld;
Texture2D<float4> _Image, _BiomeImage;
SamplerState sampler_linear_clamp;
StructuredBuffer<float2> _Paint;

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
    if (_DualPass != 0) pos = _Values[index].pointValue.xyz;
    f.pointValue = float4(pos,-1);
    f.weights = float4(_ConstraintPass == 0 ? 1 : 0,0,0,0);
    f.ids = float4(0,1,2,3);
    _Values[index] = f;
}

float SmoothUnion(float a, float b)
{
    if (_Smoothness <= 0) return max(a,b);
    float t = saturate(1-abs(a-b)/_Smoothness);
    return max(a,b) + 0.25*_Smoothness*t*t;
}

// Positive is solid. Arithmetic happens before final saturation so partial additive
// edits still contribute near the endpoints. Alpha blends toward full-strength CSG.
void ComposeDensity(inout Field f, float value, float coverage)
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
    switch (_Blend)
    {
        case 1: result = max(a,b); break;
        case 2: result = min(a,b); break;
        case 3: result = min(a,-b); break;
        case 4: result = max(min(a,-b),min(-a,b)); break;
        case 5: result = SmoothUnion(a,b); break;
        case 6: result = -SmoothUnion(-a,-b); break;
        case 7: result = -SmoothUnion(-a,b); break;
        case 8: result = a+b; break;
        case 9: result = a-b; break;
        case 10: result = a*b; break;
    }
    f.pointValue.w = clamp(lerp(a,result,saturate(coverage*_Alpha)),-1,1);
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

[numthreads(THREADS,1,1)]
void ImageField(uint id : SV_DispatchThreadID)
{
    if (id >= _Count) return;
    uint index = FieldIndex(id);
    Field f = _Values[index];
    if (f.pointValue.x < -1) return;
    float3 world = mul(_TerrainToWorld,float4(Local(f.pointValue.xyz),1)).xyz;
    float2 uv = (world.xz-_ImageRect.xy)/_ImageRect.zw;
    if (any(uv<0) || any(uv>1)) return;
    float4 height = _Image.SampleLevel(sampler_linear_clamp,uv,0);
    ComposeDensity(f,(_ImageY.x+height.r*_ImageY.y-world.y)/_Band,height.a);
    if (_HasPalette != 0) ColorField(f,_BiomeImage.SampleLevel(sampler_linear_clamp,uv,0),height.a);
    _Values[index] = f;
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
    Field f = _Values[index];
    if (f.pointValue.x < -1) return;
    float v = GraphValue(f,id).x*_Amplitude+_Bias;
    ComposeDensity(f,_Volume != 0 ? v : (v-Local(f.pointValue.xyz).y)/_Band,1);
    if (_HasPalette == 1) ColorField(f,float4(1,0,0,0),1);
    _Values[index] = f;
}

[numthreads(THREADS,1,1)]
void GraphPalette(uint id : SV_DispatchThreadID)
{
    if (id >= _Count) return;
    uint index = FieldIndex(id);
    Field f = _Values[index];
    if (f.pointValue.x < -1) return;
    ColorField(f,GraphValue(f,id),1);
    _Values[index] = f;
}

[numthreads(THREADS,1,1)]
void PaintField(uint id : SV_DispatchThreadID)
{
    if (id >= _Count) return;
    uint index = FieldIndex(id);
    Field f = _Values[index];
    if (f.pointValue.x < -1) return;
    int3 low = floor(f.pointValue.xyz);
    float3 t = frac(f.pointValue.xyz);
    float2 edit = 0;
    [unroll] for (uint k=0; k<8; ++k)
    {
        int3 offset = Corner(k);
        float3 w = lerp(1-t,t,float3(offset));
        float2 s = _Paint[Address(min(low+offset,_Grid+1))];
        edit += float2(s.x*s.y,s.y)*w.x*w.y*w.z;
    }
    if (edit.y <= 0) return;
    ComposeDensity(f,edit.x/edit.y,edit.y);
    if (_HasPalette != 0) ColorField(f,float4(1,0,0,0),edit.y);
    _Values[index] = f;
}
