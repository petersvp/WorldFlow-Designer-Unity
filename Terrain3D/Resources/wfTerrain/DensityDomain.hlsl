// Clip before counting and emitting so both baked and resident geometry
// terminate on the same six planes, independently of optional hull masks.
uint _ClipVolume;
float3 _VolumeMin, _VolumeMax;
#define DOMAIN_CORNERS 9 // initial triangle plus one corner per plane

struct DomainCorner
{
    float3 pos;
    float3 bary;
};

Vertex DomainVertex(DomainCorner corner, Vertex a, Vertex b, Vertex c)
{
    float3 w = corner.bary;
    Vertex v = a;
    v.position.xyz = clamp(corner.pos,_VolumeMin,_VolumeMax);
    if (_EdgeTags!=0) v.position.w = w.x>=max(w.y,w.z) ? a.position.w : w.y>=w.z ? b.position.w : c.position.w;
    v.normal = a.normal*w.x+b.normal*w.y+c.normal*w.z;
    v.tangent = a.tangent*w.x+b.tangent*w.y+c.tangent*w.z;
    v.uv = a.uv*w.x+b.uv*w.y+c.uv*w.z;
    v.uv.xy = v.position.xz;
    if (_FixedWeights != 0) v.weights = a.weights*w.x+b.weights*w.y+c.weights*w.z;
    else
    {
        if (w.y>0) BlendPalette(v,b.weights,1,b.ids,0,0,w.y/(w.x+w.y));
        if (w.z>0) BlendPalette(v,c.weights,1,c.ids,0,0,w.z);
    }
    return v;
}

void OutputSurface(Block block, Vertex a, Vertex b, Vertex c)
{
    float3 low = min(a.position.xyz,min(b.position.xyz,c.position.xyz));
    float3 high = max(a.position.xyz,max(b.position.xyz,c.position.xyz));
    if (_ClipVolume == 0 || (all(low >= _VolumeMin) && all(high <= _VolumeMax)))
    {
        WriteSurface(block,a,b,c);
        return;
    }
    if (any(high < _VolumeMin) || any(low > _VolumeMax)) return;

    DomainCorner poly[DOMAIN_CORNERS], scratch[DOMAIN_CORNERS];
    poly[0].pos = a.position.xyz; poly[0].bary = float3(1,0,0);
    poly[1].pos = b.position.xyz; poly[1].bary = float3(0,1,0);
    poly[2].pos = c.position.xyz; poly[2].bary = float3(0,0,1);
    uint count = 3;
    [loop] for (uint plane=0; plane<6; ++plane)
    {
        uint axis = plane/2;
        bool upper = (plane&1) != 0;
        float limit = upper ? _VolumeMax[axis] : _VolumeMin[axis];
        if (upper ? high[axis]<=limit : low[axis]>=limit) continue;
        float signDir = upper ? 1 : -1;
        DomainCorner prev = poly[count-1];
        float start = (prev.pos[axis]-limit)*signDir;
        uint used = 0;
        [loop] for (uint i=0; i<count; ++i)
        {
            DomainCorner next = poly[i];
            float end = (next.pos[axis]-limit)*signDir;
            if ((start<0 && end>0) || (start>0 && end<0))
            {
                // Canonical inside-to-outside order keeps shared edges identical.
                float t = start<0 ? start/(start-end) : end/(end-start);
                DomainCorner cut;
                cut.pos = start<0 ? lerp(prev.pos,next.pos,t) : lerp(next.pos,prev.pos,t);
                cut.bary = start<0 ? lerp(prev.bary,next.bary,t) : lerp(next.bary,prev.bary,t);
                if (axis==0) cut.pos.x = limit;
                else if (axis==1) cut.pos.y = limit;
                else cut.pos.z = limit;
                scratch[used++] = cut;
            }
            if (end<=0) scratch[used++] = next;
            prev = next;
            start = end;
        }
        if (used<3) return;
        count = used;
        [loop] for (uint j=0; j<count; ++j) poly[j] = scratch[j];
    }
    Vertex first = DomainVertex(poly[0],a,b,c);
    Vertex second = DomainVertex(poly[1],a,b,c);
    [loop] for (uint k=2; k<count; ++k)
    {
        Vertex third = DomainVertex(poly[k],a,b,c);
        float3 area = cross(second.position.xyz-first.position.xyz,third.position.xyz-first.position.xyz);
        if (dot(area,area)>0) WriteSurface(block,first,second,third);
        second = third;
    }
}
