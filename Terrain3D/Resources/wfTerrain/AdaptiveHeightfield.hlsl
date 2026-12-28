RWStructuredBuffer<uint> _State, _Leaves, _Tree;
RWByteAddressBuffer _Draw;
uint _Jobs, _Samples, _Quad, _Size, _Side;
uint _Depth, _Level, _Columns, _Words, _PerJob;
float _Distance, _Error;
float _BiomeError;
uint _HasBiomes;

uint SampleAt(uint job, uint2 p)
{
    return job * _TileArea + (p.y + _Halo) * _Pitch + p.x + _Halo;
}
uint VertexAt(Chunk c, uint2 p)
{
    return c.vertexBase + p.y * (c.cells.x + 1) + p.x;
}
bool InsideRadius(Chunk c, uint2 p)
{
    if (_Circle.w == 0) return true;
    float2 v = GridXZ(c.start + int2(p)) - _Circle.xy;
    return dot(v, v) <= _Circle.z;
}
Texture2D<float4> _LodMap;
uint _LodLevels, _BaseLod;
float4 _LodRect;
bool FarEnough(Chunk c, uint2 p, uint size)
{
    float2 xz = GridXZ(c.start + int2(p));
    float2 uv = (xz-_LodRect.xy)/_LodRect.zw;
    float detail = all(uv>=0) && all(uv<=1) ? _LodMap.SampleLevel(sampler_linear_clamp,uv,0).r : 0;
    float distanceXZ=length(xz-_Origin.xz);
    float extra=distanceXZ<_Distance ? 0 : 1+floor(log2(max(1.0,distanceXZ/_Distance)));
    float level=min((float)_LodLevels,_BaseLod+extra);
    level=round(lerp(level,detail>0 ? 0.0 : (float)_LodLevels,abs(detail)));
    return size<=(1u<<(uint)level);
}

[numthreads(GRID_THREADS,1,1)]
void ResetAdaptive(uint id : SV_DispatchThreadID)
{
    if (id >= _Count) return;
    uint i = _First + id;
    if (i == 0) _Leaves[0] = 0;
    if (i < _Jobs)
    {
        Chunk c = _Chunks[i];
        _Draw.Store4(c.slot * 16, uint4(0, 1, c.indexBase, 0));
    }
    _State[i] = _Quad;
    if (_Quad != 0) _Leaves[_Samples + 1 + i] = 0;
}

void OutputTriangle(Chunk c, uint2 a, uint2 b, uint2 d)
{
    uint dst;
    _Draw.InterlockedAdd(c.slot * 16, 3, dst);
    if (dst >= c.cells.x * c.cells.y * 6) return;
    dst += c.indexBase;
    _Indices[dst] = VertexAt(c, a);
    _Indices[dst+1] = VertexAt(c, b);
    _Indices[dst+2] = VertexAt(c, d);
}

// Quadtree. A square replaces its four children only if all four exist. A failed
// parent keeps the lower-left child's size; later levels cannot skip that failure.
[numthreads(GRID_THREADS,1,1)]
void ReduceQuad(uint id : SV_DispatchThreadID)
{
    if (id >= _Count) return;
    uint ordinal = _First + id;
    uint job = ordinal / _PerJob, tile = ordinal % _PerJob;
    Chunk c = _Chunks[job];
    uint2 p = uint2(tile % _Columns, tile / _Columns) * _Size;
    if (any(p+_Size > c.cells)) return;
    uint i = SampleAt(job,p);
    uint h = _Size / 2;
    if (_State[i] != h || _State[i+h] != h || _State[i+h*_Pitch] != h ||
        _State[i+h*(_Pitch+1)] != h || !FarEnough(c, p+h, _Size)) return;
    if (!InsideRadius(c, p) || !InsideRadius(c, p+_Size) ||
        !InsideRadius(c, p+uint2(0,_Size)) || !InsideRadius(c, p+uint2(_Size,0))) return;
    uint top = i + _Size * _Pitch;
    float a = _Heights[i], b = _Heights[top], d = _Heights[i+_Size], e = _Heights[top+_Size];
    float2 low = GridXZ(c.start + int2(p));
    float2 span = GridXZ(c.start + int2(p + _Size)) - low;
    if (any(span <= 0)) return;
    // Bound the deviation from a common plane. Both the samples and fan corners
    // are within half the tolerance, independent of the neighbors' subdivisions.
    float limit = _Error * 0.5;
    if (abs(a+e-b-d) > limit) return;
    [loop] for (uint z=0; z<=_Size; ++z)
    [loop] for (uint x=0; x<=_Size; ++x)
    {
        float2 uv = (GridXZ(c.start + int2(p) + int2(x,z)) - low) / span;
        float estimate = a + (d-a)*uv.x + (b-a)*uv.y;
        if (abs(_Heights[i + z*_Pitch + x] - estimate) > limit) return;
        if (_HasBiomes != 0)
        {
            Vertex first = _Vertices[VertexAt(c,p)];
            Vertex current = _Vertices[VertexAt(c,p+uint2(x,z))];
            if (BiomeDeviation(first,first,current,0) > _BiomeError * 0.5) return;
        }
    }
    _State[i] = _Size;
}

void Corner(uint i)
{
    InterlockedOr(_Leaves[_Samples + 1 + i], 1u);
}

[numthreads(GRID_THREADS,1,1)]
void MarkQuad(uint id : SV_DispatchThreadID)
{
    if (id >= _Count) return;
    uint i; Chunk c; int2 p;
    if (!Locate(id, i, c, p)) return;
    if (any(p < 0) || any(uint2(p) >= c.cells)) return;
    uint size = _State[i];
    if (size == 0 || size > _Side) return;
    for (uint s=size*2; s<=_Side; s*=2)
    {
        uint2 delta = uint2(p) & (s-1);
        if (_State[i - delta.x - delta.y*_Pitch] >= s) return;
    }
    if (!InsideRadius(c,p) || !InsideRadius(c,p+size) ||
        !InsideRadius(c,p+uint2(0,size)) || !InsideRadius(c,p+uint2(size,0))) return;
    Corner(i); Corner(i+size); Corner(i+size*_Pitch); Corner(i+size*(_Pitch+1));
    uint dst;
    InterlockedAdd(_Leaves[0], 1u, dst);
    _Leaves[dst+1] = i;
}

// Walk every marked corner on an edge. This supports arbitrary neighbor level gaps.
// Chunk edges always include every lattice point, even when both sides are coarse.
void FanEdge(Chunk c, uint job, int2 center, int2 start, int2 axis, int size)
{
    int2 prev = start;
    [loop] for (int i=1; i<=size; ++i)
    {
        int2 next = start + i*axis;
        if (i == size || any(next == 0) || any(next == int2(c.cells)) ||
            _Leaves[_Samples + 1 + SampleAt(job,next)] != 0)
        {
            OutputTriangle(c, center, prev, next);
            prev = next;
        }
    }
}

[numthreads(GRID_THREADS,1,1)]
void EmitQuad(uint id : SV_DispatchThreadID)
{
    if (id >= _Count) return;
    uint rank = _First + id;
    if (rank >= _Leaves[0]) return;
    uint i = _Leaves[rank+1], job = i/_TileArea, k = i%_TileArea;
    Chunk c = _Chunks[job];
    int2 p = int2(k%_Pitch,k/_Pitch) - _Halo;
    int size = _State[i];
    if (size == 1)
    {
        OutputTriangle(c,p,p+int2(0,1),p+int2(1,0));
        OutputTriangle(c,p+int2(1,0),p+int2(0,1),p+1);
        return;
    }
    int2 center = p + size/2;
    FanEdge(c,job,center,p,int2(0,1),size);
    FanEdge(c,job,center,p+int2(0,size),int2(1,0),size);
    FanEdge(c,job,center,p+size,int2(0,-1),size);
    FanEdge(c,job,center,p+int2(size,0),int2(-1,0),size);
}

// CBT: each pair of right triangles shares one longest-edge midpoint decision.
// Descendant demands propagate up both sides of each diamond before leaf mutation.
struct Bisector { uint2 a,b,c; };
Bisector Root(uint root)
{
    uint tile = root >> 1;
    uint2 p = uint2(tile%_Columns,tile/_Columns)*_Side;
    Bisector t;
    t.a = p;
    t.b = p + _Side;
    t.c = p + uint2(_Side,0);
    if ((root & 1) != 0)
    {
        t.a = p + _Side;
        t.b = p;
        t.c = p + uint2(0,_Side);
    }
    return t;
}

Bisector Child(Bisector t, uint right)
{
    Bisector r;
    r.a = right != 0 ? t.b : t.c;
    r.b = right != 0 ? t.c : t.a;
    r.c = (t.a + t.b) >> 1;
    return r;
}

bool OutsideGrid(Chunk c, Bisector t)
{
    return any(max(max(t.a,t.b),t.c) > c.cells);
}

[numthreads(GRID_THREADS,1,1)]
void ReduceDiamonds(uint id : SV_DispatchThreadID)
{
    if (id >= _Count) return;
    uint ordinal = (_First + id) << (_Depth-_Level);
    uint job = ordinal / _PerJob, path = ordinal % _PerJob;
    Chunk c = _Chunks[job];
    Bisector t = Root(path >> _Depth);
    for (uint d=0; d<_Level; ++d) t = Child(t, (path >> (_Depth-1-d)) & 1);
    uint2 m = (t.a + t.b) >> 1;
    if (any(m > c.cells)) return;
    uint destination = SampleAt(job,m);
    uint2 delta = max(t.a,t.b)-min(t.a,t.b);
    bool split = OutsideGrid(c,t) || any(m == 0) || any(m == c.cells) ||
        !FarEnough(c,m,max(delta.x,delta.y)) ||
        !InsideRadius(c,t.a) || !InsideRadius(c,t.b) || !InsideRadius(c,t.c);
    float error = 0;
    if (!split)
    {
        error = abs(_Heights[destination] - 0.5*(_Heights[SampleAt(job,t.a)] + _Heights[SampleAt(job,t.b)]));
        if (_HasBiomes != 0)
            split = BiomeDeviation(_Vertices[VertexAt(c,t.a)], _Vertices[VertexAt(c,t.b)],
                _Vertices[VertexAt(c,m)], 0.5) > _BiomeError;
        if (_Level+1 < _Depth)
        {
            uint left = SampleAt(job,(t.a+t.c)>>1);
            uint right = SampleAt(job,(t.b+t.c)>>1);
            error += asfloat(max(_State[left],_State[right]));
        }
    }
    // Nonnegative IEEE floats sort as unsigned integers. A forced split propagates
    // exactly like an excessive error, including to the opposite triangle.
    InterlockedMax(_State[destination], split ? 0x7f800000u : asuint(error));
}

Bisector Decode(uint ordinal, out uint job, out uint span)
{
    job = ordinal / _PerJob;
    uint path = ordinal % _PerJob;
    Chunk c = _Chunks[job];
    Bisector t = Root(path >> _Depth);
    span = 1u << _Depth;
    [loop] while (span > 1)
    {
        if (!OutsideGrid(c,t))
        {
            uint i = SampleAt(job,(t.a+t.b)>>1);
            if (asfloat(_State[i]) <= _Error) break;
        }
        span >>= 1;
        t = Child(t,path & span);
    }
    return t;
}

[numthreads(GRID_THREADS,1,1)]
void ClearBits(uint id : SV_DispatchThreadID)
{
    if (id < _Count) _Leaves[_First+id] = 0;
}

[numthreads(GRID_THREADS,1,1)]
void UpdateBits(uint id : SV_DispatchThreadID)
{
    if (id >= _Count) return;
    uint ordinal = _First+id, job, span;
    Bisector t = Decode(ordinal,job,span);
    if ((ordinal & (span-1)) != 0) return;
    Chunk c = _Chunks[job];
    if (OutsideGrid(c,t) || !InsideRadius(c,t.a) || !InsideRadius(c,t.b) || !InsideRadius(c,t.c)) return;
    InterlockedOr(_Leaves[ordinal>>5], 1u << (ordinal&31));
}

[numthreads(GRID_THREADS,1,1)]
void CountBits(uint id : SV_DispatchThreadID)
{
    if (id < _Count) _Tree[_Words+_First+id] = countbits(_Leaves[_First+id]);
}

[numthreads(GRID_THREADS,1,1)]
void SumTree(uint id : SV_DispatchThreadID)
{
    if (id >= _Count) return;
    uint i = _Size+_First+id;
    _Tree[i] = _Tree[2*i] + _Tree[2*i+1];
}

[numthreads(GRID_THREADS,1,1)]
void EmitBinaryBake(uint id : SV_DispatchThreadID)
{
    if (id >= _Count) return;
    uint ordinal = _First+id;
    if ((_Leaves[ordinal>>5] & (1u<<(ordinal&31))) == 0) return;
    uint job, span;
    Bisector t = Decode(ordinal,job,span);
    OutputTriangle(_Chunks[job],t.a,t.b,t.c);
}

[numthreads(GRID_THREADS,1,1)]
void EmitBinary(uint id : SV_DispatchThreadID)
{
    if (id >= _Count) return;
    uint rank = _First + id;
    if (rank >= _Tree[1]) return;
    uint node = 1;
    [loop] while (node < _Words)
    {
        node *= 2;
        uint left = _Tree[node];
        if (rank >= left) { rank -= left; node++; }
    }
    uint word = node - _Words;
    uint bits = _Leaves[word];
    if (rank >= countbits(bits)) return;
    [loop] while (rank > 0) { bits &= bits-1; rank--; }
    uint job, span;
    Bisector t = Decode(word*32 + firstbitlow(bits),job,span);
    OutputTriangle(_Chunks[job], t.a,t.b,t.c);
}
