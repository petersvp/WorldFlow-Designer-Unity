using PiDev.WorldFlow.Core;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    /// <summary>Signed field and biome inputs shared by density and Hermite extraction.</summary>
    public abstract class VolumeFieldLayer : CanvasLayer, IBiomeMapSource
    {
        [Tooltip("Material supplied by this layer when it has no biome map. Use -1 to preserve existing weights.")]
        public int materialId = -1;
        [ColorUsage(false), Tooltip("Surface tint contributed by this layer. White preserves the material color.")]
        public Color surfaceTint = Color.white;
        [Tooltip("RedBlend interpolates the first two IDs. RGBAWeights maps normalized channels to the four IDs.")]
        public HeightfieldLayerBase.BiomeChannels biomeChannels = new() { green = 1, blue = 2, alpha = 3 };

        internal abstract int Operation { get; }

        [Tooltip("Mode-dependent contribution of this density operation. See the layer inspector for each mode's semantics.")]
        [HideInInspector]
        [Range(0f, 1f)]
        public float alpha = 1f;

        [Tooltip("Smoothing width in density units for SmoothUnion, SmoothIntersection and SmoothDifference modes.")]
        [HideInInspector]
        [Min(0f)]
        public float smoothness = 0f;
    }

    public abstract class DensityFieldLayerBase : VolumeFieldLayer, IDensityFieldSource
    {
        [Tooltip("Operation applied to the accumulated density and this layer's density values.")]
        [HideInInspector]
        public DensityFieldObject.LayerBlendMode blendMode = DensityFieldObject.LayerBlendMode.Replace;
        internal override int Operation => (int)blendMode;
    }
}
