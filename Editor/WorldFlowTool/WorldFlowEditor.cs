using UnityEngine;
using UnityEditor;

namespace WorldFlow.Editor
{
    namespace WorldFlow.Editor
    {
        public static class WorldFlowEditor
        {
            public static bool active;

            // This needs to be state based 
            // - Canvas 
            //  - Object
            //   - Layer
            //    - Element 

            public static WorldFlowEditorContext context;

            public static void Activate()
            {
                active = true;
            }

            public static void Deactivate()
            {
                active = false;
            }

            public static void RefreshContext()
            {
            }

            public static void OnSceneGUI(SceneView view)
            {
            }

            public static void OnOverlayGUI()
            {
            }
        }
    }
}