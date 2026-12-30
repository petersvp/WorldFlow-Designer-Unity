// Layer program ABI shared by heightfield and density kernels.
// Header = opcode, blend operation, opacity, smoothing. Arguments follow.
#define PROGRAM_STRIDE 9
#define PROGRAM_LIMIT 16
#define OP_IMAGE 1
#define OP_PAINT 2
#define OP_GRAPH 3

float4 _LayerCode[PROGRAM_STRIDE*PROGRAM_LIMIT];
uint _LayerCount, _ProgramFirstGroup;
Texture2D<float4> _LayerImage4, _LayerImage5, _LayerImage6, _LayerImage7;
Texture2D<float4> _LayerImage0, _LayerImage1, _LayerImage2, _LayerImage3;

// Shared primitives for extending the instruction set. A path is a series
// of segments in terrain space. Equal endpoints define a single round dab.
// Positive distance is inside, matching ComposeLayer's density convention.
float StrokeDistance(float3 position,float4 startRadius,float4 endRadius)
{
    float3 axis=endRadius.xyz-startRadius.xyz;
    float length2=dot(axis,axis);
    float t=length2>0 ? saturate(dot(position-startRadius.xyz,axis)/length2) : 0;
    float4 tip=lerp(startRadius,endRadius,t);
    return tip.w-length(position-tip.xyz);
}

SculptResult ProgramSculpt(uint i,float3 p,bool volume,bool surface)
{
    float4 pointValue=float4(p,1);
    float3 pos=float3(dot(_LayerCode[i+2],pointValue),dot(_LayerCode[i+3],pointValue),dot(_LayerCode[i+4],pointValue));
    return SampleSculptGrid(pos,volume,surface,int2(_LayerCode[i+5].xy));
}

float4 ProgramImage(uint slot,float2 uv)
{
    if (slot==0) return _LayerImage0.SampleLevel(sampler_linear_clamp,uv,0);
    if (slot==1) return _LayerImage1.SampleLevel(sampler_linear_clamp,uv,0);
    if (slot==2) return _LayerImage2.SampleLevel(sampler_linear_clamp,uv,0);
    if (slot==3) return _LayerImage3.SampleLevel(sampler_linear_clamp,uv,0);
    if (slot==4) return _LayerImage4.SampleLevel(sampler_linear_clamp,uv,0);
    if (slot==5) return _LayerImage5.SampleLevel(sampler_linear_clamp,uv,0);
    if (slot==6) return _LayerImage6.SampleLevel(sampler_linear_clamp,uv,0);
    return _LayerImage7.SampleLevel(sampler_linear_clamp,uv,0);
}
