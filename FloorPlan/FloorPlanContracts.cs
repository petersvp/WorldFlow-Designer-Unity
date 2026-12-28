using System;
using System.Collections.Generic;
using UnityEngine;
using PiDev.WorldFlow.Core;

namespace PiDev.WorldFlow.FloorPlan
{
    public enum SketchMode { Automatic, Walls, Slab, Roof, Solid, Guide, Stairs, Ramp, Shaft }
    public enum SketchPath { Line, Polyline, Spline, Polygon, ClosedSpline }
    public enum PatchRole { Inner, Outer, WallTop, WallBottom, Cap, Floor, Ceiling, Edge, Roof, Soffit, Support, Reveal, Solid, Guide }
    public enum PlanPartition { InteriorExterior, Plane, Custom }
    public enum OpeningMode { Clip, Bridge, ProviderOnly, Intersections }
    public enum WallHeight { UpperPlane, Fixed, Half, Profile }
    public enum WallJoint { Miter, Bevel }

    [Serializable]
    public class SketchPoint
    {
        [HideInInspector] public string id=Guid.NewGuid().ToString("N");
        [HideInInspector] public string outgoing=Guid.NewGuid().ToString("N");
        public Vector2 position;
        public float bottom, top=3;
        [Min(0)] public float thickness=1;
        public bool hard;
    }

    [Serializable]
    public class Sketch
    {
        [HideInInspector] public string id=Guid.NewGuid().ToString("N");
        public string name="Sketch";
        public SketchPath path;
        public SketchMode mode;
        public bool visible=true, locked;
        public List<SketchPoint> points=new();
        public string roomTag="", manualGroup="", partition="", outsidePartition="", ceilingPartition="";
        public Color roomColor=Color.white;
        public bool separateRoom;
        public UnityEngine.Object luminatorVolume;
        public Vector3Int giResolution=new(16,8,16);
        [Range(0,1)] public float giBlend=1;
        public WallHeight wallHeight;
        public WallJoint joint;
        public float height=3;
        [Min(0)] public float inner=.1f, outer=.1f;
        public bool caps=true;
        public AnimationCurve bottomProfile=AnimationCurve.Constant(0,1,0), topProfile=AnimationCurve.Constant(0,1,0);
        public Material insideMaterial, outsideMaterial, topMaterial, bottomMaterial, edgeMaterial;
        public float topOffset, bottomOffset=-.2f;
        public Vector3 slabOffset;
        public bool upperSurface=true, lowerSurface=true, exposedSides=true, underground, supports;
        public AnimationCurve roofProfile=new(new Keyframe(0,0),new Keyframe(.5f,1),new Keyframe(1,0));
        public float roofRise=1, roofDirection;
        [Min(1)] public int segments=8, tessellation=1;
        public float displacement;
        public Texture2D displacementMap;
        public Vector2 displacementTiling=Vector2.one;
        public List<FloorPlanAttachment> attachments=new();
        public bool Closed=>path is SketchPath.Polygon or SketchPath.ClosedSpline;
        public bool Walls=>mode is SketchMode.Automatic or SketchMode.Walls;
        public bool Slab=>Closed && mode is SketchMode.Automatic or SketchMode.Slab;
    }

    [Serializable]
    public class DwgReferenceDrawing
    {
        public string source, entity;
        public bool visible=true, closed;
        public List<Vector2> points=new();
        public Vector2 offset;
        public float scale=1;
        public Vector2 Point(int index)=>offset+points[index]*scale;
    }

    public struct CanvasSnapPoint
    {
        public Vector2 position;
        public string source, segment;
        public float parameter;
    }

    public class ResolvedPatch : IPolygonProvider
    {
        public string sketch,segment,room,partition,cutter;
        public float start,end;
        public PatchRole role;
        public BrushFace face;
        public bool bypass;
        public int tessellation;
        public float displacement;
        public Texture2D displacementMap;
        public Vector2 tiling;
    }

    public class PlanSlot : ISplineProvider, IPolygonProvider
    {
        public Sketch sketch;
        public DrawingPlan plan;
        public string segment,point;
        public float start,end;
        public List<Vector3> path=new();
        public List<ResolvedPatch> surfaces=new();
        public string name;
    }

    public class ContinuityResult
    {
        public string sketch,cutter,partition,reason;
        public Material material;
        public PatchRole role;
        public List<Vector3> loop=new();
    }
}
