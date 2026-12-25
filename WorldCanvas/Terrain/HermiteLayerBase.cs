using PiDev.WorldFlow.Core;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    /// <summary>Abstract layer that contributes Hermite surface constraints to Dual Contouring terrain.</summary>
    public abstract class HermiteLayerBase : VolumeFieldLayer
    {
        [Tooltip("Operation used to combine this layer's Hermite data with the accumulated surface.")]
        [HideInInspector]
        public DualContouringObject.LayerBlendMode blendMode = DualContouringObject.LayerBlendMode.Replace;

        internal override int Operation => (int)blendMode;

        [Tooltip("MergeConstraints adds planes with weight Alpha times Constraint Weight to cells crossed by the final surface. It does not create geometry by itself.")]
        [Min(0f)]
        public float constraintWeight = 1f;
    }
}
