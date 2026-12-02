#ifndef NFL_FILTERS_INCLUDED
#define NFL_FILTERS_INCLUDED

float NFLClamp(float value, float low, float high) { return clamp(value, low, high); }
float NFLModulus(float value, float modulus)
{
    [branch] if (modulus == 0.0) return value;
    return fmod(value, modulus);
}

float NFLTerracing(float value, float modulus, float offset, float strength)
{
    [branch] if (modulus == 0.0) return value;
    float terraced = round((value - offset) / modulus) * modulus + offset;
    return lerp(value, terraced, strength);
}

float NFLBiasUnit(float bias, float value)
{
    float exponent = log(abs(bias)) / log(0.5);
    return sign(value) * pow(abs(value), exponent);
}

float NFLBias(float bias, float value)
{
    float normalized = value * 0.5 + 0.5;
    return NFLBiasUnit(bias, normalized) * 2.0 - 1.0;
}

float NFLGain(float gain, float value)
{
    float normalized = value * 0.5 + 0.5;
    float adjusted = normalized < 0.5
        ? 0.5 * NFLBiasUnit(1.0 - gain, 2.0 * normalized)
        : 1.0 - 0.5 * NFLBiasUnit(1.0 - gain, 2.0 - 2.0 * normalized);
    return adjusted * 2.0 - 1.0;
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
    return 2.0 / (1.0 + exp(-ramp * (value - center))) - 1.0;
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

float NFLStep(float value, float control) { return control < value ? -1.0 : 1.0; }
float NFLLinearStep(float low, float high, float control)
{
    [branch] if (high == low) return control < low ? -1.0 : 1.0;
    return 2.0 * (control - low) / (high - low) - 1.0;
}
float NFLSmoothStep(float low, float high, float control)
{
    [branch] if (high == low) return control < low ? -1.0 : 1.0;
    float t = (control - low) / (high - low);
    return 2.0 * t * t * (3.0 - 2.0 * t) - 1.0;
}
float NFLSmootherStep(float low, float high, float control)
{
    [branch] if (high == low) return control < low ? -1.0 : 1.0;
    float t = (control - low) / (high - low);
    return 2.0 * t * t * t * (t * (t * 6.0 - 15.0) + 10.0) - 1.0;
}

#endif
