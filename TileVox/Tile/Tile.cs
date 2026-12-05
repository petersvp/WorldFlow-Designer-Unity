using System;
using UnityEngine;
using UnityEngine.Splines;
using WorldFlow;

namespace TileVox
{
    /// <summary>WorldFlow triangle geometry for a tile's center and six sides.</summary>
    [CreateAssetMenu(menuName = "WorldFlow/3D Tile", order = 0)]
    public class Tile : ScriptableObject
    {
        /// <summary>Tile vertex data used by the tile mesh workflow.</summary>
        [Serializable]
        public struct Vertex : IVertex
        {
            public Vector3 position;
            public Vector3 normal;
            public Vector4 tangent;
            public Color color;
            public Vector4 uv;
            public string[] tags;

            public Vector3 Position { get => position; set => position = value; }
            public Vector3 Normal { get => normal; set => normal = value; }
            public Vector4 Tangent { get => tangent; set => tangent = value; }
            public Color Color { get => color; set => color = value; }
            public Vector4 UV0 { get => uv; set => uv = value; }
        }

        /// <summary>Tile-specific data owned by each triangle face.</summary>
        [Serializable]
        public struct Face
        {
            public string[] tags;
            public int materialId;
        }

        [Serializable]
        public struct Edge 
        {
            public string[] tags;
        }

        /// <summary>Tile adjacency mesh components.</summary>
        [Serializable]
        public class MeshComponents<TMesh> where TMesh : new()
        {
            public TMesh center = new TMesh();
            public TMesh positiveX = new TMesh();
            public TMesh negativeX = new TMesh();
            public TMesh positiveY = new TMesh();
            public TMesh negativeY = new TMesh();
            public TMesh positiveZ = new TMesh();
            public TMesh negativeZ = new TMesh();
        }

        [Serializable]
        public class MainMeshComponents : MeshComponents<TriangleMeshV<Vertex, Face, Edge>> { }

        [Serializable]
        public class ColliderMeshComponents : MeshComponents<TriangleMeshV<Vector3>> { }

        public MainMeshComponents mainMesh = new MainMeshComponents();
        public ColliderMeshComponents collisionMesh = new ColliderMeshComponents();
        public bool isCap;

        public Spline test;
    }
}
