using PiDev.WorldFlow.Core;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    /// <summary>Density-field terrain object with adaptive volumetric meshing.</summary>
    /// <remarks>
    /// Density has normalized signed semantics in the range -1 to 1, with a fixed zero isosurface.
    /// Density values are not required to be true signed distances. Prototype MCTest storage quantizes
    /// signed values to sbyte while preserving the zero crossing.
    /// </remarks>
    public class DensityFieldObject : CanvasObject
    {
        public enum MeshingMode
        {
            // Uniform-resolution voxel-grid isosurface extraction.
            MarchingCubes,

            // Octree-based chunk LOD with Transvoxel transitions.
            OctreeMarchingCubesTransvoxel,

            // Adaptive isosurface extraction on the dual grid of an octree.
            // Handles resolution transitions without Transvoxel.
            DualMarchingCubes,
        }

        public enum LayerBlendMode
        {
            Replace,
            Union,
            Intersection,
            Difference,
            ExclusiveOr,
            SmoothUnion,
            SmoothIntersection,
            SmoothDifference,
            Add,
            Subtract,
            Multiply,
        }

        public TerrainCommonSettings commonSettings = new();

        public DensityFieldSettings densityFieldSettings = new();

        [Tooltip("Terrain-object-local convex hull cutters and mask behavior for this density field.")]
        public ClippingSettings clippingSettings = new();
    }
}
