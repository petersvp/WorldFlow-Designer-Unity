using System;
using System.Collections.Generic;
using UnityEngine;
using DensityMode = PiDev.WorldFlow.Terrain.DensityFieldObject.MeshingMode;

namespace PiDev.WorldFlow.Terrain
{
    internal partial class TerrainMesher
    {
        // Work ranges address regular cells first, then the transition tiles of the
        // coarse owner. A dual cell belongs to the chunk containing its primal vertex.
        struct DensityChunk
        {
            public Vector3Int start;
            public int stride;
            public Vector3Int size;
            public int faces;
            public int first, count, side, output;
        }

        readonly List<DensityChunk> densityChunks = new();
        static readonly Vector3Int[] directions =
        {
            Vector3Int.left, Vector3Int.right, Vector3Int.down, Vector3Int.up,
            new(0,0,-1), new(0,0,1)
        };
        int[] lods, faceMasks;
        Vector3Int grid, counts, firstVoxel, sampleSize;
        Vector3 fieldMin;
        int n, maxLevel, cellJobs, samples, densityRebuilt;
        float voxel;
        DensityMode densityMode;
        bool densityOutput;
        DualContouringSettings contour;
        bool Dual => contour == null && densityMode == DensityMode.DualMarchingCubes;
        bool Transitions => contour == null && densityMode == DensityMode.OctreeMarchingCubesTransvoxel;

        int ChunkIndex(Vector3Int p) => p.x + counts.x * (p.y + counts.y * p.z);
        static int Volume(Vector3Int size) => checked(size.x * size.y * size.z);

        void PlanDensity(TerrainFieldObject owner)
        {
            var s = owner.VolumeSettings;
            contour = s as DualContouringSettings;
            var common = owner.commonSettings;
            if (s is DensityFieldSettings densitySettings) densityMode = densitySettings.meshingMode;
            counts = s.chunkCounts;
            voxel = s.voxelSize;
            n = Mathf.RoundToInt(s.chunkSize / voxel);
            if (voxel <= 0 || n < 1 || !Mathf.Approximately(n * voxel, s.chunkSize) ||
                counts.x < 1 || counts.y < 1 || counts.z < 1 || s.densityBand <= 0 || s.lodBaseDistance <= 0)
                throw new ArgumentException("Density needs positive dimensions and an integral number of voxels per chunk.");
            grid = new Vector3Int(checked(n * counts.x), checked(n * counts.y), checked(n * counts.z));
            firstVoxel = s.firstChunk * n;
            fieldMin = s.chunkingOffset + (Vector3)firstVoxel * voxel;
            sampleSize = grid + Vector3Int.one * 3; // shared endpoint and centered gradient halo
            samples = Volume(sampleSize);
            Vector3 extent = (Vector3)grid * voxel;
            bounds = new Bounds(fieldMin + extent * 0.5f, extent);
            densityChunks.Clear();
            int total = Volume(counts);
            if (lods == null || lods.Length != total)
            {
                lods = new int[total];
                faceMasks = new int[total];
            }
            Array.Clear(faceMasks, 0, total);
            maxLevel = 0;
            if (Transitions || Dual || (contour != null &&
                contour.meshingMode == DualContouringObject.MeshingMode.AdaptiveDualContouring))
            {
                if (!Mathf.IsPowerOfTwo(n)) throw new ArgumentException("Octree chunks require a power-of-two voxel count per axis.");
                while (maxLevel < common.maxLOD && (1 << maxLevel) < n) maxLevel++;
            }
            if (maxLevel > 0 && s.resolutionMap != null && !s.resolutionMap.isReadable)
                throw new ArgumentException("Enable Read/Write on the density resolution map.");
            float radius2 = common.meshGenerationRadius * common.meshGenerationRadius;
            Vector3 chunkExtent = Vector3.one * s.chunkSize;
            for (int z = 0; z < counts.z; z++)
            for (int x = 0; x < counts.x; x++)
            {
                int limit = maxLevel;
                if (maxLevel > 0 && s.resolutionMap != null)
                {
                    var map = s.resolutionMap;
                    float detail = 0;
                    for (int v = z * map.height / counts.z; v < ((z+1)*map.height + counts.z-1)/counts.z; v++)
                    for (int u = x * map.width / counts.x; u < ((x+1)*map.width + counts.x-1)/counts.x; u++)
                        detail = Mathf.Max(detail, map.GetPixel(u,v).r);
                    limit = Mathf.RoundToInt((1 - Mathf.Clamp01(detail)) * maxLevel);
                }
                for (int y = 0; y < counts.y; y++)
                {
                    Vector3Int key = new(x,y,z);
                    Vector3 center = fieldMin + (Vector3)key * s.chunkSize + chunkExtent * 0.5f;
                    float distance2 = new Bounds(center, chunkExtent).SqrDistance(origin);
                    int level = 0;
                    float distance = s.lodBaseDistance;
                    while (level < limit && distance2 >= distance * distance)
                    {
                        level++;
                        distance *= 2;
                    }
                    lods[ChunkIndex(key)] = distance2 > radius2 ? -1 : level;
                }
            }

            // Refinement propagates at most one face per level. A transition belongs
            // only to the coarse side, never both neighbors.
            if (Transitions)
            {
                for (int pass = 0; pass <= maxLevel; pass++)
                {
                    bool changed = false;
                    for (int z = 0; z < counts.z; z++)
                    for (int y = 0; y < counts.y; y++)
                    for (int x = 0; x < counts.x; x++)
                    {
                        var key = new Vector3Int(x,y,z);
                        int current = ChunkIndex(key);
                        if (lods[current] <= 0) continue;
                        for (int face = 0; face < directions.Length; face++)
                        {
                            var q = key + directions[face];
                            if (q.x < 0 || q.y < 0 || q.z < 0 || q.x >= counts.x || q.y >= counts.y || q.z >= counts.z) continue;
                            int neighbor = lods[ChunkIndex(q)];
                            if (neighbor < 0) continue;
                            if (lods[current] > neighbor + 1)
                            {
                                lods[current] = neighbor + 1;
                                changed = true;
                            }
                        }
                    }
                    if (!changed) break;
                }
                for (int z = 0; z < counts.z; z++)
                for (int y = 0; y < counts.y; y++)
                for (int x = 0; x < counts.x; x++)
                {
                    var key = new Vector3Int(x,y,z);
                    int current = ChunkIndex(key);
                    if (lods[current] <= 0) continue;
                    for (int face = 0; face < directions.Length; face++)
                    {
                        var q = key + directions[face];
                        if (q.x < 0 || q.y < 0 || q.z < 0 || q.x >= counts.x || q.y >= counts.y || q.z >= counts.z) continue;
                        if (lods[ChunkIndex(q)] == lods[current]-1) faceMasks[current] |= 1 << face;
                    }
                }
            }
            cellJobs = 0;
            ScheduleNode(Vector3Int.zero, Mathf.NextPowerOfTwo(Math.Max(counts.x, Math.Max(counts.y, counts.z))));
        }

        // Coalesce complete same-LOD octets, keeping transition-bearing blocks separate
        // so their masks always describe a complete face.
        void ScheduleNode(Vector3Int key, int span)
        {
            if (key.x >= counts.x || key.y >= counts.y || key.z >= counts.z) return;
            int index = ChunkIndex(key), level = lods[index];
            if (span > 1)
            {
                bool merge = baking && !chunkBake && Transitions && level >= 0 && span <= (1 << level) &&
                    key.x+span <= counts.x && key.y+span <= counts.y && key.z+span <= counts.z;
                for (int z = 0; merge && z < span; z++)
                for (int y = 0; merge && y < span; y++)
                for (int x = 0; merge && x < span; x++)
                {
                    int i = ChunkIndex(key + new Vector3Int(x,y,z));
                    merge = lods[i] == level && faceMasks[i] == 0;
                }
                if (!merge)
                {
                    int half = span / 2;
                    for (int i = 0; i < 8; i++)
                        ScheduleNode(key + new Vector3Int(i&1,(i>>1)&1,i>>2)*half,half);
                    return;
                }
            }
            if (level < 0) return;
            int stride = Transitions ? 1 << level : 1;
            int side = checked(span*n)/stride;
            Vector3Int size = Vector3Int.one * side;
            if (Dual)
                for (int axis = 0; axis < 3; axis++)
                    if (key[axis]+1 == counts[axis]) size[axis]++;
            int jobs = Volume(size);
            for (int bits = faceMasks[index]; bits != 0; bits &= bits-1)
                jobs = checked(jobs + side*side);
            densityChunks.Add(new DensityChunk { start = key*n, stride = stride, size = size,
                side = side, faces = faceMasks[index], first = cellJobs, count = jobs });
            cellJobs = checked(cellJobs + jobs);
        }
    }
}
