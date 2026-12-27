using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    /// <summary>Generates heightfield data from an image, including its alpha channel.</summary>
    public class ImageHeightfieldLayer : HeightfieldLayerBase
    {
        [Header("Image Settings")]
        [Range(-100,100)] public float elevation;
        public Channel channel;
        public enum Channel { Grayscale, Alpha }
        [Tooltip("Linear 2D heightmap. Red maps to the layer-local Y range of Image Bounds. Alpha multiplies layer influence. Projection follows terrain Y onto the image center plane. Outside the bounds the layer has no influence.")]
        public Texture heightmap;
        [Tooltip("Biome map texture to sample biome data from.")]
        public Texture biomeMap;
        [Tooltip("Whether the heightmap should be updated dynamically.")]
        public bool dynamicHeightmap;
        [Tooltip("Whether the biome map should be updated dynamically.")]
        public bool dynamicBiomeMap;
        [Tooltip("Image bounds in layer-local space. Move, rotate or scale the layer to place the image.")]
        public Bounds imageBounds = new(Vector3.zero,Vector3.one);
    }
}
