using PiDev.WorldFlow.Noise.Graph;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    /// <summary>Generates density data from a noise graph in heightmap or volume mode.</summary>
    public class NoiseGraphDensityFieldLayer : DensityFieldLayerBase
    {
        public enum Domain { Heightmap, Volume }
        public Domain domain;
        [Tooltip("First channel times amplitude plus bias, in local elevation units for Heightmap or signed density units for Volume.")]
        public NFLGraphNodeResult field;
        public NFLGraphNodeResult biomeMap;
        public float frequency = 1f;
        public float amplitude = 1f;
        public float bias;
        public Vector3 dataOffset;
        [Tooltip("Pack the selected normalized graph channel as an 8-bit tag in baked UV3. Volumes store solid and air tags in X and Y.")]
        public TerrainTagChannel tagChannel;
    }
}
