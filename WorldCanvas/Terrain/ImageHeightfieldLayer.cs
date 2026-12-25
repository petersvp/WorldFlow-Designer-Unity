using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    /// <summary>Generates heightfield data from an image, including its alpha channel.</summary>
    public class ImageHeightfieldLayer : HeightfieldLayerBase
    {
        [Header("Image Settings")]
        [Tooltip("Linear 2D heightmap. Red maps to the world Y range of Image Bounds. Alpha multiplies layer influence. Projection uses world XZ at terrain-local Y zero. Outside the bounds the layer has no influence.")]
        public Texture heightmap;
        [Tooltip("Biome map texture to sample biome data from.")]
        public Texture biomeMap;
        [Tooltip("Whether the heightmap should be updated dynamically.")]
        public bool dynamicHeightmap;
        [Tooltip("Whether the biome map should be updated dynamically.")]
        public bool dynamicBiomeMap;
        [Tooltip("Bounds of the image in world space. The images will be projected within these bounds.")]
        public Bounds imageBounds;
    }
}
