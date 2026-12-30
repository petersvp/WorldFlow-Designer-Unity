using System.Collections.Generic;
using PiDev.WorldFlow.Core;
using UnityEngine;
using static PiDev.WorldFlow.FloorPlan.SketchGeometry;

namespace PiDev.WorldFlow.FloorPlan
{
    internal partial class PlanPlanner
    {
        Sketch RoomAt(Vector2 p)
        {
            for (int i=floors.Count-1;i>=0;i--)
            {
                var s=floors[i].source;
                if (Contains(paths[s],p-XZ(s.slabOffset))) return s;
            }
            return null;
        }

        float WallY(Segment s,bool end,bool top)
        {
            var sketch=s.sketch;
            float t=end?s.end:s.start;
            float parameter=(s.index+t)/(sketch.Closed?sketch.points.Count:sketch.points.Count-1);
            var a=sketch.points[s.index];
            var b=sketch.points[(s.index+1)%sketch.points.Count];
            Vector2 point=end?s.b:s.a;
            if (!top) return Mathf.Lerp(a.bottom,b.bottom,t)+sketch.bottomProfile.Evaluate(parameter);
            float h=sketch.wallHeight switch
            {
                WallHeight.UpperPlane=>plane.Ceiling(point,sketch.height),
                WallHeight.Half=>sketch.height*.5f,
                WallHeight.Profile=>Mathf.Lerp(a.top,b.top,t),
                _=>sketch.height
            };
            if (sketch.wallHeight==WallHeight.UpperPlane)
                foreach (var roof in roofs)
                    if (Contains(paths[roof.source],point)) h=RoofHeight(roof.source,point)+roof.source.bottomOffset;
            return h+sketch.topProfile.Evaluate(parameter);
        }

        float Thickness(Segment s,float t)
        {
            var p=s.sketch.points;
            return Mathf.Lerp(p[s.index].thickness,p[(s.index+1)%p.Count].thickness,t);
        }

        Vector2 Offset(Segment s,bool end,float distance)
        {
            const float miterLimit=4;
            Vector2 p=end?s.b:s.a;
            Vector2 d=(s.b-s.a).normalized;
            Vector2 n=Vector2.Perpendicular(d);
            float width=distance*Thickness(s,end?s.end:s.start);
            Vector2 plain=p+n*width;
            if (s.sketch.joint==WallJoint.Bevel) return plain;
            foreach (var neighbor in walls)
            {
                if (neighbor.sketch!=s.sketch || (end?neighbor.a:neighbor.b)!=p) continue;
                Vector2 m=Vector2.Perpendicular((neighbor.b-neighbor.a).normalized);
                float denom=1+Vector2.Dot(n,m);
                if (denom<=Epsilon) return plain;
                Vector2 offset=(n+m)*(width/denom);
                return offset.magnitude>miterLimit*Mathf.Abs(width)?plain:p+offset;
            }
            return plain;
        }

        void Walls()
        {
            foreach (var s in walls)
            {
                if (s.sketch!=current) continue;
                Vector2 n=Vector2.Perpendicular((s.b-s.a).normalized);
                Vector2 middle=(s.a+s.b)/2;
                float reach=Mathf.Max(current.inner,current.outer)+Epsilon;
                Sketch left=RoomAt(middle+n*reach),right=RoomAt(middle-n*reach);
                bool flip=left==null && right!=null || right==current && left!=current;
                if (flip) (left,right)=(right,left);
                float sign=flip?-1:1;
                Vector2 a=Offset(s,false,current.inner*sign),b=Offset(s,true,current.inner*sign);
                Vector2 c=Offset(s,true,-current.outer*sign),d=Offset(s,false,-current.outer*sign);
                float lowA=WallY(s,false,false),lowB=WallY(s,true,false);
                float highA=WallY(s,false,true),highB=WallY(s,true,true);
                if (highA<=lowA || highB<=lowB) { plan.diagnostics.Add(current.name+" has an inverted height profile."); continue; }
                Vector3 A=At(a,lowA),B=At(b,lowB),C=At(c,lowB),D=At(d,lowA);
                Vector3 E=At(a,highA),F=At(b,highB),G=At(c,highB),H=At(d,highA);
                Vector3 normal=At(n*sign,0),along=At(s.b-s.a,0);
                var faces=new List<BrushFace>
                {
                    Face(new(){A,B,F,E},normal,PatchRole.Inner),
                    Face(new(){D,H,G,C},-normal,PatchRole.Outer),
                    Face(new(){A,E,H,D},-along,PatchRole.Cap),
                    Face(new(){B,C,G,F},along,PatchRole.Cap)
                };
                Quad(faces,A,D,C,B,Vector3.down,PatchRole.WallBottom);
                Quad(faces,E,F,G,H,Vector3.up,PatchRole.WallTop);
                EdgeSlot("InnerFloor",s,A,B); EdgeSlot("OuterFloor",s,D,C);
                EdgeSlot("InnerCeiling",s,E,F); EdgeSlot("OuterCeiling",s,H,G);
                EdgeSlot("BuildingProfile",s,At(s.a,highA),At(s.b,highB));
                if (plane.upper!=null) EdgeSlot("Above",s,E,F);
                if (plane.lower!=null) EdgeSlot("Below",s,A,B);
                Emit(faces,s,left,right);
                if (current.joint!=WallJoint.Bevel) continue;
                foreach (var next in walls)
                {
                    if (next.sketch!=current || next.a!=s.b) continue;
                    float turn=Cross(s.b-s.a,next.b-next.a);
                    if (Mathf.Abs(turn)<Epsilon) continue;
                    bool exterior=turn*sign>0;
                    Vector2 from=exterior?c:b;
                    Vector2 to=Offset(next,false,exterior?-current.outer*sign:current.inner*sign);
                    var tri=new List<Vector2>{s.b,from,to};
                    if (FloorShape.Area(tri)<0) tri.Reverse();
                    Prism(tri,_=>lowB,_=>highB,PatchRole.WallTop,PatchRole.WallBottom,PatchRole.Cap,left,right,s);
                }
            }
        }

        // Later traces own the whole footprint at a crossing. Extrude a
        // temporary mask past both ends of this wall's vertical range and
        // clip only its sheets. This must never cut the slab beneath it.
        List<BrushFace> TrimWall(List<BrushFace> faces,Segment trace)
        {
            if (faces.Count==0) return faces;
            var bounds=BrushBoolean.BoundsOf(faces);
            float margin=Mathf.Max(Epsilon,bounds.size.y);
            float low=bounds.min.y-margin,high=bounds.max.y+margin;
            int order=plan.sketches.IndexOf(trace.sketch);
            foreach (var other in walls)
            {
                if (other.sketch==trace.sketch || plan.sketches.IndexOf(other.sketch)<=order) continue;
                var axis=other.b-other.a;
                var normal=Vector2.Perpendicular(axis.normalized);
                var mid=(other.a+other.b)/2;
                float radius=Mathf.Max(other.sketch.inner,other.sketch.outer)+Epsilon;
                var left=RoomAt(mid+normal*radius);
                var right=RoomAt(mid-normal*radius);
                float sign=left==null && right!=null || right==other.sketch && left!=other.sketch?-1:1;
                var loop=new List<Vector2>
                {
                    Offset(other,false,sign*other.sketch.inner),Offset(other,true,sign*other.sketch.inner),
                    Offset(other,true,-sign*other.sketch.outer),Offset(other,false,-sign*other.sketch.outer)
                };
                if (FloorShape.Area(loop)<0) loop.Reverse();
                var mask=new List<BrushFace>
                {
                    Face(loop.ConvertAll(p=>At(p,low)),Vector3.down,PatchRole.Cap),
                    Face(loop.ConvertAll(p=>At(p,high)),Vector3.up,PatchRole.Cap)
                };
                for (int i=0;i<loop.Count;i++)
                {
                    var a=loop[i]; var b=loop[(i+1)%loop.Count];
                    mask.Add(Face(new(){At(a,low),At(a,high),At(b,high),At(b,low)},At(-Vector2.Perpendicular(b-a),0),PatchRole.Cap));
                }
                if (mask.Contains(null)) continue;
                faces=BrushBoolean.Combine(faces,mask,true,true);
                if (faces.Count==0) break;
            }
            return faces;
        }

        void Quad(List<BrushFace> faces,Vector3 a,Vector3 b,Vector3 c,Vector3 d,Vector3 normal,PatchRole role)
        {
            var test=new Plane(a,b,c);
            if (Mathf.Abs(test.GetDistanceToPoint(d))<=Epsilon) faces.Add(Face(new(){a,b,c,d},normal,role));
            else
            {
                faces.Add(Face(new(){a,b,c},normal,role));
                faces.Add(Face(new(){a,c,d},normal,role));
            }
        }
    }
}
