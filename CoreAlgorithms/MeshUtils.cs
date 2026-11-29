using System;
using System.Collections.Generic;
using TileVox.Meshing;
using UnityEngine;
using UnityEngine.Rendering;
using WorldFlow;

namespace WorldFlow
{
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
    public struct Face
    {
        public Vector3 a, b, c, d;
        public uint color, material;

        public Face(Vector3 a, Vector3 b, Vector3 c, Vector3 d, uint color, uint material)
        {
            this.a = a;
            this.b = b;
            this.c = c;
            this.d = d;
            this.color = color;
            this.material = material;
        }
    }

    /// <summary>Triangle face produced where a modifier cannot preserve a quad.</summary>
    public struct TriangleFace
    {
        public Vector3 a, b, c;
        public uint color, material;

        public TriangleFace(Vector3 a, Vector3 b, Vector3 c, uint color, uint material)
        {
            this.a = a;
            this.b = b;
            this.c = c;
            this.color = color;
            this.material = material;
        }
    }

    /// <summary>Planar polygon retaining its boundary until a render mesh is built.</summary>
    public struct NgonFace
    {
        public IList<Vector3> points;
        public uint color, material;

        public NgonFace(IList<Vector3> points, uint color, uint material)
        {
            this.points = points;
            this.color = color;
            this.material = material;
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
                normal += Vector3.Cross(points[remaining[i]], points[remaining[(i + 1) % remaining.Count]]);
            if (normal.sqrMagnitude < 1e-20f) yield break;
            while (remaining.Count > 3)
            {
                bool found = false;
                for (int i = 0; i < remaining.Count; i++)
                {
                    int previous = remaining[(i + remaining.Count - 1) % remaining.Count];
                    int current = remaining[i];
                    int next = remaining[(i + 1) % remaining.Count];
                    Vector3 a = points[previous], b = points[current], c = points[next];
                    if (Vector3.Dot(Vector3.Cross(b - a, c - b), normal) <= 1e-16f)
                        continue;

                    bool occupied = false;
                    foreach (int other in remaining)
                    {
                        if (other == previous || other == current || other == next) continue;
                        Vector3 p = points[other];
                        if (Vector3.Dot(Vector3.Cross(b - a, p - a), normal) >= -1e-16f &&
                            Vector3.Dot(Vector3.Cross(c - b, p - b), normal) >= -1e-16f &&
                            Vector3.Dot(Vector3.Cross(a - c, p - c), normal) >= -1e-16f)
                        {
                            occupied = true;
                            break;
                        }
                    }
                    if (occupied) continue;
                    yield return new TriangleFace(a, b, c, color, material);
                    remaining.RemoveAt(i);
                    found = true;
                    break;
                }
                if (!found)
                {
                    for (int i = 0; i < remaining.Count; i++)
                    {
                        Vector3 a = points[remaining[(i + remaining.Count - 1) % remaining.Count]];
                        Vector3 b = points[remaining[i]];
                        Vector3 c = points[remaining[(i + 1) % remaining.Count]];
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
                    points[remaining[2]], color, material);
        }
    }

    /// <summary>Boundary edge between two mesh positions.</summary>
    public struct Edge
    {
        public Vector3 a, b;

        public Edge(Vector3 a, Vector3 b)
        {
            this.a = a;
            this.b = b;
        }
    }

    /// <summary>Thread-friendly indexed mesh data used by WorldFlow's meshing pipeline.</summary>
    public class IndexedMesh
    {
        public readonly List<Vector3> vertices = new List<Vector3>();
        public readonly List<Vector3> normals = new List<Vector3>();
        public readonly List<Vector3> colors = new List<Vector3>();
        public readonly List<Vector2> uvs = new List<Vector2>();
        public readonly List<Vector3Int> triangles = new List<Vector3Int>();
        public readonly List<int> triangleGroups = new List<int>();

        public int AppendVertex(Vector3 position, Vector3 normal, Vector3 color, Vector2 uv)
        {
            int index = vertices.Count;
            vertices.Add(position);
            normals.Add(normal);
            colors.Add(color);
            uvs.Add(uv);
            return index;
        }

        public bool AppendTriangle(int a, int b, int c, int group)
        {
            if (a == b || b == c || c == a ||
                (uint)a >= vertices.Count || (uint)b >= vertices.Count || (uint)c >= vertices.Count)
                return false;
            triangles.Add(new Vector3Int(a, b, c));
            triangleGroups.Add(group);
            return true;
        }

        public void SetVertexNormal(int index, Vector3 normal) => normals[index] = normal;
    }

    /// <summary>Selects density normals or a separate normal for each terrain triangle.</summary>
    public enum TerrainShading
    {
        Smooth,
        Flat
    }

    /// <summary>Converts TileVox mesher output into Unity meshes.</summary>
    public static class MeshUtils
    {
        /// <summary>Converts block faces into a Unity triangle mesh.</summary>
        public static Mesh ToUnityMesh(StructureMesherResult3D result) => ToUnityTriangleMesh(result, out _);

        /// <summary>Converts block faces and returns material IDs in submesh order.</summary>
        public static Mesh ToUnityMesh(StructureMesherResult3D result, out uint[] materialIds) =>
            ToUnityTriangleMesh(result, out materialIds);

        /// <summary>Triangulates position-based block quads without welding their vertices.</summary>
        public static Mesh ToUnityTriangleMesh(StructureMesherResult3D result) => ToUnityTriangleMesh(result, out _);

        /// <summary>Triangulates block quads and returns numeric material IDs in submesh order.</summary>
        public static Mesh ToUnityTriangleMesh(StructureMesherResult3D result, out uint[] materialIds)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));
            if (result.Mesh != null) return ToUnityIndexedMesh(result, out materialIds);
            int vertexCapacity = (result.Quads?.Count ?? 0) * 4 + (result.Triangles?.Count ?? 0) * 3;
            if (result.Ngons != null)
                foreach (var polygon in result.Ngons)
                    vertexCapacity += Math.Max(0, (polygon.points?.Count ?? 0) - 2) * 3;
            var vertices = new List<Vector3>(vertexCapacity);
            var normals = new List<Vector3>(vertexCapacity);
            var tangents = new List<Vector4>(vertexCapacity);
            var colors = new List<Color32>(vertexCapacity);
            var uvs = new List<Vector2>(vertexCapacity);
            var submeshes = new Dictionary<uint, List<int>>();

            if (result.Quads != null)
            foreach (var quad in result.Quads)
            {
                var a = new Vector3((float)quad.a.x, (float)quad.a.y, (float)quad.a.z);
                var b = new Vector3((float)quad.b.x, (float)quad.b.y, (float)quad.b.z);
                var c = new Vector3((float)quad.c.x, (float)quad.c.y, (float)quad.c.z);
                var d = new Vector3((float)quad.d.x, (float)quad.d.y, (float)quad.d.z);
                Vector3 normal = Vector3.Cross(b - a, d - a).normalized;
                bool xFace = Mathf.Abs(normal.x) > 0.5f;
                bool yFace = Mathf.Abs(normal.y) > 0.5f;
                Vector3 tangent = xFace ? Vector3.up : yFace ? Vector3.forward : Vector3.right;
                float handedness = xFace ? Mathf.Sign(normal.x) : yFace ? Mathf.Sign(normal.y) : Mathf.Sign(normal.z);
                var vertexTangent = new Vector4(tangent.x, tangent.y, tangent.z, handedness);
                var color = new Color32((byte)(quad.color >> 24), (byte)(quad.color >> 16),
                    (byte)(quad.color >> 8), (byte)quad.color);
                int first = vertices.Count;
                vertices.Add(a);
                vertices.Add(b);
                vertices.Add(c);
                vertices.Add(d);
                for (int i = 0; i < 4; i++)
                {
                    normals.Add(normal);
                    tangents.Add(vertexTangent);
                    colors.Add(color);
                }
                uvs.Add(xFace ? new Vector2(a.y, a.z) : yFace ? new Vector2(a.z, a.x) : new Vector2(a.x, a.y));
                uvs.Add(xFace ? new Vector2(b.y, b.z) : yFace ? new Vector2(b.z, b.x) : new Vector2(b.x, b.y));
                uvs.Add(xFace ? new Vector2(c.y, c.z) : yFace ? new Vector2(c.z, c.x) : new Vector2(c.x, c.y));
                uvs.Add(xFace ? new Vector2(d.y, d.z) : yFace ? new Vector2(d.z, d.x) : new Vector2(d.x, d.y));

                if (!submeshes.TryGetValue(quad.material, out var indices))
                {
                    indices = new List<int>();
                    submeshes.Add(quad.material, indices);
                }
                indices.Add(first);
                indices.Add(first + 1);
                indices.Add(first + 2);
                indices.Add(first);
                indices.Add(first + 2);
                indices.Add(first + 3);
            }

            foreach (var triangle in EnumerateTriangles(result))
                {
                    var a = new Vector3((float)triangle.a.x, (float)triangle.a.y, (float)triangle.a.z);
                    var b = new Vector3((float)triangle.b.x, (float)triangle.b.y, (float)triangle.b.z);
                    var c = new Vector3((float)triangle.c.x, (float)triangle.c.y, (float)triangle.c.z);
                    Vector3 normal = Vector3.Cross(b - a, c - a).normalized;
                    bool xFace = Mathf.Abs(normal.x) >= Mathf.Abs(normal.y) && Mathf.Abs(normal.x) >= Mathf.Abs(normal.z);
                    bool yFace = !xFace && Mathf.Abs(normal.y) >= Mathf.Abs(normal.z);
                    Vector3 tangent = xFace ? Vector3.up : yFace ? Vector3.forward : Vector3.right;
                    float handedness = xFace ? Mathf.Sign(normal.x) : yFace ? Mathf.Sign(normal.y) : Mathf.Sign(normal.z);
                    var vertexTangent = new Vector4(tangent.x, tangent.y, tangent.z, handedness);
                    var color = new Color32((byte)(triangle.color >> 24), (byte)(triangle.color >> 16),
                        (byte)(triangle.color >> 8), (byte)triangle.color);
                    int first = vertices.Count;
                    vertices.Add(a);
                    vertices.Add(b);
                    vertices.Add(c);
                    for (int i = 0; i < 3; i++)
                    {
                        normals.Add(normal);
                        tangents.Add(vertexTangent);
                        colors.Add(color);
                    }
                    uvs.Add(xFace ? new Vector2(a.y, a.z) : yFace ? new Vector2(a.z, a.x) : new Vector2(a.x, a.y));
                    uvs.Add(xFace ? new Vector2(b.y, b.z) : yFace ? new Vector2(b.z, b.x) : new Vector2(b.x, b.y));
                    uvs.Add(xFace ? new Vector2(c.y, c.z) : yFace ? new Vector2(c.z, c.x) : new Vector2(c.x, c.y));
                    if (!submeshes.TryGetValue(triangle.material, out var indices))
                    {
                        indices = new List<int>();
                        submeshes.Add(triangle.material, indices);
                    }
                    indices.Add(first);
                    indices.Add(first + 1);
                    indices.Add(first + 2);
                }

            var mesh = new Mesh { indexFormat = vertices.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetTangents(tangents);
            mesh.SetColors(colors);
            mesh.SetUVs(0, uvs);
            mesh.subMeshCount = submeshes.Count;
            materialIds = new uint[submeshes.Count];
            submeshes.Keys.CopyTo(materialIds, 0);
            Array.Sort(materialIds);
            for (int i = 0; i < materialIds.Length; i++)
                mesh.SetIndices(submeshes[materialIds[i]], MeshTopology.Triangles, i, false);
            mesh.RecalculateBounds();
            return mesh;
        }

        private static IEnumerable<TriangleFace> EnumerateTriangles(StructureMesherResult3D result)
        {
            if (result.Triangles != null)
                foreach (var face in result.Triangles) yield return face;
            if (result.Ngons != null)
                foreach (var polygon in result.Ngons)
                    foreach (var face in polygon.Triangulate()) yield return face;
        }

        /// <summary>Converts terrain triangles and returns material IDs in submesh order.</summary>
        public static Mesh ToUnityTriangleMesh(TerrainMesherResult result, TerrainShading shading, out uint[] materialIds)
        {
            if (result == null) throw new ArgumentNullException(nameof(result));

            bool flat = shading == TerrainShading.Flat;
            var source = result.Vertices;
            int capacity = flat ? checked(result.Triangles.Count * 3) : source.Count;
            var vertices = new List<Vector3>(capacity);
            var normals = new List<Vector3>(capacity);
            var colors = new List<Color32>(capacity);
            var uvs = new List<Vector2>(capacity);
            var submeshes = new Dictionary<uint, List<int>>();

            if (!flat)
                foreach (var vertex in source)
                    AddVertex(vertex, vertex.normal);

            foreach (var triangle in result.Triangles)
            {
                int a = triangle.a, b = triangle.b, c = triangle.c;
                if (flat)
                {
                    TerrainVertex first = source[a], second = source[b], third = source[c];
                    var faceNormal = Vector3.Cross(second.position - first.position, third.position - first.position).normalized;
                    var normal = new Vector3((float)faceNormal.x, (float)faceNormal.y, (float)faceNormal.z);
                    a = vertices.Count;
                    b = a + 1;
                    c = a + 2;
                    AddVertex(first, normal);
                    AddVertex(second, normal);
                    AddVertex(third, normal);
                }
                AddIndices(submeshes, triangle.material, a, b, c);
            }

            return CreateIndexedTriangleMesh(vertices, normals, colors, uvs, submeshes, out materialIds);

            void AddVertex(TerrainVertex vertex, Vector3 normal)
            {
                var position = new Vector3((float)vertex.position.x, (float)vertex.position.y, (float)vertex.position.z);
                vertices.Add(position);
                normals.Add(new Vector3(normal.x, normal.y, normal.z));
                uvs.Add(new Vector2(position.x, position.z));
                uint color = vertex.color;
                colors.Add(new Color32((byte)(color >> 24), (byte)(color >> 16), (byte)(color >> 8), (byte)color));
            }
        }

        private static Mesh ToUnityIndexedMesh(StructureMesherResult3D result, out uint[] materialIds)
        {
            IndexedMesh source = result.Mesh;
            var vertices = new List<Vector3>(source.vertices.Count);
            var normals = new List<Vector3>(source.vertices.Count);
            var colors = new List<Color32>(source.vertices.Count);
            var uvs = new List<Vector2>(source.vertices.Count);
            for (int id = 0; id < source.vertices.Count; id++)
            {
                Vector3 color = source.colors[id];
                vertices.Add(source.vertices[id]);
                normals.Add(source.normals[id]);
                byte alpha = result.VertexAlpha != null && id < result.VertexAlpha.Count
                    ? result.VertexAlpha[id] : (byte)255;
                colors.Add(new Color32((byte)Mathf.RoundToInt(Mathf.Clamp01(color.x) * 255),
                    (byte)Mathf.RoundToInt(Mathf.Clamp01(color.y) * 255),
                    (byte)Mathf.RoundToInt(Mathf.Clamp01(color.z) * 255), alpha));
                uvs.Add(source.uvs[id]);
            }

            var materialByGroup = new Dictionary<int, uint>();
            if (result.MaterialGroups != null)
                foreach (var entry in result.MaterialGroups) materialByGroup[entry.Value] = entry.Key;
            var submeshes = new Dictionary<uint, List<int>>();
            for (int id = 0; id < source.triangles.Count; id++)
            {
                int group = source.triangleGroups[id];
                uint material = materialByGroup.TryGetValue(group, out uint mapped) ? mapped : 0;
                Vector3Int triangle = source.triangles[id];
                AddIndices(submeshes, material, triangle.x, triangle.y, triangle.z);
            }

            return CreateIndexedTriangleMesh(vertices, normals, colors, uvs, submeshes, out materialIds);
        }

        private static void AddIndices(Dictionary<uint, List<int>> submeshes, uint material, int a, int b, int c)
        {
            if (!submeshes.TryGetValue(material, out var indices))
            {
                indices = new List<int>();
                submeshes.Add(material, indices);
            }
            indices.Add(a);
            indices.Add(b);
            indices.Add(c);
        }

        private static Mesh CreateIndexedTriangleMesh(List<Vector3> vertices, List<Vector3> normals,
            List<Color32> colors, List<Vector2> uvs, Dictionary<uint, List<int>> submeshes, out uint[] materialIds)
        {
            var mesh = new Mesh { indexFormat = vertices.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetColors(colors);
            mesh.SetUVs(0, uvs);
            mesh.subMeshCount = submeshes.Count;
            materialIds = new uint[submeshes.Count];
            submeshes.Keys.CopyTo(materialIds, 0);
            Array.Sort(materialIds);
            for (int i = 0; i < materialIds.Length; i++)
                mesh.SetIndices(submeshes[materialIds[i]], MeshTopology.Triangles, i, false);
            if (vertices.Count > 0) mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
