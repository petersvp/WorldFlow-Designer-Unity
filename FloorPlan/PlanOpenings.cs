using System.Collections.Generic;
using PiDev.WorldFlow.Core;
using UnityEngine;
using static PiDev.WorldFlow.FloorPlan.SketchGeometry;

namespace PiDev.WorldFlow.FloorPlan
{
    internal partial class PlanPlanner
    {
        void CollectCutters()
        {
            var scoped=new HashSet<BrushSource>();
            foreach (var sketch in paths.Keys)
            {
                foreach (var attachment in sketch.attachments)
                {
                    if (attachment.cutter==null || !attachment.cutter.isActiveAndEnabled) continue;
                    scoped.Add(attachment.cutter);
                    Add(attachment.cutter,attachment.opening,sketch);
                }
                if (sketch.mode==SketchMode.Shaft && sketch.Closed)
                {
                    var shape=Profile(sketch);
                    cutters.Add((shape,BrushBoolean.Generate(shape,Matrix4x4.identity,sketch.id),OpeningMode.Clip,null));
                }
            }
            if (plan.Owner is FloorPlanObject owner)
                foreach (var source in BrushSource.Sources(owner))
                    if (!scoped.Contains(source)) Add(source,owner.openings,null);

            void Add(BrushSource source,OpeningMode mode,Sketch scope)
            {
                foreach (var shape in source.shapes.entries)
                {
                    if (!shape.visible || !shape.bound || scope==null && shape.operation!=BrushOperation.Difference && !shape.metadataOnly) continue;
                    var m=plane.Matrix.inverse*source.transform.localToWorldMatrix;
                    var faces=BrushBoolean.Generate(shape,m,shape.id);
                    if (faces.Count==0 || shape.surfaceOnly && shape.kind==BrushKind.Mesh) continue;
                    cutters.Add((shape,faces,shape.metadataOnly?OpeningMode.Intersections:mode,scope));
                }
            }
        }

        // Only a single matching prism is eligible for reveal generation.
        // Never join unrelated surfaces across the building.
        void Emit(List<BrushFace> faces,Segment trace,Sketch inner,Sketch outer,bool closed=true)
        {
            faces.RemoveAll(f=>f==null);
            if (faces.Count==0) return;
            if (closed)
            {
                var hull=new ConvexHullPoints { vertices=new() };
                foreach (var f in faces) hull.vertices.AddRange(f.loop);
                volumes.Add(hull);
            }
            var providers=new HashSet<string>();
            foreach (var cut in cutters)
            {
                if (cut.scope!=null && cut.scope!=current || cut.shape.id==current.id || faces.Count==0 || cut.faces.Count==0) continue;
                if (!BrushBoolean.BoundsOf(faces).Intersects(BrushBoolean.BoundsOf(cut.faces))) continue;
                var hits=new List<BrushFace>();
                BrushBoolean.Combine(faces,cut.faces,false,true,hits);
                bool data=cut.mode==OpeningMode.Intersections;
                bool bridge=closed && cut.mode is OpeningMode.Bridge or OpeningMode.ProviderOnly;
                if (!bridge || data)
                {
                    foreach (var hit in hits)
                    {
                        var record=new ContinuityResult { sketch=current.id,cutter=cut.shape.id,material=hit.material,
                            role=(PatchRole)hit.index,partition=current.partition,reason=data?"Intersection only":closed?"Clip only":"Open boundary" };
                        foreach (var vertex in hit.loop) record.loop.Add(vertex.position);
                        plan.continuity.Add(record);
                    }
                }
                if (data) continue;
                if (cut.mode==OpeningMode.ProviderOnly) providers.Add(cut.shape.id);
                faces=BrushBoolean.Combine(faces,cut.faces,true,!bridge);
                closed&=bridge;
            }
            if (type==typeof(Wall) && trace.sketch!=null) faces=TrimWall(faces,trace);
            foreach (var f in faces)
            {
                PatchRole role=f.source==current.id?(PatchRole)f.index:PatchRole.Reveal;
                bool hidden=role switch
                {
                    PatchRole.Reveal=>providers.Contains(f.source),
                    PatchRole.Cap=>!current.caps,
                    PatchRole.Edge=>!current.exposedSides,
                    PatchRole.Support=>!current.supports,
                    PatchRole.Ceiling or PatchRole.Soffit=>!current.lowerSurface || current.underground,
                    PatchRole.Floor or PatchRole.Roof=>!current.upperSurface,
                    _=>false
                };
                if (role==PatchRole.Cap && type==typeof(Wall) && trace.sketch!=null)
                {
                    bool atEnd=Vector3.Dot(f.plane.normal,At(trace.b-trace.a,0))>0;
                    var endpoint=atEnd?trace.b:trace.a;
                    foreach (var neighbor in walls)
                    {
                        if (neighbor.sketch!=trace.sketch || (atEnd?neighbor.a:neighbor.b)!=endpoint) continue;
                        hidden=true;
                        break;
                    }
                }
                Publish(f,role,role is PatchRole.Outer or PatchRole.Ceiling or PatchRole.Soffit?outer:inner,trace,hidden);
            }
        }

        BrushShape Profile(Sketch sketch)
        {
            // Profile extrusion is XY along Z. Rotate to the plan's XZ plane.
            return new BrushShape { id=sketch.id,kind=BrushKind.ProfileExtrusion,depth=sketch.height,sides=1,
                rotation=new Vector3(-90,0,0),profile=paths[sketch].ConvertAll(s=>new Vector2(s.a.x,-s.a.y)),
                material=sketch.topMaterial,position=Vector3.up*sketch.bottomOffset };
        }

        void Connector()
        {
            if (current.mode==SketchMode.Shaft) return;
            BrushShape shape;
            if (current.mode==SketchMode.Solid)
            {
                if (!current.Closed) { plan.diagnostics.Add("Close the solid outline."); return; }
                shape=Profile(current);
            }
            else
            {
                var path=paths[current];
                Vector2 a=path[0].a,b=path[^1].b;
                if (a==b) { plan.diagnostics.Add("Use an open run for stairs or ramps."); return; }
                shape=new BrushShape { kind=current.mode==SketchMode.Ramp?BrushKind.Wedge:BrushKind.Stairs,id=current.id,
                    width=current.inner+current.outer,height=plane.Ceiling(a,current.height),depth=(b-a).magnitude,
                    position=At((a+b)/2,0),rotation=Quaternion.LookRotation(At(b-a,0)).eulerAngles,
                    direction=3,sides=current.segments,material=current.topMaterial };
            }
            var faces=BrushBoolean.Generate(shape,Matrix4x4.identity,shape.id);
            if (shape.error!=null) plan.diagnostics.Add(shape.error);
            volumes.AddRange(shape.GetHulls());
            foreach (var face in faces) face.index=(int)PatchRole.Solid;
            Emit(faces,default,null,null,false);
        }
    }
}
