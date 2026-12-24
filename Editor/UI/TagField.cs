using System;
using UnityEditor;
using UnityEngine;

namespace PiDev.WorldFlow.Editor.UI
{
    public class TagField
    {
        private GUIStyle chipStyle;
        private GUIStyle fieldStyle;
        private string input = string.Empty;
        private bool refocusInput;

        private const float ChipHeight = 16f;
        private const float RemoveButtonWidth = 12f;
        private const float InputMinimumWidth = 48f;
        private const string InputControlName = "TagFieldInput";

        public void ClearInput()
        {
            input = string.Empty;
            refocusInput = false;
        }

        public void Draw(string[] tags, Action<string> addTag, Action<string> removeTag, float height,
            bool enabled)
        {
            EnsureStyles();
            EditorGUI.BeginDisabledGroup(!enabled);
            GUILayout.BeginHorizontal(fieldStyle, GUILayout.ExpandWidth(true),
                GUILayout.Height(height));
            GUILayout.BeginVertical(GUILayout.ExpandHeight(true));
            GUILayout.FlexibleSpace();
            GUILayout.BeginHorizontal(GUILayout.Height(ChipHeight));
            if (tags != null)
            {
                foreach (string tag in tags)
                {
                    if (string.IsNullOrEmpty(tag)) continue;
                    float labelWidth = EditorStyles.miniLabel.CalcSize(new GUIContent(tag)).x;
                    float chipWidth = labelWidth + RemoveButtonWidth;
                    GUILayout.BeginHorizontal(chipStyle, GUILayout.Width(chipWidth), GUILayout.Height(ChipHeight));
                    GUILayout.Label(tag, EditorStyles.miniLabel,
                        GUILayout.Width(labelWidth), GUILayout.Height(ChipHeight - 2f));
                    if (GUILayout.Button("×", GUIStyle.none,
                            GUILayout.Width(RemoveButtonWidth), GUILayout.Height(ChipHeight - 2f)))
                        removeTag(tag);
                    GUILayout.EndHorizontal();
                }
            }

            bool enterPressed = enabled && Event.current.type == EventType.KeyDown &&
                (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter) &&
                GUI.GetNameOfFocusedControl() == InputControlName;
            if (enterPressed) Event.current.Use();
            GUI.SetNextControlName(InputControlName);
            input = GUILayout.TextField(input, GUIStyle.none,
                GUILayout.MinWidth(InputMinimumWidth), GUILayout.ExpandWidth(true), GUILayout.Height(ChipHeight));
            if (refocusInput && Event.current.type == EventType.Repaint)
            {
                GUI.FocusControl(InputControlName);
                refocusInput = false;
            }
            int separator = input.IndexOf(',');
            while (separator >= 0)
            {
                addTag(input.Substring(0, separator));
                input = input.Substring(separator + 1);
                separator = input.IndexOf(',');
                refocusInput = true;
            }
            if (enterPressed)
            {
                addTag(input);
                input = string.Empty;
                refocusInput = true;
            }
            GUILayout.EndHorizontal();
            GUILayout.FlexibleSpace();
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();
            EditorGUI.EndDisabledGroup();
        }

        private void EnsureStyles()
        {
            if (chipStyle == null)
            {
                chipStyle = new GUIStyle(EditorStyles.miniButton)
                {
                    padding = new RectOffset(0, 0, 0, 0),
                    margin = new RectOffset(0, 1, 0, 0),
                    fixedHeight = ChipHeight
                };
            }
            if (fieldStyle == null)
            {
                fieldStyle = new GUIStyle(EditorStyles.textField)
                {
                    padding = new RectOffset(3, 3, 1, 1),
                    margin = new RectOffset(0, 0, 0, 0)
                };
            }
        }
    }
}
