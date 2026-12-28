using UnityEngine;
using PiDev.WorldFlow.Core;

namespace PiDev.WorldFlow.Editor
{
    public sealed class WorldFlowEditorContext
    {
        public enum CoreObjectTool
        {
            None,
            Spline,
            Volume,
            Shape,
            FloorPlan
        }

        public WorldFlowCanvas Canvas;
        public CanvasObject Object;
        public CanvasLayer Layer;

        public GameObject SelectedObject;
        public Component SelectedComponent;
        public CoreObjectTool ActiveCoreObjectTool;
    }
}
