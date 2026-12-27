using System;
using UnityEditor;
using UnityEngine;

namespace PiDev.WorldFlow.Editor.UI
{
    public class WfToolbar
    {
        private const float ButtonHeightInset = 4f;
        private const float DefaultSpacing = 0f;
        private const float DefaultHorizontalPadding = 4f;

        public float Height { get; }
        public float Spacing { get; set; } = DefaultSpacing;
        public float HorizontalPadding { get; set; } = DefaultHorizontalPadding;
        public GUIStyle BackgroundStyle { get; set; }
        public GUIStyle ButtonStyle { get; set; }

        public WfToolbar(float height)
        {
            Height = height;
            BackgroundStyle = new GUIStyle(EditorStyles.toolbar) { fixedHeight = height };
            ButtonStyle = CreateButtonStyle(EditorStyles.toolbarButton);
        }

        public GUIStyle CreateButtonStyle(GUIStyle source)
        {
            GUIStyle style = source != null ? new GUIStyle(source) : new GUIStyle(ButtonStyle);
            style.fixedHeight = Height - ButtonHeightInset;
            style.margin.left = 0;
            style.margin.right = 0;
            return style;
        }

        // Auto-sized overlay containers must measure the controls themselves.
        public void BeginLayout()
        {
            BackgroundStyle.padding.left = BackgroundStyle.padding.right = Mathf.RoundToInt(HorizontalPadding);
            GUILayout.BeginHorizontal(BackgroundStyle, GUILayout.Height(Height));
        }

        public void EndLayout() => GUILayout.EndHorizontal();

        public void Begin(Rect rect)
        {
            BackgroundStyle.padding.left = Mathf.RoundToInt(HorizontalPadding);
            BackgroundStyle.padding.right = Mathf.RoundToInt(HorizontalPadding);
            GUILayout.BeginArea(rect);
            GUILayout.BeginHorizontal(BackgroundStyle,
                GUILayout.Width(rect.width), GUILayout.Height(Height));
        }

        public void End()
        {
            GUILayout.EndHorizontal();
            GUILayout.EndArea();
        }

        public void Space()
        {
            GUILayout.Space(Spacing);
        }

        public void Label(string text, GUIStyle style = null)
        {
            GUIStyle labelStyle = style != null ? style : EditorStyles.label;
            GUIContent content = new GUIContent(text);
            GUILayout.Label(content, labelStyle,
                GUILayout.Width(labelStyle.CalcSize(content).x), GUILayout.Height(Height));
        }

        public string TextField(string value, GUIStyle style = null, float width = 0f)
        {
            GUIStyle fieldStyle = style != null ? style : EditorStyles.textField;
            float fieldWidth = width > 0f ? width : fieldStyle.CalcSize(new GUIContent(value)).x;
            return EditorGUILayout.TextField(value, fieldStyle,
                GUILayout.Width(fieldWidth), GUILayout.Height(Height - ButtonHeightInset));
        }

        public bool Button(GUIContent content, GUIStyle style = null, float width = 0f)
        {
            GUIStyle buttonStyle = style != null ? style : ButtonStyle;
            return GUILayout.Button(content, buttonStyle, GetOptions(content, buttonStyle, width));
        }

        public void Button(GUIContent content, Action action, GUIStyle style = null, float width = 0f)
        {
            if (Button(content, style, width) && action != null) action();
        }

        public bool Toggle(bool value, GUIContent content, GUIStyle style = null,
            float width = 0f, bool expandWidth = false)
        {
            GUIStyle buttonStyle = style != null ? style : ButtonStyle;
            GUILayoutOption[] options = GetOptions(content, buttonStyle, width, expandWidth);
            return GUILayout.Toggle(value, content, buttonStyle, options);
        }

        private GUILayoutOption[] GetOptions(GUIContent content, GUIStyle style,
            float width, bool expandWidth = false)
        {
            float controlWidth = width > 0f ? width : CalculateContentWidth(content, style);
            float controlHeight = style.fixedHeight > 0f
                ? style.fixedHeight : Height - ButtonHeightInset;
            if (expandWidth)
                return new[] { GUILayout.MinWidth(controlWidth), GUILayout.ExpandWidth(true),
                    GUILayout.Height(controlHeight) };

            return new[] { GUILayout.Width(controlWidth), GUILayout.Height(controlHeight) };
        }

        private float CalculateContentWidth(GUIContent content, GUIStyle style)
        {
            if (content.image == null) return style.CalcSize(content).x;

            float horizontalPadding = style.padding.horizontal;
            float textWidth = string.IsNullOrEmpty(content.text)
                ? 0f
                : Mathf.Max(0f, style.CalcSize(new GUIContent(content.text)).x - horizontalPadding);
            float controlHeight = style.fixedHeight > 0f
                ? style.fixedHeight : Height - ButtonHeightInset;
            float imageHeight = Mathf.Max(0f, controlHeight - style.padding.vertical);
            float imageWidth = content.image.height > 0
                ? imageHeight * content.image.width / content.image.height
                : imageHeight;

            if (style.imagePosition == ImagePosition.ImageAbove)
                return Mathf.Max(textWidth, imageWidth) + horizontalPadding;

            if (style.imagePosition == ImagePosition.ImageOnly)
                return imageWidth + horizontalPadding;

            if (style.imagePosition == ImagePosition.TextOnly)
                return style.CalcSize(new GUIContent(content.text)).x;

            return textWidth + imageWidth + horizontalPadding;
        }
    }
}
