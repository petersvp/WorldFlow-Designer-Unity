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
            using var storageTrace=new BakeTrace($"grid={grid} budgetBytes={TerrainGpuBudget} deferred={deferred}");
            // Keep the persistent cache small. Streaming can use half the working
            // set for fields, then spend the remaining bytes on counted geometry.
            const int PaintBytes=2*sizeof(float), ColumnBytes=4*sizeof(float);
            const int DualScratchBytes=8*sizeof(float); // links, gradients and features
            int fieldBytes=(PaletteWords+(Dual ? PositionWords : 0))*FieldStride;
            sampleBytes=fieldBytes+PaintBytes+ColumnBytes;
            if (Dual) sampleBytes+=fieldBytes+DualScratchBytes;
            if (contour!=null) sampleBytes+=fieldBytes+VertexStride+EdgesPerPoint*HermiteStride;
            sampleBudget=(int)Math.Min(CachedSamples,SystemInfo.maxGraphicsBufferSize/VertexStride);
            streamDensity = deferred || !FitsStorage(grid);
            tileSide = n;
            if (!streamDensity) { storageTrace.Result($"cached budget={sampleBudget} bytesPerSample={sampleBytes}"); return; }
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
                BakeTrace.Log($"Reducing tile side {tileSide} to {tileSide/2}");
                tileSide /= 2;
            }
            storageTrace.Result($"streaming budget={sampleBudget} bytesPerSample={sampleBytes} tileSide={tileSide}");
        }

        bool packedField;
        void BindDensityStorage(Vector3Int low, Vector3Int size, List<DensityChunk> jobs,int packedSamples=0)
        {
            using var bindingTrace=new BakeTrace($"min={low} size={size} jobs={jobs.Count} packedSamples={packedSamples}");
            storageMin = low;
            storageSize = size;
            sampleSize = size + Vector3Int.one*SamplePadding;
            packedField=packedSamples>0 && (!FitsStorage(size) || packedSamples<Volume(sampleSize));
            samples=packedField ? packedSamples : Volume(sampleSize);
            shader.SetInt("_PackedField",packedField ? 1 : 0);
            if (!deferred) Reserve(ref field,checked(samples*fieldWords),FieldStride);
            Reserve(ref blocks,jobs.Count,BlockStride);
            blocks.SetData(jobs);
            SetTriple("_StorageMin",low);
            SetTriple("_StorageSize",size);
            bindingTrace.Result($"packed={packedField} samples={samples} estimatedBytes={(long)samples*sampleBytes}");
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
            using var streamingTrace=new BakeTrace($"{batchOwner.name} scheduled={scheduled}");
            using var worker=new ChunkMeshWorker(this,batchOwner.commonSettings);
            foreach (var step in worker.Pump(ScheduleWindows(assign,worker),assign)) yield return step;
            scheduled=completed;
            fieldValid=true;
            streamingTrace.Result($"completed={completed} nonempty={NonemptyChunks} batches={DensityBatchCount}");
            batchOwner=null;
        }

        // One membership index across both lanes. Moving a node to the front
        // never leaves a second entry in the ordinary queue.
        readonly LinkedList<Vector3Int> urgentOutputs=new(),idleOutputs=new();
        readonly Dictionary<Vector3Int,LinkedListNode<Vector3Int>> queuedOutputs=new();

        BoundsInt OutputRange(BoundsInt samples)
        {
            int side=OutputSide;
            int reach=1<<maxLevel;
            int gradient=Transitions ? reach : 1;
            var lo=Vector3Int.Max(Vector3Int.zero,samples.min-Vector3Int.one*gradient)/side;
            var hi=Vector3Int.Min(counts*Subdivision,(samples.max+Vector3Int.one*(reach-1))/side+Vector3Int.one);
            return new BoundsInt(lo,Vector3Int.Max(Vector3Int.zero,hi-lo));
        }

        bool TouchesOutput(Vector3Int output,BoundsInt region)
        {
            if (!Transitions) return true;
            int level=WindowLevel(output/Subdivision,maxLevel);
            if (level<0) return false;
            var margin=Vector3Int.one*(1<<level);
            var min=output*OutputSide-margin;
            var max=(output+Vector3Int.one)*OutputSide+margin;
            return region.xMin<max.x && region.xMax>min.x && region.yMin<max.y &&
                region.yMax>min.y && region.zMin<max.z && region.zMax>min.z;
        }

        internal void SupersedeQueuedOutputs(Bounds edit)
        {
            using var supersede=new BakeTrace($"edit={edit} queued={queuedOutputs.Count}");
            if (queuedOutputs.Count==0 || FullChunkBake) { supersede.Result($"skipped full={FullChunkBake}"); return; }
            DirtySamples(edit,out var lo,out var hi);
            if (CubicCuts) { lo.y=0; hi.y=grid.y; }
            // The follow-up request owns the latest layer snapshot. Let work
            // already submitted finish, but drop its still-queued duplicates.
            var region=new BoundsInt(lo,hi-lo+Vector3Int.one);
            foreach (var key in OutputRange(region).allPositionsWithin)
                if (queuedOutputs.TryGetValue(key,out var node) && TouchesOutput(key,region))
                {
                    node.List.Remove(node);
                    queuedOutputs.Remove(key);
                }
                supersede.Result($"remaining={queuedOutputs.Count}");
        }

        IEnumerable<int> ScheduleWindows(Action<Vector3Int,Mesh> assign,ChunkMeshWorker worker)
        {
            using var schedulingTrace=new BakeTrace($"counts={counts} subdivision={Subdivision} full={FullChunkBake} brush={brush}");
            const int MaxWindowTiles=512, PlanningSlice=4096;
            var extent=counts*Subdivision;
            var stack=new Stack<BoundsInt>();
            stack.Push(new BoundsInt(Vector3Int.zero,extent));
            var children=new List<(double score,BoundsInt region)>(8);
            int remaining=PlanningSlice;
            var previousBrush=brush;
            scheduled=EstimatedCount(extent);
            densityRebuilt=0;
            urgentOutputs.Clear();
            idleOutputs.Clear();
            queuedOutputs.Clear();
            if (!FullChunkBake)
            {
                var expanded=Subdivision>1 ? new HashSet<Vector3Int>() : null;
                for (int i=0;i<touchedSamples.Count;i++)
                {
                    bool urgent=i==touchedSamples.Count-1 && brush.HasValue;
                    foreach (var key in OutputRange(touchedSamples[i]).allPositionsWithin)
                    {
                        if (--remaining==0) { remaining=PlanningSlice; yield return 0; }
                        if (!TouchesOutput(key,touchedSamples[i])) continue;
                        Enqueue(key,urgent);
                        if (Subdivision==1) continue;
                        var logical=key/Subdivision;
                        if (!expanded.Add(logical) || !batchOwner.ChangingSectionLayout(firstVoxel/n+logical,Subdivision)) continue;
                        var siblings=new BoundsInt(logical*Subdivision,Vector3Int.one*Subdivision);
                        foreach (var sibling in siblings.allPositionsWithin) Enqueue(sibling,false);
                    }
                }
                void Enqueue(Vector3Int key,bool urgent)
                {
                    if (queuedOutputs.TryGetValue(key,out var node))
                    {
                        if (!urgent) return;
                        node.List.Remove(node);
                        urgentOutputs.AddFirst(node);
                    }
                    else queuedOutputs.Add(key,urgent ? urgentOutputs.AddFirst(key) : idleOutputs.AddLast(key));
                }
                scheduled=queuedOutputs.Count;
                BakeTrace.Log($"Scheduled urgent={urgentOutputs.Count} idle={idleOutputs.Count} total={scheduled}");
                while (queuedOutputs.Count>0)
                {
                    var node=urgentOutputs.First ?? idleOutputs.First;
                    var output=node.Value;
                    node.List.RemoveFirst();
                    queuedOutputs.Remove(output);
                    var start=output*OutputSide;
                    var key=start/n;
                    if (WindowLevel(key)<0) continue;
                    int before=bakeJobs.Count;
                    ExpandTiles(key,start-key*n,n,OutputSide,bakeJobs);
                    if (before!=bakeJobs.Count) ++densityRebuilt;
                    if (bakeJobs.Count>=MaxWindowTiles)
                        foreach (var step in FlushWindow()) yield return step;
                }
                if (bakeJobs.Count!=0)
                    foreach (var step in FlushWindow()) yield return step;
                schedulingTrace.Result($"local scheduled={scheduled} rebuilt={densityRebuilt}");
                yield break;
            }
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
            schedulingTrace.Result($"full scheduled={scheduled} rebuilt={densityRebuilt}");
            IEnumerable<int> FlushWindow()
            {
                using var flushTrace=new BakeTrace($"jobs={bakeJobs.Count} queued={queuedOutputs.Count}");
                PrioritizeDensity();
                foreach (var step in RunDensityBatches(assign,null,worker)) yield return step;
                flushTrace.Result($"submitted completed={completed}");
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
            using var batchesTrace=new BakeTrace($"jobs={bakeJobs.Count} streaming={streamDensity}");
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
                bool pack=deferred && !Dual && contour==null && !CubicCuts;
                int packedSamples=0;
                var region = BatchRegion(bakeJobs[start]);
                while (end < bakeJobs.Count && end-start<batchLimit)
                {
                    var job = bakeJobs[end];
                    var next = BatchRegion(job);
                    var low = Vector3Int.Min(region.min,next.min);
                    var high = Vector3Int.Max(region.max,next.max);
                    // Coarse transition faces need the half-stride lattice.
                    int scale=job.faces==0 ? 1 : 2;
                    int tileSamples=pack ? Volume(job.size*scale+Vector3Int.one*SamplePadding) : 0;
                    if (end>start && (job.count+cellJobs>BatchCells ||
                        (!FitsStorage(high-low) && (!pack || packedSamples+tileSamples>sampleBudget)))) break;
                    job.sampleFirst=packedSamples;
                    packedSamples+=tileSamples;
                    region = new BoundsInt(low,high-low);
                    job.first = cellJobs;
                    if (baking) job.output = batchJobs.Count;
                    cellJobs += job.count;
                    batchJobs.Add(job);
                    end++;
                }

                BakeTrace.Memory($"Batch [{start},{end}) jobs={batchJobs.Count} region={region}");
                lastBatch = end == bakeJobs.Count;
                BindDensityStorage(region.min,region.size,batchJobs,packedSamples);
                nodeRegions.Clear();
                nodeRegions.Add(region);
                shader.SetInt("_DualPass",0);
                indexCount = vertexCount = 0;
                retrySmallerBatch=false;
                int beforeMesh=DispatchCount;
                batchAppend=false;
                bool fused=!packedField && TryProgramMesh(owner);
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
                    if (!EvaluateBatch(owner))
                    {
                        if (batchJobs.Count==1) throw new InvalidOperationException("Density tile exceeds the available field budget.");
                        BakeTrace.Log($"Field retry jobs={batchJobs.Count} limit={batchJobs.Count/2}");
                        batchLimit=batchJobs.Count/2;
                        continue;
                    }
                    foreach (var wait in ExtractWindow(owner)) yield return wait;
                }
                BakeTrace.Log($"Batch [{start},{end}) fused={fused} vertices={vertexCount} retry={retrySmallerBatch} dispatches={DispatchCount-beforeMesh}");
                if (retrySmallerBatch && worker!=null)
                {
                    // Output pressure only. Keep the field, dual links and Hermite
                    // nodes bound and split extraction without resampling layers.
                    var original=batchJobs.ToArray();
                    int partSize=Math.Max(1,original.Length/2);
                    if (ChunkDebug.Enabled) ChunkDebug.Log(owner,"Splitting extraction • reusing sampled field");
                    for (int first=0;first<original.Length;)
                    {
                        while (worker.Full) yield return 0;
                        int stop=Math.Min(first+partSize,original.Length);
                        batchJobs.Clear();
                        cellJobs=0;
                        for (int i=first;i<stop;i++)
                        {
                            var job=original[i];
                            job.first=cellJobs;
                            job.output=batchJobs.Count;
                            cellJobs+=job.count;
                            batchJobs.Add(job);
                        }
                        blocks.SetData(batchJobs);
                        retrySmallerBatch=false;
                        vertexCount=indexCount=0;
                        foreach (var wait in ExtractDensity()) yield return wait;
                        if (retrySmallerBatch)
                        {
                            partSize=Math.Max(1,(stop-first)/2);
                            BakeTrace.Log($"Extraction retry first={first} size={partSize} reusing density");
                            continue;
                        }
                        while (worker.WaitForStream(vertexCount)) yield return 0;
                        BakeTrace.Log($"Split stream vertices={vertexCount} bytes={(long)vertexCount*VertexStride}");
                        var data=vertexCount>0 ? new Vertex[vertexCount] : Array.Empty<Vertex>();
                        if (vertexCount>0)
                        {
                            anyGeometry=true;
                            foreach (var wait in Readback(vertices,data,vertexCount,VertexStride)) yield return wait;
                        }
                        worker.Submit(data,start+first,start+stop);
                        first=stop;
                    }
                    batchLimit=int.MaxValue;
                    start=end;
                    continue;
                }
                if (retrySmallerBatch)
                {
                    batchLimit=batchJobs.Count/2;
                    BakeTrace.Log($"Output retry limit={batchLimit}");
                    continue;
                }
                batchLimit=int.MaxValue;
                if (baking)
                {
                    if (vertexCount > 0)
                    {
                        anyGeometry = true;
                        while (worker!=null && worker.WaitForStream(vertexCount)) yield return 0;
                        BakeTrace.Log($"Stream bytes={(long)vertexCount*VertexStride} existingVertices={stream?.Length ?? 0}");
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
                BakeTrace.Memory($"Batch [{start},{end}) submitted completed={completed}");
                start = end;
            }
            if (!deferred && baking && !anyGeometry && dispatchTimes != null)
                BakeTrace.Warning($"No surface in {bounds} across {densityRebuilt} density regions with {densityLayers.Count} active layers.",owner);
            batchesTrace.Result($"geometry={anyGeometry} batches={DensityBatchCount} completed={completed}");
            if (!deferred) { fieldValid = true; batchOwner = null; }
        }
    }
}
