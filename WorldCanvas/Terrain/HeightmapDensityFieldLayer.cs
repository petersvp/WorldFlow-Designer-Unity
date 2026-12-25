using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    /// <summary>Generates density data from a heightmap texture.</summary>
    public class HeightmapDensityFieldLayer : DensityFieldLayerBase
    {
        [Tooltip("Linear 2D image. Red selects elevation within world Y bounds, alpha controls spatial influence.")]
        public Texture heightmap;
        public Texture biomeMap;
        [Tooltip("Project world XZ within this rectangle. Elevation is independent of the chunk window.")]
        public Bounds imageBounds = new(Vector3.zero, Vector3.one * 64f);
    }
}
