using PiDev.WorldFlow.Core;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    /// <summary>Hermite-data terrain object with uniform and adaptive Dual Contouring.</summary>
    public class DualContouringObject : CanvasObject
    {
        public enum MeshingMode
        {
            // Uniform-grid Dual Contouring using Hermite data and QEF vertex placement.
            // Suitable for sharp features, editor baking and localized regeneration.
            DualContouring,

            // Octree-based Dual Contouring with native multiresolution connectivity.
            // Supports geometric error, artist-driven resolution and distance-based LOD.
            // Requires neighboring leaf-cell connectivity across chunk boundaries.
            AdaptiveDualContouring,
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
            MergeConstraints,
        }

        [Header("Common Settings")]
        public TerrainCommonSettings commonSettings = new();

        [Header("Dual Contouring Settings")]
        public DualContouringSettings dualContouringSettings = new();
    }
}
