#ifndef NFL_FILTERS_INCLUDED
#define NFL_FILTERS_INCLUDED

float NFLClamp(float value, float low, float high) { return clamp(value, low, high); }
float NFLBias(float bias, float value)
{
    value = saturate(value);
    bias = saturate(bias);
    return pow(value, log(max(bias, 1e-20)) / log(0.5));
}

float NFLGain(float gain, float value)
{
    value = saturate(value);
    gain = saturate(gain);
    [branch] if (value < 0.5) return 0.5 * NFLBias(1.0 - gain, 2.0 * value);
    return 1.0 - 0.5 * NFLBias(1.0 - gain, 2.0 - 2.0 * value);
}

float NFLTiers(float value, float tierCount)
{
    [branch] if (tierCount <= 0.0) return 0.0;
    return floor(value * tierCount) / tierCount;
}

float NFLSmoothTiers(float value, float tierCount)
{
    [branch] if (tierCount <= 1.0) return value;
    float steps = tierCount - 1.0;
    float scaled = value * steps;
    float lower = floor(scaled);
    float t = frac(scaled);
    t = t * t * t * (t * (t * 6.0 - 15.0) + 10.0);
    return lerp(lower / steps, (lower + 1.0) / steps, t);
}

float NFLSigmoid(float value, float center, float ramp)
{
    return 1.0 / (1.0 + exp(-ramp * (value - center)));
}

float NFLRadial2D(float2 position) { return length(position); }
float NFLRadial3D(float3 position) { return length(position); }

float NFLCoordinate2D(float2 position, uint axis)
{
    return axis == 0u ? position.x : position.y;
}

float NFLCoordinate3D(float3 position, uint axis)
{
    [branch] if (axis == 0u) return position.x;
    [branch] if (axis == 1u) return position.y;
    return position.z;
}

float NFLForwardDerivative(float valueAtPosition, float valueAtPositiveOffset, float spacing)
{
    return (valueAtPosition - valueAtPositiveOffset) / spacing;
}

float NFLStep(float value, float control) { return control < value ? 0.0 : 1.0; }
float NFLLinearStep(float low, float high, float control)
{
    return saturate((control - low) / (high - low));
}
float NFLSmoothStep(float low, float high, float control)
{
    float t = NFLLinearStep(low, high, control);
    return t * t * (3.0 - 2.0 * t);
}
float NFLSmootherStep(float low, float high, float control)
{
    float t = NFLLinearStep(low, high, control);
    return t * t * t * (t * (t * 6.0 - 15.0) + 10.0);
}

#endif
