using PiDev.WorldFlow.Core;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    /// <summary>WorldFlow heightfield terrain and surface-detail object.</summary>
    /// <remarks>
    /// GeometryClipmaps is the origin-relative, GPU-resident realtime rendering path. It must not read
    /// generated geometry back to a Unity Mesh or MeshFilter for runtime drawing. MeshFilter/MeshCollider
    /// output is a separate baked or edit-time path. A lower-quality CPU mesh may be generated at edit
    /// time for a physics collider.
    /// </remarks>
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

            // Origin-relative nested grids with decreasing resolution. This is the intended GPU-resident
            // realtime terrain rendering mode. Runtime drawing must not depend on GPU readback to MeshFilter.
            // Ideal for infinite terrain and oceans. Edit-time physics may use a separate lower-quality CPU mesh.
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
            /// <summary>Uses the terrain bounding volume as a quad footprint under the hood.</summary>
            Quad,

            /// <summary>Uses a terrain-local center and radius. Scene view visualizes this mode as a terrain-aligned cylinder.</summary>
            Sphere,

            /// <summary>Uses an unbounded plane function. Generated terrain is limited to meshGenerationRadius around the selected meshing origin.</summary>
            InfinitePlane,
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

        public TerrainCommonSettings commonSettings = new();

        public HeightfieldSettings heightfieldSettings = new();

        [Tooltip("Terrain-object-local convex hull cutters and mask behavior for this heightfield.")]
        public ClippingSettings clippingSettings = new();
    }
}
