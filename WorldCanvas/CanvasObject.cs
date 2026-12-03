using System.Collections.Generic;
using UnityEngine;

namespace WorldFlow.Core
{
    /// <summary>Groups child Canvas layers that compose one target field and independent mesh result.</summary>
    public class CanvasObject : MonoBehaviour
    {
        [Tooltip("CanvasLayer components on child GameObjects, in evaluation order.")]
        public List<CanvasLayer> layers;
    }
}
