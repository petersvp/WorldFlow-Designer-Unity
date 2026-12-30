struct Block
{
    int3 start;
    int stride;
    int3 size;
    uint faces;
    uint first, count, side, outputIndex;
    uint sampleFirst;
};
StructuredBuffer<Block> _Blocks;
StructuredBuffer<uint> _Cases;
RWByteAddressBuffer _Args;
RWStructuredBuffer<Vertex> _Vertices;
RWStructuredBuffer<uint> _Indices, _Status;
uint _BlocksCount, _Slots, _Capacity, _ChunkBake, _Commands;
uint _ResidentChunks, _FullUpdate, _PageVertices, _PageCount;
uint _TablePages, _ResetPool, _FirstBatch;
// Header (recycled count, next physical page, mapping tail), then
// (virtual base, live pages) by chunk, recycled offsets, and span owners.
RWStructuredBuffer<uint> _Pool;
static const uint CaseWidth = 37, RegularCases = 256;
static const int Regular = -1;

// FXC cannot write a runtime-selected vector component. Rotate the basis
// instead, swapping the two tangent axes on positive transition faces.
int3 LatticeAxis(int axis)
{
    return int3(axis == 0, axis == 1, axis == 2);
}

int3 FaceOffset(int face, int normal, int u, int v)
{
    int3 axis = LatticeAxis(face/2);
    if ((face&1) != 0) return axis*normal + axis.yzx*u + axis.zxy*v;
    return axis.zxy*u + axis.yzx*v;
}

// Ranges are sorted. Transition faces have one tile per coarse square.
int FindCell(uint job, out Block c, out int3 p)
{
    uint lo = 0, hi = _BlocksCount;
    while (lo+1 < hi)
    {
        uint mid = (lo+hi)/2;
        if (_Blocks[mid].first <= job) lo = mid;
        else hi = mid;
    }
    c = _Blocks[lo];
    if (_PackedField!=0)
    {
        packedMin=c.start;
        packedBase=c.sampleFirst;
        packedStep=c.faces==0 ? c.stride : c.stride/2;
        packedSize=c.size*(c.faces==0 ? 1 : 2)+3;
    }
    uint i = job-c.first;
    uint volume = c.size.x*c.size.y*c.size.z;
    if (i < volume)
    {
        p = c.start + Coord3(i,c.size)*c.stride;
        return Regular;
    }
    i -= volume;
    uint area = c.side*c.side;
    int face = 0;
    for (; face<6; ++face)
    {
        if ((c.faces & (1u<<face)) == 0) continue;
        if (i < area) break;
        i -= area;
    }
    p = c.start + FaceOffset(face,c.side,i%c.side,i/c.side)*c.stride;
    return face;
}

uint PointIndex(Block c, int3 p, int face, uint k)
{
    if (face == Regular)
    {
#ifndef WF_TILE
        if (_DualPass != 0) return _Links[Address(p+Corner(k)-1)];
#endif
        return Address(p+Corner(k)*c.stride);
    }
    // Lengyel Fig. 4.16: fine side 0..8 in row order, coarse side 9,A,B,C
    // copies 0,2,6,8. The two basis vectors cross toward the coarse interior.
    if (k >= 9) k = ((k-9)&1)*2 + ((k-9)>>1)*6;
    p += FaceOffset(face,0,k%3,k/3)*(c.stride/2);
    return Address(p);
}

// Diagnostic bake only. Scan the actual extraction corners, excluding halo
// samples that can never create a surface in the selected chunks.
[numthreads(THREADS,1,1)]
void InspectDensity(uint id : SV_DispatchThreadID)
{
    if (id >= _Count) return;
    Block block; int3 p;
    int face = FindCell(_First+id,block,p);
    uint signs = 0;
    uint corners = face == Regular ? 8 : 9;
    [loop] for (uint k=0; k<corners; ++k)
    {
        float value = ReadField(PointIndex(block,p,face,k)).pointValue.w;
        signs |= value > 0 ? 1u : value < 0 ? 2u : value == 0 ? 4u : 8u;
    }
    if ((signs&1u) != 0 && (signs&6u) != 0) signs |= 16u;
    InterlockedOr(_Status[0],signs);
}

uint CaseOffset(Block c, int3 p, int face)
{
    const uint order[9] = {0,1,2,5,8,7,6,3,4};
    uint code = 0;
    uint count = face == Regular ? 8 : 9;
    [loop] for (uint i=0; i<count; ++i)
    {
        uint index = PointIndex(c,p,face,face == Regular ? i : order[i]);
        if (ReadField(index).pointValue.w > 0) code |= 1u << i;
    }
    return (code + (face == Regular ? 0 : RegularCases))*CaseWidth;
}

float3 Inset(Block c, float3 q)
{
    // Move coarse face crossings into their block. Pin block edges so adjacent
    // transition patches with different masks share their edge positions.
    const float fraction = 0.25;
    // Internal batch edges are not chunk edges and must not pin the seam.
    float3 d = q-(c.start/_ChunkSide)*_ChunkSide;
    float width = _ChunkSide;
    for (int axis=0; axis<3; ++axis)
    {
        int u = (axis+1)%3, v = (axis+2)%3;
        if (d[u]<=0 || d[u]>=width || d[v]<=0 || d[v]>=width) continue;
        uint mask = c.faces >> (2*axis);
        float3 delta = LatticeAxis(axis)*(c.stride*fraction);
        if ((mask&1) != 0 && d[axis]==0) q += delta;
        if ((mask&2) != 0 && d[axis]==width) q -= delta;
    }
    return q;
}

Vertex EdgePoint(Block c, int3 p, int face, uint edge)
{
    uint x = edge>>4, y = edge&15;
    uint a = PointIndex(c,p,face,x), b = PointIndex(c,p,face,y);
    // Canonical endpoint order avoids opposite rounding across chunk faces.
    uint low = min(a,b), high = max(a,b);
    Field f = ReadField(low), g = ReadField(high);
    float t = EdgeFraction(f.pointValue.w,g.pointValue.w);
    float3 q = lerp(f.pointValue.xyz,g.pointValue.xyz,t);
    float3 n;
#ifndef WF_TILE
    if (_DualPass != 0) n = lerp(_DualNormals[low],_DualNormals[high],t);
    else
#endif
    {
        n = -lerp(Gradient(int3(f.pointValue.xyz)),Gradient(int3(g.pointValue.xyz)),t);
        if (c.faces != 0 && (face == Regular || (x>=9 && y>=9))) q = Inset(c,q);
    }
    const float minNormal = 1e-12;
    n = dot(n,n)>minNormal ? normalize(n) : float3(0,1,0);
    float3 local = Local(q);
    Vertex v;
    v.position = float4(local-_Origin,EdgeTags(f,g));
    v.normal = float4(n,0);
    float3 tangent = float3(1,0,0)-n*n.x;
    v.tangent = float4(dot(tangent,tangent)>minNormal ? normalize(tangent) : float3(0,0,1),-1);
    v.uv = float4(local.xz,0,0);
    v.weights = f.weights;
    v.ids = f.ids;
    if (_FixedWeights != 0) v.weights = lerp(f.weights,g.weights,t);
    else BlendPalette(v,g.weights,1,g.ids,0,0,t);
    // Keep endpoint labels and the interpolation fraction until partitioning.
    // The solid endpoint comes first for the GPU harness's Fast vote.
    bool solid = f.pointValue.w > 0;
    v.uv.zw = solid ? float2(f.tint,g.tint) : float2(g.tint,f.tint);
    v.normal.w = solid ? t : 1-t;
#ifdef WF_BOUNDARIES
    if (_MaterialBoundaryMode == 1)
    {
        v.ids = solid ? f.ids : g.ids;
        v.weights = solid ? f.weights : g.weights;
    }
#endif
    return v;
}

uint MaterialSlot(Vertex a, Vertex b, Vertex c)
{
    float best = -1;
    uint winner = 0;
    [loop] for (uint i=0; i<_Slots; ++i)
    {
        float w = WeightOf(a,i)+WeightOf(b,i)+WeightOf(c,i);
        if (w>best) { winner = i; best = w; }
    }
    return winner;
}

uint CommandIndex(Block block, Vertex a, Vertex b, Vertex c)
{
    if (_ChunkBake != 0) return block.outputIndex;
    uint slot = _Slots == 1 ? 0 : MaterialSlot(a,b,c);
    return _ResidentChunks == 0 ? slot : slot*_ResidentChunks + block.outputIndex;
}

uint PhysicalVertex(uint id)
{
    if (_ResidentChunks == 0) return id;
    return _Indices[id/_PageVertices] + id%_PageVertices;
}

#include "DensityBoundaries.hlsl"

[numthreads(THREADS,1,1)]
void ClearResident(uint id : SV_DispatchThreadID)
{
    if (id >= _Count) return;
    Block block = _Blocks[_First+id];
    uint chunk = block.outputIndex;
    if (_FullUpdate != 0)
    {
        _Pool[3+2*chunk] = 0;
        _Pool[4+2*chunk] = 0;
    }
    for (uint s=0; s<_Slots; ++s)
        _Args.Store4((s*_ResidentChunks+chunk)*16,uint4(0,1,0,0));
}

// Return every dirty span before any batch allocates.
static const uint VacantPage = 0xffffffffu;
[numthreads(1,1,1)]
void ReleaseResident(uint id : SV_DispatchThreadID)
{
    uint stackBase = 3+2*_ResidentChunks;
    uint freeCount = _Pool[0];
    [loop] for (uint i=0; i<_BlocksCount; ++i)
    {
        uint r = 3+2*_Blocks[i].outputIndex;
        uint first = _Pool[r], count = _Pool[r+1];
        [loop] for (uint j=0; j<count; ++j)
        {
            _Pool[stackBase+freeCount] = _Indices[first+j];
            ++freeCount;
            _Indices[first+j] = VacantPage;
        }
        _Pool[r+1] = 0;
    }
    _Pool[0] = freeCount;
}

// Compact only uint mappings after a pool's worth of edits. Physical
// geometry stays in place. Each live run starts with its owner index.
uint CompactMappings(uint end, uint owners)
{
    uint dst = 0;
    [loop] for (uint src=0; src<end;)
    {
        if (_Indices[src] == VacantPage) { ++src; continue; }
        uint chunk = _Pool[owners+src];
        uint r = 3+2*chunk;
        uint count = _Pool[r+1];
        if (dst != src)
        {
            _Pool[owners+dst] = chunk;
            _Pool[r] = dst;
            [loop] for (uint j=0; j<count; ++j) _Indices[dst+j] = _Indices[src+j];
            for (uint s=0; s<_Slots; ++s)
            {
                uint address = (s*_ResidentChunks+chunk)*16+8;
                _Args.Store(address,_Args.Load(address)-(src-dst)*_PageVertices);
            }
        }
        src += count;
        dst += count;
    }
    return dst;
}

[numthreads(1,1,1)]
void AllocateResident(uint id : SV_DispatchThreadID)
{
    uint stackBase = 3+2*_ResidentChunks;
    uint owners = stackBase+_PageCount;
    uint freeCount = 0, fresh = 0, tail = 0, required = 0;
    if (_ResetPool == 0) { freeCount = _Pool[0]; fresh = _Pool[1]; tail = _Pool[2]; }
    [loop] for (uint i=0; i<_BlocksCount; ++i)
    {
        uint chunk = _Blocks[i].outputIndex;
        uint rangeIndex = 3+2*chunk;
        uint total = 0;
        for (uint s=0; s<_Slots; ++s)
        {
            uint address = (s*_ResidentChunks+chunk)*16;
            uint count = _Args.Load(address);
            _Args.Store4(address,uint4(0,1,total,0));
            total += count;
        }
        uint pages = (total+_PageVertices-1)/_PageVertices;
        _Pool[rangeIndex+1] = pages;
        required += pages;
    }
    bool overflow = required > freeCount+(_PageCount-fresh);
    _Status[0] = overflow ? 1 : 0;
    if (_FirstBatch != 0) _Status[1] = 0;
    if (overflow) _Status[1] = 1;
    if (!overflow && tail+required > _TablePages) tail = CompactMappings(tail,owners);
    [loop] for (uint k=0; k<_BlocksCount; ++k)
    {
        uint chunk = _Blocks[k].outputIndex;
        uint r = 3+2*chunk;
        if (overflow) { _Pool[r+1] = 0; continue; }
        uint pages = _Pool[r+1];
        if (pages == 0) continue;
        _Pool[r] = tail;
        _Pool[owners+tail] = chunk;
        for (uint slot=0; slot<_Slots; ++slot)
        {
            uint offsetAddress = (slot*_ResidentChunks+chunk)*16+8;
            _Args.Store(offsetAddress,_Args.Load(offsetAddress)+tail*_PageVertices);
        }
        [loop] for (uint p=0; p<pages; ++p)
        {
            uint offset;
            if (freeCount > 0) { --freeCount; offset = _Pool[stackBase+freeCount]; }
            else { offset = fresh*_PageVertices; ++fresh; }
            _Indices[tail+p] = offset;
        }
        tail += pages;
    }
    _Pool[0] = freeCount;
    _Pool[1] = fresh;
    _Pool[2] = tail;
}

[numthreads(THREADS,1,1)]
void ClearOutput(uint id : SV_DispatchThreadID)
{
    if (id < _Count) _Args.Store4((_First+id)*16,uint4(0,1,0,0));
}

// Count and Emit share classification, including degenerate dual cells with
// repeated octree leaves. There is no GPU counter readback on the resident path.
[numthreads(THREADS,1,1)]
void Count(uint id : SV_DispatchThreadID)
{
    if (id >= _Count) return;
    Block c; int3 p;
    int face = FindCell(_First+id,c,p);
    uint row = CaseOffset(c,p,face), total = _Cases[row];
    if (total == 0) return;
#ifndef WF_BOUNDARIES
    uint ignored;
    if (_Slots == 1 && _DualPass == 0 && _ClipVolume == 0)
    {
        _Args.InterlockedAdd(c.outputIndex*16,total*3,ignored);
        return;
    }
#else
    uint2 projected = 0;
#ifndef WF_TILE
    if (_MaterialBoundaryMode == CubicBoundary || _ColorBoundaryMode == CubicBoundary)
        projected = ColumnLabels(min(p,c.start+c.size*c.stride-1));
#endif
#endif
    [loop] for (uint i=0; i<total; ++i)
    {
        uint k = row+1+3*i;
        Vertex a = EdgePoint(c,p,face,_Cases[k]);
        Vertex b = EdgePoint(c,p,face,_Cases[k+1]);
        Vertex d = EdgePoint(c,p,face,_Cases[k+2]);
        float3 area = cross(b.position.xyz-a.position.xyz,d.position.xyz-a.position.xyz);
        if (_DualPass != 0 && dot(area,area)==0) continue;
#ifdef WF_BOUNDARIES
        PartitionSurface(c,a,b,d,projected);
#else
        OutputSurface(c,a,b,d);
#endif
    }
}

[numthreads(1,1,1)]
void Prefix(uint id : SV_DispatchThreadID)
{
    uint first = 0;
    for (uint s=0; s<_Commands; ++s)
    {
        uint count = _Args.Load(s*16);
        _Args.Store4(s*16,uint4(0,1,first,0));
        first += count;
    }
    _Status[0] = first > _Capacity ? 1 : 0;
}

void EmitCell(Block c,int3 p,int face)
{
    uint row = CaseOffset(c,p,face), total = _Cases[row];
    if (total == 0) return;
#ifdef WF_BOUNDARIES
    uint2 projected = 0;
#ifndef WF_TILE
    if (_MaterialBoundaryMode == CubicBoundary || _ColorBoundaryMode == CubicBoundary)
        projected = ColumnLabels(min(p,c.start+c.size*c.stride-1));
#endif
#endif
    [loop] for (uint i=0; i<total; ++i)
    {
        uint k = row+1+3*i;
        Vertex a = EdgePoint(c,p,face,_Cases[k]);
        Vertex b = EdgePoint(c,p,face,_Cases[k+1]);
        Vertex d = EdgePoint(c,p,face,_Cases[k+2]);
        float3 area = cross(b.position.xyz-a.position.xyz,d.position.xyz-a.position.xyz);
        if (_DualPass != 0 && dot(area,area)==0) continue;
#ifdef WF_BOUNDARIES
        PartitionSurface(c,a,b,d,projected);
#else
        SetTint(a,SurfaceTint(a)); SetTint(b,SurfaceTint(b)); SetTint(d,SurfaceTint(d));
        OutputSurface(c,a,b,d);
#endif
    }
}

[numthreads(THREADS,1,1)]
void Emit(uint id : SV_DispatchThreadID)
{
    if (id >= _Count || _Status[0] != 0) return;
    Block c; int3 p;
    int face = FindCell(_First+id,c,p);
    EmitCell(c,p,face);
}
