using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;
using Unity.Jobs;

namespace PiDev.WorldFlow.Terrain
{
    internal partial class TerrainMesher
    {
        // Split chunks need one ordered consumer. McTest outputs are independent.
        // Unity objects and allocation/application of MeshData stay on the main thread.
        class ChunkMeshWorker : IDisposable
        {
            const int MaxPending=3, UVCount=8, TagUV=3, MaxMcWorkers=4;
            public const long PendingBytes=128L*1024*1024;
            const MeshUpdateFlags Flags=MeshUpdateFlags.DontRecalculateBounds;
            struct CookCollider : IJob
            {
                public int meshId;
                public void Execute() => Physics.BakeMesh(meshId,false);
            }

            class Batch
            {
                public Vertex[] stream;
                public McTriangle[] mcTriangles;
                public bool interleaved;
                public (Vector3Int key,Vertex[] data,int[] indices,bool preserve,int vertexBase)[] height;
                public long bytes;
                public (int count,bool finish)[] ranges;
                public Vector3Int[] keys;
                public int[] slots;
                public Mesh.MeshDataArray data;
                public Bounds[] bounds;
                public bool allocated;
                public long queuedAt,readyAt;
                public Mesh[] prepared;
                public JobHandle cooking;
                public long cookStarted;
                public volatile bool done;
                public Exception error;
            }

            readonly TerrainMesher owner;
            readonly List<Thread> threads=new();
            readonly BlockingCollection<Batch> input=new();
            readonly List<Batch> pending=new();
            VertexAttributeDescriptor[] layout;
            readonly MeshingVertexChannels channels;
            bool edgeTags;
            readonly bool normals,tangents;
            bool colors;
            readonly List<int> uvs=new();
            volatile bool stopping;
            bool partial;
            long bytes;
            public bool Full => pending.Count>=MaxPending || bytes>=PendingBytes;
            // An indivisible oversized tile must be able to run alone.
            public bool WaitForStream(int vertices) => WaitForBytes((long)vertices*VertexStride);
            public bool WaitForBytes(long incoming) => Busy && (Full || bytes+incoming>PendingBytes);
            public bool Busy => pending.Count!=0;
            // Only independent McTest chunks can publish out of submission order.
            int ReadyIndex => !Busy ? -1 : pending[0].mcTriangles!=null
                ? pending.FindIndex(job=>job.done && (job.prepared==null || job.cooking.IsCompleted))
                : pending[0].done ? 0 : -1;
            public bool Ready => ReadyIndex>=0;

            public ChunkMeshWorker(TerrainMesher owner,TerrainCommonSettings settings)
            {
                this.owner=owner;
                channels=Channels(settings);
                normals=(channels&MeshingVertexChannels.Normal)!=0;
                tangents=(channels&MeshingVertexChannels.Tangent)!=0;
                colors=owner.densityOutput || (channels&MeshingVertexChannels.Color)!=0;
            }

            // Height tag availability is known only after the first field dispatch.
            void PrepareLayout()
            {
                edgeTags=owner.tagged;
                colors |= owner.paintedTint;
                var attributes=new List<VertexAttributeDescriptor>{new(VertexAttribute.Position,VertexAttributeFormat.Float32,3)};
                if (normals) attributes.Add(new(VertexAttribute.Normal,VertexAttributeFormat.Float32,3));
                if (tangents) attributes.Add(new(VertexAttribute.Tangent,VertexAttributeFormat.Float32,4));
                if (colors) attributes.Add(new(VertexAttribute.Color,VertexAttributeFormat.UNorm8,4));
                for (int i=0;i<UVCount;i++)
                {
                    if (((int)channels&((int)MeshingVertexChannels.TexCoord0<<i))==0 && !(edgeTags && i==TagUV)) continue;
                    uvs.Add(i);
                    attributes.Add(new((VertexAttribute)((int)VertexAttribute.TexCoord0+i),VertexAttributeFormat.Float32,4));
                }
                layout=attributes.ToArray();
            }

            public void SubmitMcTest(McJob source)
            {
                bool empty=source.triangles.Length==0;
                Enqueue(new Batch
                {
                    keys=new[]{source.key},slots=new[]{empty ? -1 : 0},
                    mcTriangles=source.triangles,
                    bytes=(long)source.triangles.Length*McTriangleBytes
                },empty ? 0 : 1);
            }

            public void Submit(Vertex[] stream,int start,int end)
            {
                using var submission=new BakeTrace($"[{start},{end}) streamVertices={stream.Length}");
                var job=new Batch{stream=stream,ranges=new (int,bool)[end-start],interleaved=owner.batchAppend};
                var keys=new List<Vector3Int>();
                var slots=new List<int>();
                int meshCount=0;
                for (int i=start;i<end;i++)
                {
                    int count=(int)owner.countsReadback[(i-start)*CommandWords];
                    var key=owner.ChunkKey(i);
                    bool finish=i+1==owner.bakeJobs.Count || owner.ChunkKey(i+1)!=key;
                    job.ranges[i-start]=(count,finish);
                    partial|=count>0;
                    if (!finish) continue;
                    keys.Add(key);
                    slots.Add(partial ? meshCount++ : -1);
                    partial=false;
                }
                job.keys=keys.ToArray();
                job.slots=slots.ToArray();
                job.bytes=(long)stream.Length*VertexStride;
                Enqueue(job,meshCount);
                submission.Result($"meshes={meshCount} keys={job.keys.Length} pending={pending.Count}");
            }

            public void SubmitHeight(List<(Vector3Int key,Vertex[] data,int[] indices,bool preserve,int vertexBase)> chunks)
            {
                var job=new Batch{height=chunks.ToArray(),keys=new Vector3Int[chunks.Count],slots=new int[chunks.Count]};
                for (int i=0;i<chunks.Count;i++)
                {
                    var chunk=chunks[i];
                    job.keys[i]=chunk.key;
                    job.slots[i]=i;
                    job.bytes+=(long)chunk.data.Length*VertexStride+(long)chunk.indices.Length*sizeof(int);
                }
                Enqueue(job,chunks.Count);
                chunks.Clear();
            }

            void Enqueue(Batch job,int meshCount)
            {
                using var enqueueTrace=new BakeTrace($"meshes={meshCount} inputBytes={job.bytes} pending={pending.Count} bytes={bytes}");
                if (layout==null) PrepareLayout();
                job.bounds=new Bounds[meshCount];
                if (meshCount>0)
                {
                    job.data=Mesh.AllocateWritableMeshData(meshCount);
                    job.allocated=true;
                }
                bytes+=job.bytes;
                pending.Add(job);
                job.queuedAt=System.Diagnostics.Stopwatch.GetTimestamp();
                input.Add(job);
                enqueueTrace.Result($"pending={pending.Count} bytes={bytes} full={Full}");
            }

            void Run()
            {
                using var threadTrace=new BakeTrace("mesh worker");
                threadTrace.Result("stopped");
                var surface=new ChunkSurface();
                var mcCorners=new Vertex[Triangle];
                foreach (var job in input.GetConsumingEnumerable())
                {
                    if (stopping) return;
                    using var logs=BakeTrace.BatchLogs();
                    try
                    {
                        if (job.mcTriangles!=null)
                        {
                            int meshIndex=job.slots[0];
                            if (meshIndex<0) continue;
                            foreach (var triangle in job.mcTriangles)
                            {
                                if (stopping) return;
                                mcCorners[0]=owner.FromMcTest(triangle.a,job.keys[0]);
                                mcCorners[1]=owner.FromMcTest(triangle.b,job.keys[0]);
                                mcCorners[2]=owner.FromMcTest(triangle.c,job.keys[0]);
                                surface.Append(mcCorners,0,Triangle);
                            }
                            surface.Complete();
                            var result=surface.ready.Dequeue();
                            job.bounds[meshIndex]=Write(job.data[meshIndex],result.vertices,result.indices);
                            continue;
                        }
                        if (job.height!=null)
                        {
                            for (int i=0;i<job.height.Length;i++)
                            {
                                if (stopping) return;
                                var part=job.height[i];
                                if (part.vertexBase!=0)
                                    for (int j=0;j<part.indices.Length;j++) part.indices[j]-=part.vertexBase;
                                job.bounds[i]=Write(job.data[i],part.data,part.indices,part.preserve);
                            }
                            continue;
                        }
                        int offset=0,key=0,block=0;
                        int[] heads=null,next=null;
                        if (job.interleaved)
                        {
                            // Bucket triangle indices instead of copying the vertex stream.
                            heads=new int[job.ranges.Length];
                            next=new int[job.stream.Length/Triangle];
                            for (int t=next.Length-1;t>=0;t--)
                            {
                                int first=t*Triangle;
                                int slot=(int)job.stream[first].position.w;
                                job.stream[first].position.w=1;
                                next[t]=heads[slot];
                                heads[slot]=t+1;
                            }
                        }
                        foreach (var range in job.ranges)
                        {
                            if (stopping) return;
                            if (job.interleaved)
                            {
                                for (int t=heads[block]-1;t>=0;t=next[t]-1)
                                    surface.Append(job.stream,t*Triangle,Triangle);
                                block++;
                            }
                            else if (range.count>0) surface.Append(job.stream,offset,range.count);
                            offset+=range.count;
                            if (!range.finish) continue;
                            int slot=job.slots[key++];
                            if (slot<0) continue;
                            surface.Complete();
                            var part=surface.ready.Dequeue();
                            job.bounds[slot]=Write(job.data[slot],part.vertices,part.indices);
                        }
                    }
                    catch (Exception ex)
                    {
                        threadTrace.Result($"failed {ex.Message}");
                        job.error=ex;
                        return;
                    }
                    finally
                    {
                        job.readyAt=System.Diagnostics.Stopwatch.GetTimestamp();
                        job.done=true;
                    }
                }
            }

            Bounds Write(Mesh.MeshData mesh,Vertex[] data,int[] indices,bool preserve=false)
            {
                using var writeTrace=new BakeTrace($"vertices={data.Length} indices={indices?.Length ?? 0} preserve={preserve}");
                int used=owner.PrepareSurface(ref data,ref indices,preserve,edgeTags,out var clipped);
                var box=WritePrepared(mesh,data,indices,used,clipped);
                writeTrace.Result($"vertices={data.Length} indices={used} bounds={box}");
                return box;
            }

            Bounds WritePrepared(Mesh.MeshData mesh,Vertex[] data,int[] indices,int used,List<int> clipped)
            {
                if (used==0) data=Array.Empty<Vertex>();
                BakeTrace.Log($"Allocating mesh vertices={data.Length} indices={used}");
                mesh.SetVertexBufferParams(data.Length,layout);
                mesh.SetIndexBufferParams(used,IndexFormat.UInt32);
                var box=new Bounds();
                if (data.Length>0)
                {
                    var dst=mesh.GetVertexData<float>();
                    int cursor=0;
                    foreach (var v in data)
                    {
                        var p=(Vector3)v.position+owner.origin;
                        if (cursor==0) box=new Bounds(p,Vector3.zero);
                        else box.Encapsulate(p);
                        dst[cursor++]=p.x; dst[cursor++]=p.y; dst[cursor++]=p.z;
                        if (normals) { dst[cursor++]=v.normal.x; dst[cursor++]=v.normal.y; dst[cursor++]=v.normal.z; }
                        if (tangents) Four(v.tangent);
                        if (colors)
                        {
                            Color32 color=new Color(v.uv.z,v.uv.w,v.normal.w);
                            dst[cursor++]=BitConverter.Int32BitsToSingle(color.r | color.g<<8 | color.b<<16 | color.a<<24);
                        }
                        foreach (int channel in uvs)
                        {
                            var uv=Vector4.zero;
                            if (channel==0) uv=v.uv;
                            if (channel==1 && (owner.materialMode==MeshingMaterialMode.FixedChannelSplatting ||
                                owner.materialMode==MeshingMaterialMode.IndexedMaterialBlending)) uv=v.weights;
                            if (channel==2 && owner.materialMode==MeshingMaterialMode.IndexedMaterialBlending) uv=v.ids;
                            if (channel==TagUV && edgeTags)
                            {
                                int tags=(int)v.position.w;
                                uv=new Vector4(tags&255,tags>>8,0,0);
                            }
                            Four(uv);
                        }
                    }
                    void Four(Vector4 v)
                    {
                        dst[cursor++]=v.x; dst[cursor++]=v.y; dst[cursor++]=v.z; dst[cursor++]=v.w;
                    }
                }
                int parts=owner.Slots ? owner.materialCount : 1;
                var sizes=new int[parts];
                if (used>0)
                {
                    var target=mesh.GetIndexData<int>();
                    if (parts==1)
                    {
                        Unity.Collections.NativeArray<int>.Copy(indices,0,target,0,used);
                        sizes[0]=used;
                    }
                    else
                    {
                        var labels=new int[used/Triangle];
                        for (int i=0;i<used;i+=Triangle)
                        {
                            int slot=clipped!=null ? clipped[i/Triangle] :
                                owner.DominantSlot(data[indices[i]],data[indices[i+1]],data[indices[i+2]]);
                            labels[i/Triangle]=slot;
                            sizes[slot]+=Triangle;
                        }
                        var offsets=new int[parts];
                        for (int s=1;s<parts;s++) offsets[s]=offsets[s-1]+sizes[s-1];
                        for (int i=0;i<used;i++) target[offsets[labels[i/Triangle]]++]=indices[i];
                    }
                }
                mesh.subMeshCount=parts;
                int first=0;
                for (int s=0;s<parts;s++)
                {
                    mesh.SetSubMesh(s,new SubMeshDescriptor(first,sizes[s]){bounds=box,vertexCount=data.Length},Flags);
                    first+=sizes[s];
                }
                return box;
            }

            public IEnumerable<int> Pump(IEnumerable<int> producer,Action<Vector3Int,Mesh> assign)
            {
                int count=owner.densityOutput && owner.LegacyMcTest
                    ? Math.Max(1,Math.Min(owner.scheduled,Math.Min(MaxMcWorkers,Environment.ProcessorCount-1))) : 1;
                using var pumpTrace=new BakeTrace($"workers={count} pending={pending.Count}");
                for (int i=0;i<count;i++)
                {
                    var thread=new Thread(Run){IsBackground=true,Name=$"WorldFlow terrain meshes {i}"};
                    thread.Start();
                    threads.Add(thread);
                }
                foreach (var wait in producer)
                {
                    if (Ready)
                    {
                        foreach (var done in Drain(assign)) yield return done;
                        // Draining may have removed the producer's reason to wait.
                        // Let it recheck before ending this editor tick.
                        if (wait==0) continue;
                    }
                    yield return wait;
                }
                FinishInput();
                while (Busy)
                {
                    if (!Ready) { yield return 0; continue; }
                    foreach (var done in Drain(assign)) yield return done;
                }
                pumpTrace.Result($"completed={owner.completed} pending={pending.Count} bytes={bytes}");
            }

            IEnumerable<int> Drain(Action<Vector3Int,Mesh> assign)
            {
                using var drainTrace=new BakeTrace($"pending={pending.Count} bytes={bytes}");
                int ready;
                while ((ready=ReadyIndex)>=0)
                {
                    var job=pending[ready];
                    if (job.error!=null) throw new InvalidOperationException("Terrain mesh preparation failed.",job.error);
                    long drainStart=System.Diagnostics.Stopwatch.GetTimestamp();
                    bool mcBatch=job.mcTriangles!=null;
                    var meshes=job.prepared ?? new Mesh[job.bounds.Length];
                    try
                    {
                        if (job.prepared!=null)
                        {
                            // ReadyIndex only selects completed cooks. Release the job safety state.
                            job.cooking.Complete();
                            job.prepared=null;
                        }
                        if (job.allocated)
                        {
                            for (int i=0;i<meshes.Length;i++) meshes[i]=new Mesh();
                            Mesh.ApplyAndDisposeWritableMeshData(job.data,meshes,Flags);
                            job.allocated=false;
                            // SubmitMcTest owns exactly one mesh per nonempty chunk.
                            if (mcBatch && meshes[0].vertexCount>0)
                            {
                                meshes[0].bounds=job.bounds[0];
                                job.cookStarted=System.Diagnostics.Stopwatch.GetTimestamp();
                                job.cooking=new CookCollider { meshId=meshes[0].GetInstanceID() }.Schedule();
                                job.prepared=meshes;
                                JobHandle.ScheduleBatchedJobs();
                                continue;
                            }
                        }
                        bytes-=job.bytes;
                        BakeTrace.Log($"Worker applied meshes={meshes.Length} releasedInputBytes={job.bytes}");
                        job.stream=null;
                        job.mcTriangles=null;
                        pending.RemoveAt(ready);
                        for (int i=0;i<job.keys.Length;i++)
                        {
                            int slot=job.slots[i];
                            Mesh mesh=null;
                            if (slot>=0)
                            {
                                mesh=meshes[slot];
                                mesh.name=owner.ChunkName(job.keys[i]);
                                if (job.cookStarted==0) mesh.bounds=job.bounds[slot];
                                if (mesh.vertexCount>0) ++owner.NonemptyChunks;
                                meshes[slot]=null;
                            }
                            owner.fixedSurface=job.height!=null && job.height[i].preserve;
                            assign(job.keys[i],mesh);
                            ++owner.completed;
                            if (!mcBatch) yield return 1;
                        }
                        if (mcBatch)
                        {
                            long prepared=job.cookStarted==0 ? drainStart : job.cookStarted;
                            BakeTrace.Log($"MC publish chunks={job.keys.Length} ms: workerQueueAndBuild={McMs(job.queuedAt,job.readyAt):F1} readyToPrepared={McMs(job.readyAt,prepared):F1} cookAndQueue={McMs(prepared,drainStart):F1} apply={McMs(drainStart,System.Diagnostics.Stopwatch.GetTimestamp()):F1}");
                        }
                    }
                    finally
                    {
                        if (job.prepared==null)
                            foreach (var unused in meshes)
                                if (unused!=null) UnityEngine.Object.DestroyImmediate(unused);
                    }
                    // Give the editor its time-budget check between independent chunks.
                    if (mcBatch) yield return job.keys.Length;
                }
                drainTrace.Result($"completed={owner.completed} pending={pending.Count} bytes={bytes}");
            }

            public void FinishInput()
            {
                if (!input.IsAddingCompleted) input.CompleteAdding();
            }

            public void Dispose()
            {
                using var disposeTrace=new BakeTrace($"worker pending={pending.Count} bytes={bytes}");
                stopping=true;
                FinishInput();
                foreach (var thread in threads) thread.Join();
                foreach (var job in pending)
                {
                    if (job.prepared!=null)
                    {
                        job.cooking.Complete();
                        foreach (var mesh in job.prepared)
                            if (mesh!=null) UnityEngine.Object.DestroyImmediate(mesh);
                    }
                    if (job.allocated) job.data.Dispose();
                }
                input.Dispose();
                disposeTrace.Result("worker disposed");
            }
        }
    }
}
