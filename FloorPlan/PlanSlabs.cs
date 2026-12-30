using System;
using System.Collections.Generic;
using PiDev.WorldFlow.Core;
using UnityEngine;
using static PiDev.WorldFlow.FloorPlan.SketchGeometry;

namespace PiDev.WorldFlow.FloorPlan
{
    internal partial class PlanPlanner
    {
        (Vector2 axis,float low,float high) RoofSpan(Sketch s)
        {
            float angle=s.roofDirection*Mathf.Deg2Rad;
            Vector2 axis=new(Mathf.Cos(angle),Mathf.Sin(angle));
            float low=float.PositiveInfinity,high=float.NegativeInfinity;
            foreach (var edge in paths[s])
            {
                float value=Vector2.Dot(edge.a,axis);
                low=Mathf.Min(low,value); high=Mathf.Max(high,value);
            }
            return (axis,low,high);
        }

        float RoofHeight(Sketch s,Vector2 point)
        {
            var (axis,lo,hi)=RoofSpan(s);
            float t=Mathf.InverseLerp(lo,hi,Vector2.Dot(point,axis));
            return s.height+s.roofRise*s.roofProfile.Evaluate(t);
        }

        void Slab(bool roof)
        {
            var collection=roof?roofs:floors;
            int first=collection.FindIndex(f=>f.source==current);
            if (first<0) { plan.diagnostics.Add("Close the outline for "+current.name); return; }
            var cells=collection[first].cells;
            for (int i=first+1;i<collection.Count;i++)
                foreach (var mask in collection[i].cells) cells=FloorShape.Subtract(cells,mask);
            if (roof)
            {
                var (axis,lo,hi)=RoofSpan(current);
                var slices=new List<List<Vector2>>();
                int steps=plan.proxy?2:Mathf.Max(2,current.segments);
                foreach (var polygon in cells)
                {
                    var rest=polygon;
                    for (int j=1;j<steps && rest.Count>=3;j++)
                    {
                        FloorShape.Split(rest,axis*Mathf.Lerp(lo,hi,(float)j/steps),axis,out var right,out var left);
                        if (left.Count>=3 && FloorShape.Area(left)>Epsilon) slices.Add(left);
                        rest=right;
                    }
                    if (rest.Count>=3 && FloorShape.Area(rest)>Epsilon) slices.Add(rest);
                }
                cells=slices;
            }
            float Base(Vector2 p)=>roof?RoofHeight(current,p):current.slabOffset.y;
            float Bottom(Vector2 p)=>Base(p)+current.bottomOffset;
            float Top(Vector2 p)=>Base(p)+current.topOffset;
            foreach (var cell in cells)
            {
                int begin=patches.Count;
                Prism(cell,Bottom,Top,roof?PatchRole.Roof:PatchRole.Floor,roof?PatchRole.Soffit:PatchRole.Ceiling,
                    PatchRole.Edge,roof?null:current,null,default);
                if (roof || below.Count==0) continue;
                // Only subdivide the underside. A single upper patch can cover
                // several independently attributed rooms on the lower plane.
                for (int j=patches.Count-1;j>=begin;j--)
                {
                    var patch=patches[j];
                    if (patch.role!=PatchRole.Ceiling || patch.bypass) continue;
                    var outline=patch.face.loop.ConvertAll(v=>XZ(v.position));
                    if (FloorShape.Area(outline)<0) outline.Reverse();
                    var rest=new List<List<Vector2>> { outline };
                    patches.RemoveAt(j);
                    foreach (var slot in slots) slot.surfaces.Remove(patch);
                    for (int k=below.Count-1;k>=0;k--)
                    foreach (var mask in below[k].cells)
                    {
                        var overlap=new List<List<Vector2>>();
                        rest=FloorShape.Subtract(rest,mask,overlap);
                        foreach (var part in overlap) Ceiling(part,below[k].source);
                    }
                    foreach (var part in rest) Ceiling(part,null);
                }
            }

            void Ceiling(List<Vector2> loop,Sketch owner)
            {
                var face=Face(loop.ConvertAll(p=>At(p,Bottom(p))),Vector3.down,PatchRole.Ceiling);
                if (face!=null) Publish(face,PatchRole.Ceiling,owner,default);
            }
        }

        void Prism(List<Vector2> cell,Func<Vector2,float> low,Func<Vector2,float> high,
            PatchRole top,PatchRole bottom,PatchRole side,Sketch inner,Sketch outer,Segment trace)
        {
            var upper=cell.ConvertAll(p=>At(p,high(p)));
            var lower=cell.ConvertAll(p=>At(p,low(p)));
            var faces=new List<BrushFace> { Face(upper,Vector3.up,top),Face(lower,Vector3.down,bottom) };
            for (int i=0;i<cell.Count;i++)
            {
                Vector2 a=cell[i],b=cell[(i+1)%cell.Count];
                Vector3 normal=At(-Vector2.Perpendicular((b-a).normalized),0);
                Vector2 middle=(a+b)/2;
                float loA=low(a),loB=low(b),hiA=high(a),hiB=high(b);
                var role=side;
                if (side==PatchRole.Edge)
                {
                    bool roof=top==PatchRole.Roof;
                    Vector2 probe=middle+XZ(normal)*Epsilon*2;
                    if (Contains(paths[current],probe-(roof?Vector2.zero:XZ(current.slabOffset)))) continue;
                    if (!roof)
                    {
                        var adjacent=RoomAt(probe);
                        if (adjacent!=null && adjacent!=current)
                        {
                            float otherLo=adjacent.slabOffset.y+adjacent.bottomOffset,otherHi=adjacent.slabOffset.y+adjacent.topOffset;
                            if (otherLo<=loA && otherHi>=hiA) continue;
                            if (otherLo<hiA && otherHi>loA)
                            {
                                if (otherLo>loA)
                                    Quad(faces,At(a,loA),At(b,loB),At(b,otherLo),At(a,otherLo),normal,role);
                                loA=loB=otherHi;
                                if (loA>=hiA) continue;
                            }
                        }
                    }
                    EdgeSlot("Perimeter",trace,At(a,hiA),At(b,hiB));
                    if (roof)
                    {
                        EdgeSlot("RoofProfile",trace,At(a,hiA),At(b,hiB));
                        if (current.supports)
                        {
                            var support=Face(new(){At(a,0),At(b,0),At(b,loB),At(a,loA)},normal,PatchRole.Support);
                            if (support!=null) Emit(new(){support},trace,inner,outer,false);
                        }
                    }
                }
                Quad(faces,At(a,loA),At(b,loB),At(b,hiB),At(a,hiA),normal,role);
            }
            Emit(faces,trace,inner,outer,faces.Count==cell.Count+2 && high(cell[0])>low(cell[0]));
        }
    }
}
