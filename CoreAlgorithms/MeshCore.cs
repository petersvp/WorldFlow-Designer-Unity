using System.Collections.Generic;
using System;
using UnityEngine;
using UnityEngine.Rendering;
using PiDev.VoxelCore;

namespace PiDev.WorldFlow
{
    /// <summary>Face geometry whose vertices retain their concrete data type.</summary>
    public interface IFace<TVertex> where TVertex : IVertex
    {
        int VertexCount { get; }
        TVertex GetVertex(int index);
    }

    /// <summary>Edge endpoints retain their concrete vertex data type.</summary>
    public interface IEdge<TVertex> where TVertex : IVertex
    {
        TVertex A { get; set; }
        TVertex B { get; set; }
    }

    /// <summary>A triangle owns one typed face value.</summary>
    public interface ITriangleData<TFace>
    {
        TFace Face { get; set; }
    }

    /// <summary>A triangle owns one face value and its three typed edges.</summary>
    public interface ITriangleData<TFace, TEdge> : ITriangleData<TFace>
    {
        TEdge EdgeAB { get; set; }
        TEdge EdgeBC { get; set; }
        TEdge EdgeCA { get; set; }
    }

    /// <summary>Simple serializable edge value using a concrete vertex type.</summary>
    [Serializable]
    public struct Edge<TVertex> : IEdge<TVertex> where TVertex : IVertex
    {
        public TVertex a, b;

        public Edge(TVertex a, TVertex b)
        {
            this.a = a;
            this.b = b;
        }

        public TVertex A { get => a; set => a = value; }
        public TVertex B { get => b; set => b = value; }
    }

    /// <summary>Polygonal faces can emit caller-selected triangle face types.</summary>
    public interface IPolygon<TVertex, TTriangle> : IFace<TVertex>
        where TVertex : IVertex
    {
        void GetTriangles(List<TTriangle> output);
    }

    /// <summary>A triangle is a polygonal face with three typed vertices.</summary>
    public interface ITriangle<TVertex, TSelf> : IPolygon<TVertex, TSelf>
        where TVertex : IVertex
        where TSelf : ITriangle<TVertex, TSelf>
    {
        TVertex A { get; set; }
        TVertex B { get; set; }
        TVertex C { get; set; }
    }

    /// <summary>A typed triangle that owns face data and participates as a polygon.</summary>
    public interface ITriangle<TVertex, TFace, TSelf> : ITriangleData<TFace>, IPolygon<TVertex, TSelf>
        where TVertex : IVertex
        where TSelf : ITriangle<TVertex, TFace, TSelf>
    {
        TVertex A { get; set; }
        TVertex B { get; set; }
        TVertex C { get; set; }
    }

    /// <summary>A typed triangle that owns face and edge data and participates as a polygon.</summary>
    public interface ITriangle<TVertex, TFace, TEdge, TSelf> : ITriangleData<TFace, TEdge>, IPolygon<TVertex, TSelf>
        where TVertex : IVertex
        where TSelf : ITriangle<TVertex, TFace, TEdge, TSelf>
    {
        TVertex A { get; set; }
        TVertex B { get; set; }
        TVertex C { get; set; }
    }

    /// <summary>Generic polygon collection without an indexed vertex store.</summary>
    [Serializable]
    public class PolygonMesh<TPolygon>
    {
        public List<TPolygon> polygons = new List<TPolygon>();
    }

    /// <summary>Polygon records with their owned typed vertices.</summary>
    [Serializable]
    public class PolygonMesh<TPolygon, TVertex>
        where TVertex : IVertex
        where TPolygon : IFace<TVertex>
    {
        [Serializable]
        public struct Polygon
        {
            public TPolygon geometry;
            public List<TVertex> vertices;
        }

        public List<Polygon> polygons = new List<Polygon>();
    }

    /// <summary>Polygon records with their owned vertices and face value.</summary>
    [Serializable]
    public class PolygonMesh<TPolygon, TVertex, TFace>
        where TVertex : IVertex
        where TPolygon : IPolygon<TVertex, TFace>
    {
        [Serializable]
        public struct Polygon
        {
            public TPolygon geometry;
            public List<TVertex> vertices;
            public TFace face;
        }

        public List<Polygon> polygons = new List<Polygon>();
    }

    /// <summary>Cache-local polygon records stored in parallel buffers.</summary>
    [Serializable]
    public class PolygonMeshCL<TPolygon>
    {
        public List<TPolygon> polygons = new List<TPolygon>();
    }

    /// <summary>Cache-local polygon and vertex buffers with per-polygon vertex ranges.</summary>
    [Serializable]
    public class PolygonMeshCL<TPolygon, TVertex>
        where TVertex : IVertex
    {
        [Serializable]
        public struct PolygonRange
        {
            public int vertexStart;
            public int vertexCount;
        }

        public List<TPolygon> polygons = new List<TPolygon>();
        public List<TVertex> vertices = new List<TVertex>();
        public List<PolygonRange> polygonRanges = new List<PolygonRange>();
    }

    /// <summary>Cache-local polygon, vertex, and face buffers aligned by polygon index.</summary>
    [Serializable]
    public class PolygonMeshCL<TPolygon, TVertex, TFace>
        where TVertex : IVertex
    {
        [Serializable]
        public struct PolygonRange
        {
            public int vertexStart;
            public int vertexCount;
        }

        public List<TPolygon> polygons = new List<TPolygon>();
        public List<TVertex> vertices = new List<TVertex>();
        public List<PolygonRange> polygonRanges = new List<PolygonRange>();
        public List<TFace> faces = new List<TFace>();
    }

    /// <summary>Triangle collection storing caller-defined triangle records directly.</summary>
    [Serializable]
    public class TriangleMesh<TTriangle>
    {
        public List<TTriangle> triangles = new List<TTriangle>();
    }

    /// <summary>Triangle records with their owned face values.</summary>
    [Serializable]
    public class TriangleMesh<TTriangle, TFace>
    {
        [Serializable]
        public struct Triangle
        {
            public TTriangle geometry;
            public TFace face;
        }

        public List<Triangle> triangles = new List<Triangle>();
    }

    /// <summary>Triangle records with their owned face and edge values.</summary>
    [Serializable]
    public class TriangleMesh<TTriangle, TFace, TEdge>
    {
        [Serializable]
        public struct Triangle
        {
            public TTriangle geometry;
            public TFace face;
            public TEdge edgeAB;
            public TEdge edgeBC;
            public TEdge edgeCA;
        }

        public List<Triangle> triangles = new List<Triangle>();
    }

    /// <summary>Cache-local triangle records in a contiguous triangle buffer.</summary>
    [Serializable]
    public class TriangleMeshCL<TTriangle>
    {
        public List<TTriangle> triangles = new List<TTriangle>();
    }

    /// <summary>Cache-local triangle and face buffers aligned by triangle index.</summary>
    [Serializable]
    public class TriangleMeshCL<TTriangle, TFace>
    {
        public List<TTriangle> triangles = new List<TTriangle>();
        public List<TFace> faces = new List<TFace>();
    }

    /// <summary>Cache-local triangle, face, and edge buffers; each triangle has three consecutive edges.</summary>
    [Serializable]
    public class TriangleMeshCL<TTriangle, TFace, TEdge>
    {
        public List<TTriangle> triangles = new List<TTriangle>();
        public List<TFace> faces = new List<TFace>();
        public List<TEdge> edges = new List<TEdge>();
    }

    /// <summary>Non-indexed triangle soup grouped into typed three-vertex records.</summary>
    [Serializable]
    public class TriangleMeshV<TVertex>
    {
        [Serializable]
        public struct Triangle
        {
            public TVertex a;
            public TVertex b;
            public TVertex c;
        }

        public List<Triangle> triangles = new List<Triangle>();
    }

    /// <summary>Non-indexed triangle records with their owned face values.</summary>
    [Serializable]
    public class TriangleMeshV<TVertex, TFace>
    {
        [Serializable]
        public struct Triangle
        {
            public TVertex a;
            public TVertex b;
            public TVertex c;
            public TFace face;
        }

        public List<Triangle> triangles = new List<Triangle>();
    }

    /// <summary>Non-indexed triangle records with their owned face and edge values.</summary>
    [Serializable]
    public class TriangleMeshV<TVertex, TFace, TEdge>
    {
        [Serializable]
        public struct Triangle
        {
            public TVertex a;
            public TVertex b;
            public TVertex c;
            public TFace face;
            public TEdge edgeAB;
            public TEdge edgeBC;
            public TEdge edgeCA;
            [NonSerialized] public bool isManuallyAssigned;
        }

        public List<Triangle> triangles = new List<Triangle>();
    }

    /// <summary>Cache-local triangle soup with three consecutive vertices per triangle.</summary>
    [Serializable]
    public class TriangleMeshVCL<TVertex>
    {
        public List<TVertex> vertices = new List<TVertex>();
    }

    /// <summary>Cache-local triangle soup; faces align with triangles, each using three vertices.</summary>
    [Serializable]
    public class TriangleMeshVCL<TVertex, TFace>
    {
        public List<TVertex> vertices = new List<TVertex>();
        public List<TFace> faces = new List<TFace>();
    }

    /// <summary>Cache-local triangle soup; each triangle has three vertices, one face, and three edges.</summary>
    [Serializable]
    public class TriangleMeshVCL<TVertex, TFace, TEdge>
    {
        public List<TVertex> vertices = new List<TVertex>();
        public List<TFace> faces = new List<TFace>();
        public List<TEdge> edges = new List<TEdge>();
    }

    /// <summary>Submesh run in an indexed triangle buffer, mapped to a material ID.</summary>
    [Serializable]
    public struct IndexedSubmeshRange
    {
        public int indexStart;
        public int indexCount;
        public int materialId;

        public IndexedSubmeshRange(int indexStart, int indexCount, int materialId)
        {
            this.indexStart = indexStart;
            this.indexCount = indexCount;
            this.materialId = materialId;
        }
    }

    /// <summary>Typed vertex and flat index buffers ready for Unity mesh construction.</summary>
    [Serializable]
    public class IndexedMesh<TVertex> where TVertex : IVertex
    {
        public List<TVertex> vertices = new List<TVertex>();
        public List<int> indices = new List<int>();
        public List<IndexedSubmeshRange> submeshes = new List<IndexedSubmeshRange>();

        public int AppendVertex(TVertex vertex)
        {
            int index = vertices.Count;
            vertices.Add(vertex);
            return index;
        }

        public bool AppendTriangle(int a, int b, int c)
        {
            if (a == b || b == c || c == a ||
                (uint)a >= vertices.Count || (uint)b >= vertices.Count || (uint)c >= vertices.Count)
                return false;
            indices.Add(a);
            indices.Add(b);
            indices.Add(c);
            return true;
        }

        public bool AppendSubmeshRange(int indexStart, int indexCount, int materialId)
        {
            if (indexStart < 0 || indexStart % 3 != 0 || indexCount < 0 || indexCount % 3 != 0 ||
                indexCount > indices.Count || indexStart > indices.Count - indexCount)
                return false;
            submeshes.Add(new IndexedSubmeshRange(indexStart, indexCount, materialId));
            return true;
        }
    }

    /// <summary>Polygon boundary data that can be enumerated as triangles.</summary>
    public interface IPolygon
    {
        int VertexCount { get; }
        IList<TriangleFace> GetTriangles();
    }

    /// <summary>Common code-facing view of a vertex's Unity mesh attributes.</summary>
    public interface IVertex
    {
        Vector3 Position { get; set; }
        Vector3 Normal { get => Vector3.up; set { } }
        Vector4 Tangent { get => new Vector4(1f, 0f, 0f, 1f); set { } }
        Color Color { get => Color.white; set { } }
        Vector4 UV0 { get => Vector4.zero; set { } }
        Vector4 UV1 { get => Vector4.zero; set { } }
        Vector4 UV2 { get => Vector4.zero; set { } }
        Vector4 UV3 { get => Vector4.zero; set { } }
        Vector4 UV4 { get => Vector4.zero; set { } }
        Vector4 UV5 { get => Vector4.zero; set { } }
        Vector4 UV6 { get => Vector4.zero; set { } }
        Vector4 UV7 { get => Vector4.zero; set { } }
        uint AttributeMask
        {
            get => (uint)(VertexAttributeMask.Normal | VertexAttributeMask.Tangent | VertexAttributeMask.Color);
            set { }
        }
        uint UVDimensions { get => 0u; set { } }

        Vector4 GetUV(int channel)
        {
            switch (channel)
            {
                case 0: return UV0;
                case 1: return UV1;
                case 2: return UV2;
                case 3: return UV3;
                case 4: return UV4;
                case 5: return UV5;
                case 6: return UV6;
                case 7: return UV7;
                default: throw new ArgumentOutOfRangeException(nameof(channel));
            }
        }

        void SetUV(int channel, Vector4 value, int dimension)
        {
            if (channel < 0 || channel > 7) throw new ArgumentOutOfRangeException(nameof(channel));
            if (dimension < 1 || dimension > 4) throw new ArgumentOutOfRangeException(nameof(dimension));
            switch (channel)
            {
                case 0: UV0 = value; break;
                case 1: UV1 = value; break;
                case 2: UV2 = value; break;
                case 3: UV3 = value; break;
                case 4: UV4 = value; break;
                case 5: UV5 = value; break;
                case 6: UV6 = value; break;
                case 7: UV7 = value; break;
            }
        }

        int GetUVDimension(int channel)
        {
            if (channel < 0 || channel > 7) throw new ArgumentOutOfRangeException(nameof(channel));
            return (int)((UVDimensions >> (channel * 3)) & 7u);
        }

        void SetDefaults() => SetDefaults(Vector3.zero);

        /// <summary>Assigns conventional defaults for a new Unity mesh vertex.</summary>
        void SetDefaults(Vector3 position)
        {
            Position = position;
            Normal = Vector3.up;
            Tangent = new Vector4(1f, 0f, 0f, 1f);
            Color = UnityEngine.Color.white;
            AttributeMask = (uint)(VertexAttributeMask.Normal | VertexAttributeMask.Tangent | VertexAttributeMask.Color);
            UVDimensions = 0;
        }
    }

    /// <summary>Presence bits for optional Unity vertex streams in MeshVertex.</summary>
    [Flags]
    public enum VertexAttributeMask : uint
    {
        None = 0,
        Normal = 1u << 0,
        Tangent = 1u << 1,
        Color = 1u << 2,
        UV0 = 1u << 8,
        UV1 = 1u << 9,
        UV2 = 1u << 10,
        UV3 = 1u << 11,
        UV4 = 1u << 12,
        UV5 = 1u << 13,
        UV6 = 1u << 14,
        UV7 = 1u << 15
    }

    /// <summary>Blittable, serializable standard vertex streams for Unity mesh data.</summary>
    [Serializable]
    public struct MeshVertex : IVertex
    {
        public Vector3 position;
        public Vector3 normal;
        public Vector4 tangent;
        public Color color;
        public Vector4 uv0, uv1, uv2, uv3, uv4, uv5, uv6, uv7;
        public uint attributeMask;
        // Three bits per channel encode UV dimension: 0 means absent, 1..4 are the channel dimensions.
        public uint uvDimensions;

        public MeshVertex(Vector3 position)
        {
            this = default;
            this.position = position;
            normal = Vector3.up;
            tangent = new Vector4(1f, 0f, 0f, 1f);
            color = Color.white;
            attributeMask = (uint)(VertexAttributeMask.Normal | VertexAttributeMask.Tangent | VertexAttributeMask.Color);
        }

        public MeshVertex(Vector3 position, Vector3 normal, Vector3 color, Vector2 uv)
        {
            this = default;
            this.position = position;
            this.normal = normal;
            this.color = new Color(color.x, color.y, color.z, 1f);
            uv0 = new Vector4(uv.x, uv.y, 0f, 0f);
            attributeMask = (uint)(VertexAttributeMask.Normal | VertexAttributeMask.Color | VertexAttributeMask.UV0);
            SetUVDimension(0, 2);
        }

        public Vector3 Position { get => position; set => position = value; }
        public float x { get => position.x; set => position.x = value; }
        public float y { get => position.y; set => position.y = value; }
        public float z { get => position.z; set => position.z = value; }
        public Vector3 Normal
        {
            get => normal;
            set { normal = value; attributeMask |= (uint)VertexAttributeMask.Normal; }
        }
        public Vector4 Tangent
        {
            get => tangent;
            set { tangent = value; attributeMask |= (uint)VertexAttributeMask.Tangent; }
        }
        public Color Color
        {
            get => color;
            set { color = value; attributeMask |= (uint)VertexAttributeMask.Color; }
        }
        public Vector4 UV0 { get => uv0; set => SetUV(0, value, 4); }
        public Vector4 UV1 { get => uv1; set => SetUV(1, value, 4); }
        public Vector4 UV2 { get => uv2; set => SetUV(2, value, 4); }
        public Vector4 UV3 { get => uv3; set => SetUV(3, value, 4); }
        public Vector4 UV4 { get => uv4; set => SetUV(4, value, 4); }
        public Vector4 UV5 { get => uv5; set => SetUV(5, value, 4); }
        public Vector4 UV6 { get => uv6; set => SetUV(6, value, 4); }
        public Vector4 UV7 { get => uv7; set => SetUV(7, value, 4); }
        public uint AttributeMask { get => attributeMask; set => attributeMask = value; }
        public uint UVDimensions { get => uvDimensions; set => uvDimensions = value; }

        public Vector4 GetUV(int channel)
        {
            switch (channel)
            {
                case 0: return uv0;
                case 1: return uv1;
                case 2: return uv2;
                case 3: return uv3;
                case 4: return uv4;
                case 5: return uv5;
                case 6: return uv6;
                case 7: return uv7;
                default: throw new ArgumentOutOfRangeException(nameof(channel));
            }
        }

        public void SetUV(int channel, Vector4 value, int dimension)
        {
            if (channel < 0 || channel > 7) throw new ArgumentOutOfRangeException(nameof(channel));
            if (dimension < 1 || dimension > 4) throw new ArgumentOutOfRangeException(nameof(dimension));
            switch (channel)
            {
                case 0: uv0 = value; break;
                case 1: uv1 = value; break;
                case 2: uv2 = value; break;
                case 3: uv3 = value; break;
                case 4: uv4 = value; break;
                case 5: uv5 = value; break;
                case 6: uv6 = value; break;
                case 7: uv7 = value; break;
            }
            attributeMask |= (uint)VertexAttributeMask.UV0 << channel;
            SetUVDimension(channel, dimension);
        }

        public int GetUVDimension(int channel)
        {
            if (channel < 0 || channel > 7) throw new ArgumentOutOfRangeException(nameof(channel));
            return (int)((uvDimensions >> (channel * 3)) & 7u);
        }

        private void SetUVDimension(int channel, int dimension)
        {
            uint shift = (uint)(channel * 3);
            uvDimensions = (uvDimensions & ~(7u << (int)shift)) | ((uint)dimension << (int)shift);
        }

        public static implicit operator MeshVertex(Vector3 position) => new MeshVertex(position);
        public static implicit operator Vector3(MeshVertex vertex) => vertex.position;
        public static Vector3 operator +(MeshVertex a, MeshVertex b) => a.position + b.position;
        public static Vector3 operator -(MeshVertex a, MeshVertex b) => a.position - b.position;
        public static Vector3 operator +(MeshVertex a, Vector3 b) => a.position + b;
        public static Vector3 operator +(Vector3 a, MeshVertex b) => a + b.position;
        public static Vector3 operator -(MeshVertex a, Vector3 b) => a.position - b;
        public static Vector3 operator -(Vector3 a, MeshVertex b) => a - b.position;
        public static Vector3 operator *(MeshVertex vertex, float scale) => vertex.position * scale;
        public static Vector3 operator *(float scale, MeshVertex vertex) => vertex.position * scale;
    }

    /// <summary>Provides convex-hull point data to WorldFlow volume consumers such as terrain clippers.</summary>
    public interface IVolume
    {
        IList<ConvexHullPoints> GetHulls();
    }

    /// <summary>Base class for serializable volume representations that expose convex hull point data to consumers.</summary>
    /// <remarks>
    /// Volume data has no transform of its own. Hull vertices use the local coordinate space of the
    /// GameObject whose component owns the data. Consumers apply that GameObject's full parent transform
    /// chain when converting the points into another coordinate space. Managed-reference serialization can
    /// be considered when WorldFlow begins storing polymorphic volume representations in serialized fields.
    /// </remarks>
    [Serializable]
    public abstract class VolumeBase : IVolume
    {
        public abstract IList<ConvexHullPoints> GetHulls();
    }

    /// <summary>Basic serializable volume represented as a decomposition into convex point hulls.</summary>
    /// <remarks>
    /// Use this representation for simple volume cutters and inside/outside clipping tools. When held by a
    /// Volume component on a child GameObject beneath a CanvasLayer, its points are local to that GameObject.
    /// </remarks>
    [Serializable]
    public class BasicPointsVolume : VolumeBase
    {
        [Tooltip("Convex hull decomposition of this volume. Each entry stores the vertices of one convex hull.")]
        public ConvexHullPoints[] hulls;
        public override IList<ConvexHullPoints> GetHulls() => hulls;
    }

    /// <summary>Convex hull data represented as a set of vertices.</summary>
    [Serializable]
    public class ConvexHullPoints
    {
        [Tooltip("Vertices defining this convex hull in the owning volume source's local coordinate space.")]
        public List<MeshVertex> vertices;
    }

    /// <summary>Convex hull data represented as a set of bounding half-space planes (H-rep).</summary>
    public class ConvexHullPlanes
    {
        // Outward-facing normal + distance from origin (dot(normal, p) <= distance is inside)
        public List<Vector4> planes; // xyz = normal, w = distance
        // must be IPlane
    }

    /// <summary>Material and color associated with a stored cell.</summary>
    public struct CellData
    {
        public uint color, material;
    }

    /// <summary>Axis-aligned exposed face of a stored cell.</summary>
    public struct FaceData
    {
        public int x, y, z, axis, sign;
        public uint color, material;
    }

    /// <summary>Surface types incident on an edge.</summary>
    public struct EdgeData
    {
        public int faceCount;
        public bool top, bottom, sideAbove, sideBelow;
        public bool materialSeam, colorSeam;
        public uint material, color;
        public int wallMask;
    }

    /// <summary>Quad face and the metadata needed to construct its mesh vertices.</summary>
    [Serializable]
    public struct Face : IPolygon
    {
        public MeshVertex a, b, c, d;
        public uint color, material;
        public int submeshIndex;

        public Face(Vector3 a, Vector3 b, Vector3 c, Vector3 d, uint color, uint material)
            : this(new MeshVertex(a), new MeshVertex(b), new MeshVertex(c), new MeshVertex(d), color, material, 0)
        {
        }

        public Face(MeshVertex a, MeshVertex b, MeshVertex c, MeshVertex d, uint color, uint material,
            int submeshIndex = 0)
        {
            this.a = a;
            this.b = b;
            this.c = c;
            this.d = d;
            this.color = color;
            this.material = material;
            this.submeshIndex = submeshIndex;
        }

        public int VertexCount => 4;

        public IList<TriangleFace> GetTriangles() => new[]
        {
            new TriangleFace(a, b, c, color, material, submeshIndex),
            new TriangleFace(a, c, d, color, material, submeshIndex)
        };
    }

    /// <summary>Triangle face produced where a modifier cannot preserve a quad.</summary>
    [System.Serializable]
    public class TriangleFace : IPolygon
    {
        public MeshVertex a, b, c;
        public uint color, material;
        public int submeshIndex;

        public TriangleFace(Vector3 a, Vector3 b, Vector3 c, uint color, uint material)
            : this(new MeshVertex(a), new MeshVertex(b), new MeshVertex(c), color, material, 0)
        {
        }

        public TriangleFace(MeshVertex a, MeshVertex b, MeshVertex c, uint color, uint material,
            int submeshIndex = 0)
        {
            this.a = a;
            this.b = b;
            this.c = c;
            this.color = color;
            this.material = material;
            this.submeshIndex = submeshIndex;
        }

        public int VertexCount => 3;

        public IList<TriangleFace> GetTriangles() => new[] { this };
    }

    /// <summary>Triangle geometry stored directly as a list of triangle faces.</summary>
    [System.Serializable]
    public class TriangleMesh
    {
        public List<TriangleFace> triangles = new List<TriangleFace>();
    }

    /// <summary>Planar polygon retaining its boundary until a render mesh is built.</summary>
    [Serializable]
    public struct NgonFace : IPolygon
    {
        public List<MeshVertex> points;
        public uint color, material;
        public int submeshIndex;

        public NgonFace(IList<MeshVertex> points, uint color, uint material, int submeshIndex = 0)
        {
            this.points = points == null ? null : points as List<MeshVertex> ?? new List<MeshVertex>(points);
            this.color = color;
            this.material = material;
            this.submeshIndex = submeshIndex;
        }

        public NgonFace(IList<Vector3> points, uint color, uint material, int submeshIndex = 0)
        {
            this.points = points == null ? null : new List<MeshVertex>(points.Count);
            if (points != null)
                foreach (Vector3 point in points) this.points.Add(new MeshVertex(point));
            this.color = color;
            this.material = material;
            this.submeshIndex = submeshIndex;
        }

        public int VertexCount => points == null ? 0 : points.Count;

        public IList<TriangleFace> GetTriangles()
        {
            var triangles = new List<TriangleFace>();
            foreach (var triangle in Triangulate())
                triangles.Add(triangle);
            return triangles;
        }

        /// <summary>Triangulates a concave planar polygon without changing its stored outline.</summary>
        public IEnumerable<TriangleFace> Triangulate()
        {
            if (points == null || points.Count < 3) yield break;
            var remaining = new List<int>(points.Count);
            for (int i = 0; i < points.Count; i++)
                if (remaining.Count == 0 ||
                    (points[i] - points[remaining[remaining.Count - 1]]).sqrMagnitude > 1e-20f)
                    remaining.Add(i);
            if (remaining.Count > 1 &&
                (points[remaining[0]] - points[remaining[remaining.Count - 1]]).sqrMagnitude < 1e-20f)
                remaining.RemoveAt(remaining.Count - 1);
            if (remaining.Count < 3) yield break;

            Vector3 normal = Vector3.zero;
            for (int i = 0; i < remaining.Count; i++)
                normal += Vector3.Cross((Vector3)points[remaining[i]], (Vector3)points[remaining[(i + 1) % remaining.Count]]);
            if (normal.sqrMagnitude < 1e-20f) yield break;
            while (remaining.Count > 3)
            {
                bool found = false;
                for (int i = 0; i < remaining.Count; i++)
                {
                    int previous = remaining[(i + remaining.Count - 1) % remaining.Count];
                    int current = remaining[i];
                    int next = remaining[(i + 1) % remaining.Count];
                    MeshVertex a = points[previous], b = points[current], c = points[next];
                    if (Vector3.Dot(Vector3.Cross(b - a, c - b), normal) <= 1e-16f)
                        continue;

                    bool occupied = false;
                    foreach (int other in remaining)
                    {
                        if (other == previous || other == current || other == next) continue;
                        MeshVertex p = points[other];
                        if (Vector3.Dot(Vector3.Cross(b - a, p - a), normal) >= -1e-16f &&
                            Vector3.Dot(Vector3.Cross(c - b, p - b), normal) >= -1e-16f &&
                            Vector3.Dot(Vector3.Cross(a - c, p - c), normal) >= -1e-16f)
                        {
                            occupied = true;
                            break;
                        }
                    }
                    if (occupied) continue;
                    yield return new TriangleFace(a, b, c, color, material, submeshIndex);
                    remaining.RemoveAt(i);
                    found = true;
                    break;
                }
                if (!found)
                {
                    for (int i = 0; i < remaining.Count; i++)
                    {
                        MeshVertex a = points[remaining[(i + remaining.Count - 1) % remaining.Count]];
                        MeshVertex b = points[remaining[i]];
                        MeshVertex c = points[remaining[(i + 1) % remaining.Count]];
                        if (Vector3.Cross(b - a, c - b).sqrMagnitude > 1e-20f) continue;
                        remaining.RemoveAt(i);
                        found = true;
                        break;
                    }
                    if (!found) yield break;
                }
            }
            if (remaining.Count == 3)
                yield return new TriangleFace(points[remaining[0]], points[remaining[1]],
                    points[remaining[2]], color, material, submeshIndex);
        }
    }

    /// <summary>Intersection helpers for the triangle geometry used throughout MeshCore.</summary>
    public static class MeshCoreGeometry
    {
        public static bool RayIntersectsTriangle(Ray ray, Vector3 a, Vector3 b, Vector3 c, CullMode cullMode,
            out float distance)
        {
            const float epsilon = 0.000001f;
            Vector3 edgeAB = b - a;
            Vector3 edgeAC = c - a;
            Vector3 cross = Vector3.Cross(ray.direction, edgeAC);
            float determinant = Vector3.Dot(edgeAB, cross);
            bool culled = cullMode == CullMode.Back
                ? determinant <= epsilon
                : cullMode == CullMode.Front ? determinant >= -epsilon : Mathf.Abs(determinant) < epsilon;
            if (culled)
            {
                distance = 0f;
                return false;
            }

            float inverseDeterminant = 1f / determinant;
            Vector3 fromA = ray.origin - a;
            float u = Vector3.Dot(fromA, cross) * inverseDeterminant;
            if (u < 0f || u > 1f)
            {
                distance = 0f;
                return false;
            }

            Vector3 crossFromA = Vector3.Cross(fromA, edgeAB);
            float v = Vector3.Dot(ray.direction, crossFromA) * inverseDeterminant;
            if (v < 0f || u + v > 1f)
            {
                distance = 0f;
                return false;
            }

            distance = Vector3.Dot(edgeAC, crossFromA) * inverseDeterminant;
            return distance >= 0f;
        }
    }

    /// <summary>Maps geometry between axis-aligned bounds using center and extent coordinates.</summary>
    public static class BoundsMath
    {
        public static TVertex RemapBounds<TVertex>(TVertex vertex, Bounds source, Bounds destination)
            where TVertex : struct, IVertex
        {
            Vector3 sourceExtents = source.extents;
            Vector3 destinationExtents = destination.extents;
            Vector3 scale = new Vector3(
                sourceExtents.x == 0f ? 0f : destinationExtents.x / sourceExtents.x,
                sourceExtents.y == 0f ? 0f : destinationExtents.y / sourceExtents.y,
                sourceExtents.z == 0f ? 0f : destinationExtents.z / sourceExtents.z);
            vertex.Position = RemapBounds(vertex.Position, source, destination);

            if ((vertex.AttributeMask & (uint)VertexAttributeMask.Normal) != 0)
            {
                Vector3 normal = new Vector3(
                    scale.x == 0f ? 0f : vertex.Normal.x / scale.x,
                    scale.y == 0f ? 0f : vertex.Normal.y / scale.y,
                    scale.z == 0f ? 0f : vertex.Normal.z / scale.z);
                vertex.Normal = normal.sqrMagnitude > 0f ? normal.normalized : Vector3.zero;
            }

            if ((vertex.AttributeMask & (uint)VertexAttributeMask.Tangent) != 0)
            {
                Vector4 sourceTangent = vertex.Tangent;
                Vector3 tangent = Vector3.Scale(
                    new Vector3(sourceTangent.x, sourceTangent.y, sourceTangent.z), scale);
                tangent = tangent.sqrMagnitude > 0f ? tangent.normalized : Vector3.zero;
                float determinant = scale.x * scale.y * scale.z;
                vertex.Tangent = new Vector4(tangent.x, tangent.y, tangent.z,
                    determinant < 0f ? -sourceTangent.w : sourceTangent.w);
            }

            return vertex;
        }

        public static Vector3 RemapBounds(Vector3 point, Bounds source, Bounds destination)
        {
            Vector3 sourceExtents = source.extents;
            Vector3 destinationExtents = destination.extents;
            Vector3 offset = point - source.center;
            return new Vector3(
                RemapAxis(offset.x, sourceExtents.x, destination.center.x, destinationExtents.x),
                RemapAxis(offset.y, sourceExtents.y, destination.center.y, destinationExtents.y),
                RemapAxis(offset.z, sourceExtents.z, destination.center.z, destinationExtents.z));
        }

        private static float RemapAxis(float offset, float sourceExtent, float destinationCenter,
            float destinationExtent)
        {
            return sourceExtent == 0f
                ? destinationCenter
                : offset * (destinationExtent / sourceExtent) + destinationCenter;
        }
    }

    /// <summary>Boundary edge between two mesh positions.</summary>
    [Serializable]
    public struct Edge
    {
        public MeshVertex a, b;

        public Edge(Vector3 a, Vector3 b)
            : this(new MeshVertex(a), new MeshVertex(b))
        {
        }

        public Edge(MeshVertex a, MeshVertex b)
        {
            this.a = a;
            this.b = b;
        }
    }

    /// <summary>Thread-friendly indexed mesh data used by WorldFlow's meshing pipeline.</summary>
    [System.Serializable]
    public class IndexedMesh
    {
        public List<MeshVertex> vertices = new List<MeshVertex>();
        public List<Vector3Int> triangles = new List<Vector3Int>();
        public List<int> triangleGroups = new List<int>();

        public int AppendVertex(MeshVertex vertex)
        {
            int index = vertices.Count;
            vertices.Add(vertex);
            return index;
        }

        public int AppendVertex(Vector3 position, Vector3 normal, Vector3 color, Vector2 uv) =>
            AppendVertex(new MeshVertex(position, normal, color, uv));

        public bool AppendTriangle(int a, int b, int c, int group)
        {
            if (a == b || b == c || c == a ||
                (uint)a >= vertices.Count || (uint)b >= vertices.Count || (uint)c >= vertices.Count)
                return false;
            triangles.Add(new Vector3Int(a, b, c));
            triangleGroups.Add(group);
            return true;
        }

        public void SetVertexNormal(int index, Vector3 normal)
        {
            MeshVertex vertex = vertices[index];
            vertex.Normal = normal;
            vertices[index] = vertex;
        }
    }

    /// <summary>Selects density normals or a separate normal for each terrain triangle.</summary>
    public enum TerrainShading
    {
        Smooth,
        Flat
    }

}
