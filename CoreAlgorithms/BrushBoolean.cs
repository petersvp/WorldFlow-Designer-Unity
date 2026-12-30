using System;
using System.Collections.Generic;
using UnityEngine;

namespace PiDev.WorldFlow.Core
{
    public class BrushFace
    {
        public string source;
        public string probe;
        public int secondaryIndex=-1;
        public bool mesh;
        public int index;
        public Material material;
        public Plane plane;
        public List<MeshVertex> loop;
        public List<int> neighbors = new();

        internal BrushFace Fragment(List<MeshVertex> corners) =>
            new() { source=source, probe=probe, secondaryIndex=secondaryIndex, mesh=mesh, index=index, material=material, plane=plane, loop=corners };

        internal void Reverse()
        {
            plane=plane.flipped;
            loop.Reverse();
            for (int i=0;i<loop.Count;i++)
            {
                var v=loop[i];
                v.normal=-v.normal;
                v.tangent.w=-v.tangent.w;
                loop[i]=v;
            }
        }
    }

    public static partial class BrushBoolean
    {
        const float RelativeTolerance=1e-6f;
        public static List<BrushFace> Generate(BrushShape shape, Matrix4x4 parent, string source,bool showHulls=false)
        {
            shape.GetHulls();
            Matrix4x4 m=parent*shape.Placement;
            if (m.determinant==0) return new();
            if (shape.kind==BrushKind.Mesh)
            {
                shape.error=null;
                return ReadMesh(shape,m,source);
            }
            if (shape.error!=null) return new();
            if (shape.boundary!=null && shape.boundaryMatrix==m && shape.boundaryIsHulls==showHulls) return shape.boundary;
            var pieces=new Queue<List<BrushFace>>();
            int index=0;
            foreach (var hull in shape.solids)
            {
                var faces=new List<BrushFace>();
                float epsilon=hull.bounds.size.magnitude*RelativeTolerance;
                foreach (var p in hull.planes)
                {
                    Vector3 n=p;
                    Vector3 u=Vector3.Cross(Mathf.Abs(n.y)<.9f?Vector3.up:Vector3.right,n).normalized;
                    Vector3 v=Vector3.Cross(n,u);
                    var settings=shape.faceSettings.Find(item=>item.face==index);
                    var loop=new List<MeshVertex>();
                    Vector3 center=default;
                    foreach (var point in hull.points)
                    {
                        if (Mathf.Abs(Vector3.Dot(point-hull.bounds.center,n)-p.w)>epsilon) continue;
                        var vertex=new MeshVertex(point){ normal=n, tangent=new Vector4(u.x,u.y,u.z,1) };
                        Vector2 uv=new(Vector3.Dot(point,u),Vector3.Dot(point,v));
                        if (settings!=null)
                        {
                            vertex.color=settings.color;
                            uv=Vector2.Scale(uv,settings.tiling)+settings.offset;
                        }
                        vertex.SetUV(0,new Vector4(uv.x,uv.y,0,0),2);
                        loop.Add(vertex);
                        center+=point;
                    }
                    if (loop.Count<3) continue;
                    center/=loop.Count;
                    float Angle(MeshVertex a)=>Mathf.Atan2(Vector3.Dot(a-center,v),Vector3.Dot(a-center,u));
                    loop.Sort((a,b)=>Angle(a).CompareTo(Angle(b)));
                    Transform(loop,m);
                    faces.Add(new BrushFace { source=source,index=index++,material=settings!=null && settings.material!=null?settings.material:shape.material,loop=loop,
                        plane=new Plane(loop[0].normal,loop[0].position) });
                }
                pieces.Enqueue(faces);
            }
            if (showHulls && pieces.Count>1)
            {
                var faces=new List<BrushFace>();
                while (pieces.Count>0) faces.AddRange(pieces.Dequeue());
                pieces.Enqueue(faces);
            }
            else while (pieces.Count>1) pieces.Enqueue(Combine(pieces.Dequeue(),pieces.Dequeue(),false));
            shape.boundaryIsHulls=showHulls;
            shape.boundaryMatrix=m;
            shape.boundary=pieces.Count==0?new():pieces.Dequeue();
            return shape.boundary;
        }

        static void Transform(List<MeshVertex> loop, Matrix4x4 m)
        {
            Matrix4x4 normal=m.inverse.transpose;
            bool flip=m.determinant<0;
            for (int i=0;i<loop.Count;i++)
            {
                var v=loop[i];
                v.position=m.MultiplyPoint3x4(v.position);
                v.normal=normal.MultiplyVector(v.normal).normalized;
                Vector3 t=m.MultiplyVector(v.tangent).normalized;
                v.tangent=new(t.x,t.y,t.z,flip?-v.tangent.w:v.tangent.w);
                loop[i]=v;
            }
            if (flip) loop.Reverse();
        }

        static List<BrushFace> ReadMesh(BrushShape shape,Matrix4x4 m,string source)
        {
            var result=new List<BrushFace>();
            Mesh mesh=shape.mesh;
            if (mesh==null || !mesh.isReadable) { shape.error="Assign a readable mesh."; return result; }
            var vertices=Array.ConvertAll(mesh.vertices,p=>new MeshVertex(p));
            var normals=mesh.normals;
            var colors=mesh.colors;
            var tangents=mesh.tangents;
            var uv=new List<Vector4>();
            for (int c=0;c<8;c++)
            {
                mesh.GetUVs(c,uv);
                if (uv.Count==0) continue;
                int dim=mesh.GetVertexAttributeDimension(UnityEngine.Rendering.VertexAttribute.TexCoord0+c);
                for (int i=0;i<uv.Count;i++) vertices[i].SetUV(c,uv[i],dim);
            }
            var edges=new HashSet<(Vector3,Vector3)>();
            bool manifold=true;
            for (int s=0;s<mesh.subMeshCount;s++)
            {
                var indices=mesh.GetTriangles(s);
                for (int i=0;i<indices.Length;i+=3)
                {
                    var loop=new List<MeshVertex>(3);
                    for (int j=0;j<3;j++)
                    {
                        int k=indices[i+j];
                        var vertex=vertices[k];
                        if (normals.Length>0) vertex.normal=normals[k];
                        if (colors.Length>0) vertex.color=colors[k];
                        if (tangents.Length>0) vertex.tangent=tangents[k];
                        loop.Add(vertex);
                        var edge=(vertex.position,vertices[indices[i+(j+1)%3]].position);
                        if (!edges.Remove((edge.Item2,edge.Item1))) manifold &= edges.Add(edge);
                    }
                    Transform(loop,m);
                    var plane=new Plane(loop[0].position,loop[1].position,loop[2].position);
                    if (plane.normal==Vector3.zero) continue;
                    if (normals.Length==0)
                        for (int j=0;j<3;j++) { var v=loop[j]; v.normal=plane.normal; loop[j]=v; }
                    result.Add(new BrushFace { source=source,mesh=true,index=result.Count,plane=plane,loop=loop,
                        material=shape.materials!=null && s<shape.materials.Length?shape.materials[s]:shape.material });
                }
            }
            if ((!manifold || edges.Count!=0) && !shape.surfaceOnly)
            { shape.error="Open or nonmanifold mesh. Enable Surface Only for uncapped clipping."; result.Clear(); }
            return result;
        }

        static MeshVertex Interpolate(MeshVertex a,MeshVertex b,float t)
        {
            a.position=Vector3.Lerp(a.position,b.position,t);
            a.normal=Vector3.Lerp(a.normal,b.normal,t).normalized;
            a.color=Color.Lerp(a.color,b.color,t);
            a.tangent=Vector4.Lerp(a.tangent,b.tangent,t);
            for (int c=0;c<8;c++)
            {
                int dim=(int)(a.uvDimensions>>(3*c))&7;
                if (dim!=0) a.SetUV(c,Vector4.Lerp(a.GetUV(c),b.GetUV(c),t),dim);
            }
            return a;
        }

        internal static Bounds BoundsOf(List<BrushFace> faces)
        {
            var bounds=new Bounds(faces[0].loop[0].position,Vector3.zero);
            foreach (var face in faces) foreach (var v in face.loop) bounds.Encapsulate(v.position);
            return bounds;
        }

        public static List<BrushFace> Combine(List<BrushFace> a,List<BrushFace> b,bool difference,
            bool surface=false,List<BrushFace> intersections=null)
        {
            var output=new List<BrushFace>();
            if (a.Count==0 || b.Count==0 || !BoundsOf(a).Intersects(BoundsOf(b)))
            {
                if (intersections==null) { output.AddRange(a); if (!difference) output.AddRange(b); }
                return output;
            }
            float epsilon=RelativeTolerance*Mathf.Min(BoundsOf(a).size.magnitude,BoundsOf(b).size.magnitude);
            if (intersections!=null)
            {
                int first=intersections.Count;
                Clip(a,b,true,false,false,epsilon,intersections);
                if (!surface) Clip(b,a,true,false,false,epsilon,intersections);
                for (int i=first;i<intersections.Count;i++)
                {
                    var hit=intersections[i];
                    intersections[i]=hit.Fragment(new(hit.loop));
                    intersections[i].probe=b[0].source;
                }
                return a;
            }
            Clip(a,b,false,true,difference,epsilon,output);
            if (!surface)
            {
                int first=output.Count;
                Clip(b,a,difference,false,difference,epsilon,output);
                if (difference)
                    for (int i=first;i<output.Count;i++)
                    {
                        var f=output[i];
                        output[i]=f.Fragment(new(f.loop));
                        output[i].Reverse();
                    }
            }
            else if (!difference) output.AddRange(b);
            return output;
        }

        // Partition only branches reached by candidate polygons. Empty front leaves are air.
        static void Clip(List<BrushFace> subjects,List<BrushFace> boundary,bool inside,bool priority,
            bool difference,float epsilon,List<BrushFace> output)
        {
            if (boundary.Exists(f=>f.mesh))
            {
                ClipMesh(subjects,boundary,inside,priority,difference,epsilon,output);
                return;
            }
            var pending=new Stack<(List<BrushFace>,List<BrushFace>)>();
            pending.Push((subjects,boundary));
            while (pending.Count>0)
            {
                var (faces,planes)=pending.Pop();
                Plane plane=planes[planes.Count/2].plane;
                var front=new List<BrushFace>();
                var back=new List<BrushFace>();
                foreach (var f in faces) Split(f,front,back,false);
                if (front.Count+back.Count==0) continue;
                var outside=new List<BrushFace>();
                var interior=new List<BrushFace>();
                foreach (var f in planes)
                    if (f!=planes[planes.Count/2]) Split(f,outside,interior,true);
                Branch(front,outside,false);
                Branch(back,interior,true);

                void Branch(List<BrushFace> parts,List<BrushFace> rest,bool solid)
                {
                    if (parts.Count==0) return;
                    if (rest.Count>0) pending.Push((parts,rest));
                    else if (solid==inside) output.AddRange(parts);
                }

                void Split(BrushFace f,List<BrushFace> plus,List<BrushFace> minus,bool building)
                {
                    int mask=0;
                    foreach (var v in f.loop)
                    {
                        float d=plane.GetDistanceToPoint(v.position);
                        mask|=d>epsilon?1:d< -epsilon?2:0;
                    }
                    if (mask==0)
                    {
                        if (building) return;
                        bool same=Vector3.Dot(plane.normal,f.plane.normal)>0;
                        bool keep=priority && same!=difference;
                        (keep!=inside?plus:minus).Add(f);
                        return;
                    }
                    if (mask!=3) { (mask==1?plus:minus).Add(f); return; }
                    var p=new List<MeshVertex>();
                    var q=new List<MeshVertex>();
                    var a=f.loop[^1];
                    float da=plane.GetDistanceToPoint(a.position);
                    foreach (var b in f.loop)
                    {
                        float db=plane.GetDistanceToPoint(b.position);
                        if ((da>epsilon && db< -epsilon)||(da< -epsilon && db>epsilon))
                        {
                            var v=Interpolate(a,b,da/(da-db));
                            p.Add(v); q.Add(v);
                        }
                        if (db>= -epsilon) p.Add(b);
                        if (db<=epsilon) q.Add(b);
                        a=b; da=db;
                    }
                    if (p.Count>=3) plus.Add(f.Fragment(p));
                    if (q.Count>=3) minus.Add(f.Fragment(q));
                }
            }
        }
    }
}
