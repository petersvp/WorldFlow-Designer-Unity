#ifndef PIDEV_MARCHING_CUBES_EXACT_INCLUDED
#define PIDEV_MARCHING_CUBES_EXACT_INCLUDED

#include "MarchingCubesCommon.hlsl"

// Exact label-region clipping shared by the Count and Emit kernels.
#define MC_MAX_SURFACE_LABELS 6
#define MC_CLIPPED_POLYGON_CAPACITY 16
#define MC_MIN_TRIANGLE_AREA_SQUARED 1e-20
#define MC_MIN_POLYGON_AREA 1e-14
#define MC_LABEL_WEIGHT_EPSILON_SQUARED 1e-24

struct SurfaceField
{
    uint label;
    float3 weights;
};

void AddFieldWeight(inout SurfaceField fields[MC_MAX_SURFACE_LABELS],
    inout uint fieldCount, uint label, uint corner, float weight)
{
    if (weight <= 0.0) return;
    uint index = 0u;
    [loop]
    while (index < fieldCount)
    {
        if (fields[index].label == label) break;
        ++index;
    }

    // At most six distinct labels can occur: two endpoint labels on each triangle corner.
    if (index == fieldCount)
    {
        fields[index].label = label;
        fields[index].weights = float3(0, 0, 0);
        ++fieldCount;
    }

    float3 cornerWeight = corner == 0u ? float3(weight, 0, 0) :
        corner == 1u ? float3(0, weight, 0) : float3(0, 0, weight);
    fields[index].weights += cornerWeight;
}

void AddBoundarySample(inout SurfaceField fields[MC_MAX_SURFACE_LABELS],
    inout uint fieldCount, uint first, uint second, float fraction, uint corner)
{
    if (first == second)
    {
        AddFieldWeight(fields, fieldCount, first, corner, 1.0);
        return;
    }
    AddFieldWeight(fields, fieldCount, first, corner, 1.0 - fraction);
    AddFieldWeight(fields, fieldCount, second, corner, fraction);
}

uint ClipPolygon(inout float3 polygon[MC_CLIPPED_POLYGON_CAPACITY],
    inout float3 scratch[MC_CLIPPED_POLYGON_CAPACITY], uint count, float3 difference)
{
    uint clippedCount = 0u;
    float3 previous = polygon[count - 1u];
    float previousWeight = dot(previous, difference);
    [loop]
    for (uint i = 0u; i < count; ++i)
    {
        float3 current = polygon[i];
        float currentWeight = dot(current, difference);
        if ((previousWeight < 0.0 && currentWeight > 0.0) ||
            (previousWeight > 0.0 && currentWeight < 0.0))
        {
            float fraction = previousWeight / (previousWeight - currentWeight);
            scratch[clippedCount++] = lerp(previous, current, fraction);
        }
        if (currentWeight >= 0.0) scratch[clippedCount++] = current;
        previous = current;
        previousWeight = currentWeight;
    }
    [loop]
    for (uint i = 0u; i < clippedCount; ++i) polygon[i] = scratch[i];
    return clippedCount;
}

uint ClipToWinner(inout float3 polygon[MC_CLIPPED_POLYGON_CAPACITY],
    inout float3 scratch[MC_CLIPPED_POLYGON_CAPACITY], uint count,
    SurfaceField fields[MC_MAX_SURFACE_LABELS], uint fieldCount, uint winnerIndex)
{
    SurfaceField winner = fields[winnerIndex];
    [loop]
    for (uint rival = 0u; rival < fieldCount; ++rival)
    {
        if (rival == winnerIndex) continue;
        float3 difference = winner.weights - fields[rival].weights;
        if (dot(difference, difference) < MC_LABEL_WEIGHT_EPSILON_SQUARED)
        {
            if (winner.label > fields[rival].label) return 0u;
            continue;
        }

        count = ClipPolygon(polygon, scratch, count, difference);
        if (count < 3u) return 0u;
    }
    return count;
}

float PolygonArea(float3 polygon[MC_CLIPPED_POLYGON_CAPACITY], uint count)
{
    float area = 0.0;
    [loop]
    for (uint i = 0u; i < count; ++i)
    {
        float3 current = polygon[i];
        float3 next = polygon[(i + 1u) % count];
        area += current.x * next.y - next.x * current.y;
    }
    return area * 0.5;
}

bool HasTriangleArea(Vertex a, Vertex b, Vertex c)
{
    float3 crossValue = cross(b.position - a.position, c.position - a.position);
    return dot(crossValue, crossValue) > MC_MIN_TRIANGLE_AREA_SQUARED;
}

uint InterpolateColor3(uint first, uint second, uint third, float3 weights)
{
    uint packed = 0u;
    [unroll]
    for (uint channel = 0u; channel < GPU_COLOR_CHANNEL_COUNT; ++channel)
    {
        uint shift = channel * GPU_COLOR_CHANNEL_BITS;
        float value = (float)((first >> shift) & GPU_COLOR_CHANNEL_MASK) * weights.x +
            (float)((second >> shift) & GPU_COLOR_CHANNEL_MASK) * weights.y +
            (float)((third >> shift) & GPU_COLOR_CHANNEL_MASK) * weights.z;
        packed |= (uint)round(clamp(value, 0.0, (float)GPU_COLOR_CHANNEL_MASK)) << shift;
    }
    return packed;
}

Vertex InterpolateSurfaceVertex(Vertex a, Vertex b, Vertex c, float3 weights,
    uint materialLabel, uint colorLabel, uint triangleMaterial, uint triangleColor)
{
    Vertex result;
    result.position = a.position * weights.x + b.position * weights.y + c.position * weights.z;
    float3 normal = a.normal * weights.x + b.normal * weights.y + c.normal * weights.z;
    result.normal = dot(normal, normal) > MC_NORMAL_EPSILON_SQUARED
        ? normalize(normal) : float3(0, 1, 0);
    result.material = _MaterialBoundaryMode == BOUNDARY_MODE_EXACT ? materialLabel : triangleMaterial;
    if (_ColorBoundaryMode == BOUNDARY_MODE_EXACT)
        result.color = colorLabel;
    else if (_ColorBoundaryMode == BOUNDARY_MODE_NONE)
        result.color = InterpolateColor3(a.color, b.color, c.color, weights);
    else
        result.color = triangleColor;
    return result;
}

// Count and Emit share this path so the count pass reserves exactly what Emit writes.
void ResolveTriangleLabels(inout Vertex a, inout Vertex b, inout Vertex c,
    uint cubeMaterial, uint cubeColor, out uint triangleMaterial, out uint triangleColor)
{
    triangleMaterial = _MaterialBoundaryMode == BOUNDARY_MODE_CUBIC ? cubeMaterial :
        a.material == b.material || a.material == c.material ? a.material :
        b.material == c.material ? b.material : min(a.material, min(b.material, c.material));
    triangleColor = _ColorBoundaryMode == BOUNDARY_MODE_CUBIC ? cubeColor :
        a.color == b.color || a.color == c.color ? a.color :
        b.color == c.color ? b.color : min(a.color, min(b.color, c.color));
    a.material = triangleMaterial;
    b.material = triangleMaterial;
    c.material = triangleMaterial;
    if (_ColorBoundaryMode != BOUNDARY_MODE_NONE)
    {
        a.color = triangleColor;
        b.color = triangleColor;
        c.color = triangleColor;
    }
}

void WriteOutputTriangle(Vertex a, Vertex b, Vertex c)
{
    OutputTriangle outputTriangle;
    outputTriangle.a = a;
    outputTriangle.b = b;
    outputTriangle.c = c;
    uint outputIndex;
    InterlockedAdd(_TriangleCount[0], 1u, outputIndex);
    _Triangles[outputIndex] = outputTriangle;
}

void WriteSimpleSurfaceTriangle(Vertex a, Vertex b, Vertex c, uint cubeMaterial, uint cubeColor)
{
    uint triangleMaterial, triangleColor;
    ResolveTriangleLabels(a, b, c, cubeMaterial, cubeColor, triangleMaterial, triangleColor);
    WriteOutputTriangle(a, b, c);
}

uint ProcessExactSurfaceTriangle(Vertex a, Vertex b, Vertex c,
    BoundarySample sampleA, BoundarySample sampleB, BoundarySample sampleC,
    uint cubeMaterial, uint cubeColor, bool writeOutput)
{
    uint triangleMaterial, triangleColor;
    ResolveTriangleLabels(a, b, c, cubeMaterial, cubeColor, triangleMaterial, triangleColor);

    bool exactMaterial = _MaterialBoundaryMode == BOUNDARY_MODE_EXACT;
    bool exactColor = _ColorBoundaryMode == BOUNDARY_MODE_EXACT;
    SurfaceField materials[MC_MAX_SURFACE_LABELS];
    SurfaceField colors[MC_MAX_SURFACE_LABELS];
    uint materialCount = 0u;
    uint colorCount = 0u;
    [unroll]
    for (uint field = 0u; field < MC_MAX_SURFACE_LABELS; ++field)
    {
        materials[field].label = 0u;
        materials[field].weights = float3(0, 0, 0);
        colors[field].label = 0u;
        colors[field].weights = float3(0, 0, 0);
    }
    if (exactMaterial)
    {
        AddBoundarySample(materials, materialCount,
            sampleA.firstMaterial, sampleA.secondMaterial, sampleA.fraction, 0u);
        AddBoundarySample(materials, materialCount,
            sampleB.firstMaterial, sampleB.secondMaterial, sampleB.fraction, 1u);
        AddBoundarySample(materials, materialCount,
            sampleC.firstMaterial, sampleC.secondMaterial, sampleC.fraction, 2u);
    }
    else
    {
        materials[0].label = triangleMaterial;
        materials[0].weights = float3(1, 1, 1);
        materialCount = 1u;
    }
    if (exactColor)
    {
        AddBoundarySample(colors, colorCount,
            sampleA.firstColor, sampleA.secondColor, sampleA.fraction, 0u);
        AddBoundarySample(colors, colorCount,
            sampleB.firstColor, sampleB.secondColor, sampleB.fraction, 1u);
        AddBoundarySample(colors, colorCount,
            sampleC.firstColor, sampleC.secondColor, sampleC.fraction, 2u);
    }
    else
    {
        colors[0].label = triangleColor;
        colors[0].weights = float3(1, 1, 1);
        colorCount = 1u;
    }

    float3 materialPolygon[MC_CLIPPED_POLYGON_CAPACITY];
    float3 region[MC_CLIPPED_POLYGON_CAPACITY];
    float3 scratch[MC_CLIPPED_POLYGON_CAPACITY];
    // Barycentric coordinates: (1,0,0), (0,1,0), (0,0,1) are the original triangle corners.
    uint outputCount = 0u;
    [loop]
    for (uint material = 0u; material < materialCount; ++material)
    {
        materialPolygon[0] = float3(1, 0, 0);
        materialPolygon[1] = float3(0, 1, 0);
        materialPolygon[2] = float3(0, 0, 1);
        uint materialSize = ClipToWinner(materialPolygon, scratch, 3u,
            materials, materialCount, material);
        if (materialSize < 3u) continue;

        [loop]
        for (uint color = 0u; color < colorCount; ++color)
        {
            [loop]
            for (uint corner = 0u; corner < materialSize; ++corner)
                region[corner] = materialPolygon[corner];
            uint colorSize = ClipToWinner(region, scratch, materialSize,
                colors, colorCount, color);
            if (colorSize < 3u || abs(PolygonArea(region, colorSize)) < MC_MIN_POLYGON_AREA) continue;

            Vertex first = InterpolateSurfaceVertex(a, b, c, region[0],
                materials[material].label, colors[color].label, triangleMaterial, triangleColor);
            [loop]
            for (uint vertex = 1u; vertex + 1u < colorSize; ++vertex)
            {
                Vertex second = InterpolateSurfaceVertex(a, b, c, region[vertex],
                    materials[material].label, colors[color].label, triangleMaterial, triangleColor);
                Vertex third = InterpolateSurfaceVertex(a, b, c, region[vertex + 1u],
                    materials[material].label, colors[color].label, triangleMaterial, triangleColor);
                if (!HasTriangleArea(first, second, third)) continue;
                if (writeOutput)
                    WriteOutputTriangle(first, second, third);
                ++outputCount;
            }
        }
    }
    return outputCount;
}

#endif
