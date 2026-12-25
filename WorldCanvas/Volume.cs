using UnityEngine;
using PiDev.WorldFlow;

namespace PiDev.WorldFlow.Core
{
    /// <summary>Scene component that owns serialized volume data in its GameObject's local coordinate space.</summary>
    /// <remarks>
    /// A Volume component can live on a child GameObject beneath a CanvasLayer. Its GameObject and ancestor
    /// transforms place the volume relative to the terrain or other consumer. The component does not copy or
    /// flatten that hierarchy into the serialized point data.
    /// </remarks>
    public class Volume : MonoBehaviour, IVolumeProvider, IPolygonProvider
    {
        [Tooltip("Basic serializable point-hull volume. Vertices are in this GameObject's local coordinate space.")]
        public BasicPointsVolume volume;

        public IVolume GetVolume() => volume;
    }
}
