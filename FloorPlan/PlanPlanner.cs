using System;
using System.Collections.Generic;
using PiDev.WorldFlow.Core;
using UnityEngine;
using static PiDev.WorldFlow.FloorPlan.SketchGeometry;

namespace PiDev.WorldFlow.FloorPlan
{
    internal partial class PlanPlanner
    {
        readonly DrawingPlan plan;
        readonly DrawingPlane plane;
        readonly Dictionary<Sketch,List<Segment>> paths=new();
        readonly List<FloorShape> floors=new(),below=new(),roofs=new();
        readonly List<Segment> walls=new();
        readonly List<(BrushShape shape,List<BrushFace> faces,OpeningMode mode,Sketch scope)> cutters=new();
        internal readonly HashSet<string> live=new();
        readonly List<ResolvedPatch> patches=new();
        readonly List<PlanSlot> slots=new();
        readonly List<ConvexHullPoints> volumes=new();
        Sketch current;
        Type type;
        Material fallback;

        internal PlanPlanner(DrawingPlan plan)
        {
            this.plan=plan;
            plane=plan.Plane;
            fallback=plan.defaultMaterial;
#if UNITY_EDITOR
            if (fallback==null) fallback=UnityEditor.AssetDatabase.GetBuiltinExtraResource<Material>("Default-Material.mat");
#endif
        }

        public void Build()
        {
            var traces=new List<Segment>();
            var identities=new HashSet<string>();
            foreach (var sketch in plan.sketches)
            {
                if (!sketch.visible) continue;
                if (!identities.Add(sketch.id)) { plan.diagnostics.Add("Duplicate sketch identity on "+sketch.name+". Create a new sketch instead."); continue; }
                var path=Sample(sketch);
                if (path.Count<(sketch.Closed?3:1)) { plan.diagnostics.Add(sketch.name+" needs more points."); continue; }
                paths.Add(sketch,path);
                if (sketch.Walls) traces.AddRange(path);
                if (sketch.Slab) floors.Add(new FloorShape(sketch,path,XZ(sketch.slabOffset)));
                if (sketch.mode==SketchMode.Roof && sketch.Closed) roofs.Add(new FloorShape(sketch,path,Vector2.zero));
            }
            walls.AddRange(Resolve(traces));
            plan.rooms.Build(paths);
            CollectLower();
            CollectCutters();
            foreach (var pair in paths)
            {
                current=pair.Key;
                if (current.Walls)
                {
                    Begin(typeof(Wall));
                    Walls();
                    Finish();
                }
                if (current.Slab || current.mode==SketchMode.Roof)
                {
                    bool roof=current.mode==SketchMode.Roof;
                    Begin(roof?typeof(Roof):typeof(Floor));
                    Slab(roof);
                    Finish();
                }
                if (current.mode is SketchMode.Solid or SketchMode.Stairs or SketchMode.Ramp or SketchMode.Shaft)
                {
                    Begin(typeof(CsgSolid));
                    Connector();
                    Finish();
                }
                if (current.mode==SketchMode.Guide)
                {
                    Begin(typeof(StaleSpline));
                    if (current.Closed)
                        foreach (var cell in new FloorShape(current,pair.Value,Vector2.zero).cells)
                        {
                            var face=Face(cell.ConvertAll(p=>At(p,0)),Vector3.up,PatchRole.Guide);
                            if (face!=null) Publish(face,PatchRole.Guide,null,default,true);
                        }
                    Finish();
                }
            }
        }

        static Vector3 At(Vector2 p,float h)=>new(p.x,h,p.y);
        static Vector2 XZ(Vector3 p)=>new(p.x,p.z);

        void CollectLower()
        {
            if (plane.lower==null || !plane.lower.TryGetComponent<DrawingPlan>(out var other) || other==null || !other.isActiveAndEnabled) return;
            var matrix=plane.Matrix.inverse*other.Plane.Matrix;
            foreach (var s in other.sketches)
            {
                if (!s.visible || !s.Slab) continue;
                var path=Sample(s);
                for (int i=0;i<path.Count;i++)
                {
                    var edge=path[i];
                    edge.a=XZ(matrix.MultiplyPoint3x4(At(edge.a,0)+s.slabOffset));
                    edge.b=XZ(matrix.MultiplyPoint3x4(At(edge.b,0)+s.slabOffset));
                    path[i]=edge;
                }
                below.Add(new FloorShape(s,path,Vector2.zero));
            }
        }

        void Begin(Type output)
        {
            type=output;
            slots.Clear(); patches.Clear(); volumes.Clear();
            var main=Slot("Main");
            foreach (var s in paths[current]) main.path.Add(At(s.a,0));
            main.path.Add(At(paths[current][^1].b,0));
            foreach (var p in current.points)
            {
                var slot=Slot("Control",null,p.id);
                slot.path.Add(At(p.position,p.bottom));
                if (p.hard) Slot("HardControl",null,p.id).path.Add(At(p.position,p.bottom));
            }
            foreach (var s in paths[current]) EdgeSlot("Trace",s,At(s.a,0),At(s.b,0));
        }

        PlanSlot Slot(string name,string segment=null,string point=null)
        {
            var slot=new PlanSlot { name=name,plan=plan,sketch=current,segment=segment,point=point,end=1 };
            slots.Add(slot);
            return slot;
        }

        void EdgeSlot(string name,Segment s,Vector3 a,Vector3 b)
        {
            var slot=Slot(name,s.id);
            slot.start=s.start; slot.end=s.end;
            slot.path.Add(a); slot.path.Add(b);
        }

        void Finish()
        {
            string key=current.id+"/"+type.Name;
            live.Add(key);
            var output=plan.Output(current,type);
            var hash=new HashCode();
            hash.Add(JsonUtility.ToJson(current));
            hash.Add(plan.proxy);
            hash.Add(fallback);
            hash.Add(plane.Matrix);
            foreach (var patch in patches)
            {
                hash.Add(patch.room); hash.Add(patch.partition); hash.Add(patch.role); hash.Add(patch.bypass);
                hash.Add(patch.face.material); hash.Add(patch.segment); hash.Add(patch.start); hash.Add(patch.end);
                foreach (var v in patch.face.loop) hash.Add(v.position);
            }
            int revision=hash.ToHashCode();
            if (output.generated!=null && output.revision==revision)
            {
                foreach (var attachment in current.attachments)
                    if (attachment.warning!=null) plan.diagnostics.Add(current.name+" • "+attachment.warning);
                return;
            }
            output.patches=new(patches);
            output.volume=new BasicPointsVolume { hulls=volumes.ToArray() };
            output.slots=new(slots);
            output.slots[0].surfaces=output.patches;
            foreach (var attachment in current.attachments)
            {
                if (attachment.slot=="Main" && current.Walls && type!=typeof(Wall)) continue;
                if (attachment.slot!="Main" && !slots.Exists(s=>s.name==attachment.slot) && current.Walls && current.Slab)
                {
                    if (type==typeof(Wall) && attachment.slot is "Floor" or "Ceiling" or "Edge") continue;
                    if (type==typeof(Floor) && attachment.slot is not ("Floor" or "Ceiling" or "Edge")) continue;
                }
                PlanSlot match=null;
                float distance=float.PositiveInfinity;
                foreach (var slot in slots)
                {
                    if (slot.name!=attachment.slot || !string.IsNullOrEmpty(attachment.point) && attachment.point!=slot.point ||
                        !string.IsNullOrEmpty(attachment.segment) && attachment.segment!=slot.segment) continue;
                    float d=Mathf.Abs(Mathf.Clamp(attachment.parameter,slot.start,slot.end)-attachment.parameter);
                    if (d>=distance || d>Epsilon && attachment.failure!=AnchorFailure.ClosestInterval) continue;
                    distance=d; match=slot;
                }
                if (attachment.Bind(match,output.transform) && match!=null)
                    foreach (var p in match.surfaces) p.bypass=true;
                if (attachment.warning!=null) plan.diagnostics.Add(current.name+" • "+attachment.warning);
            }
            output.Build(fallback);
            output.revision=revision;
        }

        BrushFace Face(List<Vector3> loop,Vector3 outward,PatchRole role)
        {
            for (int i=loop.Count-1;i>=0;i--)
                if ((loop[i]-loop[(i+1)%loop.Count]).sqrMagnitude<=Epsilon*Epsilon) loop.RemoveAt(i);
            if (loop.Count<3) return null;
            Vector3 n=default;
            for (int i=2;i<loop.Count;i++) n+=Vector3.Cross(loop[i-1]-loop[0],loop[i]-loop[0]);
            if (n.sqrMagnitude<=Epsilon*Epsilon) return null;
            if (Vector3.Dot(n,outward)<0) { loop.Reverse(); n=-n; }
            n.Normalize();
            Vector3 u=Vector3.Cross(Mathf.Abs(n.y)<.9f?Vector3.up:Vector3.forward,n).normalized;
            Vector3 v=Vector3.Cross(n,u);
            var face=new BrushFace { source=current.id,index=(int)role,plane=new Plane(n,loop[0]),loop=new(),
                material=role switch
                {
                    PatchRole.Inner=>current.insideMaterial, PatchRole.Outer=>current.outsideMaterial,
                    PatchRole.Floor or PatchRole.WallTop or PatchRole.Roof=>current.topMaterial,
                    PatchRole.Ceiling or PatchRole.WallBottom or PatchRole.Soffit=>current.bottomMaterial,
                    _=>current.edgeMaterial
                } };
            foreach (var p in loop)
            {
                var vertex=new MeshVertex(p) { normal=n,tangent=new Vector4(u.x,u.y,u.z,1) };
                vertex.SetUV(0,new Vector4(Vector3.Dot(p,u),Vector3.Dot(p,v),0,0),2);
                face.loop.Add(vertex);
            }
            return face;
        }

        void Publish(BrushFace face,PatchRole role,Sketch owner,Segment trace,bool hidden=false)
        {
            string room="";
            if (owner!=null)
            {
                if (!plan.rooms.rooms.TryGetValue(owner.id,out room))
                    room=string.IsNullOrEmpty(owner.manualGroup)?owner.id:owner.manualGroup;
            }
            string partition=plan.partitions switch
            {
                PlanPartition.Plane=>string.IsNullOrEmpty(plane.partition)?plane.id:plane.partition,
                PlanPartition.Custom when role==PatchRole.Outer=>current.outsidePartition,
                PlanPartition.Custom when role==PatchRole.Ceiling && !string.IsNullOrEmpty(current.ceilingPartition)=>current.ceilingPartition,
                PlanPartition.Custom=>owner!=null?owner.partition:current.partition,
                _=>string.IsNullOrEmpty(room)?"Exterior":"Interior"
            };
            var patch=new ResolvedPatch { sketch=current.id,segment=trace.id,start=trace.start,end=trace.end,room=room,
                partition=partition,role=role,face=face,bypass=hidden,cutter=role==PatchRole.Reveal?face.source:null,
                tessellation=plan.proxy?1:current.tessellation,displacement=plan.proxy?0:current.displacement,
                displacementMap=current.displacementMap,tiling=current.displacementTiling };
            patches.Add(patch);
            string name=role.ToString();
            var slot=slots.Find(s=>s.name==name && s.segment==trace.id && s.start==trace.start && s.end==trace.end);
            if (slot==null)
            {
                slot=Slot(name,trace.id);
                slot.start=trace.start; slot.end=trace.end;
                foreach (var vertex in face.loop) slot.path.Add(vertex.position);
                slot.path.Add(face.loop[0].position);
            }
            slot.surfaces.Add(patch);
        }
    }
}
