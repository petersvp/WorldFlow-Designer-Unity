#ifndef NFL_MIXING_INCLUDED
#define NFL_MIXING_INCLUDED

float NFLBlend(float low, float high, float control)
{
    return lerp(low, high, control);
}

float4 NFLBlend(float4 low, float4 high, float control)
{
    return lerp(low, high, control);
}

float NFLSelect(float low, float high, float control, float threshold, float falloff)
{
    [branch] if (falloff <= 0.0) return control < threshold ? low : high;
    float t = saturate((control - (threshold - falloff)) / (2.0 * falloff));
    t = t * t * t * (t * (t * 6.0 - 15.0) + 10.0);
    return lerp(low, high, t);
}

float4 NFLSelect(float4 low, float4 high, float control, float threshold, float falloff)
{
    [branch] if (falloff <= 0.0) return control < threshold ? low : high;
    float t = saturate((control - (threshold - falloff)) / (2.0 * falloff));
    t = t * t * t * (t * (t * 6.0 - 15.0) + 10.0);
    return lerp(low, high, t);
}

float2 NFLScaleDomain2D(float2 position, float scale) { return position * scale; }
float3 NFLScaleDomain3D(float3 position, float scale) { return position * scale; }
float2 NFLScaleX2D(float2 position, float scale) { position.x *= scale; return position; }
float3 NFLScaleX3D(float3 position, float scale) { position.x *= scale; return position; }
float2 NFLScaleY2D(float2 position, float scale) { position.y *= scale; return position; }
float3 NFLScaleY3D(float3 position, float scale) { position.y *= scale; return position; }
float3 NFLScaleZ3D(float3 position, float scale) { position.z *= scale; return position; }
float2 NFLTranslateDomain2D(float2 position, float2 offset) { return position + offset; }
float3 NFLTranslateDomain3D(float3 position, float3 offset) { return position + offset; }
float2 NFLTranslateX2D(float2 position, float offset) { position.x += offset; return position; }
float3 NFLTranslateX3D(float3 position, float offset) { position.x += offset; return position; }
float2 NFLTranslateY2D(float2 position, float offset) { position.y += offset; return position; }
float3 NFLTranslateY3D(float3 position, float offset) { position.y += offset; return position; }
float3 NFLTranslateZ3D(float3 position, float offset) { position.z += offset; return position; }

float2 NFLRotateDomain2D(float2 position, float angle)
{
    float sine, cosine;
    sincos(angle, sine, cosine);
    return float2(cosine * position.x - sine * position.y,
        sine * position.x + cosine * position.y);
}

float3 NFLRotateDomain3D(float3 position, float angle, float3 axis)
{
    float axisLengthSquared = dot(axis, axis);
    [branch] if (axisLengthSquared <= 1e-20) return position;
    axis *= rsqrt(axisLengthSquared);
    float sine, cosine;
    sincos(angle, sine, cosine);
    return position * cosine + cross(axis, position) * sine +
        axis * dot(axis, position) * (1.0 - cosine);
}

#endif
