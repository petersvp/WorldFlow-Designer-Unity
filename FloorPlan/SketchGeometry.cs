using System.Collections.Generic;
using UnityEngine;

namespace PiDev.WorldFlow.FloorPlan
{
    public static class SketchGeometry
    {
        public const float Epsilon=1e-5f;
        public struct Segment
        {
            public Sketch sketch;
            public string id;
            public int index;
            public float start,end;
            public Vector2 a,b;
            public Segment Slice(float u,float v)
            {
                var s=this;
                s.a=Vector2.Lerp(a,b,u); s.b=Vector2.Lerp(a,b,v);
                s.start=Mathf.Lerp(start,end,u); s.end=Mathf.Lerp(start,end,v);
                return s;
            }
        }

        public static List<Segment> Sample(Sketch sketch)
        {
            var result=new List<Segment>();
            var points=sketch.points;
            int count=points.Count;
            if (count<2) return result;
            Vector2 Point(int i)=>points[sketch.Closed?(i+count)%count:Mathf.Clamp(i,0,count-1)].position;
            bool spline=sketch.path is SketchPath.Spline or SketchPath.ClosedSpline;
            int last=sketch.path==SketchPath.Line?1:sketch.Closed?count:count-1;
            for (int i=0;i<last;i++)
            {
                Vector2 a=Point(i), b=Point(i+1);
                Vector2 u=points[i].hard?b-a:(b-Point(i-1))*.5f;
                Vector2 v=points[(i+1)%count].hard?b-a:(Point(i+2)-a)*.5f;
                Vector2 p=a;
                int steps=spline?Mathf.Max(1,sketch.segments):1;
                for (int k=1;k<=steps;k++)
                {
                    float t=(float)k/steps;
                    Vector2 q=k==steps?b:Vector2.Lerp(a,b,t*t*(3-2*t))+t*(1-t)*((1-t)*u-t*v);
                    if ((q-p).sqrMagnitude>Epsilon*Epsilon)
                        result.Add(new Segment { sketch=sketch,index=i,id=points[i].outgoing,start=(float)(k-1)/steps,end=t,a=p,b=q });
                    p=q;
                }
            }
            return result;
        }

        public static float Cross(Vector2 a,Vector2 b)=>a.x*b.y-a.y*b.x;
        public static bool Intersect(Segment a,Segment b,out float t,out float u)
        {
            Vector2 d=a.b-a.a,e=b.b-b.a;
            float det=Cross(d,e);
            t=u=0;
            if (Mathf.Abs(det)<=Epsilon*d.magnitude*e.magnitude) return false;
            t=Cross(b.a-a.a,e)/det;
            u=Cross(b.a-a.a,d)/det;
            return t>=-Epsilon && t<=1+Epsilon && u>=-Epsilon && u<=1+Epsilon;
        }

        public static float Project(Segment s,Vector2 point)=>Vector2.Dot(point-s.a,s.b-s.a)/(s.b-s.a).sqrMagnitude;
        public static bool On(Segment s,Vector2 p)
        {
            float t=Project(s,p);
            return t>=-Epsilon && t<=1+Epsilon && (Vector2.Lerp(s.a,s.b,t)-p).sqrMagnitude<=Epsilon*Epsilon;
        }

        public static bool Contains(List<Segment> loop,Vector2 point)
        {
            bool inside=false;
            foreach (var s in loop)
            {
                if (On(s,point)) return true;
                if ((s.a.y>point.y)!=(s.b.y>point.y) &&
                    point.x<s.a.x+(point.y-s.a.y)*(s.b.x-s.a.x)/(s.b.y-s.a.y)) inside=!inside;
            }
            return inside;
        }

        // Every derived interval carries its original segment and parameter range.
        public static IEnumerable<Segment> Resolve(List<Segment> traces)
        {
            var cuts=new List<float>();
            for (int i=0;i<traces.Count;i++)
            {
                var a=traces[i];
                cuts.Clear(); cuts.Add(0); cuts.Add(1);
                for (int j=0;j<traces.Count;j++)
                {
                    if (i==j) continue;
                    var b=traces[j];
                    if (Intersect(a,b,out float t,out _)) cuts.Add(Mathf.Clamp01(t));
                    else
                    {
                        if (On(a,b.a)) cuts.Add(Mathf.Clamp01(Project(a,b.a)));
                        if (On(a,b.b)) cuts.Add(Mathf.Clamp01(Project(a,b.b)));
                    }
                }
                cuts.Sort();
                for (int k=1;k<cuts.Count;k++)
                {
                    if (cuts[k]-cuts[k-1]<=Epsilon) continue;
                    var slice=a.Slice(cuts[k-1],cuts[k]);
                    bool overridden=false;
                    for (int j=i+1;j<traces.Count;j++)
                        if (On(traces[j],slice.a) && On(traces[j],slice.b)) { overridden=true; break; }
                    if (!overridden) yield return slice;
                }
            }
        }

        public static List<Segment> Visible(DrawingPlan plan)
        {
            var all=new List<Segment>();
            foreach (var s in plan.sketches) if (s.visible) all.AddRange(Sample(s));
            foreach (var r in plan.references)
            {
                if (!r.visible) continue;
                for (int i=0;i<r.points.Count-(r.closed?0:1);i++)
                    all.Add(new Segment { a=r.Point(i),b=r.Point((i+1)%r.points.Count),id=r.entity,end=1 });
            }
            return all;
        }

        public static CanvasSnapPoint Snap(DrawingPlane plane,List<Segment> lines,Vector2 p,float radius,string exclude=null)
        {
            float step=plane.grid;
            var result=new CanvasSnapPoint { position=step>0?(Vector2)Vector2Int.RoundToInt(p/step)*step:p };
            float best=radius*radius;
            void Candidate(Segment s,float t)
            {
                Vector2 q=Vector2.Lerp(s.a,s.b,t);
                float d=(q-p).sqrMagnitude;
                if (d>=best) return;
                best=d;
                result=new CanvasSnapPoint { position=q,source=s.sketch?.id,segment=s.id,parameter=Mathf.Lerp(s.start,s.end,t) };
            }
            for (int i=0;i<lines.Count;i++)
            {
                var s=lines[i];
                if (exclude!=null && s.sketch?.id==exclude) continue;
                if (plane.snapPoints) { Candidate(s,0); Candidate(s,1); }
                if (!plane.snapIntersections || (Vector2.Lerp(s.a,s.b,Project(s,p))-p).sqrMagnitude>best) continue;
                for (int j=i+1;j<lines.Count;j++)
                    if ((exclude==null || lines[j].sketch?.id!=exclude) && Intersect(s,lines[j],out float t,out _)) Candidate(s,t);
            }
            return result;
        }
    }
}
