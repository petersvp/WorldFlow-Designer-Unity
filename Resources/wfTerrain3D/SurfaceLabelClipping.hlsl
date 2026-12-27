// Shared barycentric winner clipping. The caller sizes the arrays for its label inputs.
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
