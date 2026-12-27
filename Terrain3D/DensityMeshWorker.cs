using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;
using UnityEngine.Rendering;

namespace PiDev.WorldFlow.Terrain
{
    internal partial class TerrainMesher
    {
        // One ordered consumer per bake. A chunk can span multiple GPU batches.
        // Unity objects and allocation/application of MeshData stay on the main thread.
        class ChunkMeshWorker : IDisposable
        {
            const int MaxPending=3, UVCount=8, TagUV=3;
            const long PendingBytes=128L*1024*1024;
            const MeshUpdateFlags Flags=MeshUpdateFlags.DontRecalculateBounds;
            class Batch
            {
                public Vertex[] stream;
                public (Vector3Int key,Vertex[] data,int[] indices,bool preserve,int vertexBase)[] height;
                public long bytes;
                public (int count,bool finish)[] ranges;
                public Vector3Int[] keys;
                public int[] slots;
                public Mesh.MeshDataArray data;
                public Bounds[] bounds;
                public bool allocated;
                public volatile bool done;
                public Exception error;
            }

            readonly TerrainMesher owner;
            readonly Thread thread;
            readonly BlockingCollection<Batch> input=new();
            readonly Queue<Batch> pending=new();
            readonly ChunkSurface surface=new();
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
            public bool Busy => pending.Count!=0;
            public bool Ready => Busy && pending.Peek().done;

            public ChunkMeshWorker(TerrainMesher owner,TerrainCommonSettings settings)
            {
                this.owner=owner;
                channels=Channels(settings);
                normals=(channels&MeshingVertexChannels.Normal)!=0;
                tangents=(channels&MeshingVertexChannels.Tangent)!=0;
                colors=owner.densityOutput || (channels&MeshingVertexChannels.Color)!=0;
                thread=new Thread(Run){IsBackground=true,Name="WorldFlow terrain meshes"};
            }

            // Height tag availability is known only after the first field dispatch.
            void Start()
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
                thread.Start();
            }

            public void Submit(Vertex[] stream,int start,int end)
            {
                var job=new Batch{stream=stream,ranges=new (int,bool)[end-start]};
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
                if (layout==null) Start();
                job.bounds=new Bounds[meshCount];
                if (meshCount>0)
                {
                    job.data=Mesh.AllocateWritableMeshData(meshCount);
                    job.allocated=true;
                }
                bytes+=job.bytes;
                pending.Enqueue(job);
                input.Add(job);
            }

            void Run()
            {
                foreach (var job in input.GetConsumingEnumerable())
                {
                    if (stopping) return;
                    try
                    {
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
                        int offset=0,key=0;
                        foreach (var range in job.ranges)
                        {
                            if (stopping) return;
                            if (range.count>0) surface.Append(job.stream,offset,range.count);
                            offset+=range.count;
                            if (!range.finish) continue;
                            int slot=job.slots[key++];
                            if (slot<0) continue;
                            surface.Complete();
                            var part=surface.ready.Dequeue();
                            job.bounds[slot]=Write(job.data[slot],part.vertices,part.indices);
                        }
                    }
                    catch (Exception ex) { job.error=ex; return; }
                    finally { job.done=true; }
                }
            }

            Bounds Write(Mesh.MeshData mesh,Vertex[] data,int[] indices,bool preserve=false)
            {
                int used=owner.PrepareSurface(ref data,ref indices,preserve,edgeTags,out var clipped);
                if (used==0) data=Array.Empty<Vertex>();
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
                foreach (var wait in producer)
                {
                    if (Ready)
                        foreach (var done in Drain(assign)) yield return done;
                    yield return wait;
                }
                while (Busy)
                {
                    if (!Ready) { yield return 0; continue; }
                    foreach (var done in Drain(assign)) yield return done;
                }
            }

            IEnumerable<int> Drain(Action<Vector3Int,Mesh> assign)
            {
                while (Ready)
                {
                    var job=pending.Peek();
                    if (job.error!=null) throw new InvalidOperationException("Terrain mesh preparation failed.",job.error);
                    var meshes=new Mesh[job.bounds.Length];
                    try
                    {
                        if (job.allocated)
                        {
                            for (int i=0;i<meshes.Length;i++) meshes[i]=new Mesh();
                            Mesh.ApplyAndDisposeWritableMeshData(job.data,meshes,Flags);
                            job.allocated=false;
                        }
                        bytes-=job.bytes;
                        job.stream=null;
                        pending.Dequeue();
                        for (int i=0;i<job.keys.Length;i++)
                        {
                            int slot=job.slots[i];
                            Mesh mesh=null;
                            if (slot>=0)
                            {
                                mesh=meshes[slot];
                                mesh.name=owner.ChunkName(job.keys[i]);
                                mesh.bounds=job.bounds[slot];
                                if (mesh.vertexCount>0) ++owner.NonemptyChunks;
                                meshes[slot]=null;
                            }
                            owner.fixedSurface=job.height!=null && job.height[i].preserve;
                            assign(job.keys[i],mesh);
                            ++owner.completed;
                            yield return 1;
                        }
                    }
                    finally
                    {
                        foreach (var unused in meshes)
                            if (unused!=null) UnityEngine.Object.DestroyImmediate(unused);
                    }
                }
            }

            public void Dispose()
            {
                stopping=true;
                input.CompleteAdding();
                if (layout!=null) thread.Join();
                foreach (var job in pending)
                    if (job.allocated) job.data.Dispose();
                input.Dispose();
            }
        }
    }
}
