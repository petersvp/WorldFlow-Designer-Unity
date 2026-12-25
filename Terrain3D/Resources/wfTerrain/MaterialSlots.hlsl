// Preserve each chunk's original capacity. Commands are slot-major so a material
// submits all of its chunk ranges in one indirect call, including after local edits.
RWByteAddressBuffer _SlotArgs;
RWStructuredBuffer<uint> _SlotIndices, _Winners;
uint _Slots, _ChunkCount, _Adaptive;

uint Command(uint slot, Chunk c) { return (slot * _ChunkCount + c.slot) * 16; }

[numthreads(GRID_THREADS,1,1)]
void ClearSlots(uint id : SV_DispatchThreadID)
{
    if (id >= _Count) return;
    Chunk c = _Chunks[_First+id];
    for (uint s=0; s<_Slots; ++s) _SlotArgs.Store(Command(s,c),0);
}

bool SlotCell(uint id, out Chunk c, out uint offset, out uint end)
{
    uint address; int2 p;
    offset = end = 0;
    if (!Locate(id,address,c,p)) return false;
    if (any(p < 0) || any(uint2(p) >= c.cells)) return false;
    offset = c.indexBase + 6*(p.y*c.cells.x+p.x);
    end = c.indexBase + (_Adaptive != 0 ? _Draw.Load(c.slot*16) : c.cells.x*c.cells.y*6);
    return offset < end;
}

[numthreads(GRID_THREADS,1,1)]
void CountSlots(uint id : SV_DispatchThreadID)
{
    if (id >= _Count) return;
    Chunk c; uint offset, end;
    if (!SlotCell(id,c,offset,end)) return;
    for (uint i=offset; i<min(end,offset+6); i+=3)
    {
        Vertex a = _Vertices[_Indices[i]], b = _Vertices[_Indices[i+1]], d = _Vertices[_Indices[i+2]];
        float best = -1;
        uint winner = 0;
        for (uint s=0; s<_Slots; ++s)
        {
            float w = WeightOf(a,s) + WeightOf(b,s) + WeightOf(d,s);
            if (w > best) { best = w; winner = s; }
        }
        _Winners[i/3] = winner;
        uint ignored;
        _SlotArgs.InterlockedAdd(Command(winner,c),3,ignored);
    }
}

[numthreads(GRID_THREADS,1,1)]
void PrefixSlots(uint id : SV_DispatchThreadID)
{
    if (id >= _Count) return;
    Chunk c = _Chunks[_First+id];
    uint first = c.indexBase;
    for (uint s=0; s<_Slots; ++s)
    {
        uint address = Command(s,c);
        uint count = _SlotArgs.Load(address);
        _SlotArgs.Store4(address,uint4(0,1,first,0));
        first += count;
    }
}

[numthreads(GRID_THREADS,1,1)]
void ScatterSlots(uint id : SV_DispatchThreadID)
{
    if (id >= _Count) return;
    Chunk c; uint offset, end;
    if (!SlotCell(id,c,offset,end)) return;
    for (uint i=offset; i<min(end,offset+6); i+=3)
    {
        uint address = Command(_Winners[i/3],c);
        uint target;
        _SlotArgs.InterlockedAdd(address,3,target);
        target += _SlotArgs.Load(address+8);
        _SlotIndices[target] = _Indices[i];
        _SlotIndices[target+1] = _Indices[i+1];
        _SlotIndices[target+2] = _Indices[i+2];
    }
}
