using UnityEditor;
using UnityEngine;
using PiDev.WorldFlow.Core;
using PiDev.WorldFlow.Terrain;

namespace PiDev.WorldFlow.Editor
{
    /*
    [CustomEditor(typeof(HeightfieldLayerBase), true)]
    public class HeightfieldLayerEditor : UnityEditor.Editor
    {
        const string BlendModeProperty = "blendMode";
        const string BlendWeightProperty = "blendWeight";
        const string StrengthProperty = "strength";
        const string SmoothnessProperty = "smoothness";

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            DrawCompositionHeader();

            SerializedProperty blendMode = serializedObject.FindProperty(BlendModeProperty);
            EditorGUILayout.PropertyField(blendMode);
            switch ((HeightfieldObject.LayerBlendMode)blendMode.enumValueIndex)
            {
                case HeightfieldObject.LayerBlendMode.Add:
                case HeightfieldObject.LayerBlendMode.Subtract:
                    DrawParameter(StrengthProperty, "Strength", "Scales the elevation contribution.");
                    break;
                case HeightfieldObject.LayerBlendMode.SmoothMin:
                case HeightfieldObject.LayerBlendMode.SmoothMax:
                    DrawParameter(SmoothnessProperty, "Smoothness", "Smoothing width in height units.");
                    break;
                default:
                    DrawParameter(BlendWeightProperty, "Blend / Influence",
                        "Interpolation weight for this heightfield operation.");
                    break;
            }

            DrawRemainingProperties(BlendModeProperty, BlendWeightProperty, StrengthProperty, SmoothnessProperty);
            serializedObject.ApplyModifiedProperties();
        }

        static void DrawCompositionHeader()
        {
            EditorGUILayout.LabelField("Layer Composition", EditorStyles.boldLabel);
        }

        void DrawParameter(string propertyName, string label, string tooltip)
        {
            EditorGUILayout.PropertyField(serializedObject.FindProperty(propertyName), new GUIContent(label, tooltip));
        }

        void DrawRemainingProperties(params string[] excludedProperties)
        {
            string[] properties = new string[excludedProperties.Length + 1];
            properties[0] = "m_Script";
            System.Array.Copy(excludedProperties, 0, properties, 1, excludedProperties.Length);
            EditorGUILayout.Space();
            DrawPropertiesExcluding(serializedObject, properties);
        }
    }

    [CustomEditor(typeof(DensityFieldLayerBase), true)]
    public class DensityFieldLayerEditor : UnityEditor.Editor
    {
        const string BlendModeProperty = "blendMode";
        const string AlphaProperty = "alpha";
        const string SmoothnessProperty = "smoothness";

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            EditorGUILayout.LabelField("Layer Composition", EditorStyles.boldLabel);

            SerializedProperty blendMode = serializedObject.FindProperty(BlendModeProperty);
            EditorGUILayout.PropertyField(blendMode);
            DensityFieldObject.LayerBlendMode mode = (DensityFieldObject.LayerBlendMode)blendMode.enumValueIndex;
            DrawParameter(AlphaProperty, "Alpha", GetAlphaTooltip(mode));
            if (mode == DensityFieldObject.LayerBlendMode.SmoothUnion ||
                mode == DensityFieldObject.LayerBlendMode.SmoothIntersection ||
                mode == DensityFieldObject.LayerBlendMode.SmoothDifference)
                DrawParameter(SmoothnessProperty, "Smoothness", "Smoothing width in density units.");

            DrawRemainingProperties(BlendModeProperty, AlphaProperty, SmoothnessProperty);
            serializedObject.ApplyModifiedProperties();
        }

        static string GetAlphaTooltip(DensityFieldObject.LayerBlendMode mode)
        {
            switch (mode)
            {
                case DensityFieldObject.LayerBlendMode.Replace:
                    return "Interpolates from the accumulated density to this layer's density by alpha multiplied by spatial influence.";
                case DensityFieldObject.LayerBlendMode.Union:
                case DensityFieldObject.LayerBlendMode.Intersection:
                case DensityFieldObject.LayerBlendMode.Difference:
                case DensityFieldObject.LayerBlendMode.ExclusiveOr:
                    return "Interpolates from the accumulated density to the full-strength CSG result by alpha multiplied by spatial influence. Alpha 1 gives the full CSG result; lower values interpolate the field and are not exact Boolean geometry.";
                case DensityFieldObject.LayerBlendMode.SmoothUnion:
                case DensityFieldObject.LayerBlendMode.SmoothIntersection:
                case DensityFieldObject.LayerBlendMode.SmoothDifference:
                    return "Interpolates from the accumulated density to the smooth CSG result by alpha multiplied by spatial influence. Smoothness controls the transition width.";
                case DensityFieldObject.LayerBlendMode.Add:
                    return "Scales the signed density contribution: accumulated density plus this layer's density multiplied by alpha and spatial influence.";
                case DensityFieldObject.LayerBlendMode.Subtract:
                    return "Scales the signed density contribution: accumulated density minus this layer's density multiplied by alpha and spatial influence.";
                case DensityFieldObject.LayerBlendMode.Multiply:
                    return "Interpolates from the accumulated density to accumulated density multiplied by this layer's density, using alpha multiplied by spatial influence.";
                default:
                    return "Controls this layer's contribution according to the selected blend mode.";
            }
        }

        void DrawParameter(string propertyName, string label, string tooltip)
        {
            EditorGUILayout.PropertyField(serializedObject.FindProperty(propertyName), new GUIContent(label, tooltip));
        }

        void DrawRemainingProperties(params string[] excludedProperties)
        {
            string[] properties = new string[excludedProperties.Length + 1];
            properties[0] = "m_Script";
            System.Array.Copy(excludedProperties, 0, properties, 1, excludedProperties.Length);
            EditorGUILayout.Space();
            DrawPropertiesExcluding(serializedObject, properties);
        }
    }

    [CustomEditor(typeof(HermiteLayerBase), true)]
    public class HermiteLayerEditor : UnityEditor.Editor
    {
        const string BlendModeProperty = "blendMode";
        const string SmoothnessProperty = "smoothness";
        const string ConstraintWeightProperty = "constraintWeight";

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            EditorGUILayout.LabelField("Layer Composition", EditorStyles.boldLabel);

            SerializedProperty blendMode = serializedObject.FindProperty(BlendModeProperty);
            EditorGUILayout.PropertyField(blendMode);
            switch ((DualContouringObject.LayerBlendMode)blendMode.enumValueIndex)
            {
                case DualContouringObject.LayerBlendMode.SmoothUnion:
                case DualContouringObject.LayerBlendMode.SmoothIntersection:
                case DualContouringObject.LayerBlendMode.SmoothDifference:
                    DrawParameter(SmoothnessProperty, "Smoothness", "Smoothing width for the implicit field operation.");
                    break;
                case DualContouringObject.LayerBlendMode.MergeConstraints:
                    DrawParameter(ConstraintWeightProperty, "Constraint Weight",
                        "Nonnegative relative contribution to the QEF solve.");
                    break;
            }

            DrawRemainingProperties(BlendModeProperty, SmoothnessProperty, ConstraintWeightProperty);
            serializedObject.ApplyModifiedProperties();
        }

        void DrawParameter(string propertyName, string label, string tooltip)
        {
            EditorGUILayout.PropertyField(serializedObject.FindProperty(propertyName), new GUIContent(label, tooltip));
        }

        void DrawRemainingProperties(params string[] excludedProperties)
        {
            string[] properties = new string[excludedProperties.Length + 1];
            properties[0] = "m_Script";
            System.Array.Copy(excludedProperties, 0, properties, 1, excludedProperties.Length);
            EditorGUILayout.Space();
            DrawPropertiesExcluding(serializedObject, properties);
        }
    }
    */

    public abstract class TerrainLayerDefaultInspector : UnityEditor.Editor
    {
        const float AlphaMinimum = 0f;
        const float AlphaMaximum = 1f;
        const float StateIconControlWidth = 18f;
        const float InactiveStateIconOpacity = 0.2f;

        static GUIStyle stateIconToggleStyle;

        protected abstract bool IsSmoothnessMode(string modeName);

        public override void OnInspectorGUI()
        {
            serializedObject.Update();

            SerializedProperty blendMode = serializedObject.FindProperty("blendMode");
            SerializedProperty alpha = serializedObject.FindProperty("alpha");
            SerializedProperty smoothness = serializedObject.FindProperty("smoothness");
            SerializedProperty isEnabled = serializedObject.FindProperty("isEnabled");
            SerializedProperty isLocked = serializedObject.FindProperty("isLocked");
            bool showSmoothness = blendMode != null && smoothness != null &&
                blendMode.propertyType == SerializedPropertyType.Enum &&
                blendMode.enumValueIndex >= 0 && blendMode.enumValueIndex < blendMode.enumNames.Length &&
                IsSmoothnessMode(blendMode.enumNames[blendMode.enumValueIndex]);

            EditorGUILayout.BeginHorizontal();
            if (isLocked != null && isEnabled != null)
                DrawStateToggles(isLocked, isEnabled);
            if (blendMode != null)
                EditorGUILayout.PropertyField(blendMode, GUIContent.none);
            if (alpha != null && alpha.propertyType == SerializedPropertyType.Float)
                alpha.floatValue = EditorGUILayout.Slider(alpha.floatValue, AlphaMinimum, AlphaMaximum);
            EditorGUILayout.EndHorizontal();

            if (showSmoothness)
                EditorGUILayout.PropertyField(smoothness);

            DrawPropertiesExcluding(serializedObject, "m_Script", "blendMode", "alpha", "smoothness");
            serializedObject.ApplyModifiedProperties();
        }

        static void DrawStateToggles(SerializedProperty isLocked, SerializedProperty isEnabled)
        {
            CanvasElement canvasElement = isLocked.serializedObject.targetObject as CanvasElement;
            bool effectiveLock = canvasElement != null && canvasElement.IsLocked();
            bool inheritedLock = effectiveLock && !isLocked.boolValue;

            GUIContent lockIcon = WorldFlowIcons.GetRasterizedSvg(effectiveLock ? "wfLock" : "wfUnlock",
                string.Empty, inheritedLock ? "Locked by parent Canvas object" :
                effectiveLock ? "Unlock this layer" : "Lock this layer", ContentType.Icon);
            GUIContent eyeIcon = WorldFlowIcons.GetRasterizedSvg("wfEye", string.Empty,
                isEnabled.boolValue ? "Disable this layer" : "Enable this layer", ContentType.Icon);

            using (new EditorGUI.DisabledScope(inheritedLock))
            {
                isLocked.boolValue = DrawStateIconToggle(isLocked.boolValue, effectiveLock, lockIcon);
            }
            isEnabled.boolValue = DrawStateIconToggle(isEnabled.boolValue, isEnabled.boolValue, eyeIcon);
        }

        static bool DrawStateIconToggle(bool value, bool isOn, GUIContent icon)
        {
            Rect rect = GUILayoutUtility.GetRect(StateIconControlWidth, EditorGUIUtility.singleLineHeight,
                GUILayout.Width(StateIconControlWidth));
            if (stateIconToggleStyle == null)
            {
                stateIconToggleStyle = new GUIStyle(GUIStyle.none)
                {
                    alignment = TextAnchor.MiddleCenter,
                    imagePosition = ImagePosition.ImageOnly,
                    padding = new RectOffset(0, 0, 0, 0),
                    margin = new RectOffset(0, 0, 0, 0)
                };
            }

            Color previousColor = GUI.color;
            Color iconColor = previousColor;
            iconColor.a *= isOn ? 1f : InactiveStateIconOpacity;
            GUI.color = iconColor;
            bool nextValue = GUI.Toggle(rect, value, icon, stateIconToggleStyle);
            GUI.color = previousColor;
            return nextValue;
        }
    }

    [CustomEditor(typeof(HeightfieldLayerBase), true)]
    public class HeightfieldLayerDefaultInspector : TerrainLayerDefaultInspector
    {
        protected override bool IsSmoothnessMode(string modeName)
        {
            return modeName == nameof(HeightfieldObject.LayerBlendMode.SmoothMin) ||
                modeName == nameof(HeightfieldObject.LayerBlendMode.SmoothMax);
        }
    }

    [CustomEditor(typeof(DensityFieldLayerBase), true)]
    public class DensityFieldLayerDefaultInspector : TerrainLayerDefaultInspector
    {
        protected override bool IsSmoothnessMode(string modeName)
        {
            return modeName == nameof(DensityFieldObject.LayerBlendMode.SmoothUnion) ||
                modeName == nameof(DensityFieldObject.LayerBlendMode.SmoothIntersection) ||
                modeName == nameof(DensityFieldObject.LayerBlendMode.SmoothDifference);
        }
    }

    [CustomEditor(typeof(HermiteLayerBase), true)]
    public class HermiteLayerDefaultInspector : TerrainLayerDefaultInspector
    {
        protected override bool IsSmoothnessMode(string modeName)
        {
            return modeName == nameof(DualContouringObject.LayerBlendMode.SmoothUnion) ||
                modeName == nameof(DualContouringObject.LayerBlendMode.SmoothIntersection) ||
                modeName == nameof(DualContouringObject.LayerBlendMode.SmoothDifference);
        }
    }
}
