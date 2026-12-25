using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    /// <summary>Generates Hermite terrain data from heightfield input.</summary>
    public class HeightFieldHermiteLayer : HermiteLayerBase
    {
        [Tooltip("Linear 2D image. Red selects elevation within world Y bounds, alpha controls coverage.")]
        public Texture heightmap;
        public Texture biomeMap;
        public Bounds imageBounds = new(Vector3.zero, Vector3.one * 64f);
    }
}
