using PiDev.WorldFlow.Core;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    /// <summary>Abstract layer that contributes Hermite surface constraints to Dual Contouring terrain.</summary>
    public abstract class HermiteLayerBase : CanvasLayer
    {
        [Header("Layer Composition")]
        [Tooltip("Operation used to combine this layer's Hermite data with the accumulated surface.")]
        [HideInInspector]
        public DualContouringObject.LayerBlendMode blendMode = DualContouringObject.LayerBlendMode.Replace;

        [Tooltip("Mode-dependent contribution of this Hermite layer to the accumulated surface.")]
        [HideInInspector]
        [Range(0f, 1f)]
        public float alpha = 1f;

        [Tooltip("Smoothing width for smooth CSG modes.")]
        [HideInInspector]
        [Min(0f)]
        public float smoothness = 0f;

        [Tooltip("Nonnegative relative QEF contribution used by MergeConstraints.")]
        [Min(0f)]
        public float constraintWeight = 1f;
    }
}
