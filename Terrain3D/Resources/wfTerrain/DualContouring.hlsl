#include "HermiteQef.hlsl"

RWStructuredBuffer<DcNode> _Cells;
StructuredBuffer<Vertex> _CellVertices;
float _ConstraintWeight, _ContourError, _CreaseCos;
static const float MinGradientSquared = 1e-12;

// A constraint-only brush has no samples outside its support. Use one-sided
// differences there instead of interpreting the missing values as air.
float3 ConstraintGradient(int3 p)
{
    float3 g = 0;
    [unroll] for (int axis=0; axis<3; ++axis)
    {
        int3 offset = LatticeAxis(axis);
        Field a = ReadField(Address(p-offset)), b = ReadField(Address(p+offset));
        bool left = a.weights.x > 0, right = b.weights.x > 0;
        float center = Value(p);
        g += offset * ((right ? b.pointValue.w : center) - (left ? a.pointValue.w : center)) *
            (left && right ? 0.5 : 1);
    }
    return g;
}

// One oriented intersection per positive lattice edge, shared by every
// incident cell. xyz is the surface normal, w is the fraction or -1.
RWStructuredBuffer<float4> _HermiteEdges;

[numthreads(THREADS,1,1)]
void HermiteEdges(uint id : SV_DispatchThreadID)
{
    if (id>=_Count) return;
    int3 p=NodePosition(id,1);
    uint baseIndex=Address(p)*3;
    float a=Value(p);
    for (int axis=0;axis<3;axis++)
    {
        int3 direction=LatticeAxis(axis);
        float4 edge=float4(0,0,0,-1);
        if (p[axis]<_StorageMin[axis]+_StorageSize[axis])
        {
            float b=Value(p+direction);
            if ((a>0)!=(b>0))
            {
                float t=EdgeFraction(a,b);
                float3 n=-lerp(Gradient(p),Gradient(p+direction),t);
                if (dot(n,n)<=MinGradientSquared) n=float3(direction)*(a>0 ? 1 : -1);
                BrushCrossing(Local(p),float3(direction)*_Voxel,a,b,t,n);
                edge=float4(normalize(n),t);
            }
        }
        _HermiteEdges[baseIndex+axis]=edge;
    }
}

void GatherHermite(inout DcNode q, int3 p, bool merging)
{
    // Each of the twelve edges is oriented from the smaller lattice coordinate
    // to the larger one. Incident cells thus compute identical Hermite samples.
    for (int axis=0; axis<3; ++axis)
    {
        int3 stepVector = LatticeAxis(axis);
        [unroll] for (int k=0; k<4; ++k)
        {
            int3 offset = stepVector.zxy*(k&1) + stepVector.yzx*(k>>1);
            int3 low = p+offset, high = low+stepVector;
            if (!merging)
            {
                float4 edge=_HermiteEdges[Address(low)*3+axis];
                if (edge.w>=0) AddPlane(q,float3(offset)+edge.w*stepVector,edge.xyz,1);
                continue;
            }
            float a = Value(low), b = Value(high);
            if ((a>0) == (b>0)) continue;
            float weight = _ConstraintWeight*min(ReadField(Address(low)).weights.x,ReadField(Address(high)).weights.x);
            if (weight <= 0) continue;
            float t = EdgeFraction(a,b);
            float3 n = -lerp(ConstraintGradient(low),ConstraintGradient(high),t);
            if (dot(n,n) <= MinGradientSquared) n = float3(stepVector)*(a>0 ? 1 : -1);
            AddPlane(q,float3(offset)+t*stepVector,normalize(n),weight);
        }
    }
}

[numthreads(THREADS,1,1)]
void HermiteCells(uint id : SV_DispatchThreadID)
{
    if (id >= _Count) return;
    uint i = CellAddress(NodePosition(id,1));
    DcNode q = (DcNode)0;
    q.solution.w = 1;
    GatherHermite(q,CellPosition(i),false);
    _Cells[i] = q;
}

[numthreads(THREADS,1,1)]
void MergeHermite(uint id : SV_DispatchThreadID)
{
    if (id >= _Count) return;
    uint i = CellAddress(NodePosition(id,1));
    DcNode q = _Cells[i];
    if (q.diagonal.w == 0) return;
    GatherHermite(q,CellPosition(i),true);
    _Cells[i] = q;
}

// Flood the eight cube corners along the three edge axes. A collapse must
// preserve a single connected component of each sign and have no saddle face.
bool ConnectedCorners(uint mask)
{
    if (mask == 0) return true;
    uint seen = mask & (~mask+1u);
    [unroll] for (int i=0; i<7; ++i)
    {
        uint adjacent = ((seen&0x55u)<<1)|((seen&0xaau)>>1)|
            ((seen&0x33u)<<2)|((seen&0xccu)>>2)|((seen&0x0fu)<<4)|((seen&0xf0u)>>4);
        seen |= mask & adjacent;
    }
    return seen == mask;
}

bool SimpleMask(uint m)
{
    if (!ConnectedCorners(m) || !ConnectedCorners(m^255u)) return false;
    const uint faces[6] = {0x55,0xaa,0x33,0xcc,0x0f,0xf0};
    const uint diagonal[6] = {0x41,0x82,0x21,0x84,0x09,0x90};
    [unroll] for (int i=0; i<6; ++i)
    {
        uint face = m & faces[i];
        if (face == diagonal[i] || face == (faces[i]^diagonal[i])) return false;
    }
    return true;
}

bool SafeCollapse(int3 p, int child)
{
    // The sign at each edge, face and body midpoint must occur among
    // the corners of that same feature. This rules out hidden crossings.
    uint signs = 0;
    // A geometrically flat leaf can still contain a painted color boundary.
    uint firstTint = 0;
    [loop] for (uint j=0; j<27; ++j)
    {
        uint index = Address(p+Coord3(j,uint3(3,3,3))*child)*_FieldWords;
        if (_AttributeWords>1)
        {
            uint tint = _Values[index+1]&0xffffffu;
            if (j==0) firstTint = tint;
            else if (tint!=firstTint) return false;
        }
        if (asfloat(_Values[index])>0) signs |= 1u<<j;
    }
    if (signs == 0 || signs == 0x7ffffffu) return false;
    uint parent = 0;
    [loop] for (uint k=0; k<8; ++k)
    {
        int3 offset = Corner(k);
        uint start = Index3(offset,int3(3,3,3));
        parent |= ((signs>>(2*start))&1u)<<k;
        uint sub = 0;
        [unroll] for (uint i=0; i<8; ++i)
            sub |= ((signs>>(start+Index3(Corner(i),int3(3,3,3))))&1u)<<i;
        if (!SimpleMask(sub)) return false;
    }
    if (parent == 0 || parent == 255 || !SimpleMask(parent)) return false;
    [loop] for (uint j=0; j<27; ++j)
    {
        int3 coord = Coord3(j,uint3(3,3,3));
        if (!any(coord==1)) continue;
        uint support = 255;
        if (coord.x != 1) support &= coord.x == 0 ? 0x55u : 0xaau;
        if (coord.y != 1) support &= coord.y == 0 ? 0x33u : 0xccu;
        if (coord.z != 1) support &= coord.z == 0 ? 0x0fu : 0xf0u;
        if (((signs>>j)&1u) != 0 ? (parent&support)==0 : (parent&support)==support) return false;
    }
    return true;
}

// Morton ordering puts each octet in consecutive lanes. One group owns
// either eight independent octets or a full 4x4x4 subtree.
#ifdef WF_DC_REDUCE
groupshared DcNode localNodes[THREADS];
int _LeafStride, _BrickSide, _GatherLeaves;

void CollapseLocal(uint lane,int3 p,int child,uint laneStep)
{
    int level=LeafLimit(p,2*child);
    if (level<0 || 2*child>(1<<max(level,0))) return;
    DcNode q = (DcNode)0;
    q.solution.w = 2*child;
    [loop] for (uint k=0; k<8; ++k)
    {
        int3 offset = Corner(k)*child;
        DcNode c = localNodes[lane+k*laneStep];
        if (c.solution.w != child) return;
        AddChild(q,c,offset);
    }
    if (q.diagonal.w > 0)
    {
        // Keep the open window rim at unit resolution; otherwise a flat sheet
        // can shrink by half a coarse cell at a boundary without neighboring leaves.
        if (any(p == 0) || any(p+2*child == _Grid)) return;
        if (!SafeCollapse(p,child)) return;
        float mse = SolveQef(q)*_Voxel*_Voxel;
        if (mse > _ContourError*_ContourError) return;
    }
    localNodes[lane]=q;
}
#endif

void StoreContourVertex(uint index,DcNode q)
{
    float side = q.solution.w;
    Vertex v = (Vertex)0;
    v.position.w = side;
    if (q.diagonal.w > 0)
    {
        if (side == 1) SolveQef(q);
        float3 lattice = float3(CellPosition(index))+q.solution.xyz;
        float3 local = Local(lattice);
        v.position.xyz = local-_Origin;
        float3 n = q.normal.xyz;
        if (dot(n,n) <= MinGradientSquared) n = -Gradient(int3(round(lattice)));
        n = dot(n,n)>MinGradientSquared ? normalize(n) : float3(0,1,0);
        v.normal = float4(n,0);
        v.uv = float4(local.xz,0,1);
        int3 low = min(int3(floor(lattice)),_Grid-1);
        float3 t = lattice-low;
        float total = 0;
        float3 rgb = 0;
        float2 strongest = 0;
        uint2 labels = 0;
        v.ids = float4(0,1,2,3);
        [loop] for (uint i=0; i<8; ++i)
        {
            int3 offset = Corner(i);
            float3 factor = lerp(1-t,t,float3(offset));
            float w = factor.x*factor.y*factor.z;
            if (w <= 0) continue;
            Field f = ReadField(Address(low+offset));
            total += w;
            rgb += TintRGB(f.tint)*w;
            if (w > strongest.x)
            {
                strongest = float2(w,strongest.x);
                labels = uint2(f.tint,labels.x);
            }
            else if (w > strongest.y) { strongest.y = w; labels.y = f.tint; }
            if (_FixedWeights != 0) v.weights += f.weights*w;
            else BlendPalette(v,f.weights,1,f.ids,0,0,w/total);
        }
        v.uv.zw = _ColorBoundaryMode == 0 ? float2(PackTint(rgb),PackTint(rgb)) : float2(labels);
        v.normal.w = _ColorBoundaryMode == 0 ? 0 : strongest.y/max(strongest.x+strongest.y,MinGradientSquared);
    }
    // Same allocation, new layout. No other node is read during this dispatch.
    q.diagonal = v.position; q.crossTerm = v.normal; q.rhs = v.tangent;
    q.mass = v.uv; q.normal = v.weights; q.solution = v.ids;
    _Cells[index] = q;
}

[numthreads(THREADS,1,1)]
void ContourVertices(uint id : SV_DispatchThreadID)
{
    if (id>=_Count) return;
    uint index=CellAddress(NodePosition(id,1));
    StoreContourVertex(index,_Cells[index]);
}

#ifdef WF_DC_REDUCE
[numthreads(THREADS,1,1)]
void ReduceHermite(uint id : SV_DispatchThreadID,uint lane : SV_GroupIndex)
{
    uint width=_BrickSide*_BrickSide*_BrickSide;
    uint logical=_First+id;
    int3 offset=Corner(lane&7u);
    if (_BrickSide==4) offset+=2*Corner(lane>>3);
    int3 p=_NodeMin+(Coord3(logical/width,_NodeSize)*_BrickSide+offset)*_LeafStride;
    bool valid=id<_Count;
    DcNode q=(DcNode)0;
    if (valid)
    {
        if (_GatherLeaves!=0)
        {
            q.solution.w=1;
            GatherHermite(q,p,false);
        }
        else q=_Cells[CellAddress(p)];
    }
    localNodes[lane]=q;
    GroupMemoryBarrierWithGroupSync();
    if (valid && (lane&7u)==0) CollapseLocal(lane,p,_LeafStride,1);
    GroupMemoryBarrierWithGroupSync();
    if (_BrickSide==4 && valid && lane==0) CollapseLocal(lane,p,2*_LeafStride,8);
    GroupMemoryBarrierWithGroupSync();
    if (!valid) return;
    uint index=CellAddress(p);
    // Only the first cell of each brick can be read by a coarser reduction.
    // Finalize the other cells now. Even a failed collapse must retain the
    // first child's QEF so its parent can see the rejected size.
    if (_LeafStride*_BrickSide<_MaxSide && logical%width==0)
        _Cells[index]=localNodes[lane];
    else StoreContourVertex(index,localNodes[lane]);
}
#endif

uint LeafAt(int3 p)
{
    [loop] for (int size=_MaxSide; size>1; size>>=1)
    {
        uint index = CellAddress((p/size)*size);
        if (_CellVertices[index].position.w >= size) return index;
    }
    return CellAddress(p);
}

// Flat minimal-edge traversal. Unit edges have exactly one lower-endpoint owner.
// Interior edges of merged leaves have fewer than three distinct incident leaves.
// SafeCollapse prevents duplicate sign changes along a coarsened edge.
uint Incident(int3 p, int axis, out uint4 polygon)
{
    polygon = 0;
    int u = (axis+1)%3, v = (axis+2)%3;
    if (p[u] == 0 || p[v] == 0) return 0;
    int3 stepVector = LatticeAxis(axis);
    int3 end = p+stepVector;
    bool solid = Value(p)>0;
    if (solid == (Value(end)>0)) return 0;
    int3 du = stepVector.zxy, dv = stepVector.yzx;
    uint4 ring = uint4(LeafAt(p-du-dv),LeafAt(p-dv),LeafAt(p),LeafAt(p-du));
    if (!solid) ring = ring.xwzy;
    uint count = 0;
    [unroll] for (uint i=0; i<4; ++i)
    {
        if (ring[i] == ring[(i+3)&3]) continue;
        if (count == 0) polygon.x = ring[i];
        else if (count == 1) polygon.y = ring[i];
        else if (count == 2) polygon.z = ring[i];
        else polygon.w = ring[i];
        ++count;
    }
    if (count == 4)
    {
        float3 ac = _CellVertices[polygon.x].position.xyz-_CellVertices[polygon.z].position.xyz;
        float3 bd = _CellVertices[polygon.y].position.xyz-_CellVertices[polygon.w].position.xyz;
        if (dot(bd,bd)<dot(ac,ac)) polygon = polygon.yzwx;
    }
    return count;
}

void ShadeCorner(inout Vertex v, float3 face)
{
    if (dot(face,v.normal.xyz) < _CreaseCos || _CreaseCos >= 1) v.normal.xyz = face;
    float3 n = v.normal.xyz;
    float3 tangent = float3(1,0,0)-n*n.x;
    v.tangent = float4(dot(tangent,tangent)>MinGradientSquared ? normalize(tangent) : float3(0,0,1),-1);
    v.position.w = 1;
}

void ContourJob(uint job)
{
    Block block; int3 p;
    FindCell(job,block,p);
#ifdef WF_BOUNDARIES
    uint2 projected = 0;
    bool needsProjection = _MaterialBoundaryMode == CubicBoundary || _ColorBoundaryMode == CubicBoundary;
#endif
    [loop] for (int axis=0; axis<3; ++axis)
    {
        uint4 polygon;
        uint count = Incident(p,axis,polygon);
        [loop] for (uint i=2; i<count; ++i)
        {
            Vertex a = _CellVertices[polygon.x], b = _CellVertices[polygon[i-1]], c = _CellVertices[polygon[i]];
            float3 area = cross(b.position.xyz-a.position.xyz,c.position.xyz-a.position.xyz);
            if (dot(area,area)==0) continue;
#ifndef WF_CONTOUR_COUNT
            float3 face = normalize(area);
            ShadeCorner(a,face); ShadeCorner(b,face); ShadeCorner(c,face);
            if (_EdgeTags!=0)
            {
                float tags=EdgeTags(ReadField(Address(p)),ReadField(Address(p+LatticeAxis(axis))));
                a.position.w=tags; b.position.w=tags; c.position.w=tags;
            }
#endif
#ifdef WF_BOUNDARIES
            if (needsProjection)
            {
                projected = ColumnLabels(p);
                needsProjection = false;
            }
            PartitionSurface(block,a,b,c,projected);
#else
            SetTint(a,SurfaceTint(a)); SetTint(b,SurfaceTint(b)); SetTint(c,SurfaceTint(c));
            OutputSurface(block,a,b,c);
#endif
        }
    }
}

[numthreads(THREADS,1,1)]
void CountContour(uint id : SV_DispatchThreadID)
{
    if (id < _Count) ContourJob(_First+id);
}

[numthreads(THREADS,1,1)]
void EmitContour(uint id : SV_DispatchThreadID)
{
    if (id < _Count && _Status[0]==0) ContourJob(_First+id);
}
