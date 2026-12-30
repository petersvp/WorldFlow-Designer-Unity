using System;
using System.Collections.Generic;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    internal partial class TerrainMesher
    {
        readonly bool chunkBake;
        readonly List<DensityChunk> bakeJobs = new();
        readonly List<BoundsInt> nodeRegions = new();
        readonly List<BoundsInt> touchedSamples = new();
        int[] previousLods;
        int previousMode, previousSide;
        float previousError, previousCrease;
        Vector3Int previousFirst;
        MeshingVertexChannels previousChannels;
        public bool FullChunkBake { get; private set; }

        void DirtySamples(Bounds region, out Vector3Int low, out Vector3Int high)
        {
            // Include the gradient halo and round out fractional lattice locations.
            low = Vector3Int.Max(-Vector3Int.one,
                Vector3Int.FloorToInt((region.min-fieldMin)/voxel)-Vector3Int.one);
            high = Vector3Int.Min(grid+Vector3Int.one,
                Vector3Int.CeilToInt((region.max-fieldMin)/voxel)+Vector3Int.one);
        }

        bool PlanChunkBake(TerrainFieldObject owner, List<Bounds> dirty)
        {
            using var planTrace=new BakeTrace($"{owner.name} dirty={dirty?.Count ?? 0} deferred={deferred}");
            // Editor windows sample their own halos from source data. The previous
            // GPU field, LOD window and mesh hierarchy do not define edit scope.
            if (deferred)
            {
                FullChunkBake=dirty==null;
                CollectTouchedSamples(dirty);
                planTrace.Result($"local={!FullChunkBake} deferred");
                return !FullChunkBake;
            }
            int algorithm = contour != null ? (int)contour.meshingMode : (int)densityMode;
            float error = contour != null ? contour.maxGeometricError : ((DensityFieldSettings)owner.VolumeSettings).dualError;
            float crease = contour != null ? contour.creaseAngle : 0;
            var channels = Channels(owner.commonSettings);
            bool local = dirty != null && previousLods != null && previousLods.Length == lods.Length &&
                previousFirst == firstVoxel && previousMode == algorithm && previousSide == n &&
                previousError == error && previousCrease == crease && previousChannels == channels;
            if (local)
                for (int i=0; i<lods.Length; ++i)
                    if (previousLods[i] != lods[i]) { local = false; break; }
            FullChunkBake = !local;
            if (!local)
            {
                if (previousLods == null || previousLods.Length != lods.Length) previousLods = new int[lods.Length];
                Array.Copy(lods,previousLods,lods.Length);
                previousFirst = firstVoxel;
                previousMode = algorithm;
                previousSide = n;
                previousError = error;
                previousCrease = crease;
                previousChannels = channels;
            }
            CollectTouchedSamples(local ? dirty : null);

            // Dual and Hermite cells span chunk boundaries. Positive-side owners
            // also consult the leaf immediately before their minimum corner.
            bool incident = Dual || contour != null;
            cellJobs = 0;
            for (int i=0; i<densityChunks.Count; ++i)
            {
                var block = densityChunks[i];
                if (local && !Touches(block.start/n*n,incident)) continue;
                var job = block;
                job.first = cellJobs;
                job.output = baking ? bakeJobs.Count : i;
                bakeJobs.Add(job);
                if (!streamDensity) cellJobs = checked(cellJobs+job.count);
            }

            // Octree nodes never collapse across base chunks. Rebuild only trees
            // touching the changed samples; adjacent owners reuse the cached trees.
            if (!streamDensity && local && incident && bakeJobs.Count > 0)
            {
                for (int z=0; z<counts.z; z++)
                for (int y=0; y<counts.y; y++)
                for (int x=0; x<counts.x; x++)
                {
                    var start = new Vector3Int(x,y,z)*n;
                    if (Touches(start,false)) nodeRegions.Add(new BoundsInt(start,Vector3Int.one*n));
                }
            }
            planTrace.Result($"local={local} jobs={bakeJobs.Count} cells={cellJobs} nodes={nodeRegions.Count}");
            return local;
        }

        void CollectTouchedSamples(List<Bounds> dirty)
        {
            touchedSamples.Clear();
            if (dirty!=null)
            {
                foreach (var region in dirty)
                {
                    DirtySamples(region,out var low,out var high);
                    // A change can switch the projected source anywhere in a connected column.
                    if (high.y < 0 || low.y > grid.y) continue;
                    // McTest scans only within the independently meshed chunk.
                    if (CubicCuts && !LegacyMcTest) { low.y = 0; high.y = grid.y; }
                    if (low.x <= high.x && low.y <= high.y && low.z <= high.z)
                        touchedSamples.Add(new BoundsInt(low,high-low+Vector3Int.one));
                }
            }
        }

        bool Touches(Vector3Int start, bool incident)
        {
            // Each incident octant has its own LOD, including edge and corner neighbors.
            const int octants = 8;
            for (int bits=0; bits<(incident ? octants : 1); ++bits)
            {
                var prior = new Vector3Int(bits&1,(bits>>1)&1,bits>>2);
                var key = start/n-prior;
                if (key.x < 0 || key.y < 0 || key.z < 0) continue;
                int span = 1 << Math.Max(0,lods[ChunkIndex(key)]);
                var low = start-prior*span;
                var high = start+(Vector3Int.one-prior)*n;
                foreach (var samplesChanged in touchedSamples)
                {
                    var min = samplesChanged.min;
                    var max = samplesChanged.max;
                    if (min.x <= high.x && min.y <= high.y && min.z <= high.z &&
                        max.x > low.x && max.y > low.y && max.z > low.z) return true;
                }
            }
            return false;
        }

        void RunNodes(int kernel, int step = 1)
        {
            foreach (var r in nodeRegions)
            {
                SetTriple("_NodeMin",r.min);
                SetTriple("_NodeSize",r.size/step);
                Run(kernel,Volume(r.size/step));
            }
        }

        int OutputSide => n/Subdivision;
        Vector3Int ChunkKey(int i) => firstVoxel/OutputSide+bakeJobs[i].start/OutputSide;

        // Count and emit are batched. One readback covers the dirty ranges in
        // descriptor order. CPU clipping and submesh assignment stay per chunk.
        public IEnumerable<int> ReadChunks(TerrainCommonSettings settings, Action<Vector3Int,Mesh> assign)
        {
            if (!densityOutput)
            {
                foreach (var step in ReadHeightChunks(settings,assign)) yield return step;
                yield break;
            }
            if (LegacyMcTest)
            {
                if (batchOwner==null || scheduled==0) yield break;
#if UNITY_EDITOR
                if (deferred && !Application.isPlaying && SystemInfo.supportsAsyncGPUReadback)
                {
                    foreach (var step in ReadMcSurfaces(settings,assign)) yield return step;
                    yield break;
                }
#endif
                using var worker=new ChunkMeshWorker(this,settings);
                foreach (var step in worker.Pump(RunMcTest(worker,null),assign)) yield return step;
                yield break;
            }
            if (streamDensity)
            {
                if (deferred && batchOwner!=null)
                {
                    foreach (var step in StreamWindows(assign)) yield return step;
                }
                else if (bakeJobs.Count != 0) foreach (var step in RunDensityBatches(assign,null)) yield return step;
                yield break;
            }
            var stream = new Vertex[vertexCount];
            if (vertexCount > 0) vertices.GetData(stream,0,0,vertexCount);
            bool hasGeometry = false;
            int first = 0;
            for (int i=0; i<bakeJobs.Count; ++i)
            {
                int count = (int)countsReadback[i*CommandWords];
                var key = ChunkKey(i);
                adaptiveCounts?.Add((key,count));
                if (count == 0)
                {
                    assign(key,null);
                    continue;
                }
                var data = new Vertex[count];
                Array.Copy(stream,first,data,0,count);
                first += count;
                var mesh = BuildTriangleStream(settings,data);
                if (dispatchTimes != null && mesh.vertexCount > 0) hasGeometry = true;
                mesh.name = $"C({key.x},{key.y},{key.z})";
                assign(key,mesh);
            }
            if (dispatchTimes != null && vertexCount > 0 && !hasGeometry)
                BakeTrace.Warning("The GPU emitted terrain triangles, but clipping or degenerate triangle removal discarded all of them.");
        }
    }
}
