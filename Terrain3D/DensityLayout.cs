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
            public int sampleFirst;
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
        int densityChunkCount;
        DualContouringSettings contour;
        bool Dual => contour == null && densityMode == DensityMode.DualMarchingCubes;
        bool LegacyMcTest => contour==null && densityMode==DensityMode.LegacyMcTest;
        bool Transitions => contour == null && densityMode == DensityMode.OctreeMarchingCubesTransvoxel;

        int ChunkIndex(Vector3Int p) => p.x + counts.x * (p.y + counts.y * p.z);
        static int Volume(Vector3Int size) => checked(size.x * size.y * size.z);

        void PlanDensity(TerrainFieldObject owner)
        {
            using var planTrace=new BakeTrace($"{owner.name} deferred={deferred}");
            var s = owner.VolumeSettings;
            contour = s as DualContouringSettings;
            var common = owner.commonSettings;
            if (s is DensityFieldSettings densitySettings) densityMode = densitySettings.meshingMode;
            voxel = s.voxelSize;
            if (!(voxel>0 && s.chunkSize>0 && s.densityBand>0 && s.lodBaseDistance>0))
                throw new ArgumentException("Density requires positive voxel and chunk sizes, density band and LOD distance.");
            bool octree = Transitions || Dual || (contour != null &&
                contour.meshingMode == DualContouringObject.MeshingMode.AdaptiveDualContouring);
            lodPaint=owner.lodPaint;
            manualLod=owner.lodMode==TerrainLodMode.Manual;
            planarLod=owner.CanPaintLod && owner.planarLodMap;
            spatialLod=owner.CanPaintLod && owner.volumeLodMap;
            lodPitch=owner.LodMapPitch;
            lodMapOrigin=owner.LodMapOrigin;
            baseLod=0;
            if (octree) voxel=s.lodRange.Finest(voxel,out baseLod);
            float requested = s.chunkSize / voxel;
            n = Math.Max(1,Mathf.RoundToInt(requested));
            if (octree)
            {
                // Compare against the original ratio so fractional counts snap only once.
                int upper = Mathf.NextPowerOfTwo(Math.Max(1,Mathf.CeilToInt(requested)));
                int lower = Math.Max(1,upper/2);
                n = requested-lower < upper-requested ? lower : upper;
            }
            float side = n*voxel;
            if (!s.TryGetWindow(side,out var first,out counts))
                throw new ArgumentException("Volume terrain requires positive domain dimensions.");
            // Cull before allocating chunk metadata. Keep one touching chunk on
            // exact boundaries to match the inclusive sphere test below.
            if (!LegacyMcTest && RadiusWindow(common.meshGenerationRadius,out var clippedFirst,out var clippedLast))
            {
                var last = Vector3Int.Min(first+counts,clippedLast);
                first = Vector3Int.Max(first,clippedFirst);
                counts = last-first;
                if (counts.x<=0 || counts.y<=0 || counts.z<=0)
                {
                    densityChunks.Clear();
                    densityChunkCount=cellJobs=0;
                    planTrace.Result("outside radius");
                    return;
                }
            }

            bool RadiusWindow(float radius,out Vector3Int min,out Vector3Int max)
            {
                min=max=default;
                if (!deferred || !float.IsFinite(radius)) return false;
                var center=origin-s.chunkingOffset;
                var extent=Vector3.one*Mathf.Abs(radius);
                min=Vector3Int.CeilToInt((center-extent)/side)-Vector3Int.one;
                max=Vector3Int.FloorToInt((center+extent)/side)+Vector3Int.one;
                return true;
            }
            grid = new Vector3Int(checked(n * counts.x), checked(n * counts.y), checked(n * counts.z));
            firstVoxel = first * n;
            fieldMin = s.chunkingOffset + (Vector3)firstVoxel * voxel;
            if (LegacyMcTest)
            {
                if (!baking) throw new InvalidOperationException("Legacy McTest requires baked mesh output.");
                Subdivision=1;
                bounds=s.terrainBounds;
                clipVolume=fieldMin!=bounds.min || fieldMin+(Vector3)grid*voxel!=bounds.max;
                streamDensity=true;
                cellJobs=maxLevel=0;
                densityChunks.Clear();
                densityChunkCount=EstimatedCount(counts);
                planTrace.Result($"Legacy McTest chunks={counts} cellsPerSide={n}");
                return;
            }
            ConfigureDensityStorage();
            Subdivision=1;
            // Internal tiles are independent of scene output. Split the latter only
            // when the working set of a whole output exceeds the field budget.
            while (chunkBake && streamDensity && !FitsStorage(Vector3Int.one*(n/Subdivision)) && n%(Subdivision*2)==0 &&
                n/(Subdivision*2)%tileSide==0) Subdivision*=2;
            bounds = s.terrainBounds;
            clipVolume = !fieldMin.Equals(bounds.min) || !(fieldMin + (Vector3)grid * voxel).Equals(bounds.max);
            densityChunks.Clear();
            densityChunkCount = 0;
            int total = deferred ? 0 : Volume(counts);
            if (lods == null || lods.Length != total)
            {
                lods = new int[total];
                faceMasks = new int[total];
            }
            Array.Clear(faceMasks, 0, total);
            maxLevel = 0;
            if (octree)
            {
                int limitLevels=s.lodRange.Levels(voxel,baseLod,common.maxLOD);
                while (maxLevel < limitLevels && (1 << maxLevel) < tileSide) maxLevel++;
            }
            if (deferred)
            {
                lodOrigin=origin;
                lodRadius=common.meshGenerationRadius;
                lodSpacing=s.lodBaseDistance;
                ClearWindowLevels();
                cellJobs=0;
                densityChunkCount=EstimatedCount(counts);
                planTrace.Result($"grid={grid} counts={counts} estimated={densityChunkCount} voxel={voxel}");
                return;
            }
            float radius2 = common.meshGenerationRadius * common.meshGenerationRadius;
            Vector3 chunkExtent = Vector3.one * side;
            for (int z = 0; z < counts.z; z++)
            for (int x = 0; x < counts.x; x++)
            {
                for (int y = 0; y < counts.y; y++)
                {
                    Vector3Int key = new(x,y,z);
                    Vector3 center = fieldMin + (Vector3)key * side + chunkExtent * 0.5f;
                    float distance2 = new Bounds(center, chunkExtent).SqrDistance(origin);
                    lods[ChunkIndex(key)] = distance2 > radius2 ? -1 :
                        RequestedLevel(new Bounds(center,chunkExtent),distance2,s.lodBaseDistance);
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
            planTrace.Result($"grid={grid} chunks={densityChunks.Count} cells={cellJobs}");
        }

        TerrainLodPaint lodPaint;
        bool manualLod,planarLod,spatialLod;
        bool HasLodMaps => (planarLod || spatialLod) && !lodPaint.Empty;

        float LodBias(Bounds area)
        {
            float planar=planarLod ? lodPaint.Sample(area,lodPitch,false,lodMapOrigin) : 0;
            float spatial=spatialLod ? lodPaint.Sample(area,lodPitch,true,lodMapOrigin) : 0;
            // Preserve the finest positive request across overlapping maps.
            return planar>0 || spatial>0 ? Mathf.Max(planar,spatial) : Mathf.Min(planar,spatial);
        }
        float lodPitch;
        Vector3 lodMapOrigin;
        int baseLod;
        int RequestedLevel(Bounds area,float distance2,float distance)
        {
            int level=Math.Min(baseLod,maxLevel);
            while (!manualLod && level<maxLevel && distance2>=distance*distance) { ++level; distance*=2; }
            if (maxLevel==0 || !HasLodMaps || !Transitions) return level;
            return TerrainLodRange.Bias(level,LodBias(area),maxLevel);
        }

        static int EstimatedCount(Vector3Int size) =>
            (int)Math.Min(int.MaxValue,(double)size.x*size.y*size.z);

        Vector3 lodOrigin;
        float lodRadius,lodSpacing;
        readonly Dictionary<(Vector3Int,int),int> windowLevels=new();

        void ClearWindowLevels()
        {
            windowLevels.Clear();
        }

        // At pass k the coarsest legal level is the minimum of the requested
        // level and each neighbor's level at k-1 plus one. No refinement can
        // propagate farther than maxLevel. Missing neighbors contribute nothing.
        int WindowLevel(Vector3Int key,int pass=0)
        {
            if ((uint)key.x>=counts.x || (uint)key.y>=counts.y || (uint)key.z>=counts.z) return -1;
            if (windowLevels.TryGetValue((key,pass),out int cached)) return cached;
            float side=n*voxel;
            var size=Vector3.one*side;
            var center=fieldMin+(Vector3)key*side+size*.5f;
            float d=new Bounds(center,size).SqrDistance(lodOrigin);
            if (d>lodRadius*lodRadius) return -1;
            int level=RequestedLevel(new Bounds(center,size),d,lodSpacing);
            if (pass>0 && level>1)
                foreach (var direction in directions)
                {
                    int adjacent=WindowLevel(key+direction,pass-1);
                    if (adjacent>=0) level=Math.Min(level,adjacent+1);
                    if (level<=1) break;
                }
            windowLevels[(key,pass)]=level;
            return level;
        }

        // Coalesce complete same-LOD octets, keeping transition-bearing blocks separate
        // so their masks always describe a complete face.
        void ScheduleNode(Vector3Int key, int span)
        {
            if (key.x >= counts.x || key.y >= counts.y || key.z >= counts.z) return;
            int index = ChunkIndex(key), level = lods[index];
            if (span > 1)
            {
                bool merge = !streamDensity && baking && !chunkBake && Transitions && level >= 0 && span <= (1 << level) &&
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
            int before = densityChunks.Count;
            int width = checked(span*n);
            ExpandTiles(key,Vector3Int.zero,width,width,densityChunks);
            if (densityChunks.Count > before) ++densityChunkCount;
        }

        void ExpandTiles(Vector3Int key,Vector3Int first,int width,int sideLength,List<DensityChunk> destination)
        {
            int level=deferred ? WindowLevel(key,Transitions ? maxLevel : 0) : lods[ChunkIndex(key)];
            int stride = Transitions ? 1 << level : 1;
            int maskBits=deferred ? 0 : faceMasks[ChunkIndex(key)];
            if (deferred && Transitions && level>0)
                for (int face=0;face<directions.Length;face++)
                    if (WindowLevel(key+directions[face],maxLevel)==level-1) maskBits|=1<<face;
            int step = streamDensity ? tileSide : width;
            for (int z=first.z; z<first.z+sideLength; z+=step)
            for (int y=first.y; y<first.y+sideLength; y+=step)
            for (int x=first.x; x<first.x+sideLength; x+=step)
            {
                var offset = new Vector3Int(x,y,z);
                var start = key*n+offset;
                var cells = Vector3Int.Min(Vector3Int.one*step,Vector3Int.one*width-offset);
                if (streamDensity && clipVolume)
                {
                    // A dual edge may reference a leaf on the negative side.
                    int reach = Dual || contour != null ? 1 << maxLevel : 0;
                    var min = fieldMin + (Vector3)(start-Vector3Int.one*reach)*voxel;
                    var max = fieldMin + (Vector3)(start+cells)*voxel;
                    if (min.x > bounds.max.x || min.y > bounds.max.y || min.z > bounds.max.z ||
                        max.x < bounds.min.x || max.y < bounds.min.y || max.z < bounds.min.z) continue;
                }
                var size = cells/stride;
                int faces = maskBits;
                for (int axis=0; axis<3; ++axis)
                {
                    if (offset[axis] != 0) faces &= ~(1 << (2*axis));
                    if (offset[axis]+cells[axis] != width) faces &= ~(2 << (2*axis));
                    if (Dual && start[axis]+cells[axis] == grid[axis]) size[axis]++;
                }
                int side = step/stride;
                int jobs = Volume(size);
                for (int bits = faces; bits != 0; bits &= bits-1)
                    jobs = checked(jobs + side*side);
                destination.Add(new DensityChunk { start = start, stride = stride, size = size,
                    side = side, faces = faces, first = cellJobs, count = jobs });
                if (!streamDensity) cellJobs = checked(cellJobs + jobs);
            }
        }
    }
}
