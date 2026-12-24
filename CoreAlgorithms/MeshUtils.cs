using System;
using System.Collections.Generic;
using PiDev.TileVox.Meshing;
using UnityEngine;
using UnityEngine.Rendering;
using PiDev.WorldFlow.Core;

namespace PiDev.WorldFlow
{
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
            var uvs = new List<Vector4>[8];
            var uvDimensions = new int[8];
            for (int channel = 0; channel < 8; channel++) uvs[channel] = new List<Vector4>(vertexCapacity);
            var submeshes = new Dictionary<long, List<int>>();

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
                Vector3[] positions = { a, b, c, d };
                MeshVertex[] corners = { quad.a, quad.b, quad.c, quad.d };
                int first = vertices.Count;
                for (int i = 0; i < 4; i++)
                {
                    Vector2 uv = xFace ? new Vector2(positions[i].y, positions[i].z)
                        : yFace ? new Vector2(positions[i].z, positions[i].x)
                        : new Vector2(positions[i].x, positions[i].y);
                    AppendVertex(corners[i], normal, vertexTangent, color, uv);
                }
                AddIndices(submeshes, quad.submeshIndex, quad.material, first, first + 1, first + 2);
                AddIndices(submeshes, quad.submeshIndex, quad.material, first, first + 2, first + 3);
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
                    AppendVertex(triangle.a, normal, vertexTangent, color,
                        xFace ? new Vector2(a.y, a.z) : yFace ? new Vector2(a.z, a.x) : new Vector2(a.x, a.y));
                    AppendVertex(triangle.b, normal, vertexTangent, color,
                        xFace ? new Vector2(b.y, b.z) : yFace ? new Vector2(b.z, b.x) : new Vector2(b.x, b.y));
                    AppendVertex(triangle.c, normal, vertexTangent, color,
                        xFace ? new Vector2(c.y, c.z) : yFace ? new Vector2(c.z, c.x) : new Vector2(c.x, c.y));
                    AddIndices(submeshes, triangle.submeshIndex, triangle.material, first, first + 1, first + 2);
                }

            var mesh = new Mesh { indexFormat = vertices.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetTangents(tangents);
            mesh.SetColors(colors);
            for (int channel = 0; channel < 8; channel++)
                SetUVChannel(mesh, channel, uvs[channel], uvDimensions[channel]);
            mesh.subMeshCount = submeshes.Count;
            materialIds = new uint[submeshes.Count];
            var submeshKeys = new List<long>(submeshes.Keys);
            submeshKeys.Sort();
            for (int i = 0; i < materialIds.Length; i++)
            {
                materialIds[i] = (uint)submeshKeys[i];
                mesh.SetIndices(submeshes[submeshKeys[i]], MeshTopology.Triangles, i, false);
            }
            mesh.RecalculateBounds();
            return mesh;

            void AppendVertex(MeshVertex vertex, Vector3 fallbackNormal, Vector4 fallbackTangent,
                Color32 fallbackColor, Vector2 fallbackUV)
            {
                vertices.Add(vertex.position);
                normals.Add((vertex.attributeMask & (uint)VertexAttributeMask.Normal) != 0
                    ? vertex.normal : fallbackNormal);
                tangents.Add((vertex.attributeMask & (uint)VertexAttributeMask.Tangent) != 0
                    ? vertex.tangent : fallbackTangent);
                colors.Add((vertex.attributeMask & (uint)VertexAttributeMask.Color) != 0
                    ? (Color32)vertex.color : fallbackColor);
                for (int channel = 0; channel < 8; channel++)
                {
                    int dimension = vertex.GetUVDimension(channel);
                    uvDimensions[channel] = Math.Max(uvDimensions[channel], dimension);
                    Vector4 uv = dimension > 0 ? vertex.GetUV(channel) : Vector4.zero;
                    if (channel == 0 && dimension == 0)
                    {
                        uv = new Vector4(fallbackUV.x, fallbackUV.y, 0f, 0f);
                        uvDimensions[channel] = Math.Max(uvDimensions[channel], 2);
                    }
                    uvs[channel].Add(uv);
                }
            }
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
            var tangents = new List<Vector4>(source.vertices.Count);
            var colors = new List<Color32>(source.vertices.Count);
            bool hasAnyNormal = false;
            bool hasAnyTangent = false;
            for (int id = 0; id < source.vertices.Count; id++)
            {
                MeshVertex vertex = source.vertices[id];
                vertices.Add(vertex.position);
                normals.Add(vertex.normal);
                tangents.Add(vertex.tangent);
                hasAnyNormal |= (vertex.attributeMask & (uint)VertexAttributeMask.Normal) != 0;
                hasAnyTangent |= (vertex.attributeMask & (uint)VertexAttributeMask.Tangent) != 0;
                bool hasColor = (vertex.attributeMask & (uint)VertexAttributeMask.Color) != 0;
                byte alpha = result.VertexAlpha != null && id < result.VertexAlpha.Count
                    ? result.VertexAlpha[id]
                    : hasColor ? (byte)Mathf.RoundToInt(Mathf.Clamp01(vertex.color.a) * 255f) : (byte)255;
                Color color = hasColor ? vertex.color : Color.white;
                colors.Add(new Color32((byte)Mathf.RoundToInt(Mathf.Clamp01(color.r) * 255f),
                    (byte)Mathf.RoundToInt(Mathf.Clamp01(color.g) * 255f),
                    (byte)Mathf.RoundToInt(Mathf.Clamp01(color.b) * 255f), alpha));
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

            var mesh = new Mesh { indexFormat = vertices.Count > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.SetVertices(vertices);
            if (hasAnyNormal) mesh.SetNormals(normals);
            if (hasAnyTangent) mesh.SetTangents(tangents);
            mesh.SetColors(colors);
            for (int channel = 0; channel < 8; channel++) SetUVChannel(mesh, channel, source.vertices);
            mesh.subMeshCount = submeshes.Count;
            materialIds = new uint[submeshes.Count];
            submeshes.Keys.CopyTo(materialIds, 0);
            Array.Sort(materialIds);
            for (int i = 0; i < materialIds.Length; i++)
                mesh.SetIndices(submeshes[materialIds[i]], MeshTopology.Triangles, i, false);
            if (!hasAnyNormal && vertices.Count > 0) mesh.RecalculateNormals();
            if (!hasAnyTangent && vertices.Count > 0) mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            return mesh;
        }

        private static void SetUVChannel(Mesh mesh, int channel, List<MeshVertex> vertices)
        {
            int dimension = 0;
            for (int i = 0; i < vertices.Count; i++)
                dimension = Math.Max(dimension, vertices[i].GetUVDimension(channel));
            if (dimension == 0) return;

            if (dimension == 2)
            {
                var values = new List<Vector2>(vertices.Count);
                foreach (MeshVertex vertex in vertices)
                {
                    Vector4 uv = vertex.GetUV(channel);
                    values.Add(new Vector2(uv.x, uv.y));
                }
                mesh.SetUVs(channel, values);
            }
            else if (dimension == 3)
            {
                var values = new List<Vector3>(vertices.Count);
                foreach (MeshVertex vertex in vertices)
                {
                    Vector4 uv = vertex.GetUV(channel);
                    values.Add(new Vector3(uv.x, uv.y, uv.z));
                }
                mesh.SetUVs(channel, values);
            }
            else
            {
                var values = new List<Vector4>(vertices.Count);
                foreach (MeshVertex vertex in vertices) values.Add(vertex.GetUV(channel));
                mesh.SetUVs(channel, values);
            }
        }

        private static void AddIndices(Dictionary<long, List<int>> submeshes, int submeshIndex, uint material,
            int a, int b, int c)
        {
            long key = ((long)(uint)submeshIndex << 32) | material;
            if (!submeshes.TryGetValue(key, out var indices))
            {
                indices = new List<int>();
                submeshes.Add(key, indices);
            }
            indices.Add(a);
            indices.Add(b);
            indices.Add(c);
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

        private static void SetUVChannel(Mesh mesh, int channel, List<Vector4> values, int dimension)
        {
            if (dimension < 2 || values.Count == 0) return;
            if (dimension == 2)
            {
                var channelValues = new List<Vector2>(values.Count);
                foreach (Vector4 value in values) channelValues.Add(new Vector2(value.x, value.y));
                mesh.SetUVs(channel, channelValues);
            }
            else if (dimension == 3)
            {
                var channelValues = new List<Vector3>(values.Count);
                foreach (Vector4 value in values) channelValues.Add(new Vector3(value.x, value.y, value.z));
                mesh.SetUVs(channel, channelValues);
            }
            else mesh.SetUVs(channel, values);
        }
    }
}
