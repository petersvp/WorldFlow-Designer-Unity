using System;
using UnityEngine;
using PiDev.WorldFlow;

namespace PiDev.TileVox
{
    public enum TileMode
    {
        Volume,
        Cap
    }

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

            // Vertex specific data owned by each vertex.
            public bool Preserved; // if true, decimator must NEVER remove this vertex
        }

        /// <summary>Tile-specific data owned by each triangle face.</summary>
        [Serializable]
        public struct Face
        {
            public string[] tags;
            public int materialId;
            public bool isMarkedForDeletion;
            public bool Preserved; // if true, decimator must NEVER remove this face 
            // during tile resolve, set Preserved on the vertices.

            public enum UVOrientation { Default, Wall, Floor }
            [Tooltip("The UV orientation of the face. Default is the default fallback, " +
                "Wall optimizes wall textures, "+
                "and Floor optimizes floor textures.")]
            public UVOrientation uvOrientation;
        }

        [Serializable]
        public struct Edge 
        {
            public string[] tags;
            public bool Preserved; // if true, decimator must NEVER remove this edge  
            // during tile resolve, set Preserved on the vertices.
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

        [Header("Tile Settings")]
        public TileMode tileMode;
        public bool enableUVGeneration = true;

        [Header("Tile behaviour")]
        public bool autoGroundRotation = true;
        public bool autoGroundMirroring = true;
        public bool autoWallRotation = false;
        public bool autoVerticalMirroring = false;

        [Serializable] public class TilePrefabSettings
        {
            public GameObject prefab;
            public Vector3 offset = Vector3.zero; 
            public Vector3 scale = Vector3.one; 
            public bool autoRotate = true;
        }
        public TilePrefabSettings prefabSettings = new TilePrefabSettings();

        // Those must be always last.
        [Header("Mesh Data")]
        public MainMeshComponents mainMesh = new MainMeshComponents();
        public bool hasCustomCollider;
        public ColliderMeshComponents collisionMesh = new ColliderMeshComponents();
    }
}
