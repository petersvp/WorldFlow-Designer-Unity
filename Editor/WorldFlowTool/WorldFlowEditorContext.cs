using UnityEngine;
using WorldFlow.Core;

namespace WorldFlow.Editor
{
    public sealed class WorldFlowEditorContext
    {
        public WorldFlowCanvas Canvas;
        public CanvasObject Object;
        public CanvasLayer Layer;

        public GameObject SelectedObject;
        public Component SelectedComponent;
    }
}