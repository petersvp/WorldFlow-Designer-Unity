using PiDev.WorldFlow.Core;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    /// <summary>Hermite-data terrain object with uniform and adaptive Dual Contouring.</summary>
    /// <remarks>Sign-changing edges of the composed field define connectivity. MergeConstraints
    /// contributes additional weighted planes to existing surface cells without changing signs.
    /// Each positive-axis lattice edge belongs to the chunk containing its lower endpoint.
    /// The finite window has an open boundary where there are no four incident cells.</remarks>
    public class DualContouringObject : TerrainFieldObject
    {
        public enum MeshingMode
        {
            // Uniform-grid Dual Contouring using Hermite data and QEF vertex placement.
            // Baked output is preferred. GPU-resident rendering is supported for dynamic terrain.
            DualContouring,

            // Octree-based Dual Contouring with native multiresolution connectivity.
            // Supports geometric error, artist-driven resolution and distance-based LOD.
            // Baked output is preferred. GPU-resident rendering is supported for dynamic terrain.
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

        public DualContouringSettings dualContouringSettings = new();
        internal override VolumeFieldSettings VolumeSettings => dualContouringSettings;
    }
}
