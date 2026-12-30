#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.Rendering;

namespace PiDev.WorldFlow.Terrain
{
    internal partial class TerrainMesher
    {
        // Explicit editor bakes use the same GPU output as interactive edits.
        // Retire one bounded group before allocating meshes for the next group.
        IEnumerable<int> ReadMcSurfaces(TerrainCommonSettings settings,Action<Vector3Int,Mesh> assign)
        {
            var targets=new Dictionary<Vector3Int,StrokeMesh>();
            var window=new List<Vector3Int>(McMaxFlight);
            var properties=new MaterialPropertyBlock();
            using var transfer=new StrokeTransfer();
            using var keys=McKeys().GetEnumerator();
            int epoch=0;
            bool more=keys.MoveNext();
            try
            {
                while (more || window.Count!=0)
                {
                    if (window.Count==0)
                    {
                        long bytes=0;
                        while (more && window.Count<McMaxFlight)
                        {
                            var capacity=OutputCapacity(firstVoxel/n+keys.Current,true,null);
                            bytes+=(long)capacity.x*StrokeMesh.VertexBytes+(long)capacity.y*sizeof(uint);
                            if (bytes>StrokeBudget && window.Count!=0) break;
                            window.Add(keys.Current);
                            more=keys.MoveNext();
                        }
                    }
                    if (!PreviewMc(targets,++epoch,settings,properties,true,window))
                    {
                        if (window.Count==1)
                            throw new InvalidOperationException("MC surface exceeds the editor mesh budget. Reduce chunk size.");
                        // Process a smaller subset, retaining the remaining keys for the next iteration.
                        var single=new List<Vector3Int> { window[0] };
                        if (!PreviewMc(targets,++epoch,settings,properties,true,single))
                            throw new InvalidOperationException("MC surface exceeds the editor mesh budget. Reduce chunk size.");
                    }
                    for (int i=window.Count-1;i>=0;i--)
                    {
                        var key=firstVoxel/n+window[i];
                        var target=targets[key];
                        if (target.epoch!=epoch) continue;
                        while (target.checking) yield return 0;
                        if (target.failed) throw new InvalidOperationException("MC clipping or GPU count readback failed.");
                        if (target.Overflow) continue;
                        transfer.firstMesh=batchOwner.NeedsFirstMesh(key);
                        transfer.Start(key,target);
                        Mesh mesh;
                        while (!transfer.Poll(target,false,out mesh)) yield return 0;
                        assign(key,mesh);
                        target.Dispose();
                        targets.Remove(key);
                        window.RemoveAt(i);
                        completed++;
                        yield return 1;
                    }
                }
            }
            finally
            {
                foreach (var target in targets.Values) target.Dispose();
                batchOwner=null;
            }
        }

        // One reusable readback window. Overflow repeats compaction only.
        internal class StrokeTransfer : IDisposable
        {
            const int HeaderWords=2, VertexWords=StrokeMesh.VertexBytes/sizeof(uint);
            const int SurfaceFactor=4, IndicesPerVertex=6;
            const MeshUpdateFlags Flags=MeshUpdateFlags.DontRecalculateBounds|MeshUpdateFlags.DontValidateIndices;
            static readonly uint[] EmptyHeader=new uint[HeaderWords];
            readonly ComputeShader program=Resources.Load<ComputeShader>("wfTerrain3D/McStroke");
            ComputeBuffer packed,remap;
            NativeArray<uint> words;
            AsyncGPUReadbackRequest read;
            bool reading,readReady,readError;
            int vertices,indices,indexStart;
            JobHandle cook;
            Mesh result;
            public Vector3Int key;
            public int epoch;
            public bool firstMesh;
            StrokeMesh source;
            int[] slotCounts;
            public bool Active { get; private set; }

            [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
            struct PackedVertex
            {
                public Vector3 position,normal;
                public Vector4 tangent;
                public Color32 color;
                public Vector4 uv,weights,ids;
            }

            struct Cook : IJob
            {
                public int id;
                public void Execute() => Physics.BakeMesh(id,false);
            }

            public void Start(Vector3Int coordinate,StrokeMesh input)
            {
                key=coordinate;
                source=input;
                epoch=input.epoch;
                int surface=SurfaceFactor*input.side*input.side;
                vertices=Math.Max(vertices,Math.Min(input.mesh.vertexCount,surface));
                indices=Math.Max(indices,Math.Min(input.indices.count,IndicesPerVertex*surface));
                Pack(input);
            }

            void Pack(StrokeMesh input)
            {
                if (slotCounts==null || slotCounts.Length!=input.slotCounts.Length)
                    slotCounts=new int[input.slotCounts.Length];
                input.slotCounts.CopyTo(slotCounts,0);
                indexStart=HeaderWords+vertices*VertexWords;
                int capacity=indexStart+indices;
                if (packed==null || packed.count<capacity)
                {
                    packed?.Release();
                    packed=null;
                    if (words.IsCreated) words.Dispose();
                    packed=new ComputeBuffer(capacity,sizeof(uint),ComputeBufferType.Raw);
                    words=new NativeArray<uint>(capacity,Allocator.Persistent,NativeArrayOptions.UninitializedMemory);
                }
                Reserve(ref remap,input.mesh.vertexCount,sizeof(uint));
                packed.SetData(EmptyHeader,0,0,HeaderWords);
                program.SetInt("_VertexCapacity",vertices);
                program.SetInt("_IndexCapacity",indices);
                program.SetInt("_IndexStart",indexStart*sizeof(uint));
                Dispatch("CompactVertices","_StrokeVertices",input.vertices,input.mesh.vertexCount);
                bool ordered=input.slotCounts.Length>1;
                program.SetInt("_OrderedSlots",ordered ? 1 : 0);
                int stride=input.indices.count/input.slotCounts.Length;
                int dest=0;
                for (int s=0;s<input.slotCounts.Length;s++)
                {
                    int count=ordered ? input.slotCounts[s] : stride;
                    program.SetInt("_SourceTriangle",s*stride/Triangle);
                    program.SetInt("_DestinationIndex",dest);
                    Dispatch("CompactIndices","_StrokeIndices",input.indices,count/Triangle);
                    dest+=count;
                }
                // A new stroke can pause publication longer than Unity retains a
                // completed request. The destination array remains ours.
                readReady=readError=false;
                read=AsyncGPUReadback.RequestIntoNativeArray(ref words,packed,request=>
                {
                    readError=request.hasError;
                    readReady=true;
                });
                reading=Active=true;
                BakeTrace.Log($"MC compact {key} readbackBytes={capacity*sizeof(uint)}");

                void Dispatch(string name,string binding,GraphicsBuffer buffer,int total)
                {
                    int kernel=program.FindKernel(name);
                    program.SetBuffer(kernel,binding,buffer);
                    program.SetBuffer(kernel,"_Compact",packed);
                    program.SetBuffer(kernel,"_Remap",remap);
                    program.SetInt("_CubeCount",total);
                    for (int first=0;first<total;first+=MaxDispatch)
                    {
                        int count=Math.Min(MaxDispatch,total-first);
                        program.SetInt("_CubeStart",first);
                        program.Dispatch(kernel,(count+Threads-1)/Threads,1,1);
                        if (ChunkDebug.Enabled) BakeTrace.Log($"{name} first={first} count={count}");
                    }
                }
            }

            public bool Poll(StrokeMesh input,bool flush,out Mesh mesh)
            {
                mesh=null;
                if (reading)
                {
                    if (!readReady && !flush) return false;
                    if (!readReady) read.WaitForCompletion();
                    reading=false;
                    if (readReady ? readError : read.hasError)
                        throw new InvalidOperationException("GPU mesh compaction readback failed.");
                    if (input!=source || (input.epoch!=epoch && !firstMesh))
                    { Active=false; return true; }
                    int v=checked((int)words[0]),i=checked((int)words[1]);
                    if (v>input.mesh.vertexCount || i>input.indices.count || i%Triangle!=0)
                        throw new InvalidOperationException("Invalid GPU stroke geometry counts.");
                    if (v>vertices || i>indices)
                    {
                        if (input.checking || input.Overflow || input.failed) { Active=false; return true; }
                        vertices=Math.Max(vertices,v);
                        indices=Math.Max(indices,i);
                        epoch=input.epoch;
                        Pack(input);
                        return false;
                    }
                    if (i==0) { Active=false; return true; }
                    result=new Mesh { name=input.mesh.name+" "+key };
                    result.SetVertexBufferParams(v,StrokeMesh.Layout);
                    result.SetIndexBufferParams(i,IndexFormat.UInt32);
                    var stream=words.GetSubArray(HeaderWords,v*VertexWords).Reinterpret<PackedVertex>(sizeof(uint));
                    result.SetVertexBufferData(stream,0,0,v,0,Flags);
                    result.SetIndexBufferData(words,indexStart,0,i,Flags);
                    result.subMeshCount=input.slotCounts.Length;
                    int offset=0;
                    for (int s=0;s<input.slotCounts.Length;s++)
                    {
                        int count=slotCounts.Length==1 ? i : slotCounts[s];
                        result.SetSubMesh(s,new SubMeshDescriptor(offset,count) { vertexCount=v,bounds=input.mesh.bounds },Flags);
                        offset+=count;
                    }
                    result.bounds=input.mesh.bounds;
                    if (firstMesh)
                    {
                        mesh=result;
                        result=null;
                        Active=false;
                        return true;
                    }
                    cook=new Cook { id=result.GetInstanceID() }.Schedule();
                    JobHandle.ScheduleBatchedJobs();
                    BakeTrace.Log($"MC compact {key} vertices={v} indices={i} collider scheduled");
                }
                if (!flush && !cook.IsCompleted) return false;
                cook.Complete();
                mesh=result;
                result=null;
                Active=false;
                return true;
            }

            public void Dispose()
            {
                if (reading && !readReady && !read.done) read.WaitForCompletion();
                cook.Complete();
                if (result!=null) UnityEngine.Object.DestroyImmediate(result);
                if (words.IsCreated) words.Dispose();
                packed?.Release();
                remap?.Release();
            }
        }
    }

    public abstract partial class TerrainFieldObject
    {
        [NonSerialized] TerrainMesher.StrokeTransfer publication;

        internal bool NeedsFirstMesh(Vector3Int key)
        {
            if (chunkLookup==null) IndexChunkViews(false);
            return !chunkLookup.TryGetValue((key,1),out var view) || view.filter==null ||
                view.filter.sharedMesh==null || !view.filter.TryGetComponent<MeshCollider>(out var collider) ||
                collider.sharedMesh==null;
        }

        void CancelMcPublication()
        {
            publication?.Dispose();
            publication=null;
        }

        public bool PublishMcChunk(bool flush,bool drawing=false)
        {
            if (McPreviewLost || !HasMcPreview || !isActiveAndEnabled)
            {
                ClearMcStroke();
                return true;
            }
            if (!flush && (publishingChunks || dirtyRegions?.Count>0)) return false;
            bool checking=false;
            if (publication==null || !publication.Active)
            {
                strokeInput.Clear();
                bool failed=false;
                foreach (var target in strokeMeshes.Values)
                {
                    if (target.checking)
                    {
                        if (!flush) { checking=true; continue; }
                        target.countRequest.WaitForCompletion();
                        if (target.checking) throw new InvalidOperationException("Layer preview counts unavailable.");
                    }
                    failed|=target.failed;
                    if (target.Overflow) strokeInput.Add(new Bounds(target.mesh.bounds.center,Vector3.zero));
                }
                if (failed || strokeInput.Count!=0)
                {
                    var scene=UnityEditor.SceneView.lastActiveSceneView;
                    if (!failed && DrawEditedRegions(scene!=null ? scene.camera : Camera.main,null,true))
                    {
                        UnityEditor.SceneView.RepaintAll();
                        return false;
                    }
                    // The corrected capacity exceeds the preview budget. Keep the
                    // previous baked meshes visible while the normal path catches up.
                    requireStandardBake=true;
                    foreach (var target in strokeMeshes.Values)
                        RequestMeshing(new Bounds(target.mesh.bounds.center,Vector3.zero));
                    ClearMcStroke();
                    return true;
                }
            }
            if (!flush && !drawing && !retainStrokeBuffers && UnityEngine.GUIUtility.hotControl!=0) return false;
            if (publication==null)
            {
                publication=new TerrainMesher.StrokeTransfer();
                IndexChunkViews(false);
            }
            if (!publication.Active)
            {
                foreach (var pair in strokeMeshes)
                {
                    if (pair.Value.checking) continue;
                    publication.firstMesh=NeedsFirstMesh(pair.Key);
                    if (drawing && !publication.firstMesh) continue;
                    publication.Start(pair.Key,pair.Value);
                    break;
                }
                if (!publication.Active) return !checking;
                if (!flush) return false;
            }
            var key=publication.key;
            strokeMeshes.TryGetValue(key,out var current);
            if (!publication.Poll(current,flush,out var mesh)) return false;
            bool newer=current!=null && current.epoch!=publication.epoch;
            if (current==null || (newer && (!publication.firstMesh || mesh==null)))
            {
                if (mesh!=null) DestroyImmediate(mesh);
                return false;
            }
            if (chunkLookup==null) IndexChunkViews(false);
            RetireSections(key,1,false);
            if (mesh!=null)
            {
                var view=GetView(key,1,meshRoot,false);
                mesh.name=view.filter.gameObject.name;
                ApplyChunk(view,mesh,false);
            }
            else if (chunkLookup.TryGetValue((key,1),out var old) && old.filter!=null && old.renderer!=null)
                ApplyChunk(old,null,false);
            if (!newer)
            {
                strokeMeshes.Remove(key);
                current.Dispose();
            }
            UnityEditor.EditorUtility.SetDirty(this);
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(gameObject.scene);
            UnityEditor.SceneView.RepaintAll();
            if (HasMcPreview) return false;
            if (retainStrokeBuffers) return true;
            ClearMcStroke();
            return true;
        }
    }
}
#endif
