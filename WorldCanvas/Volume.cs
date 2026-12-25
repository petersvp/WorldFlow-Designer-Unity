using UnityEngine;
using PiDev.WorldFlow;

namespace PiDev.WorldFlow.Core
{
    /// <summary>Scene component that owns reusable serialized volume data for compatible WorldFlow features.</summary>
    public class Volume : MonoBehaviour, IVolumeProvider, IPolygonProvider
    {
        [Tooltip("Basic serializable point-hull volume owned by this component.")]
        public BasicPointsVolume volume;

        public IVolume GetVolume() => volume;
    }
}
