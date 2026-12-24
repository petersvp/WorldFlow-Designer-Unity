using UnityEngine;
using System.Collections.Generic;
using PiDev.WorldFlow;

namespace PiDev.TileVox.Meshing
{
    /// <summary>How a voxel attribute partitions the terrain surface.</summary>
    public enum TerrainBoundaryMode
    {
        /// <summary>Keep the original surface topology and vertex attributes.</summary>
        None,
        /// <summary>Split where the nearest surface-vertex label changes.</summary>
        Fast,
        /// <summary>Split where interpolated voxel label fields cross.</summary>
        Exact,
        /// <summary>Project square tiles from the XZ block grid onto the surface.</summary>
        Cubic
    }

    /// <summary>A terrain surface point using the shared WorldFlow mesh vertex data.</summary>
    [System.Serializable]
    public struct TerrainVertex : IVertex
    {
        public MeshVertex vertex;
        public uint material;

        public Vector3 position { get => vertex.position; set => vertex.position = value; }
        public Vector3 normal { get => vertex.normal; set => vertex.Normal = value; }
        public uint color
        {
            get => PackColor(vertex.color);
            set => vertex.Color = UnpackColor(value);
        }

        public TerrainVertex(Vector3 position, Vector3 normal, uint color, uint material = 0)
        {
            this.vertex = new MeshVertex(position);
            this.vertex.Normal = normal;
            this.vertex.Color = UnpackColor(color);
            this.material = material;
        }

        public Vector3 Position { get => position; set => position = value; }
        public Vector3 Normal { get => normal; set => normal = value; }
        public Vector4 Tangent { get => vertex.tangent; set => vertex.Tangent = value; }
        public Color Color { get => vertex.color; set => vertex.Color = value; }
        public Vector4 UV0 { get => vertex.uv0; set => vertex.UV0 = value; }
        public Vector4 UV1 { get => vertex.uv1; set => vertex.UV1 = value; }
        public Vector4 UV2 { get => vertex.uv2; set => vertex.UV2 = value; }
        public Vector4 UV3 { get => vertex.uv3; set => vertex.UV3 = value; }
        public Vector4 UV4 { get => vertex.uv4; set => vertex.UV4 = value; }
        public Vector4 UV5 { get => vertex.uv5; set => vertex.UV5 = value; }
        public Vector4 UV6 { get => vertex.uv6; set => vertex.UV6 = value; }
        public Vector4 UV7 { get => vertex.uv7; set => vertex.UV7 = value; }
        public uint AttributeMask { get => vertex.attributeMask; set => vertex.attributeMask = value; }
        public uint UVDimensions { get => vertex.uvDimensions; set => vertex.uvDimensions = value; }
        public Vector4 GetUV(int channel) => vertex.GetUV(channel);
        public void SetUV(int channel, Vector4 value, int dimension) => vertex.SetUV(channel, value, dimension);
        public int GetUVDimension(int channel) => vertex.GetUVDimension(channel);

        private static Color UnpackColor(uint value) => new Color(
            ((value >> 24) & 255) / 255f,
            ((value >> 16) & 255) / 255f,
            ((value >> 8) & 255) / 255f,
            (value & 255) / 255f);

        private static uint PackColor(Color value) =>
            ((uint)Mathf.RoundToInt(Mathf.Clamp01(value.r) * 255f) << 24) |
            ((uint)Mathf.RoundToInt(Mathf.Clamp01(value.g) * 255f) << 16) |
            ((uint)Mathf.RoundToInt(Mathf.Clamp01(value.b) * 255f) << 8) |
            (uint)Mathf.RoundToInt(Mathf.Clamp01(value.a) * 255f);
    }

    /// <summary>Three indices into a terrain result's vertices and the triangle's material ID.</summary>
    public struct TerrainTriangle
    {
        public int a, b, c;
        public uint material;

        public TerrainTriangle(int a, int b, int c, uint material)
        {
            this.a = a;
            this.b = b;
            this.c = c;
            this.material = material;
        }
    }

    /// <summary>Raw terrain triangles with density normals and optional surface seams.</summary>
    public class TerrainMesherResult
    {
        public IList<TerrainVertex> Vertices;
        public IList<TerrainTriangle> Triangles;
        public IList<Edge> MaterialBoundaries;
        public IList<Edge> ColorBoundaries;
    }
}
