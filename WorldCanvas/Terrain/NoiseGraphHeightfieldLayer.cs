using PiDev.WorldFlow.Core;
using PiDev.WorldFlow.Noise.Graph;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    /// <summary>Generates height and biome data from a noise graph.</summary>
    public class NoiseGraphHeightfieldLayer : HeightfieldLayerBase
    {
        [Header("Noise Graph Node")]
        [Tooltip("Noise graph node that generates the heightmap data.")]
        public NFLGraphNodeResult heightMap;
        public float planeScale = 1f;
        public float heightScale = 1f;
        public Range3DF dataBoundaries;

        [Header("Biome Map system")]
        public bool useBiomeMaps = false;
        [Tooltip("Noise node that generates biome meta data.")]
        public NFLGraphNodeResult biomeMap;
    }
}
