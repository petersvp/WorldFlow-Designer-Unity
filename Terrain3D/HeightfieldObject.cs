using PiDev.WorldFlow.Core;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    /// <summary>WorldFlow heightfield terrain and surface-detail object.</summary>
    /// <remarks>
    /// GeometryClipmaps is the primary origin-relative, GPU-resident realtime rendering path. Runtime
    /// drawing must not read generated geometry back to a Unity Mesh or MeshFilter. GeometryClipmaps also
    /// supports baked MeshFilter output for non-camera-bounded use. A lower-quality CPU mesh may be generated
    /// at edit time for a physics collider. Every heightfield mode is chunk-based.
    /// </remarks>
    public class HeightfieldObject : TerrainFieldObject
    {
        public enum MeshingMode
        {
            // Regular grid triangulation with predictable topology.
            // Supports baked MeshFilter output and dynamic GPU-resident output.
            UniformGrid,

            // Bottom-up GPU quadtree. Fan edges follow adjacent leaf corners, with every
            // chunk boundary pinned to the base lattice for independent regeneration.
            // Supports GPU-resident output and baked MeshFilter output.
            QuadTree,

            // Origin-relative nested grids with decreasing resolution. This is the intended GPU-resident
            // primary realtime terrain rendering mode. Runtime drawing must not depend on GPU readback to MeshFilter.
            // Also supports baked MeshFilter output for non-camera-bounded terrain. Edit-time physics may use a
            // separate lower-quality CPU mesh.
            GeometryClipmaps,

            // GPU-parallel adaptive triangle subdivision using concurrent binary trees.
            // Supports baking and is optimized for GPU-resident indirect rendering.
            ConcurrentBinaryTrees,

            // SLOW! Adaptive irregular triangulation driven by geometric error.
            // Baked MeshFilter output only due to algorithm complexity and cost.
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
            /// <summary>Camera-facing sector of the radius. A non-camera pin uses a disk.</summary>
            CameraArc,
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

        public HeightfieldSettings heightfieldSettings = new();
    }
}
