using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    /// <summary>Generates heightfield data from an image, including its alpha channel.</summary>
    public class ImageHeightfieldLayer : HeightfieldLayerBase
    {
        public Texture heightmap;
    }
}
