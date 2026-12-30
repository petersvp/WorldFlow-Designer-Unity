using System;
using System.Collections.Generic;
using UnityEngine;

namespace PiDev.WorldFlow.Core
{
    // Store just the used vector glyphs. Player builds can change curve
    // resolution, style and dimensions without loading the editor font reader.
    [Serializable]
    public struct VectorText
    {
        const float Tolerance=1e-6f, ItalicShear=.2f, BoldOffset=.018f, MiterLimit=3;
        [Serializable]
        public struct Command
        {
            public int degree; // 0 moves to the start of the next closed contour.
            public Vector2 a,b,end;
        }
        [Serializable]
        public struct Glyph
        {
            public int code;
            public float advance;
            public List<Command> commands;
        }
        [Serializable]
        public struct Axis
        {
            public string tag;
            public float minimum,maximum,defaultValue,value;
        }
        public List<Axis> axes;
        public Font font;
        public string text,message;
        public List<Glyph> glyphs;

        struct Edge
        {
            public Vector2 low,high;
            public int winding;
            public float X(float y)=>Mathf.Lerp(low.x,high.x,(y-low.y)/(high.y-low.y));
        }

        public IEnumerable<Vector3[]> Extrude(BrushShape shape)
        {
            if (shape.font==null) throw new ArgumentException("Choose a TTF or OTF font.");
            if (!string.IsNullOrEmpty(message)) throw new ArgumentException(message);
            if (font!=shape.font || text!=shape.text || glyphs==null || glyphs.Count==0)
                throw new ArgumentException("Enter text and refresh font outlines.");
            if (shape.fontSize<=0 || shape.depth<=0) throw new ArgumentException("Font size and depth must be positive.");
            bool italic=shape.style is FontStyle.Italic or FontStyle.BoldAndItalic;
            bool bold=shape.style is FontStyle.Bold or FontStyle.BoldAndItalic;
            float pen=0,size=shape.fontSize,z=shape.depth/2;
            var cache=new Dictionary<int,List<Vector3[]>>();
            for (int i=0;i<text.Length;i++)
            {
                int code=char.ConvertToUtf32(text,i);
                if (char.IsHighSurrogate(text[i])) i++;
                var glyph=glyphs.Find(g=>g.code==code);
                if (!cache.TryGetValue(code,out var pieces))
                {
                    pieces=Decompose(glyph,Mathf.Max(1,shape.sides),bold);
                    cache.Add(code,pieces);
                }
                foreach (var piece in pieces)
                {
                    var prism=new Vector3[piece.Length*2];
                    for (int j=0;j<piece.Length;j++)
                    {
                        Vector3 p=piece[j];
                        float x=pen+size*(p.x+(italic?ItalicShear*p.y:0)),y=size*p.y;
                        prism[j]=new(x,y,-z);
                        prism[j+piece.Length]=new(x,y,z);
                    }
                    yield return prism;
                }
                pen+=size*glyph.advance+shape.spacing;
            }
        }

        static List<List<Vector2>> Flatten(Glyph glyph,int steps)
        {
            var loops=new List<List<Vector2>>();
            List<Vector2> loop=null;
            foreach (var cmd in glyph.commands)
            {
                if (cmd.degree==0)
                {
                    loop=new List<Vector2> { cmd.end };
                    loops.Add(loop);
                    continue;
                }
                Vector2 p=loop[^1];
                int count=cmd.degree==1?1:steps;
                for (int i=1;i<=count;i++)
                {
                    float t=(float)i/count,u=1-t;
                    Vector2 q=i==count?cmd.end:cmd.degree==2?
                        u*u*p+2*u*t*cmd.a+t*t*cmd.end:
                        u*u*u*p+3*u*u*t*cmd.a+3*u*t*t*cmd.b+t*t*t*cmd.end;
                    if ((q-loop[^1]).sqrMagnitude>Tolerance*Tolerance) loop.Add(q);
                }
            }
            foreach (var points in loops)
                if (points.Count>1 && points[0]==points[^1]) points.RemoveAt(points.Count-1);
            loops.RemoveAll(points=>points.Count<3);
            return loops;
        }

        static float Cross(Vector2 a,Vector2 b)=>a.x*b.y-a.y*b.x;

        static void Embolden(List<List<Vector2>> loops)
        {
            // The dominant contour determines winding. The inner contours
            // run in reverse, so the same signed offset contracts counters.
            float dominant=0;
            foreach (var loop in loops)
            {
                float area=0;
                for (int i=0;i<loop.Count;i++) area+=Cross(loop[i],loop[(i+1)%loop.Count]);
                if (Mathf.Abs(area)>Mathf.Abs(dominant)) dominant=area;
            }
            float offset=-Mathf.Sign(dominant)*BoldOffset;
            foreach (var loop in loops)
            {
                var original=loop.ToArray();
                for (int i=0;i<loop.Count;i++)
                {
                    Vector2 p=original[i];
                    Vector2 a=Vector2.Perpendicular((p-original[(i+loop.Count-1)%loop.Count]).normalized);
                    Vector2 b=Vector2.Perpendicular((original[(i+1)%loop.Count]-p).normalized);
                    Vector2 delta=(a+b)*offset/Mathf.Max(Tolerance,1+Vector2.Dot(a,b));
                    loop[i]=p+Vector2.ClampMagnitude(delta,MiterLimit*BoldOffset);
                }
            }
        }

        static List<Vector3[]> Decompose(Glyph glyph,int steps,bool bold)
        {
            var loops=Flatten(glyph,steps);
            if (bold) Embolden(loops);
            var levels=new List<float>();
            var edges=new List<Edge>();
            foreach (var loop in loops)
            {
                Vector2 a=loop[^1];
                foreach (var b in loop)
                {
                    levels.Add(b.y);
                    if (Mathf.Abs(b.y-a.y)>Tolerance)
                        edges.Add(b.y>a.y?new Edge { low=a,high=b,winding=1 }:new Edge { low=b,high=a,winding=-1 });
                    a=b;
                }
            }
            // Split at crossings too, so no two sides can swap order inside
            // a band, even for overlapping components of a composite glyph.
            edges.Sort((a,b)=>a.low.y.CompareTo(b.low.y));
            for (int i=0;i<edges.Count;i++)
            {
                var a=edges[i];
                for (int j=i+1;j<edges.Count && edges[j].low.y<a.high.y;j++)
                {
                    var b=edges[j];
                    float lo=b.low.y,hi=Mathf.Min(a.high.y,b.high.y);
                    float left=a.X(lo)-b.X(lo),right=a.X(hi)-b.X(hi);
                    if (left*right<0) levels.Add(Mathf.Lerp(lo,hi,left/(left-right)));
                }
            }
            levels.Sort();
            var active=new List<Edge>();
            var result=new List<Vector3[]>();
            int next=0;
            for (int i=0;i+1<levels.Count;i++)
            {
                float lo=levels[i],hi=levels[i+1];
                if (hi-lo<=Tolerance) continue;
                float mid=(lo+hi)/2;
                while (next<edges.Count && edges[next].low.y<=mid) active.Add(edges[next++]);
                active.RemoveAll(e=>e.high.y<=mid);
                active.Sort((a,b)=>a.X(mid).CompareTo(b.X(mid)));
                int winding=0;
                Edge start=default;
                foreach (var edge in active)
                {
                    if (winding==0) start=edge;
                    winding+=edge.winding;
                    if (winding!=0) continue;
                    float a=start.X(lo),b=edge.X(lo),c=edge.X(hi),d=start.X(hi);
                    if (Mathf.Max(b-a,c-d)<=Tolerance) continue;
                    Vector3 p=new(a,lo),q=new(b,lo),r=new(c,hi),s=new(d,hi);
                    if (b-a<=Tolerance) result.Add(new[]{(p+q)/2,r,s});
                    else if (c-d<=Tolerance) result.Add(new[]{p,q,(r+s)/2});
                    else result.Add(new[]{p,q,r,s});
                }
            }
            return result;
        }
    }
}
