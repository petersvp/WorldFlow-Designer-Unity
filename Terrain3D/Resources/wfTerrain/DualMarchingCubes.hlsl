// Schaefer-Warren dual grid. Fit tangent planes to the *graph* of density in
// (x,y,z,f), including non-crossing cells. These are not Hermite surface QEFs.
StructuredBuffer<int> _Lods;
int3 _LodMin, _LodSize;
RWStructuredBuffer<float4> _Features;
RWStructuredBuffer<uint> _Links;
RWStructuredBuffer<uint> _DualValues;
RWStructuredBuffer<float3> _DualNormals;
int _Size, _MaxSide, _LodSide;
uint _InterpolateDual;

// Every painted block overlapped by a parent must permit its collapse.
int LeafLimit(int3 p,int side)
{
    int3 start=p/_LodSide-_LodMin;
    int limit=_Lods[Index3(start,_LodSize)];
    if (side<=_LodSide) return limit;
    int span=side/_LodSide;
    [loop] for (int z=0;z<span;z++)
    [loop] for (int y=0;y<span;y++)
    [loop] for (int x=0;x<span;x++)
        limit=min(limit,_Lods[Index3(start+int3(x,y,z),_LodSize)]);
    return limit;
}
float _DualError;

float3x3 Outer(float3 a)
{
    return float3x3(a.x*a, a.y*a, a.z*a);
}

[numthreads(THREADS,1,1)]
void FitNodes(uint id : SV_DispatchThreadID)
{
    if (id >= _Count) return;
    int3 p = NodePosition(id,_Size);
    if (_Size > 1)
    {
        int lod = LeafLimit(p,_Size);
        if (_Size > (1 << max(0,lod))) return;
        int child = _Size/2;
        for (uint k=0; k<8; ++k)
            if (_Features[Address(p + Corner(k)*child)].w != child) return;
    }

    // Center in voxel units. g.x - f = g.p - f(p). Eliminate the free vertical
    // intercept using weighted means before solving the remaining 3x3 system.
    float3 center = float3(p) + 0.5*_Size;
    float3x3 gg = (float3x3)0;
    float3 gSum = 0, gb = 0;
    float bSum = 0, bb = 0, total = 0;
    float lo = 1, hi = -1, cornerLo = 1, cornerHi = -1;
    int side = _Size == 1 ? 2 : 3;
    int stepSize = max(1,_Size/2);
    [loop] for (int j=0; j<side*side*side; ++j)
    {
        int3 offset = Coord3(j, uint3(side,side,side))*stepSize;
        int3 q = p+offset;
        float3 g = Gradient(q) / _Voxel;
        float f = Value(q);
        float b = dot(g,(float3(q)-center)*_Voxel) - f;
        float weight = rcp(1+dot(g,g));
        gg += Outer(g)*weight;
        gSum += g*weight;
        gb += g*(weight*b);
        bSum += b*weight;
        bb += b*b*weight;
        total += weight;
        lo = min(lo,f); hi = max(hi,f);
        if (all((offset == 0) | (offset == _Size)))
        {
            cornerLo = min(cornerLo,f);
            cornerHi = max(cornerHi,f);
        }
    }
    if (_Size > 1 && lo <= 0 && hi > 0 && (cornerLo > 0 || cornerHi <= 0)) return;
    float3x3 A = gg - Outer(gSum)/total;
    float3 rhs = gb - gSum*(bSum/total);
    // Bias unresolved directions toward the cell center and keep dual points
    // strictly inside the owning leaf, including on flat or saturated fields.
    const float relativeBias = 1e-4, minimumBias = 1e-6, innerRadius = 0.499;
    float ridge = max(minimumBias,(A[0].x + A[1].y + A[2].z)*relativeBias);
    float3x3 B = A + float3x3(ridge,0,0, 0,ridge,0, 0,0,ridge);
    float3 r0 = cross(B[1],B[2]), r1 = cross(B[2],B[0]), r2 = cross(B[0],B[1]);
    float det = dot(B[0],r0);
    float3 x = 0;
    if (det > 0) x = float3(dot(r0,rhs),dot(r1,rhs),dot(r2,rhs))/det;
    float limit = innerRadius*_Size*_Voxel;
    x = clamp(x,-limit,limit);
    float residual = max(0,bb-bSum*bSum/total + dot(x,mul(A,x)-2*rhs));
    if (_Size > 1 && residual > _DualError*_DualError*total) return;
    _Features[Address(p)] = float4(center+x/_Voxel,_Size);
}

// Flat equivalent of the octree vertex traversal. Every incident fine cell links
// to the same representative of its coarsest accepted ancestor. Exterior ghost
// cells place their vertices on the domain planes, closing the half-cell margin.
[numthreads(THREADS,1,1)]
void DualPoints(uint id : SV_DispatchThreadID)
{
    if (id >= _Count) return;
    uint index = FieldIndex(id);
    int3 p = _StorageMin+Coord3(index,_StorageSize+3)-1;
    uint leaf = index;
    float3 q = clamp(float3(p)+0.5,0,float3(_Grid));
    if (all(p>=0) && all(p<_Grid))
    {
        for (int side=_MaxSide; side>=1; side >>= 1)
        {
            uint candidate = Address((p/side)*side);
            if (_Features[candidate].w >= side)
            {
                leaf = candidate;
                q = _Features[leaf].xyz;
                break;
            }
        }
    }
    _Links[index] = leaf;
    Field f = (Field)0;
    f.pointValue.xyz = leaf == index ? q : float3(-2,-2,-2);
    uint posIndex = index*_FieldWords+_AttributeWords;
    _DualValues[posIndex] = asuint(f.pointValue.x);
    _DualValues[posIndex+1] = asuint(f.pointValue.y);
    _DualValues[posIndex+2] = asuint(f.pointValue.z);
    if (leaf != index) return;
    int3 low = floor(q);
    float3 t = frac(q), gradient = 0;
    float interpolated=0;
    [unroll] for (uint k=0; k<8; ++k)
    {
        int3 offset = Corner(k);
        float3 w = lerp(1-t,t,float3(offset));
        gradient += Gradient(low+offset)*w.x*w.y*w.z;
        if (_InterpolateDual!=0) interpolated+=Value(low+offset)*w.x*w.y*w.z;
    }
    if (_InterpolateDual!=0)
    {
        // Keep discrete palette IDs, weights and tags from the same corner.
        uint nearest=Address(low+int3(t>=0.5))*_FieldWords;
        _DualValues[index*_FieldWords]=asuint(interpolated);
        for (uint word=1;word<_AttributeWords;word++)
            _DualValues[index*_FieldWords+word]=_Values[nearest+word];
    }
    _DualNormals[index] = -gradient;
}
