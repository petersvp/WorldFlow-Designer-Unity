using System.Collections.Generic;
using UnityEngine;
using WorldFlow.Core;

namespace WorldFlow
{
    /// <summary>Root component for a WorldFlow Canvas workspace containing independent Canvas objects.</summary>
    public class WorldFlowCanvas : MonoBehaviour
    {
        [Tooltip("Bounds in Canvas-local coordinates. The Canvas transform sets their world position and orientation.")]
        public Range3DF canvasBounds;

        [Tooltip("Should the canvas be infinite?")]
        public bool infinite = false;

        [Tooltip("CanvasObject components on child GameObjects. Each object owns its own layer stack and build result.")]
        public List<CanvasObject> objects;
    }
}
