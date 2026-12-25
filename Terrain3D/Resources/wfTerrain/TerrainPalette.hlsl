void BlendPalette(inout Vertex v, float4 map, float coverage, float4 layerIds, uint redBlend, uint fixedWeights, float opacity)
{
    float4 incoming = redBlend != 0 ? float4(1-saturate(map.r), saturate(map.r), 0, 0) : max(map,0);
    float sum = dot(incoming, float4(1,1,1,1));
    if (sum <= 0 || coverage <= 0) return;
    float alpha = saturate(opacity * coverage);
    incoming *= alpha / sum;
    v.weights *= 1-alpha;
    if (fixedWeights != 0)
    {
        [unroll] for (int k=0; k<4; ++k)
            v.weights[k] += dot(incoming, float4(layerIds == k));
    }
    else
    {
        // Combine repeated IDs before truncating. Ascending ID order breaks ties.
        float4 w = 0, ids = 0;
        [loop] for (int id=0; id<16; ++id)
        {
            float value = WeightOf(v,id) + dot(incoming,float4(layerIds == id));
            float key = id;
            [unroll] for (int j=0; j<4; ++j)
            {
                if (value > w[j] || (value == w[j] && key < ids[j]))
                {
                    float old = w[j], prior = ids[j];
                    w[j] = value; ids[j] = key;
                    value = old; key = prior;
                }
            }
        }
        v.weights = w / dot(w,float4(1,1,1,1));
        v.ids = ids;
    }
}
