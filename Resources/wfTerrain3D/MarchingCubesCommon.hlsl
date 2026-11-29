#ifndef PIDEV_MARCHING_CUBES_COMMON_INCLUDED
#define PIDEV_MARCHING_CUBES_COMMON_INCLUDED

#include "VoxelLayout.hlsl"

// Mesher resources, buffer formats, voxel sampling, and marching-cubes geometry helpers.
#define MC_CORNER_COUNT 8
#define MC_TABLE_ROW_WIDTH 16
#define MC_MAX_TRIANGLES_PER_CUBE 5
#define MC_TABLE_TRIANGLE_INDEX_COUNT (MC_MAX_TRIANGLES_PER_CUBE * 3)
#define MC_EMPTY_CASE_MASK 0u
#define MC_FULL_CASE_MASK 255u
#define MC_SURFACE_EPSILON 1e-10
#define MC_NORMAL_EPSILON_SQUARED 1e-10
#define MC_FACE_NORMAL_EPSILON_SQUARED 1e-12

// These numeric values mirror TileVox.TerrainBoundaryMode.
#define BOUNDARY_MODE_NONE 0
#define BOUNDARY_MODE_FAST 1
#define BOUNDARY_MODE_EXACT 2
#define BOUNDARY_MODE_CUBIC 3

// One vertex is 32 bytes: float3 position, float3 normal, uint color, uint material.
struct Vertex
{
    float3 position;
    float3 normal;
    uint color;
    uint material;
};

struct BoundarySample
{
    // Labels on the crossed voxel edge and the density-zero interpolation fraction.
    uint firstColor;
    uint secondColor;
    uint firstMaterial;
    uint secondMaterial;
    float fraction;
};

struct OutputTriangle
{
    Vertex a;
    Vertex b;
    Vertex c;
};

// Buffer formats:
// _ChunkHash: int4(chunkX, chunkY, chunkZ, voxelChunkIndex); w=-1 means empty.
// _CubeChunks: int4(chunkX, chunkY, chunkZ, activeFlag).
// _Voxels: flat 16-byte Voxel records, chunk-major and x-fastest.
// _TriangleTable: 256 rows of 16 signed ints; -1 terminates each row.
// _TriangleCount: one uint counter; _Triangles: 96-byte records containing three vertices.
StructuredBuffer<int4> _ChunkHash;
StructuredBuffer<int4> _CubeChunks;
StructuredBuffer<Voxel> _Voxels;
StructuredBuffer<int> _TriangleTable;
RWStructuredBuffer<uint> _TriangleCount;
RWStructuredBuffer<OutputTriangle> _Triangles;

uint _CubeStart, _CubeCount;
uint _HashMask;
int3 _TerrainMin, _TerrainMax;
int3 _MesherMin, _MesherMax;
int _SurfaceMinimumY;
int _FlatShading;
int _CubicMaterial;
int _MaterialBoundaryMode;
int _ColorBoundaryMode;
uint _DefaultColor;

Voxel Sample(int3 p)
{
    Voxel result;
    result.density = GPU_DENSITY_AIR;
    result.material = 0u;
    result.color = _DefaultColor;
    result.padding = 0u;
    if (any(p < _TerrainMin) || any(p > _TerrainMax)) return result;

    int3 key = p >> (int)GPU_CHUNK_COORD_BITS;
    uint slot = Hash(key) & _HashMask;
    // The CPU builds a power-of-two table, so masking wraps linear probing.
    [loop]
    for (uint probe = 0u; probe <= _HashMask; ++probe)
    {
        int4 entry = _ChunkHash[slot];
        if (entry.w < 0) break;
        if (all(entry.xyz == key))
        {
            uint3 local = (uint3)(p & (int)GPU_CHUNK_COORD_MASK);
            uint localIndex = ChunkLocalIndex(local);
            return _Voxels[ChunkVoxelIndex((uint)entry.w, localIndex)];
        }
        slot = (slot + 1u) & _HashMask;
    }

    if (p.y < _SurfaceMinimumY) result.density = GPU_DENSITY_SOLID;
    return result;
}

int3 CornerOffset(uint corner)
{
    // The corner table uses the z=0 face for 0..3 and the z=1 face for 4..7.
    if (corner == 0u) return int3(0, 0, 0);
    if (corner == 1u) return int3(1, 0, 0);
    if (corner == 2u) return int3(1, 1, 0);
    if (corner == 3u) return int3(0, 1, 0);
    if (corner == 4u) return int3(0, 0, 1);
    if (corner == 5u) return int3(1, 0, 1);
    if (corner == 6u) return int3(1, 1, 1);
    return int3(0, 1, 1);
}

uint2 EdgeCorners(uint edge)
{
    // Edge IDs match the rows in the uploaded marching-cubes triangle table.
    if (edge == 0u) return uint2(0, 1);
    if (edge == 1u) return uint2(1, 2);
    if (edge == 2u) return uint2(3, 2);
    if (edge == 3u) return uint2(0, 3);
    if (edge == 4u) return uint2(4, 5);
    if (edge == 5u) return uint2(5, 6);
    if (edge == 6u) return uint2(7, 6);
    if (edge == 7u) return uint2(4, 7);
    if (edge == 8u) return uint2(0, 4);
    if (edge == 9u) return uint2(1, 5);
    if (edge == 10u) return uint2(2, 6);
    return uint2(3, 7);
}

float3 DensityNormal(int3 p)
{
    float3 normal = float3(
        Sample(p + int3(-1, 0, 0)).density - Sample(p + int3(1, 0, 0)).density,
        Sample(p + int3(0, -1, 0)).density - Sample(p + int3(0, 1, 0)).density,
        Sample(p + int3(0, 0, -1)).density - Sample(p + int3(0, 0, 1)).density);
    float lengthSquared = dot(normal, normal);
    return lengthSquared > MC_NORMAL_EPSILON_SQUARED
        ? normal * rsqrt(lengthSquared) : float3(0, 1, 0);
}

uint MixColor(uint first, uint second, float t)
{
    uint packed = 0u;
    [unroll]
    for (uint channel = 0u; channel < GPU_COLOR_CHANNEL_COUNT; ++channel)
    {
        uint shift = channel * GPU_COLOR_CHANNEL_BITS;
        packed |= (uint)round(lerp(
            (float)((first >> shift) & GPU_COLOR_CHANNEL_MASK),
            (float)((second >> shift) & GPU_COLOR_CHANNEL_MASK), t)) << shift;
    }
    return packed;
}

// Edge endpoints are interpolated at density zero; the same fraction weights attributes.
float EdgeFraction(float firstDensity, float secondDensity)
{
    float denominator = secondDensity - firstDensity;
    float safeDenominator = abs(denominator) > MC_SURFACE_EPSILON ? denominator : MC_SURFACE_EPSILON;
    // A marching-cubes edge normally straddles zero; keep a defined midpoint for degenerate input.
    return abs(denominator) > MC_SURFACE_EPSILON
        ? saturate(-firstDensity / safeDenominator) : 0.5;
}

Vertex Crossing(int3 origin, uint edge, Voxel corners[MC_CORNER_COUNT],
    float3 cornerNormals[MC_CORNER_COUNT], out BoundarySample boundarySample)
{
    uint2 pair = EdgeCorners(edge);
    Voxel first = corners[pair.x], second = corners[pair.y];
    int3 a = origin + CornerOffset(pair.x);
    int3 b = origin + CornerOffset(pair.y);
    float t = EdgeFraction(first.density, second.density);
    Vertex result;
    result.position = lerp((float3)a, (float3)b, t);
    float3 blendedNormal = lerp(cornerNormals[pair.x], cornerNormals[pair.y], t);
    result.normal = dot(blendedNormal, blendedNormal) > MC_NORMAL_EPSILON_SQUARED
        ? normalize(blendedNormal) : float3(0, 1, 0);
    result.color = _ColorBoundaryMode == BOUNDARY_MODE_NONE ? MixColor(first.color, second.color, t) :
        first.density > 0.0 ? first.color : second.color;
    result.material = first.density > 0.0 ? first.material : second.material;
    boundarySample.firstColor = first.color;
    boundarySample.secondColor = second.color;
    boundarySample.firstMaterial = first.material;
    boundarySample.secondMaterial = second.material;
    boundarySample.fraction = t;
    return result;
}

float3 CrossingPosition(int3 origin, uint edge, Voxel corners[MC_CORNER_COUNT])
{
    uint2 pair = EdgeCorners(edge);
    int3 a = origin + CornerOffset(pair.x);
    int3 b = origin + CornerOffset(pair.y);
    float t = EdgeFraction(corners[pair.x].density, corners[pair.y].density);
    return lerp((float3)a, (float3)b, t);
}

bool CubeOrigin(uint index, out int3 origin)
{
    uint chunkIndex = index >> GPU_CHUNK_VOXEL_SHIFT;
    uint localIndex = index & GPU_CHUNK_VOXEL_MASK;
    int4 chunk = _CubeChunks[chunkIndex];
    origin = chunk.xyz * (int)GPU_CHUNK_SIZE + (int3)ChunkLocalCoordinates(localIndex);
    if (any(origin < _MesherMin) || any(origin > _MesherMax)) return false;
    if (chunk.w != 0) return true;

    // Inactive chunks are retained only for cubes touching the one-cell terrain boundary.
    return origin.x == _TerrainMin.x - 1 || origin.x == _TerrainMax.x ||
        origin.z == _TerrainMin.z - 1 || origin.z == _TerrainMax.z ||
        origin.y == _TerrainMin.y - 1 || origin.y == _TerrainMax.y;
}

#endif
