using System.Collections.Generic;
using UnityEngine;

namespace PiDev.WorldFlow.Core
{
    public static partial class BrushBoolean
    {
        static Bounds FaceBounds(BrushFace face)
        {
            Bounds b=new(face.loop[0].position,Vector3.zero);
            foreach (var vertex in face.loop) b.Encapsulate(vertex.position);
            return b;
        }

        // All fragments are convex. Build a median hierarchy over the current
        // boundary, including any previous cuts, without triangulating it.
        class FaceIndex
        {
            const int LeafSize=8;
            readonly Bounds bounds;
            readonly FaceIndex left,right;
            readonly List<BrushFace> leaf;

            public FaceIndex(List<BrushFace> faces)
            {
                bounds=BoundsOf(faces);
                if (faces.Count<=LeafSize) { leaf=faces; return; }
                Vector3 size=bounds.size;
                int axis=size.x>size.y?0:1;
                if (size.z>size[axis]) axis=2;
                faces.Sort((a,b)=>a.loop[0].position[axis].CompareTo(b.loop[0].position[axis]));
                int mid=faces.Count/2;
                left=new FaceIndex(faces.GetRange(0,mid));
                right=new FaceIndex(faces.GetRange(mid,faces.Count-mid));
            }

            public void Query(Bounds box,List<BrushFace> hits)
            {
                if (!bounds.Intersects(box)) return;
                if (leaf==null) { left.Query(box,hits); right.Query(box,hits); return; }
                foreach (var face in leaf) if (FaceBounds(face).Intersects(box)) hits.Add(face);
            }

            public void Nearest(Ray ray,float epsilon,ref float nearest,ref bool inside)
            {
                if (!bounds.IntersectRay(ray,out float distance) || distance>nearest) return;
                if (leaf==null)
                {
                    left.Nearest(ray,epsilon,ref nearest,ref inside);
                    right.Nearest(ray,epsilon,ref nearest,ref inside);
                    return;
                }
                foreach (var f in leaf)
                {
                    if (!f.plane.Raycast(ray,out float t) || t>=nearest || !Contains(f,ray.GetPoint(t),epsilon)) continue;
                    nearest=t;
                    inside=Vector3.Dot(ray.direction,f.plane.normal)>0;
                }
            }
        }

        static bool Contains(BrushFace face,Vector3 point,float epsilon)
        {
            Vector3 a=face.loop[^1].position;
            foreach (var v in face.loop)
            {
                Vector3 edge=v.position-a;
                if (Vector3.Dot(Vector3.Cross(edge,point-a),face.plane.normal)<-epsilon*edge.magnitude) return false;
                a=v.position;
            }
            return true;
        }

        static void ClipMesh(List<BrushFace> subjects,List<BrushFace> boundary,bool inside,bool priority,
            bool difference,float epsilon,List<BrushFace> output)
        {
            var index=new FaceIndex(new(boundary));
            var hits=new List<BrushFace>();
            var parts=new List<BrushFace>();
            // An oblique ray avoids systematic grid-aligned edge and vertex hits.
            Vector3 direction=new Vector3(1,Mathf.Sqrt(2),Mathf.Sqrt(3)).normalized;
            foreach (var subject in subjects)
            {
                hits.Clear();
                var box=FaceBounds(subject);
                box.Expand(2*epsilon);
                index.Query(box,hits);
                parts.Clear();
                parts.Add(subject);
                foreach (var f in hits)
                {
                    float lo=float.PositiveInfinity,hi=float.NegativeInfinity;
                    foreach (var v in f.loop)
                    {
                        float d=subject.plane.GetDistanceToPoint(v.position);
                        lo=Mathf.Min(lo,d); hi=Mathf.Max(hi,d);
                    }
                    if (lo>epsilon || hi< -epsilon) continue;
                    if (lo< -epsilon || hi>epsilon) Partition(f.plane);
                    else
                    {
                        Vector3 a=f.loop[^1].position;
                        foreach (var b in f.loop)
                        {
                            Partition(new Plane(Vector3.Cross(b.position-a,f.plane.normal),a));
                            a=b.position;
                        }
                    }
                }
                foreach (var part in parts)
                {
                    Vector3 center=default;
                    foreach (var v in part.loop) center+=v.position;
                    center/=part.loop.Count;
                    bool coplanar=false;
                    foreach (var f in hits)
                    {
                        if (Mathf.Abs(f.plane.GetDistanceToPoint(center))>epsilon || !Contains(f,center,epsilon)) continue;
                        coplanar=true;
                        if (priority && (Vector3.Dot(f.plane.normal,subject.plane.normal)>0)!=difference) output.Add(part);
                        break;
                    }
                    if (coplanar) continue;
                    bool solid=false;
                    float nearest=float.PositiveInfinity;
                    index.Nearest(new Ray(center,direction),epsilon,ref nearest,ref solid);
                    if (solid==inside) output.Add(part);
                }
            }

            void Partition(Plane plane)
            {
                for (int i=parts.Count-1;i>=0;i--)
                {
                    var face=parts[i];
                    bool plus=false,minus=false;
                    foreach (var v in face.loop)
                    {
                        float d=plane.GetDistanceToPoint(v.position);
                        plus|=d>epsilon;
                        minus|=d< -epsilon;
                    }
                    if (!plus || !minus) continue;
                    var front=new List<MeshVertex>();
                    var back=new List<MeshVertex>();
                    var a=face.loop[^1];
                    float da=plane.GetDistanceToPoint(a.position);
                    foreach (var b in face.loop)
                    {
                        float db=plane.GetDistanceToPoint(b.position);
                        if (da>epsilon && db< -epsilon || da< -epsilon && db>epsilon)
                        {
                            var v=Interpolate(a,b,da/(da-db));
                            front.Add(v); back.Add(v);
                        }
                        if (db>= -epsilon) front.Add(b);
                        if (db<=epsilon) back.Add(b);
                        a=b; da=db;
                    }
                    parts[i]=face.Fragment(front);
                    parts.Add(face.Fragment(back));
                }
            }
        }
    }
}
