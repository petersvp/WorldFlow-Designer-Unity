using System.Collections.Generic;
using UnityEngine;
using static PiDev.WorldFlow.FloorPlan.SketchGeometry;

namespace PiDev.WorldFlow.FloorPlan
{
    // Convex cells preserve planar patches. Concave outlines are partitioned
    // only in the planner, never by rewriting the source drawing.
    public class FloorShape
    {
        public Sketch source;
        public List<List<Vector2>> cells=new();

        public FloorShape(Sketch sketch,List<Segment> outline,Vector2 offset)
        {
            source=sketch;
            var loop=outline.ConvertAll(edge=>edge.a+offset);
            if (loop.Count<3) return;
            if (Area(loop)<0) loop.Reverse();
            bool convex=true;
            for (int i=0;i<loop.Count;i++)
                if (Cross(loop[(i+1)%loop.Count]-loop[i],loop[(i+2)%loop.Count]-loop[(i+1)%loop.Count])< -Epsilon)
                { convex=false; break; }
            if (convex) { if (Area(loop)>Epsilon) cells.Add(loop); return; }
            var ngon=new NgonFace(loop.ConvertAll(p=>new Vector3(p.x,p.y,0)),0,0);
            foreach (var triangle in ngon.Triangulate())
                cells.Add(new List<Vector2>{triangle.a.position,triangle.b.position,triangle.c.position});
        }

        public static float Area(List<Vector2> loop)
        {
            float result=0;
            for (int i=0;i<loop.Count;i++) result+=Cross(loop[i],loop[(i+1)%loop.Count]);
            return result*.5f;
        }

        public static void Split(List<Vector2> loop,Vector2 origin,Vector2 normal,out List<Vector2> inside,out List<Vector2> outside)
        {
            inside=new(); outside=new();
            var a=loop[^1];
            float da=Vector2.Dot(a-origin,normal);
            foreach (var b in loop)
            {
                float db=Vector2.Dot(b-origin,normal);
                if (da>Epsilon && db< -Epsilon || da< -Epsilon && db>Epsilon)
                {
                    var p=Vector2.Lerp(a,b,da/(da-db));
                    inside.Add(p); outside.Add(p);
                }
                if (db>=-Epsilon) inside.Add(b);
                if (db<=Epsilon) outside.Add(b);
                a=b; da=db;
            }
        }

        // Extract the portion covered by the convex mask. The remainder is a
        // disjoint cover, including when a mask lies entirely inside a floor.
        public static List<List<Vector2>> Subtract(List<List<Vector2>> source,List<Vector2> mask,List<List<Vector2>> overlap=null)
        {
            var result=new List<List<Vector2>>();
            foreach (var polygon in source)
            {
                var cell=polygon;
                int first=result.Count;
                for (int i=0;i<mask.Count && cell.Count>=3;i++)
                {
                    Vector2 a=mask[i],b=mask[(i+1)%mask.Count];
                    Split(cell,a,Vector2.Perpendicular(b-a).normalized,out var keep,out var reject);
                    if (reject.Count>=3 && Area(reject)>Epsilon) result.Add(reject);
                    cell=keep;
                }
                if (cell.Count>=3 && Area(cell)>Epsilon) overlap?.Add(cell);
                else
                {
                    result.RemoveRange(first,result.Count-first);
                    result.Add(polygon);
                }
            }
            return result;
        }
    }
}
