using PiDev.WorldFlow.Core;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    /// <summary>Density-field terrain object with adaptive volumetric meshing.</summary>
    /// <remarks>
    /// Density has normalized signed semantics in the range -1 to 1, with a fixed zero isosurface.
    /// Positive density is solid. Layers start in air (-1) and compose bottom-to-top. The finite
    /// chunk window uses a shared lattice with bounded batches and a gradient halo. Generation radius
    /// culls whole chunks. Local requests refresh an expanded density region and affected
    /// MeshFilters or resident GPU pages. Clean chunks retain their geometry.
    /// Larger windows resample the halo of each selected batch using global voxel coordinates.
    /// Density values need not be signed distances. PaintDensityFieldLayer.Import converts MCTest
    /// signed bytes with one scale on both sides of zero to preserve interpolation fractions.
    /// </remarks>
    public class DensityFieldObject : TerrainFieldObject
    {
        public enum MeshingMode
        {
            // Uniform-resolution voxel-grid isosurface extraction. Baked output is preferred.
            // GPU-resident rendering is supported for dynamic terrain.
            MarchingCubes,

            // Octree-based chunk LOD with Transvoxel transitions. Baked output is preferred.
            // GPU-resident rendering is supported for dynamic terrain.
            OctreeMarchingCubesTransvoxel,

            // Adaptive isosurface extraction on the dual grid of an octree.
            // Handles resolution transitions without Transvoxel.
            // Baked output is preferred. Use GPU-resident runtime output when implementation performance is suitable.
            // Use baked output otherwise. Determine resident suitability using the proposed per-hardware benchmark
            // plan in Prompt2. Its budget and workload values are proposals, not established requirements.
            DualMarchingCubes,

            [InspectorName("Legacy McTest")]
            LegacyMcTest,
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

        public DensityFieldSettings densityFieldSettings = new();
        internal override VolumeFieldSettings VolumeSettings => densityFieldSettings;
    }
}
