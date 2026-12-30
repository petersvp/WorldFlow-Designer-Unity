using PiDev.WorldFlow.Terrain;
using UnityEditor;
using UnityEngine;

namespace WorldFlow.Editor.UI
{
    [CustomPropertyDrawer(typeof(TerrainLodMode))]
    public class TerrainLodControl : PropertyDrawer
    {
        static float Step=>EditorGUIUtility.singleLineHeight+EditorGUIUtility.standardVerticalSpacing;

        public override float GetPropertyHeight(SerializedProperty property,GUIContent label)
        {
            int maps=property.enumValueIndex==0 ? 0 : property.serializedObject.targetObject is HeightfieldObject ? 1 : 2;
            return EditorGUIUtility.singleLineHeight+maps*Step;
        }

        public override void OnGUI(Rect rect,SerializedProperty property,GUIContent label)
        {
            var data=property.serializedObject;
            rect.height=EditorGUIUtility.singleLineHeight;
            EditorGUI.BeginProperty(rect,label,property);
            EditorGUI.BeginChangeCheck();
            var mode=(TerrainLodMode)EditorGUI.EnumPopup(rect,"LOD Mode",(TerrainLodMode)property.enumValueIndex);
            if (EditorGUI.EndChangeCheck()) property.enumValueIndex=(int)mode;
            EditorGUI.EndProperty();
            if (property.enumValueIndex==0) return;
            rect.y+=Step;
            EditorGUI.PropertyField(rect,data.FindProperty("planarLodMap"),new GUIContent("2D LOD map"));
            if (data.targetObject is HeightfieldObject) return;
            rect.y+=Step;
            EditorGUI.PropertyField(rect,data.FindProperty("volumeLodMap"),new GUIContent("Volumetric LOD map"));
        }
    }
}
