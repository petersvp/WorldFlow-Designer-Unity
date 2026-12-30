using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.Rendering;
using Stopwatch=System.Diagnostics.Stopwatch;

namespace PiDev.WorldFlow.Terrain
{
    internal partial class TerrainMesher
    {
        // VoxelLayout.hlsl and GpuMCTest share 16^3 hash pages, independent of the WF chunk size.
        const int McPage=16, McPageSamples=McPage*McPage*McPage, McVoxelBytes=16;
        const int McTriangleBytes=96, McMaxFlight=8, McTableLength=256*16;
        static double McMs(long start,long end) => (end-start)*1000.0/Stopwatch.Frequency;
        const int McTrianglesPerSurfaceCell=8, McMaxTrianglesPerCell=5;
        static readonly McTriangle[] McHeaders=new McTriangle[McMaxFlight];
        ComputeBuffer mcOutput,mcVoxels,mcCubes,mcTable;
        readonly ComputeBuffer[] mcHashes=new ComputeBuffer[McMaxFlight];
        McEntry[] mcHashEntries;
        int mcLayoutSide;
        readonly HashSet<Vector3Int> mcDirty=new();
        readonly HashSet<Vector3Int> mcBoundary=new();
        internal readonly List<Vector3Int> mcExcluded=new();
        internal bool strictEmptyMask;

        void PlanMcTest()
        {
            mcDirty.Clear();
            mcBoundary.Clear();
            if (!FullChunkBake)
                foreach (var region in touchedSamples)
                    foreach (var key in OutputRange(region).allPositionsWithin) mcDirty.Add(key);
            densityRebuilt=scheduled=FullChunkBake ? densityChunkCount : mcDirty.Count;
            if (mask.Count==0) return;
            var size=Vector3.one*(n*voxel);
            foreach (var key in McCandidates())
            {
                var center=fieldMin+(Vector3)(key*n)*voxel+size*.5f;
                var coverage=mask.Classify(new Bounds(center,size));
                if (coverage==TerrainClipMask.Coverage.Skip)
                {
                    if (!FullChunkBake) mcExcluded.Add(firstVoxel/n+key);
                }
                else if (FullChunkBake) mcDirty.Add(key);
                if (coverage==TerrainClipMask.Coverage.Boundary) mcBoundary.Add(firstVoxel/n+key);
            }
            foreach (var key in mcExcluded) mcDirty.Remove(key-firstVoxel/n);
            densityRebuilt=scheduled=mcDirty.Count;
        }

        IEnumerable<Vector3Int> McKeys() => FullChunkBake && mask.Count==0 ? McCandidates() : mcDirty;

        IEnumerable<Vector3Int> McCandidates()
        {
            if (FullChunkBake)
            {
                foreach (var key in new BoundsInt(Vector3Int.zero,counts).allPositionsWithin) yield return key;
            }
            else foreach (var key in mcDirty) yield return key;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct McEntry
        {
            public Vector3Int key;
            public int index;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct McVertex
        {
            public Vector3 position,normal;
            public uint color,material;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct McTriangle { public McVertex a,b,c; }

        Vertex FromMcTest(McVertex source,Vector3Int key)
        {
            var p=fieldMin+((Vector3)(key*n-firstVoxel)+source.position)*voxel;
            var normal=source.normal;
            var tangent=Vector3.right-normal*normal.x;
            tangent=tangent.sqrMagnitude>1e-12f ? tangent.normalized : Vector3.forward;
            var tint=source.color;
            var v=new Vertex
            {
                position=new Vector4(p.x,p.y,p.z,1),
                normal=new Vector4(normal.x,normal.y,normal.z,((tint>>16)&255)/255f),
                tangent=new Vector4(tangent.x,tangent.y,tangent.z,-1),
                uv=new Vector4(p.x,p.z,(tint&255)/255f,((tint>>8)&255)/255f),
                ids=new Vector4(source.material,0,0,0),
                weights=new Vector4(1,0,0,0)
            };
            if (materialMode==MeshingMaterialMode.FixedChannelSplatting)
            {
                v.ids=new Vector4(0,1,2,3);
                v.weights=Vector4.zero;
                v.weights[(int)(source.material&3)]=1;
            }
            return v;
        }

        class McJob
        {
            public Vector3Int key;
            public ComputeBuffer hash;
            public int start,capacity;
            public bool submitted;
            public McTriangle[] triangles;
        }

        static int McHash(Vector3Int p,int mask)
        {
            unchecked
            {
                uint h=(uint)p.x*73856093u ^ (uint)p.y*19349663u ^ (uint)p.z*83492791u;
                h^=h>>16;
                h*=0x7feb352du;
                return (int)((h^(h>>15))&(uint)mask);
            }
        }

        IEnumerable<int> RunMcTest(ChunkMeshWorker worker,List<Vertex> combined,List<Vector3Int> window=null)
        {
            if (scheduled==0) yield break;
            var owner=batchOwner;
            var mc=Resources.Load<ComputeShader>("wfTerrain3D/MarchingCubesMesher");
            var pack=Resources.Load<ComputeShader>("wfTerrain/PackMcTest");
            var asset=Resources.Load<TextAsset>("MarchingCubesTriangleTable");
            if (mc==null || pack==null || asset==null)
                throw new InvalidOperationException("Missing McTest compute shader, field adapter or triangle table.");
            int emitKernel=mc.FindKernel("EmitMcTest");
            int packKernel=pack.FindKernel("PackMcTest");
            int pitch=checked(n+SamplePadding);
            var firstCell=Vector3Int.FloorToInt((bounds.min-fieldMin)/voxel);
            var lastCell=Vector3Int.CeilToInt((bounds.max-fieldMin)/voxel)-Vector3Int.one;
            int pages=(n+1)/McPage+2;
            int cubePages=(n-1)/McPage+1;
            int pageCount=checked(pages*pages*pages);
            int voxelCount=checked(pageCount*McPageSamples);
            int sampleCount=checked(pitch*pitch*pitch);
            long inputBytes=(long)voxelCount*McVoxelBytes;
            long fieldBytes=(long)sampleCount*fieldWords*FieldStride;
            if (inputBytes>SystemInfo.maxGraphicsBufferSize || fieldBytes>SystemInfo.maxGraphicsBufferSize ||
                inputBytes+fieldBytes>TerrainGpuBudget/2)
                throw new InvalidOperationException("One Legacy McTest volume exceeds the input budget. Reduce chunk size.");
            long available=Math.Min(SystemInfo.maxGraphicsBufferSize,TerrainGpuBudget/2-fieldBytes);
            int requestedCount=window==null ? scheduled : window.Count;
            int flight=(int)Math.Min(Math.Min(McMaxFlight,requestedCount),available/inputBytes);
            var context=System.Threading.SynchronizationContext.Current;
            bool asyncRead=deferred && context!=null && SystemInfo.supportsAsyncGPUReadback;
            Reserve(ref mcVoxels,checked(flight*voxelCount),McVoxelBytes);
            var voxels=mcVoxels;
            if (mcLayoutSide!=n || mcCubes==null) PrepareLayout();
            if (mcTable==null)
            {
                var bytes=asset.bytes;
                if (bytes.Length!=McTableLength) throw new InvalidOperationException("Invalid McTest triangle table.");
                var table=new int[McTableLength];
                for (int i=0;i<table.Length;i++) table[i]=unchecked((sbyte)bytes[i]);
                mcTable=new ComputeBuffer(table.Length,sizeof(int));
                mcTable.SetData(table);
            }
            void PrepareLayout()
            {
                foreach (var buffer in mcHashes) buffer?.Dispose();
                Array.Clear(mcHashes,0,mcHashes.Length);
                mcCubes?.Dispose();
                mcCubes=null;
                var hash=new McEntry[Mathf.NextPowerOfTwo(pageCount*2)];
                for (int i=0;i<hash.Length;i++) hash[i].index=-1;
                var cubes=new McEntry[checked(cubePages*cubePages*cubePages)];
                int cursor=0;
                foreach (var key in new BoundsInt(-Vector3Int.one,Vector3Int.one*pages).allPositionsWithin)
                {
                    int slot=McHash(key,hash.Length-1);
                    while (hash[slot].index>=0) slot=(slot+1)&(hash.Length-1);
                    hash[slot]=new McEntry{key=key,index=key.x+1+pages*(key.y+1+pages*(key.z+1))};
                    if ((uint)key.x<cubePages && (uint)key.y<cubePages && (uint)key.z<cubePages)
                        cubes[cursor++]=new McEntry{key=key,index=1};
                }
                mcHashEntries=hash;
                mcCubes=new ComputeBuffer(cubes.Length,Marshal.SizeOf<McEntry>());
                mcCubes.SetData(cubes);
                mcLayoutSide=n;
            }
            var jobs=new McJob[flight];
            using var keys=(window==null ? McKeys() : window).GetEnumerator();
            using var trace=new BakeTrace($"Legacy McTest chunks={requestedCount} flight={flight} samples={sampleCount} inputBytes={inputBytes}");
            int maxRecords=(int)(Math.Min(ChunkMeshWorker.PendingBytes,SystemInfo.maxGraphicsBufferSize)/McTriangleBytes);
            int initialCapacity=(int)Math.Min(maxRecords/flight-1,
                Math.Min((long)McMaxTrianglesPerCell*n*n*n,(long)McTrianglesPerSurfaceCell*n*n));
            long callbackStart=0,callbackEnd=0;
            McTriangle[] syncData=null;
            bool fused=false;
            bool closed=false,finished=false,waitingForSpace=false;
            Exception failure=null;
            IEnumerator<bool> pipeline=null;
            try
            {
                pipeline=Produce();
                for (int i=0;i<flight;i++)
                {
                    if (mcHashes[i]==null)
                    {
                        // Slots are allocated in order. Advance the staging offsets once per new slot.
                        if (i>0)
                            for (int h=0;h<mcHashEntries.Length;h++)
                                if (mcHashEntries[h].index>=0) mcHashEntries[h].index+=pageCount;
                        mcHashes[i]=new ComputeBuffer(mcHashEntries.Length,Marshal.SizeOf<McEntry>());
                        mcHashes[i].SetData(mcHashEntries);
                    }
                    jobs[i]=new McJob { hash=mcHashes[i] };
                }
                Advance();
                while (!finished)
                {
                    if (failure!=null) throw failure;
                    yield return 0;
                    if (waitingForSpace) Advance();
                }
                trace.Result($"submitted={requestedCount} waves={DensityBatchCount}");
                if (window==null) batchOwner=null;
            }
            finally
            {
                closed=true;
                pipeline?.Dispose();
            }

            // Resume on Unity's main thread outside the readback callback. Tick only
            // needs to drain meshes and release backpressure from the worker queue.
            void ReadCompleted(Exception error)
            {
                context.Post(_=>
                {
                    if (closed || failure!=null || finished) return;
                    if (error!=null) { failure=error; return; }
                    Advance();
                },null);
            }

            void Advance()
            {
                if (closed || failure!=null || finished) return;
                using var logs=BakeTrace.BatchLogs();
                try
                {
                    if (owner==null || owner.BakeRootLost) throw new OperationCanceledException();
                    finished=!pipeline.MoveNext();
                    waitingForSpace=!finished && pipeline.Current;
                }
                catch (Exception ex) { failure=ex; }
            }

            IEnumerator<bool> Produce()
            {
                int submitted=0;
                while (true)
                {
                    int active=0;
                    batchJobs.Clear();
                    while (active<flight && keys.MoveNext())
                    {
                        var job=jobs[active++];
                        job.key=firstVoxel/n+keys.Current;
                        batchJobs.Add(new DensityChunk { start=keys.Current*n,size=Vector3Int.one*n,stride=1 });
                    }
                    if (active==0) break;
                    int before=DispatchCount;
                    long waveStart=Stopwatch.GetTimestamp();
                    FillWave(active);
                    long fieldEnd=Stopwatch.GetTimestamp();
                    int fieldCalls=DispatchCount-before;
                    ++DensityBatchCount;
#if UNITY_EDITOR
                    if (strokeTargets!=null)
                    {
                        for (int i=0;i<active;i++) EmitStroke(jobs[i],firstCell,lastCell,mc);
                        submitted+=active;
                        if (submitted==requestedCount) break;
                        continue;
                    }
#endif
                    for (int i=0;i<active;i++)
                    {
                        jobs[i].capacity=initialCapacity;
                        jobs[i].submitted=false;
                    }
                    int remaining=active,reads=0,overflows=0;
                    long transferred=0;
                    double emitCPU=0,wait=0,copy=0,post=0,queueWait=0;
                    while (remaining>0)
                    {
                        long begin=Stopwatch.GetTimestamp();
                        int records=active;
                        for (int i=0;i<active;i++)
                        {
                            var job=jobs[i];
                            job.start=0;
                            if (job.submitted || job.capacity>maxRecords-records) continue;
                            job.start=records;
                            records+=job.capacity;
                        }
                        if (records==active)
                            throw new InvalidOperationException("One McTest output exceeds the stream budget. Reduce chunk size.");
                        Reserve(ref mcOutput,records,McTriangleBytes);
                        mcOutput.SetData(McHeaders,0,0,active);
                        for (int i=0;i<active;i++)
                            if (jobs[i].start!=0) Dispatch(jobs[i],i);

                        int readBytes=checked(records*McTriangleBytes);
                        transferred+=readBytes;
                        ++reads;
                        if (asyncRead)
                        {
                            AsyncGPUReadback.Request(mcOutput,readBytes,0,request=>
                            {
                                if (closed) return;
                                callbackStart=Stopwatch.GetTimestamp();
                                try
                                {
                                    if (request.hasError) throw new InvalidOperationException("McTest geometry readback failed.");
                                    var data=request.GetData<McTriangle>();
                                    for (int i=0;i<active;i++)
                                    {
                                        var job=jobs[i];
                                        if (job.start==0 || !Accept(job,data[i].a.material)) continue;
                                        if (job.triangles.Length>0)
                                            Unity.Collections.NativeArray<McTriangle>.Copy(data,job.start,job.triangles,0,job.triangles.Length);
                                    }
                                }
                                catch (Exception ex) { ReadCompleted(ex); return; }
                                callbackEnd=Stopwatch.GetTimestamp();
                                ReadCompleted(null);
                            });
                            long sent=Stopwatch.GetTimestamp();
                            emitCPU+=McMs(begin,sent);
                            yield return false;
                            wait+=McMs(sent,callbackStart);
                            copy+=McMs(callbackStart,callbackEnd);
                            post+=McMs(callbackEnd,Stopwatch.GetTimestamp());
                        }
                        else
                        {
                            long sent=Stopwatch.GetTimestamp();
                            emitCPU+=McMs(begin,sent);
                            if (syncData==null || syncData.Length<records) syncData=new McTriangle[records];
                            mcOutput.GetData(syncData,0,0,records);
                            wait+=McMs(sent,Stopwatch.GetTimestamp());
                            for (int i=0;i<active;i++)
                            {
                                var job=jobs[i];
                                if (job.start==0 || !Accept(job,syncData[i].a.material)) continue;
                                Array.Copy(syncData,job.start,job.triangles,0,job.triangles.Length);
                            }
                        }
                        long pending=0;
                        for (int i=0;i<active;i++)
                            if (jobs[i].triangles!=null) pending+=(long)jobs[i].triangles.Length*McTriangleBytes;
                        long queued=Stopwatch.GetTimestamp();
                        while (worker!=null && worker.WaitForBytes(pending)) yield return true;
                        queueWait+=McMs(queued,Stopwatch.GetTimestamp());
                        for (int i=0;i<active;i++)
                        {
                            var job=jobs[i];
                            if (job.triangles==null) continue;
                            if (worker!=null) worker.SubmitMcTest(job);
                            else
                            {
                                foreach (var t in job.triangles)
                                {
                                    combined.Add(FromMcTest(t.a,job.key));
                                    combined.Add(FromMcTest(t.b,job.key));
                                    combined.Add(FromMcTest(t.c,job.key));
                                }
                                ++completed;
                            }
                            job.triangles=null;
                            job.submitted=true;
                            --remaining;
                        }
                    }
                    submitted+=active;
                    BakeTrace.Log($"MC wave={DensityBatchCount} chunks={active} dispatches={DispatchCount-before} field={(fused?"fused":"staged")}/{fieldCalls} readbacks={reads} bytes={transferred} overflows={overflows} ms: fieldCPU={McMs(waveStart,fieldEnd):F1} emitCPU={emitCPU:F1} wait={wait:F1} post={post:F1} copy={copy:F1} backpressure={queueWait:F1} total={McMs(waveStart,Stopwatch.GetTimestamp()):F1}");
                    if (submitted==scheduled) break;
                    while (worker!=null && worker.Full) yield return true;

                    bool Accept(McJob job,uint count)
                    {
                        if (count>job.capacity)
                        {
                            ++overflows;
                            job.capacity=checked((int)count);
                            return false;
                        }
                        job.triangles=count==0 ? Array.Empty<McTriangle>() : new McTriangle[(int)count];
                        return true;
                    }
                }
                worker?.FinishInput();
            }

            void FillWave(int active)
            {
                // A different terrain can use the shared shader while this iterator waits.
                // Rebind the entire field state here, with no yield before submission.
                BindDensitySettings(owner,chunkBake && owner.DirectPaint);
                BindDensityWords();
                // The enclosing bounds select layer resources only. Empty space between
                // distant chunks never enters the sample stream.
                var low=batchJobs[0].start;
                var high=low;
                for (int i=1;i<active;i++)
                {
                    low=Vector3Int.Min(low,batchJobs[i].start);
                    high=Vector3Int.Max(high,batchJobs[i].start);
                }
                storageMin=low;
                sampleSize=high-low+Vector3Int.one*pitch;
                int total=checked(active*sampleCount);
                shader.SetInt("_DualPass",0);
                fused=BindLayerProgram(owner,false,total,out int kernel);
                if (!fused)
                {
                    Reserve(ref field,checked(sampleCount*fieldWords),FieldStride);
                    for (int i=0;i<active;i++) FillStaged(batchJobs[i].start,i*pageCount);
                    return;
                }
                Reserve(ref blocks,active,BlockStride);
                blocks.SetData(batchJobs);
                shader.SetBuffer(kernel,"_Blocks",blocks);
                shader.SetBuffer(kernel,"_McVoxels",voxels);
                shader.SetInt("_McPages",pages);
                shader.SetInt("_McSamples",sampleCount);
                for (int first=0;first<total;first+=programLaneLimit)
                {
                    int count=Math.Min(programLaneLimit,total-first);
                    shader.SetInt("_First",first);
                    shader.SetInt("_Count",count);
                    Submit(shader,kernel,(count+Threads-1)/Threads,firstSample:first,sampleCount:count,laneLimit:programLaneLimit);
                }
            }

            void FillStaged(Vector3Int start,int pageBase)
            {
                storageMin=start;
                storageSize=Vector3Int.one*n;
                sampleSize=Vector3Int.one*pitch;
                samples=sampleCount;
                packedField=false;
                shader.SetInt("_PackedField",0);
                shader.SetInt("_DualPass",0);
                SetTriple("_StorageMin",storageMin);
                SetTriple("_StorageSize",storageSize);
                EvaluateDensity(owner,field,start-Vector3Int.one,sampleSize);
                pack.SetBuffer(packKernel,"_Field",field);
                pack.SetBuffer(packKernel,"_Output",voxels);
                pack.SetInt("_PageBase",pageBase);
                pack.SetInt("_Words",fieldWords);
                pack.SetInt("_Pitch",pitch);
                pack.SetInt("_Pages",pages);
                for (int first=0;first<samples;first+=MaxDispatch)
                {
                    int count=Math.Min(MaxDispatch,samples-first);
                    pack.SetInt("_First",first);
                    pack.SetInt("_Count",count);
                    Submit(pack,packKernel,(count+Threads-1)/Threads,"PackMcTest",first,count);
                }
            }

            void Dispatch(McJob job,int header)
            {
                int kernel=emitKernel;
                mc.SetInt("_McHeader",header);
                mc.SetInt("_McStart",job.start);
                mc.SetInt("_McCapacity",job.capacity);
                mc.SetBuffer(kernel,"_Triangles",mcOutput);
                DispatchMcSurface(mc,kernel,job,firstCell,lastCell,"EmitMcTest");
            }
        }

        void DispatchMcSurface(ComputeShader mc,int kernel,McJob job,Vector3Int firstCell,Vector3Int lastCell,
            string label="EmitSurface")
        {
                int total=checked(mcCubes.count*McPageSamples);
                mc.SetBuffer(kernel,"_ChunkHash",job.hash);
                mc.SetBuffer(kernel,"_CubeChunks",mcCubes);
                mc.SetBuffer(kernel,"_Voxels",mcVoxels);
                mc.SetBuffer(kernel,"_TriangleTable",mcTable);
                mc.SetInts("_TerrainMin",-1,-1,-1);
                mc.SetInts("_TerrainMax",n+1,n+1,n+1);
                // Cull outside cells before readback and welding. Preserve the full
                // vertical scan for cubic labels and the original gradient halo.
                var start=job.key*n-firstVoxel;
                var low=Vector3Int.Max(Vector3Int.zero,firstCell-start);
                var high=Vector3Int.Min(Vector3Int.one*(n-1),lastCell-start);
                if (CubicCuts) { low.y=0; high.y=n-1; }
                mc.SetInts("_MesherMin",low.x,low.y,low.z);
                mc.SetInts("_MesherMax",high.x,high.y,high.z);
                mc.SetInt("_SurfaceMinimumY",-1);
                mc.SetInt("_DefaultColor",-1);
                mc.SetInt("_HashMask",mcHashEntries.Length-1);
                mc.SetInt("_FlatShading",0);
                mc.SetInt("_CubicMaterial",materialCuts==PiDev.TileVox.Meshing.TerrainBoundaryMode.Cubic ? 1 : 0);
                mc.SetInt("_MaterialBoundaryMode",(int)materialCuts);
                mc.SetInt("_ColorBoundaryMode",(int)colorCuts);
                mc.SetInt("_CubeCount",total);
                for (int first=0;first<total;first+=MaxDispatch)
                {
                    int count=Math.Min(MaxDispatch,total-first);
                    mc.SetInt("_CubeStart",first);
                    Submit(mc,kernel,(count+Threads-1)/Threads,label,first,count);
                }
        }
    }
}
