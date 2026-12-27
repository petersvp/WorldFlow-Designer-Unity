using PiDev.WorldFlow.Noise.Graph;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    /// <summary>Generates Hermite terrain data from a noise graph.</summary>
    public class NoiseGraphHermiteLayer : HermiteLayerBase
    {
        public NoiseGraphDensityFieldLayer.Domain domain;
        [Tooltip("First channel times amplitude plus bias. Heightmap uses local elevation, Volume uses signed density with positive values inside.")]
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
