using PiDev.WorldFlow.Core;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    /// <summary>WorldFlow heightfield terrain and surface-detail object.</summary>
    public class HeightfieldObject : CanvasObject
    {
        public enum MeshingMode
        {
            // Regular grid triangulation with predictable topology.
            // Ideal for baking, dynamic heightfields, liquids and frequent regeneration.
            UniformGrid,

            // Hierarchical subdivision supporting artist-driven resolution and adaptive LOD.
            // Suitable for baking, localized regeneration and dynamic rendering.
            QuadTree,

            // BEST for CAMERA FITTED meshing. Origin-relative nested grids with decreasing resolution.
            // Ideal for infinite terrain, oceans and GPU-driven indirect rendering.
            GeometryClipmaps,

            // GPU-parallel adaptive triangle subdivision using concurrent binary trees.
            // Suitable for optimized baking, adaptive LOD and dynamic indirect rendering.
            ConcurrentBinaryTrees,

            // SLOW! Adaptive irregular triangulation driven by geometric error.
            // Ideal for optimized baking and infrequent regeneration, not dynamic remeshing.
            AdaptiveDelaunayTriangulation,
        }

        public enum HeightfieldDomainType
        {
            Quad,
            Sphere,
            InfinitePlane,
        }

        public enum DefaultClippingMode
        {
            Inclusive,
            Exclusive,
        }

        public enum LayerBlendMode
        {
            Replace,
            Add,
            Subtract,
            Multiply,
            Divide,
            Min,
            Max,
            SmoothMin,
            SmoothMax,
            Difference,
        }

        [Header("Common Settings")]
        public TerrainCommonSettings commonSettings = new();

        [Header("Heightfield Settings")]
        public HeightfieldSettings heightfieldSettings = new();
    }
}
