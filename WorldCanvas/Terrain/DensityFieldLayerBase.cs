using PiDev.WorldFlow.Core;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    /// <summary>Abstract layer that provides density and optional biome-map data.</summary>
    public abstract class DensityFieldLayerBase : CanvasLayer, IDensityFieldSource, IBiomeMapSource
    {
        [Header("Layer Composition")]
        [Tooltip("Operation applied to the accumulated density and this layer's density values.")]
        [HideInInspector]
        public DensityFieldObject.LayerBlendMode blendMode = DensityFieldObject.LayerBlendMode.Replace;

        [Tooltip("Mode-dependent contribution of this density operation. See the layer inspector for each mode's semantics.")]
        [HideInInspector]
        [Range(0f, 1f)]
        public float alpha = 1f;

        [Tooltip("Smoothing width in density units for SmoothUnion, SmoothIntersection and SmoothDifference modes.")]
        [HideInInspector]
        [Min(0f)]
        public float smoothness = 0f;
    }
}
