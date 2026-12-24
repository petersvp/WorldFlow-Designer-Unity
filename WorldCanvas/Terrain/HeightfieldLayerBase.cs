using PiDev.WorldFlow.Core;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    /// <summary>Abstract base for layers that contribute heightfield data.</summary>
    public abstract class HeightfieldLayerBase : CanvasLayer
    {
        [Header("Layer Composition")]
        [Tooltip("Operation applied to the accumulated heightfield and this layer's height values.")]
        [HideInInspector]
        public HeightfieldObject.LayerBlendMode blendMode = HeightfieldObject.LayerBlendMode.Replace;

        [Tooltip("Mode-dependent contribution parameter: interpolation weight for Replace, Multiply, Divide, Min, Max and Difference, or contribution scale for Add and Subtract.")]
        [HideInInspector]
        [Range(0f, 1f)]
        public float alpha = 1f;

        [Tooltip("Smoothing width in height units for SmoothMin and SmoothMax modes.")]
        [HideInInspector]
        [Min(0f)]
        public float smoothness = 0f;
    }
}
