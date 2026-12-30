#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace PiDev.WorldFlow.Terrain
{
    internal partial class TerrainMesher
    {
        internal class StrokeMesh : IDisposable
        {
            internal const int VertexBytes=92;
            public readonly Mesh mesh;
            public readonly GraphicsBuffer vertices,indices;
            public readonly int side;
            public int epoch;
            public readonly int[] slotCounts;
            public bool failed;
            public readonly int vertexCapacity,indexCapacity;
            public bool checking;
            public AsyncGPUReadbackRequest countRequest;
            public Vector2Int required;
            public bool Overflow => required.x>vertexCapacity || required.y>indexCapacity;
            public long Storage => (long)vertexCapacity*VertexBytes+(long)indexCapacity*sizeof(uint);

            public static Vector2Int Capacity(int n,bool packed,StrokeMesh previous)
            {
                const int SurfaceFactor=6, IndicesPerVertex=6;
                const int CellIndices=McMaxTrianglesPerCell*Triangle;
                int width=n+1;
                var full=new Vector2Int(width*width*width*3,n*n*n*CellIndices);
                if (!packed) return full;
                int surface=SurfaceFactor*n*n;
                var result=new Vector2Int(surface,surface*IndicesPerVertex);
                if (previous!=null && previous.side==n)
                {
                    if (previous.vertexCapacity<full.x)
                        result=Vector2Int.Max(result,new Vector2Int(previous.vertexCapacity,previous.indexCapacity));
                    if (previous.Overflow) result=Vector2Int.Max(result,previous.required*2);
                }
                result.y=(result.y+CellIndices-1)/CellIndices*CellIndices;
                return Vector2Int.Min(full,result);
            }

            public StrokeMesh(int n,Vector2Int capacity,int slots)
            {
                slotCounts=new int[slots];
                side=n;
                vertexCapacity=capacity.x;
                indexCapacity=capacity.y;
                mesh=new Mesh { name="WorldFlow MC stroke" };
                try
                {
                    mesh.vertexBufferTarget|=GraphicsBuffer.Target.Raw;
                    mesh.indexBufferTarget|=GraphicsBuffer.Target.Raw;
                    mesh.SetVertexBufferParams(vertexCapacity,Layout);
                    if (mesh.GetVertexBufferStride(0)!=VertexBytes)
                        throw new InvalidOperationException("MC stroke vertex layout does not match the compute shader.");
                    mesh.SetIndexBufferParams(indexCapacity,IndexFormat.UInt32);
                    mesh.subMeshCount=slots;
                    int stride=indexCapacity/slots;
                    for (int i=0;i<slots;i++)
                        mesh.SetSubMesh(i,new SubMeshDescriptor(i*stride,stride) { vertexCount=mesh.vertexCount },
                            MeshUpdateFlags.DontRecalculateBounds|MeshUpdateFlags.DontValidateIndices);
                    // Finish initial CPU uploads before compute takes ownership of the buffers.
                    mesh.UploadMeshData(false);
                    vertices=mesh.GetVertexBuffer(0);
                    indices=mesh.GetIndexBuffer();
                }
                catch { Dispose(); throw; }
            }

            internal static readonly VertexAttributeDescriptor[] Layout={
                new(VertexAttribute.Position),new(VertexAttribute.Normal),
                new(VertexAttribute.Tangent,VertexAttributeFormat.Float32,4),
                new(VertexAttribute.Color,VertexAttributeFormat.UNorm8,4),
                new(VertexAttribute.TexCoord0,VertexAttributeFormat.Float32,4),
                new(VertexAttribute.TexCoord1,VertexAttributeFormat.Float32,4),
                new(VertexAttribute.TexCoord2,VertexAttributeFormat.Float32,4)
            };

            public void Dispose()
            {
                vertices?.Dispose();
                indices?.Dispose();
                if (mesh!=null) UnityEngine.Object.DestroyImmediate(mesh);
            }
        }

        ComputeShader strokeProgram;
        ComputeBuffer strokePick;
        ComputeBuffer layerCounts,layerRemap;
        StrokeMesh[] layerTargets;
        int layerSlot;
        static readonly uint[] NoHit={uint.MaxValue};
        int nextPick,lastPick;
        Vector3 pickPoint,pickNormal;
        bool hasPick;
        Dictionary<Vector3Int,StrokeMesh> strokeTargets;
        int strokeEpoch;
        const long StrokeBudget=TerrainGpuBudget/8;

        internal void PickStroke(Dictionary<Vector3Int,StrokeMesh> targets,Ray ray)
        {
            var cs=strokeProgram;
            int kernel=cs.FindKernel("StrokePick");
            bool submitted=false;
            foreach (var target in targets.Values)
            {
                if (!target.mesh.bounds.IntersectRay(ray)) continue;
                if (!submitted)
                {
                    strokePick ??= new ComputeBuffer(1,sizeof(uint));
                    strokePick.SetData(NoHit);
                    cs.SetBuffer(kernel,"_Pick",strokePick);
                    cs.SetVector("_RayOrigin",ray.origin);
                    cs.SetVector("_RayDirection",ray.direction);
                    submitted=true;
                }
                cs.SetBuffer(kernel,"_StrokeVertices",target.vertices);
                cs.SetBuffer(kernel,"_StrokeIndices",target.indices);
                int total=target.indexCapacity/(McMaxTrianglesPerCell*Triangle);
                cs.SetInt("_CubeCount",total);
                for (int first=0;first<total;first+=MaxDispatch)
                {
                    int count=Math.Min(MaxDispatch,total-first);
                    cs.SetInt("_CubeStart",first);
                    Submit(cs,kernel,(count+Threads-1)/Threads,"StrokePick",first,count);
                }
            }
            int sequence=++nextPick;
            if (!submitted) { lastPick=sequence; hasPick=false; return; }
            AsyncGPUReadback.Request(strokePick,request=>
            {
                if (disposed || sequence<=lastPick) return;
                lastPick=sequence;
                hasPick=false;
                if (request.hasError) return;
                uint packed=request.GetData<uint>()[0];
                if (packed==uint.MaxValue) return;
                const uint AxisMask=63, DistanceMask=0xfffff000u;
                float x=((packed>>6)&AxisMask)*(2f/AxisMask)-1;
                float y=(packed&AxisMask)*(2f/AxisMask)-1;
                float z=1-Mathf.Abs(x)-Mathf.Abs(y);
                float fold=Mathf.Max(0,-z);
                pickNormal=new Vector3(x-Mathf.Sign(x)*fold,y-Mathf.Sign(y)*fold,z).normalized;
                pickPoint=ray.GetPoint(BitConverter.Int32BitsToSingle(unchecked((int)(packed&DistanceMask))));
                hasPick=true;
            });
        }

        // Project the current ray onto the latest local surface only within the tip.
        internal bool ProjectPick(Ray ray,float radius,out Vector3 point,out Vector3 normal)
        {
            point=default;
            normal=pickNormal;
            if (!hasPick || !new Plane(normal,pickPoint).Raycast(ray,out float distance)) return false;
            point=ray.GetPoint(distance);
            return (point-pickPoint).sqrMagnitude<=radius*radius;
        }

        int StrokeSlots => Slots ? materialCount : 1;
        bool SurfaceOutput(Vector3Int key) => Slots || materialCuts!=0 || colorCuts!=0 || mcBoundary.Contains(key);

        Vector2Int OutputCapacity(Vector3Int key,bool packed,StrokeMesh old)
        {
            if (!SurfaceOutput(key)) return StrokeMesh.Capacity(n,packed,old);
            const int SurfaceFactor=12,Group=McMaxTrianglesPerCell*Triangle;
            int vertices=SurfaceFactor*n*n;
            if (old!=null && old.side==n && old.slotCounts.Length==StrokeSlots)
                vertices=Math.Max(vertices,Math.Max(old.vertexCapacity,old.required.x));
            vertices=checked((vertices+Group-1)/Group*Group);
            return new Vector2Int(vertices,checked(vertices*StrokeSlots));
        }

        internal bool PreviewMc(Dictionary<Vector3Int,StrokeMesh> targets,int epoch,TerrainCommonSettings settings,
            MaterialPropertyBlock properties,bool layerEdit,List<Vector3Int> window=null)
        {
            if (!LegacyMcTest || scheduled==0 || (FullChunkBake && window==null) || n<=0 || StrokeSlots<1) return false;
            int outputCount=window==null ? scheduled : window.Count;
            layerEdit|=Slots || materialCuts!=0 || colorCuts!=0 || mcBoundary.Count!=0;
            int slots=StrokeSlots;
            long bytes=0;
            foreach (var pair in targets)
                if (window==null && !mcDirty.Contains(pair.Key-firstVoxel/n)) bytes+=pair.Value.Storage;
            IEnumerable<Vector3Int> selected=window==null ? mcDirty : window;
            foreach (var key in selected)
            {
                targets.TryGetValue(firstVoxel/n+key,out var old);
                var capacity=OutputCapacity(firstVoxel/n+key,layerEdit,old);
                bytes+=(long)capacity.x*StrokeMesh.VertexBytes+(long)capacity.y*sizeof(uint);
                if (bytes>StrokeBudget) return false;
            }
            if (strokeProgram==null) strokeProgram=Resources.Load<ComputeShader>("wfTerrain3D/McStroke");
            if (strokeProgram==null) return false;
            properties.SetInteger("_WfVolume",1);
            properties.SetInteger("_WfHeightWidth",0);
            BindArrays(settings,properties,0);
            strokeTargets=targets;
            strokeEpoch=epoch;
            if (layerEdit)
            {
                Reserve(ref layerCounts,outputCount*slots,2*sizeof(uint));
                Reserve(ref layerRemap,(n+1)*(n+1)*(n+1)*3,sizeof(uint));
                layerTargets=new StrokeMesh[outputCount];
                layerSlot=0;
            }
            try
            {
                foreach (var step in RunMcTest(null,null,window))
                    throw new InvalidOperationException("GPU preview cannot wait for CPU geometry.");
                if (layerEdit)
                {
                    // Counts never gate drawing. Only oversized chunks need another dispatch.
                    var outputs=layerTargets;
                    var read=AsyncGPUReadback.Request(layerCounts,outputs.Length*slots*2*sizeof(uint),0,request=>
                    {
                        var counts=request.hasError ? default : request.GetData<Vector2Int>();
                        for (int i=0;i<outputs.Length;i++)
                        {
                            var target=outputs[i];
                            if (target==null || target.epoch!=epoch) continue;
                            target.failed=request.hasError || counts[i*slots].x>=ClipFailure;
                            if (!target.failed)
                            {
                                target.required=counts[i*slots];
                                for (int s=0;s<slots;s++) target.slotCounts[s]=counts[i*slots+s].y;
                            }
                            target.checking=false;
                        }
                    });
                    foreach (var target in outputs) target.countRequest=read;
                }
                return true;
            }
            finally { strokeTargets=null; layerTargets=null; }
        }

        internal void TintStroke(Dictionary<Vector3Int,StrokeMesh> targets,
            List<(SculptVolume paint,Matrix4x4 grid,float alpha)> layers)
        {
            if (layers.Count==0) return;
            var cs=strokeProgram;
            int kernel=cs.FindKernel("StrokeTint");
            foreach (var target in targets.Values)
            {
                if (target.epoch!=strokeEpoch) continue;
                foreach (var layer in layers)
                {
                    SelectSculptPages(layer.paint,layer.grid,target.mesh.bounds);
                    if (visiblePages.Count==0) continue;
                    UploadPages(layer.paint.PageSize);
                    cs.SetBuffer(kernel,"_SculptPages",brushTable);
                    cs.SetBuffer(kernel,"_SculptCells",brushBuffer);
                    cs.SetMatrix("_SculptGrid",layer.grid);
                    cs.SetInt("_SculptHashMask",pageTable.Length-1);
                    cs.SetInt("_SculptSide",SculptVolume.Side);
                    cs.SetFloat("_TintAlpha",layer.alpha);
                    cs.SetBuffer(kernel,"_StrokeVertices",target.vertices);
                    int total=target.mesh.vertexCount;
                    cs.SetInt("_CubeCount",total);
                    for (int first=0;first<total;first+=MaxDispatch)
                    {
                        int count=Math.Min(MaxDispatch,total-first);
                        cs.SetInt("_CubeStart",first);
                        Submit(cs,kernel,(count+Threads-1)/Threads,"StrokeTint",first,count);
                    }
                }
            }
        }

        const int ClipFailure=1<<30;

        void EmitStroke(McJob job,Vector3Int firstCell,Vector3Int lastCell,ComputeShader mc)
        {
            strokeTargets.TryGetValue(job.key,out var target);
            bool packed=layerTargets!=null;
            var capacity=OutputCapacity(job.key,packed,target);
            if (target!=null && (target.side!=n || target.slotCounts.Length!=StrokeSlots ||
                target.vertexCapacity!=capacity.x || target.indexCapacity!=capacity.y))
            {
                target.Dispose();
                strokeTargets.Remove(job.key);
                target=null;
            }
            if (target==null) strokeTargets.Add(job.key,target=new StrokeMesh(n,capacity,StrokeSlots));
            target.failed=false;
            target.epoch=strokeEpoch;
            target.checking=packed;
            target.required=default;
            var start=job.key*n-firstVoxel;
            var low=Vector3Int.Max(Vector3Int.zero,firstCell-start);
            var high=Vector3Int.Min(Vector3Int.one*(n-1),lastCell-start);
            Vector3 min=fieldMin+(Vector3)start*voxel;
            var size=Vector3.one*(n*voxel);
            target.mesh.bounds=new Bounds(min+size*.5f,size);
            var cs=strokeProgram;
            cs.SetVector("_BaseStep",new Vector4(min.x,min.y,min.z,voxel));
            cs.SetInt("_Side",n);
            cs.SetInt("_FixedChannels",materialMode==MeshingMaterialMode.FixedChannelSplatting ? 1 : 0);
            cs.SetInts("_TerrainMin",-1,-1,-1);
            cs.SetInts("_TerrainMax",n+1,n+1,n+1);
            cs.SetInts("_MesherMin",low.x,low.y,low.z);
            cs.SetInts("_MesherMax",high.x,high.y,high.z);
            cs.SetInt("_SurfaceMinimumY",-1);
            cs.SetInt("_DefaultColor",-1);
            cs.SetInt("_HashMask",mcHashEntries.Length-1);
            if (packed)
            {
                layerTargets[layerSlot]=target;
                cs.SetInt("_LayerSlot",layerSlot*StrokeSlots);
                cs.SetInt("_SlotCount",StrokeSlots);
                layerSlot++;
                cs.SetInt("_VertexCapacity",capacity.x);
                cs.SetInt("_IndexCapacity",capacity.y);
                DispatchStroke("ClearLayer",Math.Max(capacity.x,capacity.y/Triangle),target.indices);
                if (SurfaceOutput(job.key))
                {
                    int kernel=mc.FindKernel("EmitSurface");
                    mask.Bind(mc,kernel,mcBoundary.Contains(job.key));
                    mc.SetBuffer(kernel,"_StrokeVertices",target.vertices);
                    mc.SetBuffer(kernel,"_StrokeIndices",target.indices);
                    mc.SetBuffer(kernel,"_LayerCounts",layerCounts);
                    mc.SetInt("_LayerSlot",(layerSlot-1)*StrokeSlots);
                    mc.SetInt("_SlotCount",StrokeSlots);
                    mc.SetInt("_SlotStride",capacity.y/StrokeSlots);
                    mc.SetInt("_VertexCapacity",capacity.x);
                    mc.SetInt("_FixedChannels",materialMode==MeshingMaterialMode.FixedChannelSplatting ? 1 : 0);
                    mc.SetVector("_BaseStep",new Vector4(min.x,min.y,min.z,voxel));
                    DispatchMcSurface(mc,kernel,job,firstCell,lastCell);
                    return;
                }
            }
            DispatchStroke(packed ? "LayerVertices" : "StrokeVertices",(n+1)*(n+1)*(n+1)*3,target.vertices);
            DispatchStroke(packed ? "LayerIndices" : "StrokeIndices",n*n*n,target.indices);

            void DispatchStroke(string kernelName,int total,GraphicsBuffer output)
            {
                int kernel=cs.FindKernel(kernelName);
                if (packed) cs.SetBuffer(kernel,"_LayerCounts",layerCounts);
                if (kernelName=="ClearLayer") cs.SetBuffer(kernel,"_StrokeVertices",target.vertices);
                else
                {
                    cs.SetBuffer(kernel,"_ChunkHash",job.hash);
                    cs.SetBuffer(kernel,"_Voxels",mcVoxels);
                    if (packed) cs.SetBuffer(kernel,"_Remap",layerRemap);
                    if (output==target.indices)
                    {
                        cs.SetBuffer(kernel,"_TriangleTable",mcTable);
                        if (!packed) cs.SetBuffer(kernel,"_StrokeVertices",target.vertices);
                    }
                }
                cs.SetBuffer(kernel,output==target.indices ? "_StrokeIndices" : "_StrokeVertices",output);
                cs.SetInt("_CubeCount",total);
                for (int first=0;first<total;first+=MaxDispatch)
                {
                    int count=Math.Min(MaxDispatch,total-first);
                    cs.SetInt("_CubeStart",first);
                    Submit(cs,kernel,(count+Threads-1)/Threads,kernelName,first,count);
                }
            }
        }
    }
}
#endif
