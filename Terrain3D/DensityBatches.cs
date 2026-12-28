using System;
using System.Collections.Generic;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    internal partial class TerrainMesher
    {
        // Keep small fields cached for incremental edits. Large fields reuse one
        // working set. All positions, LOD lookups and ownership remain global.
        const int CachedSamples = 1024 * 1024;
        const int TileCells = 32;
        const int BatchCells = int.MaxValue / MaxCaseIndices;
        const int SamplePadding = 3; // shared endpoint plus two gradient samples
        readonly List<DensityChunk> batchJobs = new();
        Vector3Int storageMin, storageSize;
        TerrainFieldObject batchOwner;
        int tileSide, sampleBudget, sampleBytes;
        bool streamDensity, firstBatch, lastBatch;
        public int DensityBatchCount { get; private set; }
        public long BatchDispatchCount { get; private set; }
        public double BatchSubmitMs { get; private set; }
        public int NonemptyChunks { get; private set; }

        bool FitsStorage(Vector3Int size)
        {
            long x = size.x + (long)SamplePadding;
            long y = size.y + (long)SamplePadding;
            long z = size.z + (long)SamplePadding;
            return x <= sampleBudget/y/z;
        }

        void ConfigureDensityStorage()
        {
            // Keep the persistent cache small. Streaming can use half the working
            // set for fields, then spend the remaining bytes on counted geometry.
            const int PaintBytes=2*sizeof(float), ColumnBytes=4*sizeof(float);
            const int DualScratchBytes=8*sizeof(float); // links, gradients and features
            int fieldBytes=(PaletteWords+(Dual ? PositionWords : 0))*FieldStride;
            sampleBytes=fieldBytes+PaintBytes+ColumnBytes;
            if (Dual) sampleBytes+=fieldBytes+DualScratchBytes;
            if (contour!=null) sampleBytes+=fieldBytes+VertexStride;
            sampleBudget=(int)Math.Min(CachedSamples,SystemInfo.maxGraphicsBufferSize/VertexStride);
            streamDensity = deferred || !FitsStorage(grid);
            tileSide = n;
            if (!streamDensity) return;
            sampleBudget=(int)Math.Min(TerrainGpuBudget/(2*sampleBytes),SystemInfo.maxGraphicsBufferSize/VertexStride);
            const int CutTileCells=16;
            tileSide = Math.Min(n,ExactCuts && baking ? CutTileCells : TileCells);
            // Both dual algorithms need the previous incident leaf. Cubic
            // projection must see the complete vertical column across batches.
            while (true)
            {
                int width = tileSide * (Dual || contour != null ? 2 : 1);
                if (FitsStorage(new Vector3Int(width,CubicCuts ? grid.y : width,width))) break;
                if (tileSide == 1) throw new InvalidOperationException("A single terrain column exceeds the density working set.");
                tileSide /= 2;
            }
        }

        void BindDensityStorage(Vector3Int low, Vector3Int size, List<DensityChunk> jobs)
        {
            storageMin = low;
            storageSize = size;
            sampleSize = size + Vector3Int.one*SamplePadding;
            samples = Volume(sampleSize);
            if (!deferred) Reserve(ref field,checked(samples*fieldWords),FieldStride);
            Reserve(ref blocks,jobs.Count,BlockStride);
            blocks.SetData(jobs);
            SetTriple("_StorageMin",low);
            SetTriple("_StorageSize",size);
        }

        BoundsInt BatchRegion(DensityChunk job)
        {
            Vector3Int low = job.start;
            Vector3Int high = Vector3Int.Min(grid,low + job.size*job.stride);
            if (Dual || contour != null)
            {
                int side = 1 << maxLevel;
                low = Vector3Int.Max(Vector3Int.zero,low-Vector3Int.one*side);
            }
            if (CubicCuts) { low.y = 0; high.y = grid.y; }
            return new BoundsInt(low,high-low);
        }

        Mesh BuildTriangleStream(TerrainCommonSettings settings, Vertex[] data)
        {
            var surface = IndexSurface(data);
            return BuildMesh(settings,surface.vertices,surface.indices);
        }

        // Depth-first subdivision bounds the live priority list by tree depth.
        // Every leaf is one complete MeshFilter, including all its sampling tiles.
        IEnumerable<int> StreamWindows(Action<Vector3Int,Mesh> assign)
        {
            using var worker=new ChunkMeshWorker(this,batchOwner.commonSettings);
            foreach (var step in worker.Pump(ScheduleWindows(assign,worker),assign)) yield return step;
            scheduled=completed;
            fieldValid=true;
            batchOwner=null;
        }

        IEnumerable<int> ScheduleWindows(Action<Vector3Int,Mesh> assign,ChunkMeshWorker worker)
        {
            const int MaxWindowTiles=512, PlanningSlice=4096;
            var extent=counts*Subdivision;
            var stack=new Stack<BoundsInt>();
            stack.Push(new BoundsInt(Vector3Int.zero,extent));
            var children=new List<(double score,BoundsInt region)>(8);
            int remaining=PlanningSlice;
            var previousBrush=brush;
            scheduled=EstimatedCount(extent);
            densityRebuilt=0;
            while (stack.Count>0)
            {
                if (--remaining==0) { remaining=PlanningSlice; yield return 0; }
                if (previousBrush!=brush)
                {
                    previousBrush=brush;
                    children.Clear();
                    foreach (var pending in stack)
                    {
                        var span=(Vector3)pending.size*(OutputSide*voxel);
                        var middle=fieldMin+(Vector3)pending.min*(OutputSide*voxel)+span*.5f;
                        children.Add((Priority(new Bounds(middle,span)),pending));
                    }
                    children.Sort((a,b)=>b.score.CompareTo(a.score));
                    stack.Clear();
                    foreach (var child in children) stack.Push(child.region);
                }
                var region=stack.Pop();
                var start=region.min*OutputSide;
                var regionSize=(Vector3)region.size*(OutputSide*voxel);
                var regionCenter=fieldMin+(Vector3)start*voxel+regionSize*.5f;
                // Radius selection belongs to base chunks, even when output is split.
                float reach=lodRadius+(Subdivision>1 ? n*voxel*Mathf.Sqrt(3) : 0);
                if (new Bounds(regionCenter,regionSize).SqrDistance(lodOrigin)>reach*reach) continue;
                if (!FullChunkBake)
                {
                    var padded=new BoundsInt(start,region.size*OutputSide);
                    padded.min-=Vector3Int.one*(1<<maxLevel);
                    padded.max+=Vector3Int.one;
                    bool touched=false;
                    foreach (var r in touchedSamples)
                        if (r.xMin < padded.xMax && r.xMax > padded.xMin &&
                            r.yMin < padded.yMax && r.yMax > padded.yMin &&
                            r.zMin < padded.zMax && r.zMax > padded.zMin)
                        {
                            touched=true;
                            break;
                        }
                    if (!touched) continue;
                }
                if (region.size!=Vector3Int.one)
                {
                    children.Clear();
                    var mid=region.min+region.size/2;
                    for (int i=0;i<8;i++)
                    {
                        var lo=region.min;
                        var hi=region.max;
                        for (int axis=0;axis<3;axis++)
                            if ((i&(1<<axis))==0) hi[axis]=mid[axis]; else lo[axis]=mid[axis];
                        if (lo.x==hi.x || lo.y==hi.y || lo.z==hi.z) continue;
                        var size=(Vector3)(hi-lo)*(OutputSide*voxel);
                        var center=fieldMin+(Vector3)lo*(OutputSide*voxel)+size*.5f;
                        children.Add((Priority(new Bounds(center,size)),new BoundsInt(lo,hi-lo)));
                    }
                    children.Sort((a,b)=>b.score.CompareTo(a.score));
                    foreach (var child in children) stack.Push(child.region);
                    continue;
                }
                var key=start/n;
                if (WindowLevel(key)<0) continue;
                int before=bakeJobs.Count;
                ExpandTiles(key,start-key*n,n,OutputSide,bakeJobs);
                if (before!=bakeJobs.Count) ++densityRebuilt;
                if (bakeJobs.Count<MaxWindowTiles) continue;
                foreach (var step in FlushWindow()) yield return step;
            }
            if (bakeJobs.Count!=0)
                foreach (var step in FlushWindow()) yield return step;
            IEnumerable<int> FlushWindow()
            {
                if (!FullChunkBake) scheduled=densityRebuilt;
                PrioritizeDensity();
                foreach (var step in RunDensityBatches(assign,null,worker)) yield return step;
                bakeJobs.Clear();
                ClearWindowLevels();
            }
        }

        // Weld a chunk incrementally. The hash table retains indices, not copies
        // of the six float4s, and collisions are checked against the actual data.
        class ChunkSurface
        {
            readonly Dictionary<int,int> heads=new();
            readonly List<int> next=new(), triangles=new();
            readonly List<Vertex> unique=new();
            public readonly Queue<(Vertex[] vertices,int[] indices)> ready=new();

            public void Append(Vertex[] input,int first,int count)
            {
                for (int i=first;i<first+count;i++)
                {
                    var v=input[i];
                    int hash=HashCode.Combine(v.position,v.normal,v.tangent,v.uv,v.weights,v.ids);
                    int head=heads.TryGetValue(hash,out int found) ? found : -1;
                    int index=head;
                    for (;index>=0;index=next[index])
                    {
                        var u=unique[index];
                        if (u.position.Equals(v.position) && u.normal.Equals(v.normal) && u.tangent.Equals(v.tangent) &&
                            u.uv.Equals(v.uv) && u.weights.Equals(v.weights) && u.ids.Equals(v.ids)) break;
                    }
                    if (index<0)
                    {
                        heads[hash]=index=unique.Count;
                        unique.Add(v);
                        next.Add(head);
                    }
                    triangles.Add(index);
                }
            }

            public void Complete()
            {
                ready.Enqueue((unique.ToArray(),triangles.ToArray()));
                heads.Clear(); next.Clear(); triangles.Clear(); unique.Clear();
            }
        }

        // Scheduling keeps all pieces of a logical chunk consecutive. Never
        // retain the geometry of completed MeshFilters in the staging buffers.
        IEnumerable<int> RunDensityBatches(Action<Vector3Int,Mesh> assign, List<Vertex> combined,ChunkMeshWorker worker=null)
        {
            var owner = batchOwner;
            if (owner == null) throw new InvalidOperationException("Missing terrain batch owner.");
            if (ChunkDebug.Enabled) ChunkDebug.Keys(owner,"Volume requested window",DensityKeys(bakeJobs),this);
            var pieces = assign!=null && worker==null ? new ChunkSurface() : null;
            Vertex[] stream = null;
            bool anyGeometry = false;
            int probed=0, batchLimit=int.MaxValue;
            var previousBrush=brush;
            for (int start=0; start<bakeJobs.Count;)
            {
                while (worker!=null && worker.Full) yield return 0;
                if (deferred && brush!=previousBrush && (start==0 || ChunkKey(start)!=ChunkKey(start-1)))
                {
                    previousBrush=brush;
                    PrioritizeDensity(start);
                    probed=0;
                }
                if (start>=probed && (start==0 || ChunkKey(start)!=ChunkKey(start-1)))
                    foreach (var wait in ProbeVolume(start,next=>probed=next)) yield return wait;
                ++DensityBatchCount;
                firstBatch = start == 0;
                batchJobs.Clear();
                cellJobs = 0;
                int end = start;
                var region = BatchRegion(bakeJobs[start]);
                while (end < bakeJobs.Count && end-start<batchLimit)
                {
                    var job = bakeJobs[end];
                    var next = BatchRegion(job);
                    var low = Vector3Int.Min(region.min,next.min);
                    var high = Vector3Int.Max(region.max,next.max);
                    if (end > start && (job.count+cellJobs > BatchCells || !FitsStorage(high-low))) break;
                    region = new BoundsInt(low,high-low);
                    job.first = cellJobs;
                    if (baking) job.output = batchJobs.Count;
                    cellJobs += job.count;
                    batchJobs.Add(job);
                    end++;
                }

                lastBatch = end == bakeJobs.Count;
                BindDensityStorage(region.min,region.size,batchJobs);
                nodeRegions.Clear();
                nodeRegions.Add(region);
                shader.SetInt("_DualPass",0);
                indexCount = vertexCount = 0;
                retrySmallerBatch=false;
                int beforeMesh=DispatchCount;
                bool fused=TryProgramMesh(owner);
                if (fused)
                {
                    if (ChunkDebug.Enabled) ChunkDebug.Keys(owner,$"Fused volume meshing • {DispatchCount-beforeMesh} dispatch(es)",DensityKeys(batchJobs),this);
                    foreach (var wait in ReadCommands(countsReadback,CommandWords)) yield return wait;
                    fused=countsReadback[0]<=programCapacity;
                    if (fused) indexCount=vertexCount=(int)countsReadback[0];
                }
                if (!fused)
                {
                    if (deferred) Reserve(ref field,checked(samples*fieldWords),FieldStride);
                    EvaluateBatch(owner);
                    foreach (var wait in ExtractWindow(owner)) yield return wait;
                }
                if (retrySmallerBatch)
                {
                    batchLimit=batchJobs.Count/2;
                    continue;
                }
                batchLimit=int.MaxValue;
                if (baking)
                {
                    if (vertexCount > 0)
                    {
                        anyGeometry = true;
                        if (stream == null || stream.Length < vertexCount) stream = new Vertex[vertexCount];
                        foreach (var wait in Readback(vertices,stream,vertexCount,VertexStride)) yield return wait;
                    }
                    if (worker!=null)
                    {
                        worker.Submit(stream ?? Array.Empty<Vertex>(),start,end);
                        stream=null;
                        start=end;
                        continue;
                    }
                    if (assign==null)
                    {
                        if (vertexCount>0) combined.AddRange(new ArraySegment<Vertex>(stream,0,vertexCount));
                        start=end;
                        continue;
                    }
                    void WeldBatch()
                    {
                        int offset=0;
                        for (int i=start;i<end;i++)
                        {
                            int count=(int)countsReadback[(i-start)*CommandWords];
                            if (count>0) pieces.Append(stream,offset,count);
                            offset+=count;
                            if (i+1==bakeJobs.Count || ChunkKey(i+1)!=ChunkKey(i)) pieces.Complete();
                        }
                    }
                    WeldBatch();
                    for (int i=start;i<end;i++)
                    {
                        var key=ChunkKey(i);
                        if (i+1<bakeJobs.Count && ChunkKey(i+1)==key) continue;
                        Mesh mesh=null;
                        var surface=pieces.ready.Dequeue();
                        if (surface.vertices.Length!=0)
                        {
                            mesh=BuildMesh(owner.commonSettings,surface.vertices,surface.indices);
                            if (mesh.vertexCount!=0) ++NonemptyChunks;
                            mesh.name=ChunkName(key);
                        }
                        assign(key,mesh);
                        ++completed;
                        if (deferred) yield return 1;
                    }
                }
                start = end;
            }
            if (!deferred && baking && !anyGeometry && dispatchTimes != null)
                Debug.LogWarning($"No surface in {bounds} across {densityRebuilt} density regions with {densityLayers.Count} active layers.",owner);
            if (!deferred) { fieldValid = true; batchOwner = null; }
        }
    }
}
