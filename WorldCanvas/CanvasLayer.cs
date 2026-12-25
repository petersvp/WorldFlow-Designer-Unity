using UnityEngine;

namespace PiDev.WorldFlow.Core
{
    /// <summary>Base component for a layer contributing to its parent Canvas object's build result.</summary>
    /// <remarks>
    /// A layer GameObject can contain arbitrary user-created child GameObjects, including volume cutter sources.
    /// Layer editing and meshing workflows must preserve those children and their transform hierarchy.
    /// </remarks>
    public class CanvasLayer : CanvasElement
    {
        [Tooltip("Whether this layer contributes to its Canvas object's result.")]
        [HideInInspector] public bool isEnabled = true;

        [Tooltip("Whether this layer is protected from editing by WorldFlow tools.")]
        [HideInInspector] public bool isLocked;
    }
}
