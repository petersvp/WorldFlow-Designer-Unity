using UnityEngine;
using PiDev.WorldFlow.Core;

namespace PiDev.WorldFlow.Editor
{
    public sealed class WorldFlowEditorContext
    {
        public enum CoreObjectTool
        {
            None,
            FloorPlan
        }

        public enum CreateTool { None, Spline, Hull, Nurbs }

        public WorldFlowCanvas Canvas;
        public CanvasObject Object;
        public CanvasLayer Layer;

        public GameObject SelectedObject;
        public Component SelectedComponent;
        public CoreObjectTool ActiveCoreObjectTool;
    }
}
