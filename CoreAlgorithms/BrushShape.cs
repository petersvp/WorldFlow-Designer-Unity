using System;
using System.Collections.Generic;
using UnityEngine;
using static UnityEngine.Mathf;

namespace PiDev.WorldFlow.Core
{
    public enum BrushKind { Box, Cylinder, Wedge, Arch, Stairs, ProfileExtrusion, Sphere, Cone, Pyramid, Gable, Ring, Helix, ProfileSpin, Text, Mesh, Convex }
    [Serializable]
    public class BrushFaceSettings
    {
        [Min(0)] public int face;
        public Material material;
        public Color color=Color.white;
        public Vector2 tiling=Vector2.one, offset;
    }
    public enum BrushOperation { Union, Difference }
    public enum StairLayout { Linear, Radial, Meta }
    public enum BrushClip { None, Exact, CullInside, CullTouching }
    public interface IBrushShape : IVolume { Matrix4x4 Placement { get; } }

    [Serializable]
    public class ShapeCollection
    {
        public List<BrushShape> entries = new();
    }

    [Serializable]
    public class BrushShape : VolumeBase, IBrushShape
    {
        [HideInInspector] public string id = Guid.NewGuid().ToString("N");
        public bool bound = true, visible = true, locked;
        public long order; public BrushOperation operation;
        public bool metadataOnly;
        public Material material;
        public List<BrushFaceSettings> faceSettings=new();
        public List<Vector3> corners=new() { new(-1,0,-1),new(1,0,-1),new(1,0,1),new(-1,0,1),new(0,1,0) };
        public bool main = true, paintColor, paintLod;
        public Color color = Color.white;
        [Range(-1,1)] public float lod;
        public BrushClip clip;
        public Terrain.DensityFieldObject.LayerBlendMode blend = Terrain.DensityFieldObject.LayerBlendMode.Union;
        public Terrain.HeightfieldObject.LayerBlendMode heightBlend = Terrain.HeightfieldObject.LayerBlendMode.Max;
        [Min(0)] public float bevel;
        public Vector3 position, rotation, scale = Vector3.one;
        public BrushKind kind;
        [Min(0)] public float width = 2, height = 2, depth = 2;
        public Vector2 top, offset, inner = Vector2.one * .5f;
        [Min(1)] public int sides = 16;
        [Min(2)] public int latitude = 8;
        public float start, arc = 360, latitudeStart = -90, latitudeEnd = 90;
        public int direction;
        public float slopeStart, slopeEnd = 1, ridgeOffset;
        public StairLayout layout;
        public bool descending, border = true, clockwise;
        public float spring = 1, rise = 1, thickness = .2f, turns = 1, pitch, twist;
        public Vector3 axis = Vector3.up, extrusion = Vector3.forward;
        public Vector2 endScale = Vector2.one;
        public List<Vector2> profile = new() { new(0,0), new(1,0), new(1,1), new(0,1) };
        public string text = "O";
        public Font font;
        [HideInInspector] public VectorText outlines=new();
        public FontStyle style;
        public float fontSize = 1, spacing;
        public Mesh mesh;
        public bool surfaceOnly;
        public Material[] materials;
        public Matrix4x4 Placement => Matrix4x4.TRS(position, Quaternion.Euler(rotation), scale);
        [NonSerialized] public string error;
        [NonSerialized] string revision;
        [NonSerialized] List<ConvexHullPoints> hulls;
        [NonSerialized] internal List<Terrain.TerrainClipMask.Hull> solids;
        [NonSerialized] internal List<BrushFace> boundary;
        [NonSerialized] internal Matrix4x4 boundaryMatrix;
        [NonSerialized] internal bool boundaryIsHulls;

        public override IList<ConvexHullPoints> GetHulls()
        {
            string key = JsonUtility.ToJson(this);
            if (key == revision && hulls != null) return hulls;
            revision = key;
            boundary=null;
            error = null;
            hulls = new();
            solids = new();
            try
            {
                if (Placement.determinant == 0) throw new ArgumentException("Scale must be nonzero.");
                if (kind == BrushKind.Mesh) return hulls;
                if (kind is BrushKind.Sphere or BrushKind.Cylinder or BrushKind.Cone or BrushKind.Ring or BrushKind.ProfileSpin &&
                    (arc<=0 || arc>360)) throw new ArgumentException("Arc must be above 0 and at most 360 degrees.");
                if (kind==BrushKind.Sphere && (latitudeStart< -90 || latitudeEnd>90 || latitudeStart>=latitudeEnd))
                    throw new ArgumentException("Latitude must increase within -90 to 90 degrees.");
                if (kind is BrushKind.Ring or BrushKind.Helix || kind==BrushKind.Stairs && layout==StairLayout.Radial)
                    if (inner.x<0 || inner.y<0 || inner.x>=width/2 || inner.y>=depth/2)
                        throw new ArgumentException("Inner radii must be nonnegative and smaller than the outer radii.");
                if (kind==BrushKind.Arch && (rise<=0 || spring<0 || border && (thickness<=0 || thickness>=width/2 || thickness>=rise)))
                    throw new ArgumentException("Check the springline, rise and border thickness.");
                if (kind==BrushKind.ProfileSpin && axis==Vector3.zero || kind==BrushKind.ProfileExtrusion && extrusion==Vector3.zero)
                    throw new ArgumentException("Choose a nonzero sweep direction.");
                if (kind==BrushKind.ProfileSpin && profile.Exists(p=>p.x<0))
                    throw new ArgumentException("Profile X is the radius and must be nonnegative.");
                using var builder = new Terrain.TerrainClipMask();
                foreach (var points in Pieces())
                {
                    var solid = new Terrain.TerrainClipMask.Hull();
                    var hull = new ConvexHullPoints { vertices = new() };
                    foreach (var p in points)
                        if (!solid.points.Contains(p)) { solid.points.Add(p); hull.vertices.Add(Placement.MultiplyPoint3x4(p)); }
                    if (solid.points.Count < 4) continue;
                    builder.BuildHull(solid);
                    solids.Add(solid);
                    hulls.Add(hull);
                }
                if (hulls.Count == 0) throw new ArgumentException("Empty brush. Check dimensions, arc and profile.");
            }
            catch (ArgumentException e) { error = e.Message; solids.Clear(); hulls.Clear(); }
            return hulls;
        }

        // Local origin is the center of the base. Width and depth are diameters for radial shapes.
        IEnumerable<Vector3[]> Pieces()
        {
            float x = width/2, z = depth/2, h = height;
            int n = Max(kind is BrushKind.Stairs or BrushKind.ProfileExtrusion ? 1:3,sides);
            Vector3[] Block(float left,float right,float near,float far,float low,float high) =>
                new Vector3[] { new(left,low,near),new(right,low,near),new(right,low,far),new(left,low,far),
                    new(left,high,near),new(right,high,near),new(right,high,far),new(left,high,far) };
            Vector3 Polar(float t,float rx,float rz,float y)
            {
                float a = Repeat(t,360)*Deg2Rad;
                return new(rx*Cos(a),y,rz*Sin(a));
            }
            switch (kind)
            {
                case BrushKind.Convex:
                    yield return corners.ToArray();
                    yield break;
                case BrushKind.Box:
                    yield return Block(-x,x,-z,z,0,h);
                    yield break;
                case BrushKind.Wedge:
                case BrushKind.Gable:
                    bool swap = (direction & 1) != 0;
                    float a = swap ? z : x, b = swap ? x : z;
                    var roof = new List<Vector3>(Block(-a,a,-b,b,0,0));
                    foreach (float side in new[]{-b,b})
                        if (kind == BrushKind.Gable) roof.Add(new(Clamp(ridgeOffset,-a,a),h,side));
                        else
                        {
                            roof.Add(new(-a,h*slopeStart,side));
                            roof.Add(new(a,h*slopeEnd,side));
                        }
                    for (int i=0;i<roof.Count;i++) roof[i] = Quaternion.Euler(0,90*direction,0)*roof[i];
                    yield return roof.ToArray();
                    yield break;
                case BrushKind.Stairs when layout != StairLayout.Radial:
                    for (int i=0;i<n;i++)
                        yield return Block(-x,x,-z+depth*i/n,-z+depth*(i+1)/n,0,h*(descending?n-i:i+1)/n);
                    yield break;
                case BrushKind.Arch:
                    float wall = border ? thickness : x;
                    if (spring > 0)
                    {
                        yield return Block(-x,-x+wall,-z,z,0,spring);
                        yield return Block(x-wall,x,-z,z,0,spring);
                    }
                    for (int i=0;i<n;i++)
                    {
                        var sector = new List<Vector3>();
                        foreach (float v in new[]{-z,z})
                        foreach (int k in new[]{i,i+1})
                        {
                            float angle = PI*k/n;
                            sector.Add(new(x*Cos(angle),spring+rise*Sin(angle),v));
                            sector.Add(new((x-wall)*Cos(angle),spring+Max(0,rise-(border?wall:rise))*Sin(angle),v));
                        }
                        yield return sector.ToArray();
                    }
                    yield break;
                case BrushKind.Text:
                    foreach (var prism in outlines.Extrude(this)) yield return prism;
                    yield break;
                case BrushKind.ProfileSpin:
                case BrushKind.ProfileExtrusion:
                    bool spin = kind == BrushKind.ProfileSpin;
                    ValidateProfile();
                    var loop = new List<Vector3>();
                    foreach (var p in profile) loop.Add(p);
                    var triangles = new NgonFace(loop,0,0).GetTriangles();
                    if (triangles.Count != profile.Count-2) throw new ArgumentException("Use a simple closed profile without duplicate points.");
                    Vector3 Sweep(Vector3 p,float t)
                    {
                        if (spin)
                        {
                            Vector3 up = axis.normalized;
                            Vector3 right = Vector3.Cross(up,Abs(up.z)<.99f?Vector3.forward:Vector3.right).normalized;
                            return Quaternion.AngleAxis(start+arc*t,up)*right*p.x+up*(p.y+pitch*arc*t/360);
                        }
                        Vector2 q = Vector2.Scale(p,Vector2.Lerp(Vector2.one,endScale,t));
                        Vector3 local = Quaternion.AngleAxis(t*twist,Vector3.forward)*(Vector3)q+(Vector3)(offset*t);
                        return Quaternion.FromToRotation(Vector3.forward,extrusion.normalized)*local+extrusion.normalized*(depth*t);
                    }
                    foreach (var tri in triangles)
                    {
                        Vector3[] basePoints={tri.a,tri.b,tri.c};
                        // Shared edges must choose the same diagonal on adjacent sweeps.
                        Array.Sort(basePoints,(p,q)=>p.x==q.x?p.y.CompareTo(q.y):p.x.CompareTo(q.x));
                        for (int i=0;i<n;i++)
                        {
                            float u=(float)i/n,v=(float)(i+1)/n;
                            Vector3 p=Sweep(basePoints[0],u), q=Sweep(basePoints[1],u), r=Sweep(basePoints[2],u);
                            Vector3 endP=Sweep(basePoints[0],v), endQ=Sweep(basePoints[1],v), endR=Sweep(basePoints[2],v);
                            if (spin ? pitch==0 : twist==0 && endScale.x==endScale.y)
                                yield return new[]{p,q,r,endP,endQ,endR};
                            else
                            {
                                yield return new[]{p,q,r,endR};
                                yield return new[]{p,q,endQ,endR};
                                yield return new[]{p,endP,endQ,endR};
                            }
                        }
                    }
                    yield break;
                case BrushKind.Cylinder when arc == 360:
                case BrushKind.Cone when arc == 360:
                case BrushKind.Pyramid:
                    var cap = new List<Vector3>();
                    bool pyramid = kind == BrushKind.Pyramid;
                    Vector2 end = kind == BrushKind.Cylinder ? new(x,z) : pyramid ? top/2 : top;
                    for (int i=0;i<n;i++)
                    {
                        float angle = start+360f*i/n;
                        cap.Add(Polar(angle,x,z,0));
                        cap.Add(Polar(angle,end.x,end.y,h)+(pyramid?new Vector3(offset.x,0,offset.y):Vector3.zero));
                    }
                    yield return cap.ToArray();
                    yield break;
            }
            bool helix = kind == BrushKind.Helix;
            int count = helix ? Max(1,CeilToInt(turns*n)) : n;
            for (int i=0;i<count;i++)
            {
                var points = new List<Vector3>();
                foreach (int k in new[]{i,i+1})
                {
                    float t=(float)k/count;
                    float angle=start+t*(helix ? turns*360*(clockwise?-1:1) : arc);
                    if (kind == BrushKind.Sphere)
                    {
                        for (int j=0;j<=latitude;j++)
                        {
                            float lat=Lerp(latitudeStart,latitudeEnd,(float)j/latitude)*Deg2Rad;
                            float r=j==0 && latitudeStart==-90 || j==latitude && latitudeEnd==90 ? 0 : Cos(lat);
                            float y=h*(1+Sin(lat))/2;
                            points.Add(Polar(angle,x*r,z*r,y));
                            if (j==0 || j==latitude) points.Add(new(0,y,0));
                        }
                        continue;
                    }
                    float bottom=helix?h*t:0;
                    float high=helix?bottom+thickness:kind==BrushKind.Stairs?h*(descending?n-i:i+1)/n:h;
                    Vector2 hole=kind is BrushKind.Ring or BrushKind.Helix or BrushKind.Stairs ? inner : Vector2.zero;
                    points.Add(Polar(angle,hole.x,hole.y,bottom));
                    points.Add(Polar(angle,hole.x,hole.y,high));
                    points.Add(Polar(angle,x,z,bottom));
                    points.Add(kind==BrushKind.Cone ? Polar(angle,top.x,top.y,high) : Polar(angle,x,z,high));
                }
                yield return points.ToArray();
            }
        }

        void ValidateProfile()
        {
            const string message="Use at least three distinct points and a simple, non-crossing outline.";
            if (profile.Count<3) throw new ArgumentException(message);
            float Side(Vector2 a,Vector2 b,Vector2 p)=>(b.x-a.x)*(p.y-a.y)-(b.y-a.y)*(p.x-a.x);
            for (int i=0;i<profile.Count;i++)
            {
                Vector2 a=profile[i],b=profile[(i+1)%profile.Count];
                if (a==b) throw new ArgumentException(message);
                for (int j=i+2;j<profile.Count;j++)
                {
                    if (i==0 && j==profile.Count-1) continue;
                    Vector2 c=profile[j],d=profile[(j+1)%profile.Count];
                    if (Vector2.Max(Vector2.Min(a,b),Vector2.Min(c,d)).x>Vector2.Min(Vector2.Max(a,b),Vector2.Max(c,d)).x ||
                        Vector2.Max(Vector2.Min(a,b),Vector2.Min(c,d)).y>Vector2.Min(Vector2.Max(a,b),Vector2.Max(c,d)).y) continue;
                    if (Side(a,b,c)*Side(a,b,d)<=0 && Side(c,d,a)*Side(c,d,b)<=0) throw new ArgumentException(message);
                }
            }
        }
    }
}
