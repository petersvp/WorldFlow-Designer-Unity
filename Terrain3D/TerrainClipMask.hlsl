#ifndef WF_TERRAIN_CLIP_MASK
#define WF_TERRAIN_CLIP_MASK

// TerrainClipMask.Bind packs a bounding box and a variable-length plane list per hull.
StructuredBuffer<float4> _WfHulls;
uint _WfHullCount;
uint _WfInclusive;

bool WfInsideHullUnion(float3 terrainPosition)
{
    uint cursor = 0;
    [loop] for (uint h = 0; h < _WfHullCount; ++h)
    {
        float4 header = _WfHulls[cursor];
        float3 extent = _WfHulls[cursor + 1].xyz;
        uint firstPlane = cursor + 2;
        cursor = firstPlane + (uint)header.w;
        float3 delta = terrainPosition - header.xyz;
        if (any(abs(delta) > extent)) continue;

        bool contained = true;
        [loop] for (uint i = firstPlane; i < cursor; ++i)
        {
            float4 plane = _WfHulls[i];
            if (dot(delta, plane.xyz) > plane.w)
            {
                contained = false;
                break;
            }
        }
        if (contained) return true;
    }
    return false;
}
#endif
