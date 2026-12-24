using PiDev.WorldFlow.Core;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    /// <summary>
    /// Canvas terrain object that combines different terrain representations
    /// using a shared hierarchy of terrain layers.
    /// </summary>
    public class TerrainIntegrator : CanvasObject
    {
        [Header("Terrain Representations")]

        public bool enableHeightfield = true;
        public bool enableDensityField = false;
        public bool enableDualContouring = false;

        public HeightfieldSettings heightfieldSettings = new();
        public DensityFieldSettings densityFieldSettings = new();
        public DualContouringSettings dualContouringSettings = new();
        public TerrainCommonSettings commonSettings = new();
    }
}
