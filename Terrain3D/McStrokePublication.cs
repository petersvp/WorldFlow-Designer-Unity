#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.Rendering;
namespace PiDev.WorldFlow.Terrain
{
    internal partial class TerrainMesher
    {
        internal class StrokeBatchTransfer: IDisposable
        {
            internal const int MaxChunks=15;
            const int MaxSlots=16, OutputCountsOffset=7, HeaderStride=OutputCountsOffset+MaxSlots;
            const uint ClipFailure=1u<<30;
            internal const int HeaderBytesPerChunk=HeaderStride*sizeof(uint);
            // Keep each persistent native readback well below the allocator block size seen in the crash dump.
            internal const long MaxBytes=8L<<20;
            const int VertexWords=StrokeMesh.VertexBytes/sizeof(uint);
            const MeshUpdateFlags Flags=MeshUpdateFlags.DontRecalculateBounds|MeshUpdateFlags.DontValidateIndices;
            readonly ComputeShader program=Resources.Load<ComputeShader>("wfTerrain3D/McStroke");
            ComputeBuffer output;
            NativeArray<uint> words;
            AsyncGPUReadbackRequest read;
            Task<Payload[]> build;
            Payload[] payloads;
            NativeArray<int> colliderIds;
            JobHandle cook;
            bool reading,cooking;
            Chunk[] chunks;
            [StructLayout(LayoutKind.Sequential)] struct PackedVertex {
                public Vector3 position,normal;
                public Vector4 tangent;
                public Color32 color;
                public Vector4 uv,weights,ids;
            }
            internal class Chunk
            {
                public Vector3Int key;
                public StrokeMesh source;
                public int epoch;
                public bool firstMesh;
                public Mesh mesh;
                public Bounds bounds;
                public int slots,indexStride,indexCapacity;
                public int countOffset=-1,required;
                public bool failed;
            }
            class Payload
            {
                public PackedVertex[] vertices;
                public uint[] indices;
                public int[] slots;
                public Bounds bounds;
                public int required;
                public bool failed;
            }
            struct CookAll: IJobParallelFor
            {
                [ReadOnly] public NativeArray<int> ids;
                public void Execute(int index) {
                    int id=ids[index];
                    if (id!=0) Physics.BakeMesh(id,false);
                }
            }
            public bool Active {
                get;
                private set;
            }
            public Chunk[] Chunks=>chunks;
            public bool Start(List<Chunk> selected,ComputeBuffer sourceCounts) {
                if (selected.Count==0) return false;
                if (selected.Count>MaxChunks) throw new InvalidOperationException($"MC batch supports at most {MaxChunks} chunks per dispatch.");
                if (program==null) throw new InvalidOperationException("Missing wfTerrain3D/McStroke batch exporter.");
                if (sourceCounts==null) throw new InvalidOperationException("MC batch export requires its GPU count buffer.");
                if (Marshal.SizeOf<PackedVertex>()!=StrokeMesh.VertexBytes) throw new InvalidOperationException("MC batch vertex layout does not match the stroke GPU buffer.");
                chunks=selected.ToArray();
                int headerWords=chunks.Length*HeaderStride;
                var header=new uint[headerWords];
                int maxTriangles=0;
                long dataBytes=0;
                for (int i=0;  i<chunks.Length;  i++) {
                    var source=chunks[i].source;
                    if (source.slotCounts.Length>MaxSlots) throw new InvalidOperationException("MC batch has too many material slots.");
                    int stride=source.indices.count/source.slotCounts.Length;
                    if (chunks[i].countOffset>=0 && chunks[i].countOffset+source.slotCounts.Length>sourceCounts.count)
                        throw new InvalidOperationException("MC batch count range exceeds its GPU count buffer.");
                    if (stride%Triangle!=0) throw new InvalidOperationException("MC chunk index ranges are not triangle-aligned.");
                    chunks[i].bounds=source.mesh.bounds;
                    chunks[i].slots=source.slotCounts.Length;
                    chunks[i].indexStride=stride;
                    chunks[i].indexCapacity=source.indices.count;
                    int headerStart=i*HeaderStride;
                    header[headerStart]=(uint)stride;
                    header[headerStart+1]=(uint)source.slotCounts.Length;
                    header[headerStart+2]=checked((uint)dataBytes);
                    header[headerStart+3]=(uint)stride;
                    header[headerStart+4]=chunks[i].countOffset<0 ? uint.MaxValue: (uint)chunks[i].countOffset;
                    dataBytes=checked(dataBytes+(long)source.indices.count*StrokeMesh.VertexBytes);
                    maxTriangles=Math.Max(maxTriangles,stride/Triangle);
                }
                long totalBytes=headerWords*sizeof(uint)+dataBytes;
                if (totalBytes>MaxBytes) throw new InvalidOperationException("MC batch exceeds the safe readback batch budget.");
                if (totalBytes>SystemInfo.maxGraphicsBufferSize || totalBytes>int.MaxValue) throw new InvalidOperationException("MC batch readback exceeds the graphics buffer limit.");
                output=new ComputeBuffer(checked((int)(totalBytes/sizeof(uint))),sizeof(uint),ComputeBufferType.Raw);
                output.SetData(header,0,0,header.Length);
                int kernel=program.FindKernel("CompactBatch");
                program.SetBuffer(kernel,"_BatchOutput",output);
                program.SetBuffer(kernel,"_BatchSourceCounts",sourceCounts);
                program.SetInt("_BatchChunkCount",chunks.Length);
                program.SetInt("_BatchHeaderBytes",headerWords*sizeof(uint));
                for (int i=0;  i<MaxChunks;  i++) {
                    var source=chunks[i<chunks.Length ? i : 0].source;
                    program.SetBuffer(kernel,$"_BatchSourceVertices[{i}]",source.vertices);
                    program.SetBuffer(kernel,$"_BatchSourceIndices[{i}]",source.indices);
                }
                int groups=Math.Max(1,(maxTriangles+63)/64);
                program.Dispatch(kernel,groups,chunks.Length,MaxSlots);
                words=new NativeArray<uint>(checked((int)(totalBytes/sizeof(uint))),Allocator.Persistent,NativeArrayOptions.UninitializedMemory);
                read=AsyncGPUReadback.RequestIntoNativeArray(ref words,output,request=> { });
                reading=true;
                Active=true;
                BakeTrace.Log($"MC batch compact chunks={chunks.Length} dispatch=1 readbackBytes={totalBytes}");
                return true;
            }
            public bool Poll(bool flush) {
                if (!Active) return true;
                if (reading) {
                    if (!read.done && !flush) return false;
                    if (!read.done) read.WaitForCompletion();
                    reading=false;
                    BakeTrace.Log($"MC batch readback complete chunks={chunks.Length} error={read.hasError}");
                    if (read.hasError) throw new InvalidOperationException("MC batch readback failed.");
                    output?.Release();
                    output=null;
                    var captured=chunks;
                    int headerWords=captured.Length*HeaderStride;
                    BakeTrace.Log($"MC batch CPU pack start chunks={captured.Length}");
                    build=Task.Run(()=>Build(words,captured,headerWords));
                }
                if (build!=null) {
                    if (!build.IsCompleted) return false;
                    if (build.IsFaulted) throw build.Exception;
                    payloads=build.Result;
                    int totalVertices=0;
                    foreach (var payload in payloads) totalVertices+=payload.vertices.Length;
                    BakeTrace.Log($"MC batch CPU pack complete chunks={chunks.Length} vertices={totalVertices}");
                    build=null;
                    if (words.IsCreated) words.Dispose();
                    colliderIds=new NativeArray<int>(chunks.Length,Allocator.TempJob,NativeArrayOptions.ClearMemory);
                    BakeTrace.Log($"MC batch mesh upload start chunks={chunks.Length}");
                    for (int i=0;  i<chunks.Length;  i++) {
                        var payload=payloads[i];
                        chunks[i].required=payload.required;
                        chunks[i].failed=payload.failed;
                        if (payload.vertices.Length==0) {
                            payload.vertices=null;
                            payload.indices=null;
                            continue;
                        }
                        var mesh=new Mesh { name=$"WorldFlow MC {chunks[i].key}" };
                        chunks[i].mesh=mesh;
                        mesh.SetVertexBufferParams(payload.vertices.Length,StrokeMesh.Layout);
                        mesh.SetVertexBufferData(payload.vertices,0,0,payload.vertices.Length,0,Flags);
                        mesh.SetIndexBufferParams(payload.indices.Length,IndexFormat.UInt32);
                        mesh.SetIndexBufferData(payload.indices,0,0,payload.indices.Length,Flags);
                        mesh.subMeshCount=payload.slots.Length;
                        int first=0;
                        for (int slot=0;  slot<payload.slots.Length;  slot++) {
                            int count=payload.slots[slot];
                            mesh.SetSubMesh(slot,new SubMeshDescriptor(first,count) {
                                vertexCount=payload.vertices.Length,bounds=payload.bounds
                            },Flags);
                            first+=count;
                        }
                        mesh.bounds=payload.bounds;
                        payload.vertices=null;
                        payload.indices=null;
                        if (!chunks[i].firstMesh) colliderIds[i]=mesh.GetInstanceID();
                    }
                    BakeTrace.Log($"MC batch mesh upload complete chunks={chunks.Length}");
                    cook=new CookAll { ids=colliderIds }.Schedule(chunks.Length,1);
                    JobHandle.ScheduleBatchedJobs();
                    cooking=true;
                    BakeTrace.Log($"MC batch collider cook start chunks={chunks.Length}");
                }
                if (cooking) {
                    if (!flush && !cook.IsCompleted) return false;
                    cook.Complete();
                    colliderIds.Dispose();
                    cooking=false;
                    BakeTrace.Log($"MC batch collider cook complete chunks={chunks.Length}");
                }
                Active=false;
                return true;
            }
            static Payload[] Build(NativeArray<uint> data,Chunk[] chunks,int headerWords) {
                var result=new Payload[chunks.Length];
                int dataBase=headerWords;
                int chunkDataBytes=0;
                for (int chunk=0;  chunk<chunks.Length;  chunk++) {
                    var item=chunks[chunk];
                    int slots=item.slots,stride=item.indexStride;
                    uint required=data[chunk*HeaderStride+6];
                    var counts=new int[slots];
                    int total=0;
                    for (int slot=0;  slot<slots;  slot++) {
                        counts[slot]=checked((int)data[chunk*HeaderStride+OutputCountsOffset+slot]);
                        if (counts[slot]%3!=0 || counts[slot]>stride) throw new InvalidOperationException("MC batch returned invalid submesh counts.");
                        total+=counts[slot];
                    }
                    var vertices=new PackedVertex[total];
                    var indices=new uint[total];
                    for (int v=0;  v<total;  v++) indices[v]=(uint)v;
                    int written=0;
                    for (int slot=0;  slot<slots;  slot++) {
                        int start=dataBase+chunkDataBytes/sizeof(uint)+slot*stride*VertexWords;
                        for (int v=0;  v<counts[slot];  v++) {
                            int word=start+v*VertexWords;
                            vertices[written++]=new PackedVertex {
                                position=new Vector3(U(data,word),U(data,word+1),U(data,word+2)), normal=new Vector3(U(data,word+3),U(data,word+4),U(data,word+5)), tangent=new Vector4(U(data,word+6),U(data,word+7),U(data,word+8),U(data,word+9)), color=UnpackColor(data[word+10]), uv=new Vector4(U(data,word+11),U(data,word+12),U(data,word+13),U(data,word+14)), weights=new Vector4(U(data,word+15),U(data,word+16),U(data,word+17),U(data,word+18)), ids=new Vector4(U(data,word+19),U(data,word+20),U(data,word+21),U(data,word+22))
                            };
                        }
                    }
                    result[chunk]=new Payload {
                        vertices=vertices,indices=indices,slots=counts,bounds=item.bounds, required=(int)(required&~ClipFailure),failed=(required&ClipFailure)!=0
                    };
                    chunkDataBytes+=item.indexCapacity*StrokeMesh.VertexBytes;
                }
                return result;
                static float U(NativeArray<uint> source,int index)=>BitConverter.Int32BitsToSingle(unchecked((int)source[index]));
                static Color32 UnpackColor(uint packed)=>new((byte)packed,(byte)(packed>>8),(byte)(packed>>16),(byte)(packed>>24));
            }
            public void Dispose() {
                if (reading && !read.done) read.WaitForCompletion();
                reading=false;
                if (build!=null && !build.IsCompleted) {
                    var pending=build;
                    var pendingWords=words;
                    build=null;
                    words=default;
                    pending.ContinueWith(_=> {
                        if (pendingWords.IsCreated) pendingWords.Dispose();
                    },TaskScheduler.Default);
                    Active=false;
                    return;
                }
                if (build!=null) {
                    try {
                        build.Wait();
                    }
                    catch (AggregateException) {
                    }
                    build=null;
                }
                if (cooking) cook.Complete();
                cooking=false;
                if (colliderIds.IsCreated) colliderIds.Dispose();
                if (words.IsCreated) words.Dispose();
                output?.Release();
                output=null;
                if (chunks!=null) foreach (var chunk in chunks) if (chunk.mesh!=null && chunk.mesh!=chunk.source.mesh) UnityEngine.Object.DestroyImmediate(chunk.mesh);
                payloads=null;
                Active=false;
            }
        }
        // Explicit editor bakes use the same GPU output as interactive edits.
        // Retire one bounded group before allocating meshes for the next group.
        IEnumerable<int> ReadMcSurfaces(TerrainCommonSettings settings,Action<Vector3Int,Mesh> assign) {
            var targets=new Dictionary<Vector3Int,StrokeMesh>();
            var window=new List<Vector3Int>(StrokeBatchTransfer.MaxChunks);
            var properties=new MaterialPropertyBlock();
            using var keys=McKeys().GetEnumerator();
            int epoch=0;
            bool more=keys.MoveNext();
            try {
                while (more || window.Count!=0) {
                    long bytes=0;
                    while (more && window.Count<StrokeBatchTransfer.MaxChunks) {
                        var capacity=OutputCapacity(firstVoxel/n+keys.Current,true,null);
                        long next=(long)capacity.y*StrokeMesh.VertexBytes+StrokeBatchTransfer.HeaderBytesPerChunk;
                        if (window.Count!=0 && bytes+next>StrokeBatchTransfer.MaxBytes) break;
                        if (next>StrokeBatchTransfer.MaxBytes) throw new InvalidOperationException("One MC chunk exceeds the safe readback batch budget.");
                        window.Add(keys.Current);
                        bytes+=next;
                        more=keys.MoveNext();
                    }
                    if (!PreviewMc(targets,++epoch,settings,properties,true,window)) throw new InvalidOperationException("MC surface batch could not be generated within the editor budget.");
                    var selected=new List<StrokeBatchTransfer.Chunk>(window.Count);
                    foreach (var key in window) {
                        var coordinate=firstVoxel/n+key;
                        var target=targets[coordinate];
                        selected.Add(new StrokeBatchTransfer.Chunk {
                            key=coordinate,source=target,epoch=target.epoch,bounds=target.mesh.bounds,slots=target.slotCounts.Length,
                            indexStride=target.indices.count/target.slotCounts.Length,indexCapacity=target.indices.count,
                            firstMesh=batchOwner.NeedsFirstMesh(coordinate),countOffset=target.countOffset
                        });
                    }
                    using var transfer=new StrokeBatchTransfer();
                    transfer.Start(selected,layerCounts);
                    while (!transfer.Poll(false)) yield return 0;
                    foreach (var item in transfer.Chunks) {
                        if (item.failed || item.required>item.source.vertexCapacity) throw new InvalidOperationException("MC surface batch exceeded its preview capacity.");
                        assign(item.key,item.mesh);
                        item.mesh=null;
                        var target=targets[item.key];
                        target.Dispose();
                        targets.Remove(item.key);
                        completed++;
                        yield return 1;
                    }
                    window.Clear();
                }
            }
            finally {
                foreach (var target in targets.Values) target.Dispose();
                batchOwner=null;
            }
        }
    }
    public abstract partial class TerrainFieldObject
    {
        [NonSerialized] TerrainMesher.StrokeBatchTransfer publication;
        internal bool NeedsFirstMesh(Vector3Int key) {
            if (chunkLookup==null) IndexChunkViews(false);
            return !chunkLookup.TryGetValue((key,1),out var view) || view.filter==null || view.filter.sharedMesh==null || !view.filter.TryGetComponent<MeshCollider>(out var collider) || collider.sharedMesh==null;
        }
        void CancelMcPublication() {
            publication?.Dispose();
            publication=null;
        }
        public bool PublishMcChunk(bool flush,bool drawing=false) {
            if (McPreviewLost || !HasMcPreview || !isActiveAndEnabled) {
                ClearMcStroke();
                return true;
            }
            if (!flush && (publishingChunks || dirtyRegions?.Count>0)) return false;
            if (publication==null || !publication.Active) {
                strokeInput.Clear();
                bool failed=false;
                foreach (var target in strokeMeshes.Values) {
                    failed|=target.failed;
                    if (target.Overflow) strokeInput.Add(new Bounds(target.mesh.bounds.center,Vector3.zero));
                }
                if (failed || strokeInput.Count!=0) {
                    var scene=UnityEditor.SceneView.lastActiveSceneView;
                    if (!failed && DrawEditedRegions(scene!=null ? scene.camera: Camera.main,null,true)) {
                        UnityEditor.SceneView.RepaintAll();
                        return false;
                    }
                    // The corrected capacity exceeds the preview budget. Keep the
                    // previous baked meshes visible while the normal path catches up.
                    requireStandardBake=true;
                    foreach (var target in strokeMeshes.Values) RequestMeshing(new Bounds(target.mesh.bounds.center,Vector3.zero));
                    ClearMcStroke();
                    return true;
                }
            }
            if (!flush && !drawing && !retainStrokeBuffers && UnityEngine.GUIUtility.hotControl!=0) return false;
            if (publication==null) publication=new TerrainMesher.StrokeBatchTransfer();
            if (!publication.Active) {
                IndexChunkViews(false);
                var selected=new List<TerrainMesher.StrokeBatchTransfer.Chunk>();
                long batchBytes=0;
                foreach (var pair in strokeMeshes) {
                    bool firstMesh=NeedsFirstMesh(pair.Key);
                    if (drawing && !firstMesh) continue;
                    long next=(long)pair.Value.indices.count*TerrainMesher.StrokeMesh.VertexBytes+ TerrainMesher.StrokeBatchTransfer.HeaderBytesPerChunk;
                    if (selected.Count!=0 && (selected.Count==TerrainMesher.StrokeBatchTransfer.MaxChunks || batchBytes+next>TerrainMesher.StrokeBatchTransfer.MaxBytes)) break;
                    if (next>TerrainMesher.StrokeBatchTransfer.MaxBytes) throw new InvalidOperationException("One MC chunk exceeds the batch export budget.");
                    selected.Add(new TerrainMesher.StrokeBatchTransfer.Chunk {
                        key=pair.Key,source=pair.Value,epoch=pair.Value.epoch,firstMesh=firstMesh,bounds=pair.Value.mesh.bounds,
                        slots=pair.Value.slotCounts.Length,indexStride=pair.Value.indices.count/pair.Value.slotCounts.Length,
                        indexCapacity=pair.Value.indices.count,countOffset=pair.Value.countOffset
                    });
                    batchBytes+=next;
                }
                if (selected.Count==0) return true;
                try {
                    publication.Start(selected,strokeGenerator.StrokeCountBuffer);
                }
                catch {
                    publication.Dispose();
                    publication=null;
                    throw;
                }
                if (!flush) return false;
            }
            bool completed;
            try {
                completed=publication.Poll(flush);
            }
            catch {
                publication.Dispose();
                publication=null;
                throw;
            }
            if (!completed) return false;
            bool batchFailed=false;
            foreach (var item in publication.Chunks) {
                if (!strokeMeshes.TryGetValue(item.key,out var current) || current!=item.source || current.epoch!=item.epoch) continue;
                current.failed=item.failed;
                current.required=new Vector2Int(item.required,0);
                batchFailed|=item.failed;
                if (!item.failed && current.Overflow) strokeInput.Add(new Bounds(current.mesh.bounds.center,Vector3.zero));
            }
            if (batchFailed || strokeInput.Count!=0) {
                publication.Dispose();
                publication=null;
                var scene=UnityEditor.SceneView.lastActiveSceneView;
                if (!batchFailed && DrawEditedRegions(scene!=null ? scene.camera: Camera.main,null,true)) {
                    UnityEditor.SceneView.RepaintAll();
                    return false;
                }
                requireStandardBake=true;
                foreach (var target in strokeMeshes.Values) RequestMeshing(new Bounds(target.mesh.bounds.center,Vector3.zero));
                ClearMcStroke();
                return true;
            }
            bool applied=false;
            foreach (var item in publication.Chunks) {
                if (!strokeMeshes.TryGetValue(item.key,out var current) || current!=item.source || current.epoch!=item.epoch) continue;
                RetireSections(item.key,1,false);
                if (item.mesh!=null) {
                    var view=GetView(item.key,1,meshRoot,false);
                    item.mesh.name=view.filter.gameObject.name;
                    ApplyChunk(view,item.mesh,false);
                    item.mesh=null;
                }
                else if (chunkLookup.TryGetValue((item.key,1),out var old) && old.filter!=null && old.renderer!=null) ApplyChunk(old,null,false);
                strokeMeshes.Remove(item.key);
                current.Dispose();
                applied=true;
            }
            publication.Dispose();
            publication=null;
            if (applied) {
                UnityEditor.EditorUtility.SetDirty(this);
                UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(gameObject.scene);
                UnityEditor.SceneView.RepaintAll();
            }
            if (HasMcPreview) return false;
            if (retainStrokeBuffers) return true;
            ClearMcStroke();
            return true;
        }
    }
}
#endif
