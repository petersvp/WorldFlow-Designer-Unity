#ifndef WF_HEIGHTFIELD_VERTEX
#define WF_HEIGHTFIELD_VERTEX

// Matches TerrainMesher.Vertex for all heightfield and density outputs.
struct Vertex
{
    float4 position, normal, tangent, uv;
    float4 weights, ids;
};

float WeightOf(Vertex v, float id)
{
    return dot(v.weights, float4(v.ids == id));
}

float BiomeDeviation(Vertex a, Vertex b, Vertex actual, float t)
{
    float error = 0;
    [unroll] for (int i=0; i<4; ++i)
    {
        float key = actual.ids[i];
        error = max(error, abs(WeightOf(actual,key) - lerp(WeightOf(a,key), WeightOf(b,key), t)));
        key = a.ids[i];
        error = max(error, abs(WeightOf(actual,key) - lerp(WeightOf(a,key), WeightOf(b,key), t)));
        key = b.ids[i];
        error = max(error, abs(WeightOf(actual,key) - lerp(WeightOf(a,key), WeightOf(b,key), t)));
    }
    return error;
}

#endif
