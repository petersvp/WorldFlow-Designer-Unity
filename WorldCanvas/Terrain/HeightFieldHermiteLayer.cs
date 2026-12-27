using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    /// <summary>Generates Hermite terrain data from heightfield input.</summary>
    public class HeightFieldHermiteLayer : HermiteLayerBase
    {
        [Tooltip("Linear 2D image. Red selects elevation within layer-local Y bounds, alpha controls coverage.")]
        public Texture heightmap;
        public Texture biomeMap;
        public VolumeImageMode imageMode;
        [Tooltip("Thickness along local Y, centered on Image Bounds.")]
        [Min(.001f)] public float depth = 1;
        [Range(0,1)] public float threshold = .5f;
        [Tooltip("Image bounds in layer-local space. Move, rotate or scale the layer to place the image.")]
        public Bounds imageBounds = new(Vector3.zero, Vector3.one * 64f);
    }
}
