using PiDev.WorldFlow.Core;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    /// <summary>
    /// Canvas terrain object that coordinates terrain subobjects and combines their representations
    /// using a shared hierarchy of terrain layers. Setting ownership is per concern. Some settings are
    /// defined by a terrain subobject and some by the integrator itself. Subobjects define separate mesh
    /// partitions. Integrator meshing and cross-representation seam handling are future work.
    /// </summary>
    public class TerrainIntegrator : CanvasObject
    {
        public TerrainCommonSettings commonSettings = new();
        public HeightfieldSettings heightfieldSettings = new();
        public DensityFieldSettings densityFieldSettings = new();
        public DualContouringSettings dualContouringSettings = new();

        [Tooltip("Terrain-object-local convex hull cutters and mask behavior for the integrated terrain.")]
        public ClippingSettings clippingSettings = new();
    }
}
