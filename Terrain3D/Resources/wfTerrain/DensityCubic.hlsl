// Connected-column projection from GPU MCTest. Use the primal lattice for
// dual surfaces too. Transvoxel indexes corners in XYZ bit order.
StructuredBuffer<uint> _Primal;

Field ColumnSample(int3 p)
{
    if (_DualPass == 0) return ReadField(Address(p));
    uint i = Address(p)*_FieldWords;
    Field f = (Field)0;
    f.pointValue.w = asfloat(_Primal[i]);
    f.tint = 0xffffffu;
    if (_AttributeWords>1) f.tint = _Primal[i+1]&0xffffffu;
    if (_AttributeWords>2)
    {
        f.ids = UnpackIds(_Primal[i+2]);
        f.weights = asfloat(uint4(_Primal[i+3],_Primal[i+4],_Primal[i+5],_Primal[i+6]));
    }
    return f;
}

float3 ColumnCrossing(uint edge, float density[8])
{
    uint a = edge>>4, b = edge&15;
    return lerp(float3(Corner(a)),float3(Corner(b)),EdgeFraction(density[a],density[b]));
}

uint ColumnSurface(int3 p, out float area, out float3 normal)
{
    float density[8];
    uint mask = 0;
    [unroll] for (uint i=0; i<8; ++i)
    {
        density[i] = ColumnSample(p+Corner(i)).pointValue.w;
        if (density[i]>0) mask |= 1u<<i;
    }
    uint row = mask*CaseWidth;
    area = 0;
    normal = 0;
    [loop] for (uint j=0; j<_Cases[row]; ++j)
    {
        uint start = row+1+3*j;
        float3 a = ColumnCrossing(_Cases[start],density);
        float3 b = ColumnCrossing(_Cases[start+1],density);
        float3 c = ColumnCrossing(_Cases[start+2],density);
        float3 n = cross(b-a,c-a);
        area += length(n);
        normal += n;
    }
    return mask;
}

uint FaceVote(uint4 labels)
{
    if (labels.x == labels.y || labels.x == labels.z || labels.x == labels.w) return labels.x;
    if (labels.y == labels.z || labels.y == labels.w) return labels.y;
    return labels.z == labels.w ? labels.z : labels.x;
}

uint2 ColumnLabels(int3 p)
{
    const uint bottom = 0x33u, top = 0xccu;
    const float topCos = 0.76604444; // 40 degrees
    p = clamp(p,0,_Grid-1);
    float best;
    float3 normal;
    uint mask = ColumnSurface(p,best,normal);
    int3 source = p;
    [unroll] for (int passIndex=0; passIndex<2; ++passIndex)
    {
        int stepY = passIndex == 0 ? 1 : -1;
        uint exitMask = stepY > 0 ? top : bottom;
        uint entryMask = stepY > 0 ? bottom : top;
        uint current = mask;
        int3 q = p;
        [loop] while ((current & exitMask) != 0)
        {
            q.y += stepY;
            if (q.y < 0 || q.y >= _Grid.y) break;
            float area;
            float3 n;
            current = ColumnSurface(q,area,n);
            if ((current & entryMask) == 0) break;
            if (area > best) { best = area; source = q; normal = n; }
        }
    }
    int axis = abs(normal.y) >= length(normal)*topCos ? 1 : abs(normal.x)>=abs(normal.z) ? 0 : 2;
    bool positive = normal[axis] >= 0;
    uint4 corners = axis == 1 ? uint4(1,0,5,4) : axis == 0 ? uint4(0,2,4,6) : uint4(0,1,3,2);
    if (axis == 1 && !positive) corners = uint4(0,1,4,5);
    if (positive) corners += 1u<<axis;
    uint4 materials, colors;
    [unroll] for (uint k=0; k<4; ++k)
    {
        Field f = ColumnSample(source+Corner(corners[k]));
        materials[k] = DominantLabel(f.weights,f.ids);
        colors[k] = f.tint;
    }
    return uint2(FaceVote(materials),FaceVote(colors));
}
