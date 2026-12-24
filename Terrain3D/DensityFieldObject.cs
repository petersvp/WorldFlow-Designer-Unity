using PiDev.WorldFlow.Core;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    /// <summary>Density-field terrain object with adaptive volumetric meshing.</summary>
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

        [Header("Common Settings")]
        public TerrainCommonSettings commonSettings = new();

        [Header("Density Field Settings")]
        public DensityFieldSettings densityFieldSettings = new();
    }
}
