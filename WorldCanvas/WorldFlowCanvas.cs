using UnityEngine;
using PiDev.WorldFlow.Core;

namespace PiDev.WorldFlow
{
    /// <summary>Root component for a WorldFlow Canvas workspace containing independent Canvas objects.</summary>
    public class WorldFlowCanvas : MonoBehaviour
    {
        [Tooltip("Bounds in Canvas-local coordinates. The Canvas transform sets their world position and orientation.")]
        public Range3DF canvasBounds;

        [Tooltip("Should the canvas be infinite?")]
        public bool infinite = false;
    }
}
