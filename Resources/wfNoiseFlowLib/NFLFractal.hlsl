#ifndef NFL_FRACTAL_INCLUDED
#define NFL_FRACTAL_INCLUDED

#include "NFLSources.hlsl"

#define NFL_FRACTAL_FBM 0u
#define NFL_FRACTAL_RIDGEDMULTI 1u
#define NFL_FRACTAL_BILLOW 2u
#define NFL_FRACTAL_MULTI 3u
#define NFL_FRACTAL_HYBRIDMULTI 4u

struct NFLFractalAccumulator
{
    uint type;
    uint octave;
    float lacunarity;
    float h;
    float gain;
    float offset;
    float value;
    float feedback;
};

NFLFractalAccumulator NFLFractalBegin(uint type, float lacunarity, float h, float gain, float offset)
{
    NFLFractalAccumulator state;
    state.type = type;
    state.octave = 0u;
    state.lacunarity = lacunarity;
    state.h = h;
    state.gain = gain;
    state.offset = offset;
    state.value = type == NFL_FRACTAL_MULTI ? 1.0 : 0.0;
    state.feedback = 0.0;
    return state;
}

void NFLFractalAccumulate(inout NFLFractalAccumulator state, float source)
{
    float amplitude = pow(state.lacunarity, -(float)state.octave * state.h);
    [branch] if (state.type == NFL_FRACTAL_FBM)
    {
        state.value += source * amplitude;
    }
    else [branch] if (state.type == NFL_FRACTAL_RIDGEDMULTI)
    {
        float ridge = state.offset - abs(source);
        state.value += ridge * ridge * amplitude;
    }
    else [branch] if (state.type == NFL_FRACTAL_BILLOW)
    {
        state.value += (2.0 * abs(source) - 1.0) * amplitude;
    }
    else [branch] if (state.type == NFL_FRACTAL_MULTI)
    {
        state.value *= source * amplitude + 1.0;
    }
    else
    {
        [branch] if (state.octave == 0u)
        {
            state.value = source + state.offset;
            state.feedback = state.gain * state.value;
        }
        else
        {
            float signal = (source + state.offset) * amplitude;
            state.value += min(state.feedback, 1.0) * signal;
            state.feedback *= state.gain * signal;
        }
    }
    state.octave++;
}

float NFLFractalFinishRaw(NFLFractalAccumulator state)
{
    float value = state.value;
    [branch] if (state.type == NFL_FRACTAL_BILLOW) value += 0.5;
    return value;
}

float NFLFractalFinishClamped(NFLFractalAccumulator state)
{
    return clamp(NFLFractalFinishRaw(state), -1.0, 1.0);
}

float NFLFractalFbmAmplitude(uint octave, float persistence)
{
    return pow(persistence, (float)octave);
}

float NFLBasisFbm2D(float2 position, uint seed, uint basis, uint interpolation,
    uint octaveCount, float frequency, float lacunarity, float persistence)
{
    float value = 0.0;
    float amplitude = 1.0;
    float amplitudeSum = 0.0;
    float2 octavePosition = position * frequency;
    [loop] for (uint octave = 0u; octave < octaveCount; octave++)
    {
        value += NoiseFlowSampleBasis2D(octavePosition, basis, seed + octave * 300u,
            interpolation, 0u, NOISE_FLOW_CELL_EUCLIDEAN) * amplitude;
        amplitudeSum += amplitude;
        amplitude *= persistence;
        octavePosition *= lacunarity;
    }
    return amplitudeSum > 0.0 ? value / amplitudeSum : 0.0;
}

float NFLBasisFbm3D(float3 position, uint seed, uint basis, uint interpolation,
    uint octaveCount, float frequency, float lacunarity, float persistence)
{
    float value = 0.0;
    float amplitude = 1.0;
    float amplitudeSum = 0.0;
    float3 octavePosition = position * frequency;
    [loop] for (uint octave = 0u; octave < octaveCount; octave++)
    {
        value += NoiseFlowSampleBasis3D(octavePosition, basis, seed + octave * 300u,
            interpolation, 0u, NOISE_FLOW_CELL_EUCLIDEAN) * amplitude;
        amplitudeSum += amplitude;
        amplitude *= persistence;
        octavePosition *= lacunarity;
    }
    return amplitudeSum > 0.0 ? value / amplitudeSum : 0.0;
}

float NFLFractalAccumulatePersistence(float value, float source, uint octave, float persistence)
{
    return value + source * NFLFractalFbmAmplitude(octave, persistence);
}

float NFLFnlFractalBounding(uint octaveCount, float gain)
{
    float amplitude = abs(gain);
    float total = 1.0;
    float octaveAmplitude = amplitude;
    [loop] for (uint octave = 1u; octave < octaveCount; octave++)
    {
        total += octaveAmplitude;
        octaveAmplitude *= amplitude;
    }
    return rcp(total);
}

float NFLRandomize(uint seed, float low, float high)
{
    return lerp(low, high, NoiseFlowHashToSignedFloat(NoiseFlowHash(seed)) * 0.5 + 0.5);
}

float NFLCurveSection(float lowValue, float t0, float t1, float value0, float value1, float control)
{
    [branch] if (control < t0) return lowValue;
    float t = saturate((control - t0) / (t1 - t0));
    t = t * t * t * (t * (t * 6.0 - 15.0) + 10.0);
    return lerp(value0, value1, t);
}

int2 NFLHexTileIndex(float2 position)
{
    const float rise = 0.5;
    const float slope = rise / 0.8660254;
    int x = (int)floor(position.x / 1.732051);
    int y = (int)floor(position.y / 1.5);
    float offsetX = position.x - (float)x * 1.732051;
    float offsetY = position.y - (float)y * 1.5;
    [branch] if (y % 2 == 0)
    {
        [branch] if (offsetY < -slope * offsetX + rise) { x--; y--; }
        else [branch] if (offsetY < slope * offsetX - rise) { y--; }
    }
    else [branch] if (offsetX >= 0.8660254)
    {
        [branch] if (offsetY < -slope * offsetX + rise * 2.0) y--;
    }
    else [branch] if (offsetY < slope * offsetX)
    {
        y--;
    }
    else
    {
        x--;
    }
    return int2(x, y);
}

float2 NFLHexTileCenter(int2 tile)
{
    float stagger = tile.y % 2 != 0 ? 0.8660254 : 0.0;
    return float2((float)tile.x * 1.732051 + stagger + 0.8660254,
        (float)tile.y * 1.5 + 1.0);
}

float NFLHexBump(float2 position)
{
    int2 tile = NFLHexTileIndex(position);
    float2 delta = position - NFLHexTileCenter(tile);
    [branch] if (all(delta == float2(0.0, 0.0))) return 1.0;
    float angle = atan2(delta.y, delta.x);
    float sector = floor(angle * (3.0 / 3.141592653589793));
    float angle0 = sector * (3.141592653589793 / 3.0);
    float angle1 = angle0 + (3.141592653589793 / 3.0);
    float2 axis0 = float2(cos(angle0), sin(angle0));
    float2 axis1 = float2(cos(angle1), sin(angle1));
    float2 projection0 = axis0 * dot(delta, axis0);
    float2 projection1 = axis1 * dot(delta, axis1);
    float distance0 = length(delta - projection0);
    float distance1 = length(delta - projection1);
    return (distance0 < distance1 ? length(projection0) : length(projection1)) /
        0.8660254037844386;
}

float NFLHexTile(float2 position, uint seed)
{
    int2 tile = NFLHexTileIndex(position);
    return (float)(NoiseFlowHash2(tile, seed) & 255u) / 255.0;
}

#endif
