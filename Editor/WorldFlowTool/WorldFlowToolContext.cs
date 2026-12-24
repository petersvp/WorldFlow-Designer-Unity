using UnityEditor;
using UnityEditor.EditorTools;
using PiDev.WorldFlow.Core;
using UnityEngine;

namespace PiDev.WorldFlow.Editor
{
    [Icon("Packages/com.pidev.worldflow/Editor/UI/Icons/wfLogo.png")]
    [EditorToolContext("WorldFlow", typeof(CanvasElement))]
    public class WorldFlowToolContext : EditorToolContext
    {
        public override void OnToolGUI(EditorWindow window)
        {
        }
    }
}
