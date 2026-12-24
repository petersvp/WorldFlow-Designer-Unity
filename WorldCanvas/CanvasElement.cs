using UnityEngine;

namespace PiDev.WorldFlow.Core
{
    /// <summary>Base component for WorldFlow Canvas objects and layers.</summary>
    public abstract class CanvasElement : MonoBehaviour
    {
        /// <summary>Returns whether this element or its owning Canvas object is locked.</summary>
        public bool IsLocked()
        {
            CanvasObject canvasObject = this as CanvasObject;
            if (canvasObject != null && canvasObject.isLocked)
                return true;

            CanvasLayer canvasLayer = this as CanvasLayer;
            if (canvasLayer != null && canvasLayer.isLocked)
                return true;

            Transform ancestor = transform.parent;
            while (ancestor != null)
            {
                CanvasObject ancestorObject = ancestor.GetComponent<CanvasObject>();
                if (ancestorObject != null && ancestorObject.isLocked)
                    return true;

                ancestor = ancestor.parent;
            }

            return false;
        }
    }
}
