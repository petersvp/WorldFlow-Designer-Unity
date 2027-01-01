using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace PiDev.WorldFlow.CSG
{
    // One scratch allocation per active chunk, never per resident chunk.
    // The progress header and strides match Resources/wfCSG/BrushBoolean.compute.
    internal class GpuBrushWork : IDisposable
    {
        const int Width=64, MaxGroups=65535, JobStride=24, CornerStride=16, TriangleStride=48;
        const int Cursor=0, Limit=1, Tail=2, Corners=3, Triangles=4, Phase=5, Overflow=6, Operations=7;
        const int SolidCells=8, CandidateFaces=9, Counters=10;
        const int InitialJobs=2048, InitialCorners=16384, InitialTriangles=2048, Finished=3;
        const int JobOverflow=1, CornerOverflow=2, TriangleOverflow=4, InvalidCap=8;
        const float RelativeTolerance=1e-6f;
        const int TriangleSize=3;
        const MeshUpdateFlags MeshFlags=MeshUpdateFlags.DontRecalculateBounds|MeshUpdateFlags.DontValidateIndices;
        static readonly VertexAttributeDescriptor[] Layout={
            new(VertexAttribute.Position),new(VertexAttribute.Normal),new(VertexAttribute.Tangent,VertexAttributeFormat.Float32,4),
            new(VertexAttribute.Color,VertexAttributeFormat.Float32,4),new(VertexAttribute.TexCoord0,VertexAttributeFormat.Float32,2)
        };

        [StructLayout(LayoutKind.Sequential)]
        struct Hull
        {
            public int first,count,solid,pad;
            public Vector4 low,high;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Surface
        {
            public Vector4 plane,u,v,tangent,color;
            public int material,source,face,pad;
        }

        readonly ComputeShader shader;
        readonly int seed,resolve,advance,publish;
        readonly List<Material> palette=new();
        readonly float size;
        readonly Action wake;
        ComputeBuffer hulls,surfaces,jobs,corners,triangles,progress;
        int jobCount=InitialJobs,cornerCount=InitialCorners,triangleCount=InitialTriangles;
        uint[] status;
        bool disposed,started;
        internal bool waiting { get; private set; }
        internal string error { get; private set; }
        internal int passes { get; private set; }
        internal uint operations=>status[Operations];
        internal uint pending=>status[Tail]-status[Cursor];
        internal uint completedTriangles=>status[Triangles];
        internal uint solidCells=>status[SolidCells];
        internal uint candidateFaces=>status[CandidateFaces];
        internal uint phase=>status[Phase];
        internal bool complete=>!waiting && phase==Finished;
        internal long ScratchBytes=>(long)jobCount*JobStride+(long)cornerCount*CornerStride+(long)triangleCount*TriangleStride;

        public GpuBrushWork(ComputeShader shader,float size,Action wake)
        {
            this.shader=shader;
            this.size=size;
            this.wake=wake;
            seed=shader.FindKernel("Seed");
            resolve=shader.FindKernel("Resolve");
            advance=shader.FindKernel("Advance");
            publish=shader.FindKernel("Publish");
        }

        public void Prepare(Vector3 center,IList<GpuBrushChunks.Part> parts,Material fallback)
        {
            var input=new List<Hull>(parts.Count);
            var planes=new List<Surface>();
            for (int axis=0;axis<3;axis++)
            for (int side=-1;side<=1;side+=2)
            {
                Vector4 p=new(0,0,0,size/2);
                p[axis]=side;
                planes.Add(new Surface { plane=p });
            }
            for (int i=0;i<parts.Count;i++)
            {
                var part=parts[i];
                input.Add(new Hull { first=planes.Count,count=part.hull.planes.Count,solid=part.add?1:0,
                    low=part.bounds.min-center,high=part.bounds.max-center });
                // Work in chunk coordinates. UV covectors stay in the original
                // brush frame, including after mirrored/non-uniform transforms.
                Matrix4x4 m=Matrix4x4.Translate(-center)*part.matrix;
                Matrix4x4 covector=m.inverse.transpose;
                int index=part.first;
                foreach (var p in part.hull.planes)
                {
                    Vector3 n=p;
                    Vector3 u=Vector3.Cross(Mathf.Abs(n.y)<.9f?Vector3.up:Vector3.right,n).normalized;
                    Vector3 v=Vector3.Cross(n,u);
                    Vector3 normal=covector.MultiplyVector(n).normalized;
                    Vector3 onPlane=m.MultiplyPoint3x4(part.hull.bounds.center+n*p.w);
                    var settings=part.settings.Find(item=>item.face==index);
                    var mat=settings!=null && settings.material!=null?settings.material:part.material;
                    if (mat==null) mat=fallback;
                    int slot=palette.IndexOf(mat);
                    if (slot<0) { slot=palette.Count; palette.Add(mat); }
                    var tiling=settings!=null?settings.tiling:Vector2.one;
                    var offset=settings!=null?settings.offset:Vector2.zero;
                    Vector3 t=m.MultiplyVector(u).normalized;
                    planes.Add(new Surface {
                        plane=new Vector4(normal.x,normal.y,normal.z,Vector3.Dot(normal,onPlane)),
                        u=covector*new Vector4(u.x*tiling.x,u.y*tiling.x,u.z*tiling.x,offset.x),
                        v=covector*new Vector4(v.x*tiling.y,v.y*tiling.y,v.z*tiling.y,offset.y),
                        tangent=new Vector4(t.x,t.y,t.z,m.determinant<0?-1:1),
                        color=settings!=null?settings.color:Color.white,
                        source=i,face=index++,material=slot
                    });
                }
            }
            hulls=new ComputeBuffer(input.Count,Marshal.SizeOf<Hull>());
            hulls.SetData(input);
            surfaces=new ComputeBuffer(planes.Count,Marshal.SizeOf<Surface>());
            surfaces.SetData(planes);
            status=new uint[Counters+palette.Count];
            progress=new ComputeBuffer(status.Length,sizeof(uint));
        }

        void ResetScratch()
        {
            jobs?.Dispose(); corners?.Dispose(); triangles?.Dispose();
            jobs=new ComputeBuffer(jobCount,JobStride);
            corners=new ComputeBuffer(cornerCount,CornerStride);
            triangles=new ComputeBuffer(triangleCount,TriangleStride);
            Array.Clear(status,0,status.Length);
            progress.SetData(status);
            Bind(seed);
            shader.Dispatch(seed,1,1,1);
            started=true;
        }

        void Bind(int kernel)
        {
            shader.SetBuffer(kernel,"_Progress",progress);
            shader.SetBuffer(kernel,"_Corners",corners);
            shader.SetBuffer(kernel,"_Jobs",jobs);
            shader.SetBuffer(kernel,"_Surfaces",surfaces);
        }

        public void Dispatch(int batch,int steps,int rounds,long maxBytes)
        {
            if (waiting || disposed || error!=null || complete) return;
            uint flags=status[Overflow];
            if ((flags&InvalidCap)!=0) { error="Degenerate convex section. Check brush scale and near-coincident faces."; return; }
            if (flags!=0)
            {
                // Capacity exhaustion is separate from ordinary continuation.
                // Retry only this chunk and only grow exhausted arenas.
                if ((flags&JobOverflow)!=0) jobCount=checked(jobCount*2);
                if ((flags&CornerOverflow)!=0) cornerCount=checked(cornerCount*2);
                if ((flags&TriangleOverflow)!=0) triangleCount=checked(triangleCount*2);
                started=false;
            }
            if (ScratchBytes>maxBytes)
            { error="CSG scratch limit reached. Reduce chunk size or increase the per-chunk memory budget."; return; }
            shader.SetFloat("_Half",size/2);
            shader.SetFloat("_Epsilon",size*RelativeTolerance);
            shader.SetInt("_HullCount",hulls.count);
            shader.SetInt("_JobCapacity",jobCount);
            shader.SetInt("_CornerCapacity",cornerCount);
            shader.SetInt("_TriangleCapacity",triangleCount);
            shader.SetInt("_Batch",batch);
            shader.SetInt("_Steps",steps);
            if (!started) ResetScratch();
            Bind(resolve);
            shader.SetBuffer(resolve,"_Hulls",hulls);
            shader.SetBuffer(resolve,"_Triangles",triangles);
            shader.SetBuffer(advance,"_Progress",progress);
            int groups=(batch+Width-1)/Width;
            for (int i=0;i<rounds;i++)
            {
                shader.Dispatch(resolve,groups,1,1);
                shader.Dispatch(advance,1,1,1);
            }
            passes++;
            waiting=true;
            AsyncGPUReadback.Request(progress,ReadProgress);
        }

        void ReadProgress(AsyncGPUReadbackRequest request)
        {
            if (disposed) return;
            waiting=false;
            if (request.hasError) error="GPU progress readback failed.";
            else request.GetData<uint>().CopyTo(status);
            wake();
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Vertex
        {
            public Vector3 position,normal;
            public Vector4 tangent,color;
            public Vector2 uv;
        }

        GraphicsBuffer output;
        NativeArray<Vertex> vertexData;

        // Read the material-ordered stream once for scene serialization and physics.
        public bool BeginReadback()
        {
            int total=checked((int)status[Triangles]);
            if (total==0 || vertexData.IsCreated) return false;
            var starts=new int[palette.Count];
            for (int i=1;i<starts.Length;i++) starts[i]=starts[i-1]+(int)status[Counters+i-1];
            int words=Marshal.SizeOf<Vertex>()/sizeof(uint);
            output=new GraphicsBuffer(GraphicsBuffer.Target.Raw,checked(total*TriangleSize*words),sizeof(uint));
            using var offsets=new ComputeBuffer(starts.Length,sizeof(int));
            offsets.SetData(starts);
            shader.SetBuffer(publish,"_Vertices",output);
            shader.SetBuffer(publish,"_Offsets",offsets);
            shader.SetBuffer(publish,"_Surfaces",surfaces);
            shader.SetBuffer(publish,"_Triangles",triangles);
            shader.SetInt("_PublishCount",total);
            for (int start=0;start<total;start+=MaxGroups*Width)
            {
                shader.SetInt("_PublishFirst",start);
                shader.Dispatch(publish,Mathf.Min(MaxGroups,(total-start+Width-1)/Width),1,1);
            }
            waiting=true;
            AsyncGPUReadback.Request(output,ReadVertices);
            return true;
        }

        void ReadVertices(AsyncGPUReadbackRequest request)
        {
            if (disposed) return;
            waiting=false;
            if (request.hasError) error="GPU vertex readback failed.";
            else vertexData=new NativeArray<Vertex>(request.GetData<Vertex>(),Allocator.Persistent);
            output.Dispose();
            output=null;
            wake();
        }

        public Mesh Publish(string name,out Material[] materials)
        {
            materials=palette.ToArray();
            int total=(int)status[Triangles];
            if (total==0) return null;
            int vertices=checked(total*TriangleSize);
            var mesh=new Mesh { name=name };
            try
            {
                mesh.SetVertexBufferParams(vertices,Layout);
                mesh.SetIndexBufferParams(vertices,IndexFormat.UInt32);
                mesh.SetVertexBufferData(vertexData,0,0,vertices,0,MeshFlags);
                var indices=new NativeArray<uint>(vertices,Allocator.Temp,NativeArrayOptions.UninitializedMemory);
                try
                {
                    for (int i=0;i<vertices;i++) indices[i]=(uint)i;
                    mesh.SetIndexBufferData(indices,0,0,vertices,MeshFlags);
                }
                finally { indices.Dispose(); }
                mesh.subMeshCount=palette.Count;
                var bounds=new Bounds(Vector3.zero,Vector3.one*size);
                int first=0;
                for (int i=0;i<palette.Count;i++)
                {
                    int count=(int)status[Counters+i];
                    mesh.SetSubMesh(i,new SubMeshDescriptor(first*TriangleSize,count*TriangleSize)
                        { bounds=bounds,firstVertex=first*TriangleSize,vertexCount=count*TriangleSize },MeshFlags);
                    first+=count;
                }
                mesh.bounds=bounds;
                return mesh;
            }
            catch
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(mesh);
                else UnityEngine.Object.DestroyImmediate(mesh);
                throw;
            }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed=true;
            output?.Dispose();
            if (vertexData.IsCreated) vertexData.Dispose();
            jobs?.Dispose(); corners?.Dispose(); triangles?.Dispose();
            hulls?.Dispose(); surfaces?.Dispose(); progress?.Dispose();
        }
    }
}
