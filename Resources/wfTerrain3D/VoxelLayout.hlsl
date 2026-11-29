#ifndef PIDEV_GPU_VOXEL_LAYOUT_INCLUDED
#define PIDEV_GPU_VOXEL_LAYOUT_INCLUDED

// Shared CPU/GPU contract for voxel records, chunk addressing, and hash-table lookup.
// CPU and GPU agree on 16^3 voxels per chunk. Local x is the fastest-changing axis.
#define GPU_CHUNK_COORD_BITS 4u
#define GPU_CHUNK_SIZE (1u << GPU_CHUNK_COORD_BITS)
#define GPU_CHUNK_COORD_MASK (GPU_CHUNK_SIZE - 1u)
#define GPU_CHUNK_VOXEL_SHIFT (3u * GPU_CHUNK_COORD_BITS)
#define GPU_CHUNK_VOXEL_COUNT (1u << GPU_CHUNK_VOXEL_SHIFT)
#define GPU_CHUNK_VOXEL_MASK (GPU_CHUNK_VOXEL_COUNT - 1u)
#define GPU_VOXEL_STRIDE_BYTES 16

#define GPU_COLOR_CHANNEL_COUNT 4u
#define GPU_COLOR_CHANNEL_BITS 8u
#define GPU_COLOR_CHANNEL_MASK 255u

#define GPU_DENSITY_AIR (-128.0)
#define GPU_DENSITY_SOLID 127.0

// Structured-buffer format (16 bytes):
//   float density; uint materialId; uint packedColor; uint padding;
// packedColor is 0xAABBGGRR (R in bits 0..7, then G, B, A).
// Example: (3, 5, 2) -> local index 2*256 + 5*16 + 3 = 595.
// In chunk 7, that voxel has flat buffer index 7*4096 + 595 = 29267.
struct Voxel
{
    float density;
    uint material;
    uint color;
    uint padding;
};

uint3 ChunkLocalCoordinates(uint localIndex)
{
    return uint3(
        localIndex & GPU_CHUNK_COORD_MASK,
        (localIndex >> GPU_CHUNK_COORD_BITS) & GPU_CHUNK_COORD_MASK,
        localIndex >> (2u * GPU_CHUNK_COORD_BITS));
}

uint ChunkLocalIndex(uint3 local)
{
    return (local.z * GPU_CHUNK_SIZE * GPU_CHUNK_SIZE) +
        (local.y * GPU_CHUNK_SIZE) + local.x;
}

uint ChunkVoxelIndex(uint chunkIndex, uint localIndex)
{
    return (chunkIndex << GPU_CHUNK_VOXEL_SHIFT) | localIndex;
}

#define GPU_HASH_X_MULTIPLIER 73856093u
#define GPU_HASH_Y_MULTIPLIER 19349663u
#define GPU_HASH_Z_MULTIPLIER 83492791u
#define GPU_HASH_FINAL_MULTIPLIER 0x7feb352du

// Keep in sync with GpuMCTest.Hash: CPU planning and GPU lookup share this hash.
uint Hash(int3 p)
{
    uint h = asuint(p.x) * GPU_HASH_X_MULTIPLIER ^
        asuint(p.y) * GPU_HASH_Y_MULTIPLIER ^ asuint(p.z) * GPU_HASH_Z_MULTIPLIER;
    h ^= h >> 16;
    h *= GPU_HASH_FINAL_MULTIPLIER;
    h ^= h >> 15;
    return h;
}

#endif
