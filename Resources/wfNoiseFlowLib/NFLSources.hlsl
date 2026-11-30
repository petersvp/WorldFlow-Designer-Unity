#ifndef NFL_SOURCES_INCLUDED
#define NFL_SOURCES_INCLUDED

#define NOISE_FLOW_BASIS_VALUE 0u
#define NOISE_FLOW_BASIS_GRADIENT 1u
#define NOISE_FLOW_BASIS_SIMPLEX 2u
#define NOISE_FLOW_BASIS_GRADVAL 3u
#define NOISE_FLOW_BASIS_WHITE 4u
#define NOISE_FLOW_BASIS_CELLULAR 5u

#define NOISE_FLOW_CELL_EUCLIDEAN 0u
#define NOISE_FLOW_CELL_MANHATTAN 1u
#define NOISE_FLOW_CELL_LEAST_AXIS 2u
#define NOISE_FLOW_CELL_GREATEST_AXIS 3u

#define NOISE_FLOW_INTERP_NONE 0u
#define NOISE_FLOW_INTERP_LINEAR 1u
#define NOISE_FLOW_INTERP_CUBIC 2u
#define NOISE_FLOW_INTERP_QUINTIC 3u

#define NOISE_FLOW_HASH_X 0x8da6b343u
#define NOISE_FLOW_HASH_Y 0xd8163841u
#define NOISE_FLOW_HASH_Z 0xcb1ab31fu
#define NOISE_FLOW_HASH_SEED 0x9e3779b9u
#define NOISE_FLOW_HASH_MIX 0x7feb352du
#define NOISE_FLOW_HASH_MIX2 0x846ca68bu
#define NOISE_FLOW_GRADIENT_DIAGONAL 0.70710678118

uint NoiseFlowHash(uint value)
{
    value ^= value >> 16;
    value *= NOISE_FLOW_HASH_MIX;
    value ^= value >> 15;
    value *= NOISE_FLOW_HASH_MIX2;
    value ^= value >> 16;
    return value;
}

uint NoiseFlowHash2(int2 cell, uint seed)
{
    return NoiseFlowHash(asuint(cell.x) * NOISE_FLOW_HASH_X ^
        asuint(cell.y) * NOISE_FLOW_HASH_Y ^ seed * NOISE_FLOW_HASH_SEED);
}

uint NoiseFlowHash3(int3 cell, uint seed)
{
    return NoiseFlowHash(asuint(cell.x) * NOISE_FLOW_HASH_X ^
        asuint(cell.y) * NOISE_FLOW_HASH_Y ^
        asuint(cell.z) * NOISE_FLOW_HASH_Z ^
        seed * NOISE_FLOW_HASH_SEED);
}

float NoiseFlowHashToSignedFloat(uint hash)
{
    return (float)(hash >> 8) * (2.0 / 16777215.0) - 1.0;
}

float NoiseFlowHashToUnitFloat(uint hash)
{
    return (float)(hash >> 8) * (1.0 / 16777215.0);
}

float NoiseFlowHash2ToValue(int2 cell, uint seed)
{
    return NoiseFlowHashToSignedFloat(NoiseFlowHash2(cell, seed));
}

float NoiseFlowHash3ToValue(int3 cell, uint seed)
{
    return NoiseFlowHashToSignedFloat(NoiseFlowHash3(cell, seed));
}

float NoiseFlowInterpolate(float value, uint interpolation)
{
    [branch] if (interpolation == NOISE_FLOW_INTERP_NONE) return 0.0;
    [branch] if (interpolation == NOISE_FLOW_INTERP_LINEAR) return value;
    [branch] if (interpolation == NOISE_FLOW_INTERP_CUBIC) return value * value * (3.0 - 2.0 * value);
    return value * value * value * (value * (value * 6.0 - 15.0) + 10.0);
}

float NoiseFlowGradientDot2(int2 cell, float2 offset, uint seed)
{
    uint h = NoiseFlowHash2(cell, seed) % 8u;
    float2 gradient;
    [branch] if (h == 0u) gradient = float2(1.0, 0.0);
    else [branch] if (h == 1u) gradient = float2(-1.0, 0.0);
    else [branch] if (h == 2u) gradient = float2(0.0, 1.0);
    else [branch] if (h == 3u) gradient = float2(0.0, -1.0);
    else [branch] if (h == 4u) gradient = float2(NOISE_FLOW_GRADIENT_DIAGONAL, NOISE_FLOW_GRADIENT_DIAGONAL);
    else [branch] if (h == 5u) gradient = float2(-NOISE_FLOW_GRADIENT_DIAGONAL, NOISE_FLOW_GRADIENT_DIAGONAL);
    else [branch] if (h == 6u) gradient = float2(NOISE_FLOW_GRADIENT_DIAGONAL, -NOISE_FLOW_GRADIENT_DIAGONAL);
    else gradient = float2(-NOISE_FLOW_GRADIENT_DIAGONAL, -NOISE_FLOW_GRADIENT_DIAGONAL);
    return dot(gradient, offset);
}

float NoiseFlowGradientDot3(int3 cell, float3 offset, uint seed)
{
    uint h = NoiseFlowHash3(cell, seed) % 12u;
    float3 gradient;
    [branch] if (h == 0u) gradient = float3(1.0, 1.0, 0.0);
    else [branch] if (h == 1u) gradient = float3(-1.0, 1.0, 0.0);
    else [branch] if (h == 2u) gradient = float3(1.0, -1.0, 0.0);
    else [branch] if (h == 3u) gradient = float3(-1.0, -1.0, 0.0);
    else [branch] if (h == 4u) gradient = float3(1.0, 0.0, 1.0);
    else [branch] if (h == 5u) gradient = float3(-1.0, 0.0, 1.0);
    else [branch] if (h == 6u) gradient = float3(1.0, 0.0, -1.0);
    else [branch] if (h == 7u) gradient = float3(-1.0, 0.0, -1.0);
    else [branch] if (h == 8u) gradient = float3(0.0, 1.0, 1.0);
    else [branch] if (h == 9u) gradient = float3(0.0, -1.0, 1.0);
    else [branch] if (h == 10u) gradient = float3(0.0, 1.0, -1.0);
    else gradient = float3(0.0, -1.0, -1.0);
    return dot(gradient * NOISE_FLOW_GRADIENT_DIAGONAL, offset);
}

float NoiseFlowValue2D(float2 position, uint seed, uint interpolation)
{
    int2 cell = (int2)floor(position);
    float2 local = position - (float2)cell;
    float2 blend = float2(
        NoiseFlowInterpolate(local.x, interpolation),
        NoiseFlowInterpolate(local.y, interpolation));
    float a = NoiseFlowHash2ToValue(cell, seed);
    float b = NoiseFlowHash2ToValue(cell + int2(1, 0), seed);
    float c = NoiseFlowHash2ToValue(cell + int2(0, 1), seed);
    float d = NoiseFlowHash2ToValue(cell + int2(1, 1), seed);
    return lerp(lerp(a, b, blend.x), lerp(c, d, blend.x), blend.y);
}

float NoiseFlowValue3D(float3 position, uint seed, uint interpolation)
{
    int3 cell = (int3)floor(position);
    float3 local = position - (float3)cell;
    float3 blend = float3(
        NoiseFlowInterpolate(local.x, interpolation),
        NoiseFlowInterpolate(local.y, interpolation),
        NoiseFlowInterpolate(local.z, interpolation));
    float c000 = NoiseFlowHash3ToValue(cell, seed);
    float c100 = NoiseFlowHash3ToValue(cell + int3(1, 0, 0), seed);
    float c010 = NoiseFlowHash3ToValue(cell + int3(0, 1, 0), seed);
    float c110 = NoiseFlowHash3ToValue(cell + int3(1, 1, 0), seed);
    float c001 = NoiseFlowHash3ToValue(cell + int3(0, 0, 1), seed);
    float c101 = NoiseFlowHash3ToValue(cell + int3(1, 0, 1), seed);
    float c011 = NoiseFlowHash3ToValue(cell + int3(0, 1, 1), seed);
    float c111 = NoiseFlowHash3ToValue(cell + int3(1, 1, 1), seed);
    float lower = lerp(lerp(c000, c100, blend.x), lerp(c010, c110, blend.x), blend.y);
    float upper = lerp(lerp(c001, c101, blend.x), lerp(c011, c111, blend.x), blend.y);
    return lerp(lower, upper, blend.z);
}

float NoiseFlowGradient2D(float2 position, uint seed, uint interpolation)
{
    int2 cell = (int2)floor(position);
    float2 local = position - (float2)cell;
    float2 blend = float2(
        NoiseFlowInterpolate(local.x, interpolation),
        NoiseFlowInterpolate(local.y, interpolation));
    float a = NoiseFlowGradientDot2(cell, local, seed);
    float b = NoiseFlowGradientDot2(cell + int2(1, 0), local - float2(1, 0), seed);
    float c = NoiseFlowGradientDot2(cell + int2(0, 1), local - float2(0, 1), seed);
    float d = NoiseFlowGradientDot2(cell + int2(1, 1), local - float2(1, 1), seed);
    return lerp(lerp(a, b, blend.x), lerp(c, d, blend.x), blend.y);
}

float NoiseFlowGradient3D(float3 position, uint seed, uint interpolation)
{
    int3 cell = (int3)floor(position);
    float3 local = position - (float3)cell;
    float3 blend = float3(
        NoiseFlowInterpolate(local.x, interpolation),
        NoiseFlowInterpolate(local.y, interpolation),
        NoiseFlowInterpolate(local.z, interpolation));
    float c000 = NoiseFlowGradientDot3(cell, local, seed);
    float c100 = NoiseFlowGradientDot3(cell + int3(1, 0, 0), local - float3(1, 0, 0), seed);
    float c010 = NoiseFlowGradientDot3(cell + int3(0, 1, 0), local - float3(0, 1, 0), seed);
    float c110 = NoiseFlowGradientDot3(cell + int3(1, 1, 0), local - float3(1, 1, 0), seed);
    float c001 = NoiseFlowGradientDot3(cell + int3(0, 0, 1), local - float3(0, 0, 1), seed);
    float c101 = NoiseFlowGradientDot3(cell + int3(1, 0, 1), local - float3(1, 0, 1), seed);
    float c011 = NoiseFlowGradientDot3(cell + int3(0, 1, 1), local - float3(0, 1, 1), seed);
    float c111 = NoiseFlowGradientDot3(cell + int3(1, 1, 1), local - float3(1, 1, 1), seed);
    float lower = lerp(lerp(c000, c100, blend.x), lerp(c010, c110, blend.x), blend.y);
    float upper = lerp(lerp(c001, c101, blend.x), lerp(c011, c111, blend.x), blend.y);
    return lerp(lower, upper, blend.z);
}

float NoiseFlowGradval2D(float2 position, uint seed, uint interpolation)
{
    return NoiseFlowValue2D(position, seed, interpolation) +
        NoiseFlowGradient2D(position, seed, interpolation);
}

float NoiseFlowGradval3D(float3 position, uint seed, uint interpolation)
{
    return NoiseFlowValue3D(position, seed, interpolation) +
        NoiseFlowGradient3D(position, seed, interpolation);
}

float NoiseFlowWhite2D(float2 position, uint seed)
{
    return NoiseFlowHash2ToValue((int2)floor(position), seed);
}

float NoiseFlowWhite3D(float3 position, uint seed)
{
    return NoiseFlowHash3ToValue((int3)floor(position), seed);
}

float NoiseFlowSimplex2D(float2 position, uint seed)
{
    const float skew = 0.3660254037844386;
    const float unskew = 0.2113248654051871;
    float skewed = (position.x + position.y) * skew;
    int2 cell = (int2)floor(position + skewed);
    float unskewed = (cell.x + cell.y) * unskew;
    float2 local0 = position - ((float2)cell - unskewed);
    int2 step1 = local0.x > local0.y ? int2(1, 0) : int2(0, 1);
    float2 local1 = local0 - (float2)step1 + unskew;
    float2 local2 = local0 - 1.0 + 2.0 * unskew;

    float a = max(0.5 - dot(local0, local0), 0.0);
    float b = max(0.5 - dot(local1, local1), 0.0);
    float c = max(0.5 - dot(local2, local2), 0.0);
    a *= a; b *= b; c *= c;
    return 70.0 * (a * a * NoiseFlowGradientDot2(cell, local0, seed) +
        b * b * NoiseFlowGradientDot2(cell + step1, local1, seed) +
        c * c * NoiseFlowGradientDot2(cell + 1, local2, seed));
}

float NoiseFlowSimplex3D(float3 position, uint seed)
{
    const float unskew = 1.0 / 6.0;
    const float skew = 1.0 / 3.0;
    float skewed = (position.x + position.y + position.z) * skew;
    int3 cell = (int3)floor(position + skewed);
    float unskewed = (cell.x + cell.y + cell.z) * unskew;
    float3 local0 = position - ((float3)cell - unskewed);

    int3 step1, step2;
    [branch] if (local0.x >= local0.y)
    {
        [branch] if (local0.y >= local0.z) { step1 = int3(1, 0, 0); step2 = int3(1, 1, 0); }
        else [branch] if (local0.x >= local0.z) { step1 = int3(1, 0, 0); step2 = int3(1, 0, 1); }
        else { step1 = int3(0, 0, 1); step2 = int3(1, 0, 1); }
    }
    else
    {
        [branch] if (local0.y < local0.z) { step1 = int3(0, 0, 1); step2 = int3(0, 1, 1); }
        else [branch] if (local0.x < local0.z) { step1 = int3(0, 1, 0); step2 = int3(0, 1, 1); }
        else { step1 = int3(0, 1, 0); step2 = int3(1, 1, 0); }
    }

    float3 local1 = local0 - (float3)step1 + unskew;
    float3 local2 = local0 - (float3)step2 + 2.0 * unskew;
    float3 local3 = local0 - 1.0 + 3.0 * unskew;
    float a = max(0.6 - dot(local0, local0), 0.0);
    float b = max(0.6 - dot(local1, local1), 0.0);
    float c = max(0.6 - dot(local2, local2), 0.0);
    float d = max(0.6 - dot(local3, local3), 0.0);
    a *= a; b *= b; c *= c; d *= d;
    return 32.0 * (a * a * NoiseFlowGradientDot3(cell, local0, seed) +
        b * b * NoiseFlowGradientDot3(cell + step1, local1, seed) +
        c * c * NoiseFlowGradientDot3(cell + step2, local2, seed) +
        d * d * NoiseFlowGradientDot3(cell + 1, local3, seed));
}

float NoiseFlowCellularDistance2D(float2 delta, uint distanceFunction)
{
    delta = abs(delta);
    [branch] if (distanceFunction == NOISE_FLOW_CELL_MANHATTAN) return delta.x + delta.y;
    [branch] if (distanceFunction == NOISE_FLOW_CELL_LEAST_AXIS) return min(delta.x, delta.y);
    [branch] if (distanceFunction == NOISE_FLOW_CELL_GREATEST_AXIS) return max(delta.x, delta.y);
    return length(delta);
}

float NoiseFlowCellularDistance3D(float3 delta, uint distanceFunction)
{
    delta = abs(delta);
    [branch] if (distanceFunction == NOISE_FLOW_CELL_MANHATTAN) return delta.x + delta.y + delta.z;
    [branch] if (distanceFunction == NOISE_FLOW_CELL_LEAST_AXIS) return min(delta.x, min(delta.y, delta.z));
    [branch] if (distanceFunction == NOISE_FLOW_CELL_GREATEST_AXIS) return max(delta.x, max(delta.y, delta.z));
    return length(delta);
}

void NoiseFlowInsertCellular(float distance, float displacement,
    inout float4 distances, inout float4 displacements)
{
    [branch] if (distance < distances.x)
    {
        distances = float4(distance, distances.xyz);
        displacements = float4(displacement, displacements.xyz);
    }
    else [branch] if (distance < distances.y)
    {
        distances.yzw = float3(distance, distances.yz);
        displacements.yzw = float3(displacement, displacements.yz);
    }
    else [branch] if (distance < distances.z)
    {
        distances.zw = float2(distance, distances.z);
        displacements.zw = float2(displacement, displacements.z);
    }
    else [branch] if (distance < distances.w)
    {
        distances.w = distance;
        displacements.w = displacement;
    }
}

float NoiseFlowCellular2D(float2 position, uint seed, uint distanceFunction,
    float4 featureWeights, float4 displacementWeights)
{
    int2 baseCell = (int2)floor(position);
    float4 distances = 3.402823466e+38;
    float4 displacements = 0.0;
    [loop] for (int y = -1; y <= 1; y++)
    {
        [loop] for (int x = -1; x <= 1; x++)
        {
            int2 cell = baseCell + int2(x, y);
            uint hash = NoiseFlowHash2(cell, seed);
            float2 randomPoint = float2(
                NoiseFlowHashToUnitFloat(hash),
                NoiseFlowHashToUnitFloat(NoiseFlowHash(hash ^ NOISE_FLOW_HASH_SEED)));
            float2 delta = (float2)cell + randomPoint - position;
            float displacement = NoiseFlowHashToSignedFloat(hash);
            NoiseFlowInsertCellular(
                NoiseFlowCellularDistance2D(delta, distanceFunction),
                displacement, distances, displacements);
        }
    }
    return dot(distances, featureWeights) + dot(displacements, displacementWeights);
}

float NoiseFlowCellular3D(float3 position, uint seed, uint distanceFunction,
    float4 featureWeights, float4 displacementWeights)
{
    int3 baseCell = (int3)floor(position);
    float4 distances = 3.402823466e+38;
    float4 displacements = 0.0;
    [loop] for (int z = -1; z <= 1; z++)
    {
        [loop] for (int y = -1; y <= 1; y++)
        {
            [loop] for (int x = -1; x <= 1; x++)
            {
                int3 cell = baseCell + int3(x, y, z);
                uint hash = NoiseFlowHash3(cell, seed);
                float3 randomPoint = float3(
                    NoiseFlowHashToUnitFloat(hash),
                    NoiseFlowHashToUnitFloat(NoiseFlowHash(hash ^ NOISE_FLOW_HASH_SEED)),
                    NoiseFlowHashToUnitFloat(NoiseFlowHash(hash ^ NOISE_FLOW_HASH_Z)));
                float3 delta = (float3)cell + randomPoint - position;
                float displacement = NoiseFlowHashToSignedFloat(hash);
                NoiseFlowInsertCellular(
                    NoiseFlowCellularDistance3D(delta, distanceFunction),
                    displacement, distances, displacements);
            }
        }
    }
    return dot(distances, featureWeights) + dot(displacements, displacementWeights);
}

float NoiseFlowSampleBasis2D(float2 position, uint basis, uint seed, uint interpolation,
    uint cellularMode, uint distanceFunction)
{
    [branch] if (basis == NOISE_FLOW_BASIS_VALUE) return NoiseFlowValue2D(position, seed, interpolation);
    [branch] if (basis == NOISE_FLOW_BASIS_GRADIENT) return NoiseFlowGradient2D(position, seed, interpolation);
    [branch] if (basis == NOISE_FLOW_BASIS_GRADVAL) return NoiseFlowGradval2D(position, seed, interpolation);
    [branch] if (basis == NOISE_FLOW_BASIS_SIMPLEX) return NoiseFlowSimplex2D(position, seed);
    [branch] if (basis == NOISE_FLOW_BASIS_CELLULAR)
    {
        float4 featureWeights = cellularMode == 0u ? float4(1.0, 0.0, 0.0, 0.0) :
            cellularMode == 2u ? float4(-1.0, 1.0, 0.0, 0.0) : 0.0;
        float4 displacementWeights = cellularMode == 1u ? float4(1.0, 0.0, 0.0, 0.0) : 0.0;
        float cellularValue = NoiseFlowCellular2D(position, seed, distanceFunction,
            featureWeights, displacementWeights);
        [branch] if (cellularMode == 0u) return 1.0 - cellularValue * 2.0;
        return cellularMode == 1u ? cellularValue : cellularValue * 2.0 - 1.0;
    }
    return NoiseFlowWhite2D(position, seed);
}

float NoiseFlowSampleBasis3D(float3 position, uint basis, uint seed, uint interpolation,
    uint cellularMode, uint distanceFunction)
{
    [branch] if (basis == NOISE_FLOW_BASIS_VALUE) return NoiseFlowValue3D(position, seed, interpolation);
    [branch] if (basis == NOISE_FLOW_BASIS_GRADIENT) return NoiseFlowGradient3D(position, seed, interpolation);
    [branch] if (basis == NOISE_FLOW_BASIS_GRADVAL) return NoiseFlowGradval3D(position, seed, interpolation);
    [branch] if (basis == NOISE_FLOW_BASIS_SIMPLEX) return NoiseFlowSimplex3D(position, seed);
    [branch] if (basis == NOISE_FLOW_BASIS_CELLULAR)
    {
        float4 featureWeights = cellularMode == 0u ? float4(1.0, 0.0, 0.0, 0.0) :
            cellularMode == 2u ? float4(-1.0, 1.0, 0.0, 0.0) : 0.0;
        float4 displacementWeights = cellularMode == 1u ? float4(1.0, 0.0, 0.0, 0.0) : 0.0;
        float cellularValue = NoiseFlowCellular3D(position, seed, distanceFunction,
            featureWeights, displacementWeights);
        [branch] if (cellularMode == 0u) return 1.0 - cellularValue * 2.0;
        return cellularMode == 1u ? cellularValue : cellularValue * 2.0 - 1.0;
    }
    return NoiseFlowWhite3D(position, seed);
}

#endif
