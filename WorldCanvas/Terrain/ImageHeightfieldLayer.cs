using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    /// <summary>Generates heightfield data from an image, including its alpha channel.</summary>
    public class ImageHeightfieldLayer : HeightfieldLayerBase
    {
        [Header("Image Settings")]
        [Tooltip("Heightmap texture to sample heightfield data from.")]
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
