#ifndef PIDEV_MARCHING_CUBES_CUBIC_INCLUDED
#define PIDEV_MARCHING_CUBES_CUBIC_INCLUDED

#include "MarchingCubesCommon.hlsl"

// Cubic-mode label selection from projected faces and connected vertical cubes.
#define MC_PROJECTION_FACE_CORNER_COUNT 4
#define MC_BOTTOM_FACE_CORNERS_MASK 0x33u
#define MC_TOP_FACE_CORNERS_MASK 0xCCu
#define MC_TOP_PROJECTION_COS_40_DEGREES 0.76604444

struct CubeSurfaceInfo
{
    float surfaceArea;
    float3 areaWeightedNormal;
    uint material;
    uint color;
    uint topSolid;
    uint bottomSolid;
};

// The y-bottom face is corners 0,1,4,5; the y-top face is corners 2,3,6,7.
uint ProjectionCorner(uint axis, bool positive, uint index)
{
    if (axis == 1u)
    {
        if (positive)
        {
            if (index == 0u) return 2u;
            if (index == 1u) return 3u;
            if (index == 2u) return 6u;
            return 7u;
        }
        if (index == 0u) return 0u;
        if (index == 1u) return 1u;
        if (index == 2u) return 4u;
        return 5u;
    }
    if (axis == 0u)
    {
        if (positive)
        {
            if (index == 0u) return 1u;
            if (index == 1u) return 2u;
            if (index == 2u) return 5u;
            return 6u;
        }
        if (index == 0u) return 0u;
        if (index == 1u) return 3u;
        if (index == 2u) return 4u;
        return 7u;
    }
    if (positive)
    {
        if (index == 0u) return 4u;
        if (index == 1u) return 5u;
        if (index == 2u) return 6u;
        return 7u;
    }
    return index;
}

uint DominantProjectedMaterial(Voxel corners[MC_CORNER_COUNT], uint axis, bool positive)
{
    uint dominant = corners[ProjectionCorner(axis, positive, 0u)].material;
    uint dominantCount = 0u;
    [unroll]
    for (uint candidateIndex = 0u; candidateIndex < MC_PROJECTION_FACE_CORNER_COUNT; ++candidateIndex)
    {
        uint candidate = corners[ProjectionCorner(axis, positive, candidateIndex)].material;
        uint count = 0u;
        [unroll]
        for (uint corner = 0u; corner < MC_PROJECTION_FACE_CORNER_COUNT; ++corner)
            if (corners[ProjectionCorner(axis, positive, corner)].material == candidate) ++count;
        // Strict comparison preserves the first projected corner's label on a tie.
        if (count > dominantCount)
        {
            dominant = candidate;
            dominantCount = count;
        }
    }
    return dominant;
}

uint DominantProjectedColor(Voxel corners[MC_CORNER_COUNT], uint axis, bool positive)
{
    uint dominant = corners[ProjectionCorner(axis, positive, 0u)].color;
    uint dominantCount = 0u;
    [unroll]
    for (uint candidateIndex = 0u; candidateIndex < MC_PROJECTION_FACE_CORNER_COUNT; ++candidateIndex)
    {
        uint candidate = corners[ProjectionCorner(axis, positive, candidateIndex)].color;
        uint count = 0u;
        [unroll]
        for (uint corner = 0u; corner < MC_PROJECTION_FACE_CORNER_COUNT; ++corner)
            if (corners[ProjectionCorner(axis, positive, corner)].color == candidate) ++count;
        if (count > dominantCount)
        {
            dominant = candidate;
            dominantCount = count;
        }
    }
    return dominant;
}

CubeSurfaceInfo GetCubeSurfaceInfo(int3 origin, Voxel corners[MC_CORNER_COUNT], uint mask)
{
    CubeSurfaceInfo info;
    info.surfaceArea = 0.0;
    info.areaWeightedNormal = float3(0, 0, 0);
    info.material = 0u;
    info.color = 0u;
    info.bottomSolid = (mask & MC_BOTTOM_FACE_CORNERS_MASK) != 0u ? 1u : 0u;
    info.topSolid = (mask & MC_TOP_FACE_CORNERS_MASK) != 0u ? 1u : 0u;
    if (mask == MC_EMPTY_CASE_MASK || mask == MC_FULL_CASE_MASK) return info;

    uint rowStart = mask * MC_TABLE_ROW_WIDTH;
    [loop]
    for (uint entry = 0u; entry < MC_TABLE_TRIANGLE_INDEX_COUNT; entry += 3u)
    {
        int first = _TriangleTable[rowStart + entry];
        if (first < 0) break;
        float3 a = CrossingPosition(origin, (uint)first, corners);
        float3 b = CrossingPosition(origin, (uint)_TriangleTable[rowStart + entry + 2u], corners);
        float3 c = CrossingPosition(origin, (uint)_TriangleTable[rowStart + entry + 1u], corners);
        float3 areaNormal = cross(b - a, c - a);
        info.surfaceArea += length(areaNormal);
        info.areaWeightedNormal += areaNormal;
    }

    // Within 40 degrees of vertical, prefer the top/bottom projection; otherwise choose a wall.
    float normalLength = length(info.areaWeightedNormal);
    uint projectionAxis = 1u;
    bool positive = true;
    if (normalLength > MC_SURFACE_EPSILON)
    {
        if (info.areaWeightedNormal.y >= normalLength * MC_TOP_PROJECTION_COS_40_DEGREES)
        {
            projectionAxis = 1u;
            positive = true;
        }
        else if (info.areaWeightedNormal.y <= -normalLength * MC_TOP_PROJECTION_COS_40_DEGREES)
        {
            projectionAxis = 1u;
            positive = false;
        }
        else if (abs(info.areaWeightedNormal.x) >= abs(info.areaWeightedNormal.z))
        {
            projectionAxis = 0u;
            positive = info.areaWeightedNormal.x >= 0.0;
        }
        else
        {
            projectionAxis = 2u;
            positive = info.areaWeightedNormal.z >= 0.0;
        }
    }
    info.material = DominantProjectedMaterial(corners, projectionAxis, positive);
    info.color = DominantProjectedColor(corners, projectionAxis, positive);
    return info;
}

CubeSurfaceInfo SampleCubeSurfaceInfo(int3 origin)
{
    Voxel corners[MC_CORNER_COUNT];
    uint mask = 0u;
    [unroll]
    for (uint corner = 0u; corner < MC_CORNER_COUNT; ++corner)
    {
        corners[corner] = Sample(origin + CornerOffset(corner));
        if (corners[corner].density > 0.0) mask |= 1u << corner;
    }
    return GetCubeSurfaceInfo(origin, corners, mask);
}

#endif
