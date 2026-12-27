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
        [Tooltip("Multiply terrain-local XZ by this frequency and the scale of each sampled graph before adding Data Offset XZ and evaluating the graph in 2D.")]
        public float planeScale = 1f;
        [Tooltip("Multiply the first output channel by this value to obtain terrain-local elevation.")]
        public float heightScale = 1f;
        public Vector3 dataOffset;
        [Tooltip("Pack the selected normalized graph channel as an 8-bit tag in baked UV3. Volumes store solid and air tags in X and Y.")]
        public TerrainTagChannel tagChannel;

        [Header("Biome Map system")]
        public bool useBiomeMaps = false;
        [Tooltip("Noise node that generates biome meta data.")]
        public NFLGraphNodeResult biomeMap;
    }
}
