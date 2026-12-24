using System;
using System.Collections.Generic;
using UnityEngine;

namespace PiDev.WorldFlow.Core
{
    /// <summary>Groups child Canvas layers that compose one target field and independent mesh result.</summary>
    public class CanvasObject : CanvasElement
    {
        [Tooltip("Whether this object contributes a result to the WorldFlow Canvas.")]
        [HideInInspector]
        public bool isEnabled = true;

        [Tooltip("Whether this object is protected from editing by WorldFlow tools.")]
        [HideInInspector]
        public bool isLocked;

        [NonSerialized] public List<CanvasLayer> layers;
    }
}
