using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using UnityEngine.UIElements;
using PiDev.WorldFlow.Core;
using PiDev.WorldFlow.Terrain;

namespace PiDev.WorldFlow.Editor
{
    [CustomEditor(typeof(WorldFlowCanvas))]
    public class WorldFlowCanvasEditor : UnityEditor.Editor
    {
        static readonly Color BoundsColor = new Color(0.25f, 0.8f, 1f, 1f);
        readonly BoxBoundsHandle boundsHandle = new BoxBoundsHandle();
        bool objectsExpanded = true;
        bool createExpanded = true;

        public override void OnInspectorGUI()
        {
            serializedObject.Update();

            SerializedProperty infinite = serializedObject.FindProperty("infinite");
            EditorGUILayout.PropertyField(infinite);

            if (!infinite.boolValue)
                EditorGUILayout.PropertyField(serializedObject.FindProperty("canvasBounds"), true);

            serializedObject.ApplyModifiedProperties();

            DrawCanvasObjects((WorldFlowCanvas)target);

            DrawObjectCreationButtons((WorldFlowCanvas)target);
        }

        void DrawCanvasObjects(WorldFlowCanvas canvas)
        {
            CanvasObject[] objects = objectsExpanded ? canvas.GetComponentsInChildren<CanvasObject>(true) : null;
            objectsExpanded = DrawDisclosureHeader(objectsExpanded, "Objects",
                objects == null ? null : objects.Length.ToString());
            if (objectsExpanded)
            {
                if (objects == null) objects = canvas.GetComponentsInChildren<CanvasObject>(true);
                if (objects.Length == 0)
                {
                    EditorGUILayout.LabelField("No Canvas Objects", EditorStyles.miniLabel);
                }
                else
                {
                    GUIStyle typeStyle = new GUIStyle(EditorStyles.centeredGreyMiniLabel);
                    typeStyle.padding.top += 2;
                    for (int i = 0; i < objects.Length; i++)
                        DrawCanvasObjectRow(objects[i], typeStyle);
                }
            }
        }

        internal static void DrawCanvasObjectRow(CanvasObject canvasObject, GUIStyle typeStyle, float labelIndent = 0f)
        {
            GameObject objectGameObject = canvasObject.gameObject;
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);

            GUIContent icon = CanvasObjectCreationMenu.GetObjectIcon(canvasObject);
            if (GUILayout.Button(new GUIContent(icon.image), EditorStyles.toolbarButton, GUILayout.Width(22f)))
                SelectCanvasObject(objectGameObject);
            if (labelIndent > 0f) GUILayout.Space(labelIndent);

            GUIStyle nameStyle = new GUIStyle(EditorStyles.toolbarButton)
            {
                alignment = TextAnchor.MiddleLeft,
                fontStyle = Selection.activeGameObject == objectGameObject ? FontStyle.Bold : FontStyle.Normal
            };
            if (GUILayout.Button(objectGameObject.name, nameStyle))
                SelectCanvasObject(objectGameObject);

            GUILayout.Label(canvasObject.GetType().Name, typeStyle);
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
        }

        static void SelectCanvasObject(GameObject objectGameObject)
        {
            Selection.activeGameObject = objectGameObject;
            EditorGUIUtility.PingObject(objectGameObject);
        }

        void OnSceneGUI()
        {
            var canvas = (WorldFlowCanvas)target;
            if (canvas == null || canvas.infinite) return;

            Range3DF bounds = canvas.canvasBounds;
            boundsHandle.center = bounds.center;
            boundsHandle.size = bounds.extents * 2f;
            boundsHandle.SetColor(BoundsColor);

            using (new Handles.DrawingScope(canvas.transform.localToWorldMatrix))
            {
                Handles.Label(
                    bounds.center + new Vector3(-bounds.extents.x, bounds.extents.y, -bounds.extents.z),
                    "Canvas Bounds");

                EditorGUI.BeginChangeCheck();
                boundsHandle.DrawHandle();
                if (!EditorGUI.EndChangeCheck()) return;
            }

            Undo.RecordObject(canvas, "Edit Canvas Bounds");
            bounds.center = boundsHandle.center;
            bounds.extents = boundsHandle.size * 0.5f;
            canvas.canvasBounds = bounds;
            EditorUtility.SetDirty(canvas);
            PrefabUtility.RecordPrefabInstancePropertyModifications(canvas);
        }

        void DrawObjectCreationButtons(WorldFlowCanvas canvas)
        {
            const float addObjectButtonHeight = 24f;

            EditorGUILayout.Space();
            GUIContent addObjectContent = WorldFlowIcons.Get(
                "wfLogo", "Add WorldFlow Object", "Show or hide WorldFlow object creation options", ContentType.IconAndText);
            GUIStyle addObjectButtonStyle = new GUIStyle(GUI.skin.button)
            {
                fixedHeight = addObjectButtonHeight
            };
            EditorGUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();
            createExpanded = GUILayout.Toggle(createExpanded, addObjectContent, addObjectButtonStyle);
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
            if (!createExpanded) return;

            CanvasObjectCreationMenu.GroupDefinition[] groups = CanvasObjectCreationMenu.Groups;
            for (int groupIndex = 0; groupIndex < groups.Length; groupIndex++)
            {
                CanvasObjectCreationMenu.SectionDefinition[] sections = groups[groupIndex].sections;
                for (int sectionIndex = 0; sectionIndex < sections.Length; sectionIndex++)
                {
                    CanvasObjectCreationMenu.SectionDefinition section = sections[sectionIndex];
                    DrawCreateHeading(section.title);
                    for (int entryIndex = 0; entryIndex < section.entries.Length; entryIndex++)
                        CanvasObjectCreationMenu.DrawEntry(section.entries[entryIndex], canvas, false);
                }
            }
        }

        static void DrawCreateHeading(string text)
        {
            const float headerHeight = 22f;
            const float backgroundExtension = 3f;
            const float bottomBorderRaise = 2f;
            const float borderWidthPixels = 1f;
            const float labelInset = 8f;
            const float labelWidthInset = 16f;
            const int labelFontSize = 13;
            const float whiteChannel = 1f;
            const float blackChannel = 0f;
            const float proBackgroundAlpha = 0.06f;
            const float lightBackgroundAlpha = 0.05f;
            const float borderAlpha = 0.25f;

            Rect rect = EditorGUILayout.GetControlRect(false, headerHeight);
            float borderWidth = borderWidthPixels / EditorGUIUtility.pixelsPerPoint;
            float bottomBorderOffset = backgroundExtension - bottomBorderRaise;
            Color backgroundColor = EditorGUIUtility.isProSkin
                ? new Color(whiteChannel, whiteChannel, whiteChannel, proBackgroundAlpha)
                : new Color(blackChannel, blackChannel, blackChannel, lightBackgroundAlpha);
            Color borderColor = EditorGUIUtility.isProSkin
                ? new Color(whiteChannel, whiteChannel, whiteChannel, borderAlpha)
                : new Color(blackChannel, blackChannel, blackChannel, borderAlpha);

            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(new Rect(rect.x, rect.y, rect.width, rect.height + backgroundExtension), backgroundColor);
                EditorGUI.DrawRect(new Rect(rect.x, rect.y, rect.width, borderWidth), borderColor);
                EditorGUI.DrawRect(new Rect(rect.x, rect.yMax + bottomBorderOffset - borderWidth, rect.width, borderWidth), borderColor);
                EditorGUI.DrawRect(new Rect(rect.x, rect.y, borderWidth, rect.height), borderColor);
                EditorGUI.DrawRect(new Rect(rect.xMax - borderWidth, rect.y, borderWidth, rect.height), borderColor);
            }

            GUIStyle labelStyle = new GUIStyle(EditorStyles.boldLabel) { fontSize = labelFontSize };
            GUI.Label(new Rect(rect.x + labelInset, rect.y, rect.width - labelWidthInset, rect.height), text, labelStyle);
        }

        internal static bool DrawDisclosureHeader(bool expanded, string title, string trailingLabel = null)
        {
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            if (GUILayout.Button(expanded ? "▼" : "▶", EditorStyles.toolbarButton, GUILayout.Width(24f)))
                expanded = !expanded;
            GUILayout.Label(title, EditorStyles.boldLabel);
            GUILayout.FlexibleSpace();
            if (!string.IsNullOrEmpty(trailingLabel))
                GUILayout.Label(trailingLabel, EditorStyles.centeredGreyMiniLabel);
            EditorGUILayout.EndHorizontal();
            return expanded;
        }

        internal static WorldFlowCanvas CreateEmptyCanvas()
        {
            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Create WorldFlow Canvas");

            var canvasGameObject = new GameObject("WorldFlow Canvas");
            Undo.RegisterCreatedObjectUndo(canvasGameObject, "Create WorldFlow Canvas");
            var canvas = Undo.AddComponent<WorldFlowCanvas>(canvasGameObject);

            Undo.CollapseUndoOperations(undoGroup);
            Selection.activeGameObject = canvasGameObject;
            EditorGUIUtility.PingObject(canvasGameObject);
            return canvas;
        }

        internal static CanvasObject CreateCanvasObject(WorldFlowCanvas canvas, string objectName,
            Type canvasObjectType = null, bool selectCreatedObject = true, string objectTag = null)
        {
            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Create " + objectName);

            if (canvas == null)
            {
                var canvasGameObject = new GameObject("WorldFlow Canvas");
                Undo.RegisterCreatedObjectUndo(canvasGameObject, "Create WorldFlow Canvas");
                canvas = Undo.AddComponent<WorldFlowCanvas>(canvasGameObject);
            }

            var objectGameObject = new GameObject(objectName);
            if (!string.IsNullOrEmpty(objectTag))
                objectGameObject.tag = objectTag;
            Undo.RegisterCreatedObjectUndo(objectGameObject, "Create " + objectName);
            Undo.SetTransformParent(objectGameObject.transform, canvas.transform, "Parent Canvas Object");
            Undo.RecordObject(canvas.transform, "Order Canvas Object");
            objectGameObject.transform.SetAsFirstSibling();
            PrefabUtility.RecordPrefabInstancePropertyModifications(canvas.transform);
            Undo.RecordObject(objectGameObject.transform, "Set Canvas Object Transform");
            objectGameObject.transform.localPosition = Vector3.zero;
            objectGameObject.transform.localRotation = Quaternion.identity;
            objectGameObject.transform.localScale = Vector3.one;

            CanvasObject canvasObject = canvasObjectType == null
                ? Undo.AddComponent<CanvasObject>(objectGameObject)
                : Undo.AddComponent(objectGameObject, canvasObjectType) as CanvasObject;

            Undo.CollapseUndoOperations(undoGroup);

            if (selectCreatedObject)
            {
                Selection.activeGameObject = objectGameObject;
                EditorGUIUtility.PingObject(objectGameObject);
            }
            return canvasObject;
        }

        internal static CanvasLayer CreateCanvasLayer(CanvasObject canvasObject, string layerName, Type layerType)
        {
            if (canvasObject == null || layerType == null) return null;

            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Create " + layerName + " Layer");

            var layerGameObject = new GameObject(layerName);
            Undo.RegisterCreatedObjectUndo(layerGameObject, "Create " + layerName + " Layer");
            Undo.SetTransformParent(layerGameObject.transform, canvasObject.transform, "Parent Canvas Layer");
            Undo.RecordObject(canvasObject.transform, "Order Canvas Layer");
            layerGameObject.transform.SetAsFirstSibling();
            PrefabUtility.RecordPrefabInstancePropertyModifications(canvasObject.transform);
            Undo.RecordObject(layerGameObject.transform, "Set Canvas Layer Transform");
            layerGameObject.transform.localPosition = Vector3.zero;
            layerGameObject.transform.localRotation = Quaternion.identity;
            layerGameObject.transform.localScale = Vector3.one;
            CanvasLayer layer = Undo.AddComponent(layerGameObject, layerType) as CanvasLayer;

            Undo.RecordObject(canvasObject, "Add Canvas Layer");
            if (canvasObject.layers == null) canvasObject.layers = new List<CanvasLayer>();
            canvasObject.layers.Add(layer);
            EditorUtility.SetDirty(canvasObject);
            PrefabUtility.RecordPrefabInstancePropertyModifications(canvasObject);
            Undo.CollapseUndoOperations(undoGroup);

            Selection.activeGameObject = layerGameObject;
            EditorGUIUtility.PingObject(layerGameObject);
            return layer;
        }
    }

    // [CustomEditor(typeof(CanvasObject), true)]
    // public class CanvasObjectEditor : UnityEditor.Editor
    // {
    //     public override void OnInspectorGUI()
    //     {
    //         DrawDefaultInspector();
    //     }
    // 
    // }

    [InitializeOnLoad]
    static class WorldCanvasInspectorSelectionTree
    {
        const float TreeRowIconColumnWidth = 22f;
        const float TreeRowDisclosureWidth = 16f;
        const int TreeObjectDisclosureFontSize = 8;
        const float TreeRowTextGap = 4f;
        const float TreeSelectedRowAlpha = 0.25f;
        const float TreeObjectRowProBackgroundAlpha = 0.06f;
        const float TreeObjectRowLightBackgroundAlpha = 0.05f;
        const float TreeHeaderToggleWidth = 24f;
        const float TreeHeaderBorderWidthPixels = 1f;
        const float TreeHeaderBorderAlpha = 0.25f;
        const float TreeHeaderBorderYOffset = 3f;
        const float TreeLayerToggleWidth = 18f;
        const float TreeNestedObjectIndentWidth = 16f;
        const float ComponentHeaderRightSideControlsWidth = 86f;
        const float TreeSearchFieldMinimumWidth = 100f;
        const float TreeModeDropdownWidth = 150f;
        const float TreeParameterControlMinimumWidth = 150f;
        const float TreeParameterSliderMin = 0f;
        const float TreeParameterSliderUnitMax = 1f;
        const float TreeUnboundedSliderMinimumMax = 1f;
        const float TreeUnboundedSliderRangeMultiplier = 2f;
        const float TreeInactiveIconOpacity = 0.2f;
        static string treeSearchText = string.Empty;
        static GUIStyle stateIconToggleStyle;
        static readonly HashSet<int> collapsedObjects = new HashSet<int>();
        static bool expanded = true;

        static WorldCanvasInspectorSelectionTree()
        {
            UnityEditor.Editor.finishedDefaultHeaderGUI += DrawSelectionTree;
        }

        static void DrawSelectionTree(UnityEditor.Editor editor)
        {
            GameObject selectedObject = editor.target as GameObject;
            if (selectedObject == null || selectedObject != Selection.activeGameObject) return;

            WorldFlowCanvas canvas = selectedObject.GetComponentInParent<WorldFlowCanvas>(true);
            CanvasObject selectedCanvasObject = selectedObject.GetComponent<CanvasObject>();
            if (selectedCanvasObject == null)
                selectedCanvasObject = selectedObject.GetComponentInParent<CanvasObject>(true);

            CanvasObject[] canvasObjects;
            if (canvas != null)
            {
                canvasObjects = canvas.GetComponentsInChildren<CanvasObject>(true);
            }
            else if (selectedCanvasObject != null)
            {
                canvasObjects = new[] { selectedCanvasObject };
            }
            else
            {
                return;
            }

            int validObjectCount = 0;
            for (int i = 0; i < canvasObjects.Length; i++)
                if (canvasObjects[i] != null) validObjectCount++;
            if (validObjectCount == 0) return;

            string rootName = canvas != null ? canvas.gameObject.name : selectedCanvasObject.gameObject.name;
            string rootType = canvas != null ? "WorldFlow Canvas" : "Canvas Object";
            expanded = DrawSelectionTreeHeader(expanded, rootName, rootType, validObjectCount);
            if (!expanded) return;
            CanvasLayer selectedLayer = selectedObject.GetComponent<CanvasLayer>();
            treeSearchText = DrawTreeFilterRow(treeSearchText, selectedLayer);

            GUIStyle typeStyle = new GUIStyle(EditorStyles.centeredGreyMiniLabel);
            typeStyle.padding.top += 2;
            for (int objectIndex = 0; objectIndex < canvasObjects.Length; objectIndex++)
            {
                CanvasObject canvasObject = canvasObjects[objectIndex];
                if (canvasObject == null) continue;
                if (HasCollapsedCanvasObjectAncestor(canvasObject)) continue;

                CanvasLayer[] descendantLayers = canvasObject.GetComponentsInChildren<CanvasLayer>(true);
                int ownedLayerCount = 0;
                bool objectMatches = MatchesTreeSearch(canvasObject.gameObject.name, canvasObject.GetType().Name);
                bool hasMatchingLayer = false;
                for (int layerIndex = 0; layerIndex < descendantLayers.Length; layerIndex++)
                {
                    CanvasLayer layer = descendantLayers[layerIndex];
                    if (!IsOwnedByCanvasObject(layer, canvasObject)) continue;

                    ownedLayerCount++;
                    if (MatchesTreeSearch(layer.gameObject.name, layer.GetType().Name))
                    {
                        hasMatchingLayer = true;
                    }
                }

                if (!objectMatches && !hasMatchingLayer) continue;
                bool hasChildren = ownedLayerCount > 0 || HasChildCanvasObject(canvasObjects, canvasObject);
                int objectDepth = GetCanvasObjectDepth(canvasObject);
                bool objectExpanded = DrawTreeObjectRow(canvasObject, typeStyle, hasChildren, objectDepth);
                if (!objectExpanded) continue;

                for (int layerIndex = 0; layerIndex < descendantLayers.Length; layerIndex++)
                {
                    CanvasLayer layer = descendantLayers[layerIndex];
                    if (!IsOwnedByCanvasObject(layer, canvasObject)) continue;
                    if (!objectMatches && !MatchesTreeSearch(layer.gameObject.name, layer.GetType().Name)) continue;
                    DrawTreeLayerRow(layer, typeStyle, objectDepth);
                }
            }
        }

        internal static void DrawComponentHeaderToggles(CanvasElement canvasElement, Rect componentHeaderRect)
        {
            Rect buttonBarRect = new Rect(componentHeaderRect.x,
                componentHeaderRect.y,
                componentHeaderRect.width - ComponentHeaderRightSideControlsWidth,
                componentHeaderRect.height);
            DrawCanvasElementStateToggles(canvasElement, buttonBarRect);
        }

        static bool HasCollapsedCanvasObjectAncestor(CanvasObject canvasObject)
        {
            Transform ancestor = canvasObject.transform.parent;
            while (ancestor != null)
            {
                CanvasObject ancestorObject = ancestor.GetComponent<CanvasObject>();
                if (ancestorObject != null && collapsedObjects.Contains(ancestorObject.GetInstanceID()))
                    return true;
                ancestor = ancestor.parent;
            }

            return false;
        }

        static bool HasChildCanvasObject(CanvasObject[] canvasObjects, CanvasObject parentObject)
        {
            for (int i = 0; i < canvasObjects.Length; i++)
            {
                CanvasObject candidate = canvasObjects[i];
                if (candidate != null && candidate != parentObject &&
                    GetParentCanvasObject(candidate) == parentObject)
                    return true;
            }

            return false;
        }

        static CanvasObject GetParentCanvasObject(CanvasObject canvasObject)
        {
            Transform ancestor = canvasObject.transform.parent;
            while (ancestor != null)
            {
                CanvasObject parentObject = ancestor.GetComponent<CanvasObject>();
                if (parentObject != null) return parentObject;
                ancestor = ancestor.parent;
            }

            return null;
        }

        static int GetCanvasObjectDepth(CanvasObject canvasObject)
        {
            int depth = 0;
            Transform ancestor = canvasObject.transform.parent;
            while (ancestor != null)
            {
                if (ancestor.GetComponent<CanvasObject>() != null) depth++;
                ancestor = ancestor.parent;
            }

            return depth;
        }

        static bool IsOwnedByCanvasObject(CanvasLayer layer, CanvasObject canvasObject)
        {
            return layer != null && layer.GetComponentInParent<CanvasObject>(true) == canvasObject;
        }

        static string DrawTreeFilterRow(string searchText, CanvasLayer selectedLayer)
        {
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            searchText = GUILayout.TextField(searchText, EditorStyles.toolbarSearchField,
                GUILayout.MinWidth(TreeSearchFieldMinimumWidth));
            DrawLayerCompositionControls(selectedLayer);
            EditorGUILayout.EndHorizontal();
            return searchText;
        }

        static void DrawLayerCompositionControls(CanvasLayer layer)
        {
            if (layer == null) return;

            SerializedObject layerObject = new SerializedObject(layer);
            layerObject.Update();
            SerializedProperty blendMode = layerObject.FindProperty("blendMode");
            if (blendMode == null || blendMode.propertyType != SerializedPropertyType.Enum)
                return;

            int selectedMode = EditorGUILayout.Popup(blendMode.enumValueIndex, blendMode.enumDisplayNames,
                EditorStyles.toolbarDropDown, GUILayout.Width(TreeModeDropdownWidth));
            if (selectedMode != blendMode.enumValueIndex)
                blendMode.enumValueIndex = selectedMode;

            string parameterName = GetLayerParameterName(layer);
            SerializedProperty parameter = parameterName != null ? layerObject.FindProperty(parameterName) : null;
            if (parameter != null && parameter.propertyType == SerializedPropertyType.Float)
            {
                float sliderMax = parameterName == "alpha"
                    ? TreeParameterSliderUnitMax
                    : Mathf.Max(TreeUnboundedSliderMinimumMax,
                        parameter.floatValue * TreeUnboundedSliderRangeMultiplier);
                parameter.floatValue = EditorGUILayout.Slider(GUIContent.none, parameter.floatValue,
                    TreeParameterSliderMin, sliderMax,
                    GUILayout.MinWidth(TreeParameterControlMinimumWidth));
            }

            layerObject.ApplyModifiedProperties();
        }

        static string GetLayerParameterName(CanvasLayer layer)
        {
            if (layer is HeightfieldLayerBase || layer is DensityFieldLayerBase || layer is HermiteLayerBase)
                return "alpha";

            return null;
        }

        static bool MatchesTreeSearch(string objectName, string className)
        {
            if (string.IsNullOrWhiteSpace(treeSearchText)) return true;
            return objectName.IndexOf(treeSearchText, System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                className.IndexOf(treeSearchText, System.StringComparison.OrdinalIgnoreCase) >= 0;
        }

        static bool DrawSelectionTreeHeader(bool isExpanded, string rootName, string rootType, int objectCount)
        {
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            GUIContent toggleContent = WorldFlowIcons.Get("wfLogo", "", "Show or hide Canvas objects and layers", ContentType.Icon);
            isExpanded = GUILayout.Toggle(isExpanded, toggleContent, EditorStyles.toolbarButton,
                GUILayout.Width(TreeHeaderToggleWidth));
            GUILayout.Label(rootName, EditorStyles.boldLabel);
            GUILayout.Label(rootType, EditorStyles.centeredGreyMiniLabel);
            GUILayout.FlexibleSpace();
            GUILayout.Label(objectCount.ToString(), EditorStyles.centeredGreyMiniLabel);
            Rect headerRect = GUILayoutUtility.GetLastRect();
            EditorGUILayout.EndHorizontal();

            if (Event.current.type == EventType.Repaint)
            {
                const float whiteChannel = 1f;
                const float blackChannel = 0f;
                Color borderColor = EditorGUIUtility.isProSkin
                    ? new Color(whiteChannel, whiteChannel, whiteChannel, TreeHeaderBorderAlpha)
                    : new Color(blackChannel, blackChannel, blackChannel, TreeHeaderBorderAlpha);
                float borderWidth = TreeHeaderBorderWidthPixels / EditorGUIUtility.pixelsPerPoint;
                headerRect.y -= TreeHeaderBorderYOffset;
                EditorGUI.DrawRect(new Rect(0f, headerRect.y, EditorGUIUtility.currentViewWidth, borderWidth), borderColor);
            }

            return isExpanded;
        }

        static bool DrawTreeObjectRow(CanvasObject canvasObject, GUIStyle typeStyle, bool hasChildren, int depth)
        {
            GameObject objectGameObject = canvasObject.gameObject;
            Rect rowRect = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight, EditorStyles.toolbar,
                GUILayout.ExpandWidth(true));
            bool isSelected = Selection.activeGameObject == objectGameObject;
            DrawTreeRowBackground(rowRect, isSelected, true);

            int objectId = canvasObject.GetInstanceID();
            bool objectExpanded = !collapsedObjects.Contains(objectId);
            float hierarchyIndent = depth * TreeNestedObjectIndentWidth;
            float rowContentStart = hierarchyIndent + (hasChildren ? TreeRowDisclosureWidth : 0f);
            Rect rowClickRect = new Rect(rowRect.x + rowContentStart, rowRect.y,
                rowRect.width - rowContentStart - (TreeLayerToggleWidth * 2f), rowRect.height);
            if (GUI.Button(rowClickRect, GUIContent.none, GUIStyle.none))
                SelectTreeObject(objectGameObject);

            if (hasChildren)
            {
                Rect disclosureRect = new Rect(rowRect.x + hierarchyIndent, rowRect.y,
                    TreeRowDisclosureWidth, rowRect.height);
                GUIStyle disclosureStyle = new GUIStyle(EditorStyles.miniLabel)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontSize = TreeObjectDisclosureFontSize,
                    padding = new RectOffset(0, 0, 0, 0)
                };
                bool nextExpanded = GUI.Toggle(disclosureRect, objectExpanded,
                    objectExpanded ? "▼" : "▶", disclosureStyle);
                if (nextExpanded != objectExpanded)
                {
                    if (nextExpanded) collapsedObjects.Remove(objectId);
                    else collapsedObjects.Add(objectId);
                    objectExpanded = nextExpanded;
                }
            }

            GUIContent icon = CanvasObjectCreationMenu.GetObjectIcon(canvasObject);
            float iconX = rowRect.x + hierarchyIndent + TreeRowDisclosureWidth;
            GUI.Label(new Rect(iconX, rowRect.y, TreeRowIconColumnWidth, rowRect.height), icon, EditorStyles.label);

            string className = canvasObject.GetType().Name;
            float classWidth = typeStyle.CalcSize(new GUIContent(className)).x;
            float nameX = iconX + TreeRowIconColumnWidth;
            float classX = rowRect.xMax - classWidth - TreeRowTextGap;
            classX -= TreeLayerToggleWidth * 2f;
            float nameWidth = Mathf.Max(0f, classX - nameX);
            GUI.Label(new Rect(nameX, rowRect.y, nameWidth, rowRect.height), objectGameObject.name, EditorStyles.boldLabel);
            GUI.Label(new Rect(classX, rowRect.y, classWidth, rowRect.height), className, typeStyle);
            DrawCanvasElementStateToggles(canvasObject, rowRect);
            return objectExpanded;
        }

        static void DrawTreeLayerRow(CanvasLayer layer, GUIStyle typeStyle, int objectDepth)
        {
            GameObject layerGameObject = layer.gameObject;
            Rect rowRect = EditorGUILayout.GetControlRect(false, EditorGUIUtility.singleLineHeight, EditorStyles.toolbar,
                GUILayout.ExpandWidth(true));
            bool isSelected = Selection.activeGameObject == layerGameObject;
            DrawTreeRowBackground(rowRect, isSelected);
            Rect rowClickRect = new Rect(rowRect.x, rowRect.y,
                rowRect.width - (TreeLayerToggleWidth * 2f), rowRect.height);
            if (GUI.Button(rowClickRect, GUIContent.none, GUIStyle.none))
                SelectTreeObject(layerGameObject);

            float labelIndent = (objectDepth * TreeNestedObjectIndentWidth) +
                TreeRowDisclosureWidth + TreeRowIconColumnWidth;
            string className = layer.GetType().Name;
            float classWidth = typeStyle.CalcSize(new GUIContent(className)).x;
            float classX = rowRect.xMax - (TreeLayerToggleWidth * 2f) - classWidth - TreeRowTextGap;
            float nameWidth = Mathf.Max(0f, classX - rowRect.x - labelIndent);
            GUI.Label(new Rect(rowRect.x + labelIndent, rowRect.y, nameWidth, rowRect.height),
                layerGameObject.name, EditorStyles.label);
            GUI.Label(new Rect(classX, rowRect.y, classWidth, rowRect.height), className, typeStyle);
            DrawCanvasElementStateToggles(layer, rowRect);
        }

        static void DrawCanvasElementStateToggles(UnityEngine.Object target, Rect rowRect)
        {
            if (target == null) return;

            SerializedObject serializedTarget = new SerializedObject(target);
            serializedTarget.Update();
            SerializedProperty isEnabledProperty = serializedTarget.FindProperty("isEnabled");
            SerializedProperty isLockedProperty = serializedTarget.FindProperty("isLocked");
            if (isEnabledProperty == null || isLockedProperty == null) return;

            Rect enabledRect = new Rect(rowRect.xMax - TreeLayerToggleWidth, rowRect.y,
                TreeLayerToggleWidth, rowRect.height);
            Rect lockedRect = new Rect(enabledRect.x - TreeLayerToggleWidth, rowRect.y,
                TreeLayerToggleWidth, rowRect.height);

            GUIContent enabledIcon = WorldFlowIcons.GetRasterizedSvg("wfEye", string.Empty,
                "Enable or disable this element", ContentType.Icon);
            bool isEnabled = DrawStateIconToggle(enabledRect, isEnabledProperty.boolValue, enabledIcon);
            isEnabledProperty.boolValue = isEnabled;

            CanvasElement canvasElement = target as CanvasElement;
            bool inheritedLock = canvasElement != null && canvasElement.IsLocked() &&
                !isLockedProperty.boolValue;
            GUIContent lockedIcon = WorldFlowIcons.GetRasterizedSvg(
                canvasElement != null && canvasElement.IsLocked() ? "wfLock" : "wfUnlock", string.Empty,
                canvasElement != null && canvasElement.IsLocked()
                    ? inheritedLock ? "Locked by parent Canvas object" : "Unlock this element"
                    : "Lock this element",
                ContentType.Icon);
            bool isLocked = isLockedProperty.boolValue;
            using (new EditorGUI.DisabledScope(inheritedLock))
                isLocked = DrawStateIconToggle(lockedRect,
                    canvasElement != null && canvasElement.IsLocked(), lockedIcon);
            isLockedProperty.boolValue = isLocked;
            serializedTarget.ApplyModifiedProperties();
        }

        static bool DrawStateIconToggle(Rect rect, bool isOn, GUIContent icon)
        {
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
            iconColor.a *= isOn ? 1f : TreeInactiveIconOpacity;
            GUI.color = iconColor;
            bool nextValue = GUI.Toggle(rect, isOn, icon, stateIconToggleStyle);
            GUI.color = previousColor;
            return nextValue;
        }

        static void DrawTreeRowBackground(Rect rowRect, bool isSelected, bool isObjectRow = false)
        {
            if (Event.current.type != EventType.Repaint) return;

            EditorStyles.toolbar.Draw(rowRect, false, false, false, false);
            if (isSelected)
            {
                Color selectionColor = GUI.skin.settings.selectionColor;
                selectionColor.a = TreeSelectedRowAlpha;
                EditorGUI.DrawRect(rowRect, selectionColor);
            }
            else if (isObjectRow)
            {
                Color backgroundColor = EditorGUIUtility.isProSkin ? Color.white : Color.black;
                backgroundColor.a = EditorGUIUtility.isProSkin
                    ? TreeObjectRowProBackgroundAlpha
                    : TreeObjectRowLightBackgroundAlpha;
                EditorGUI.DrawRect(rowRect, backgroundColor);
            }
        }

        static void SelectTreeObject(GameObject gameObject)
        {
            if (gameObject == null) return;
            Selection.activeGameObject = gameObject;
            EditorGUIUtility.PingObject(gameObject);
        }

    }

    [InitializeOnLoad]
    static class WorldCanvasComponentHeaderInjection
    {
        const string EditorElementTypeName = "UnityEditor.UIElements.EditorElement";
        const string EditorElementClassName = "editor-element-inspector";
        const string HeaderContainerFieldName = "m_HeaderIMGUIContainer";
        const string EditorPropertyName = "editor";

        static readonly ConditionalWeakTable<IMGUIContainer, HeaderCallbackState> wrappedHeaderCallbacks =
            new ConditionalWeakTable<IMGUIContainer, HeaderCallbackState>();
        static Type editorElementType;
        static FieldInfo headerContainerField;
        static PropertyInfo editorProperty;
        static bool reflectionUnavailable;
        static bool installScheduled;

        static WorldCanvasComponentHeaderInjection()
        {
            Selection.selectionChanged += ScheduleInstall;
            EditorApplication.hierarchyChanged += ScheduleInstall;
            Undo.undoRedoPerformed += ScheduleInstall;
            UnityEditor.Editor.finishedDefaultHeaderGUI += ScheduleInstallAfterHeader;
            ScheduleInstall();
        }

        static bool ResolveReflectionMembers()
        {
            try
            {
                Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
                for (int i = 0; i < assemblies.Length && editorElementType == null; i++)
                    editorElementType = assemblies[i].GetType(EditorElementTypeName, false);

                if (editorElementType == null)
                    return Bail("UnityEditor.UIElements.EditorElement was not found.");

                const BindingFlags InstanceMembers = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                headerContainerField = editorElementType.GetField(HeaderContainerFieldName, InstanceMembers);
                editorProperty = editorElementType.GetProperty(EditorPropertyName, InstanceMembers);
                if (headerContainerField == null || editorProperty == null)
                    return Bail("The Inspector component-header members were not found.");

                if (!typeof(IMGUIContainer).IsAssignableFrom(headerContainerField.FieldType) ||
                    !typeof(UnityEditor.Editor).IsAssignableFrom(editorProperty.PropertyType))
                    return Bail("The Inspector component-header member types changed.");

                return true;
            }
            catch (Exception exception)
            {
                return Bail("Could not resolve the Inspector component-header members. " + exception.Message);
            }
        }

        static void ScheduleInstallAfterHeader(UnityEditor.Editor editor)
        {
            ScheduleInstall();
        }

        static void ScheduleInstall()
        {
            if (reflectionUnavailable || installScheduled) return;
            installScheduled = true;
            EditorApplication.delayCall += InstallForOpenInspectors;
        }

        static void InstallForOpenInspectors()
        {
            installScheduled = false;
            if (reflectionUnavailable) return;
            if (editorElementType == null && !ResolveReflectionMembers()) return;

            try
            {
                EditorWindow[] windows = Resources.FindObjectsOfTypeAll<EditorWindow>();
                for (int windowIndex = 0; windowIndex < windows.Length; windowIndex++)
                    InstallForVisualElement(windows[windowIndex].rootVisualElement);
            }
            catch (Exception exception)
            {
                Bail("Could not inspect Unity's Inspector UI. " + exception.Message);
            }
        }

        static void InstallForVisualElement(VisualElement root)
        {
            if (root == null) return;

            if (editorElementType.IsInstanceOfType(root))
                InstallForEditorElement(root);

            for (int childIndex = 0; childIndex < root.childCount; childIndex++)
                InstallForVisualElement(root.hierarchy.ElementAt(childIndex));
        }

        static void InstallForEditorElement(VisualElement editorElement)
        {
            if (!editorElement.ClassListContains(EditorElementClassName)) return;

            try
            {
                UnityEditor.Editor componentEditor = editorProperty.GetValue(editorElement, null) as UnityEditor.Editor;
                if (componentEditor == null || !(componentEditor.target is CanvasElement)) return;

                IMGUIContainer headerContainer = headerContainerField.GetValue(editorElement) as IMGUIContainer;
                if (headerContainer == null || headerContainer.onGUIHandler == null) return;

                Action originalCallback = headerContainer.onGUIHandler;
                if (wrappedHeaderCallbacks.TryGetValue(headerContainer, out HeaderCallbackState callbackState) &&
                    ReferenceEquals(originalCallback, callbackState.callback))
                    return;

                Action wrappedCallback = () =>
                {
                    originalCallback();
                    DrawCanvasElementHeaderButtons(editorElement);
                };

                headerContainer.onGUIHandler = wrappedCallback;
                wrappedHeaderCallbacks.Remove(headerContainer);
                wrappedHeaderCallbacks.Add(headerContainer, new HeaderCallbackState(wrappedCallback));
            }
            catch (Exception exception)
            {
                Bail("Could not hook a Canvas component header. " + exception.Message);
            }
        }

        static void DrawCanvasElementHeaderButtons(VisualElement editorElement)
        {
            if (reflectionUnavailable) return;

            try
            {
                UnityEditor.Editor componentEditor = editorProperty.GetValue(editorElement, null) as UnityEditor.Editor;
                if (componentEditor == null) return;

                CanvasElement canvasElement = componentEditor.target as CanvasElement;
                if (canvasElement == null) return;

                Rect headerRect = GUILayoutUtility.GetLastRect();
                if (headerRect.height > 0f)
                    WorldCanvasInspectorSelectionTree.DrawComponentHeaderToggles(canvasElement, headerRect);
            }
            catch (Exception exception)
            {
                Bail("Could not draw Canvas component-header buttons. " + exception.Message);
            }
        }

        static bool Bail(string reason)
        {
            if (!reflectionUnavailable)
                Debug.LogWarning("WorldFlow component-header controls are disabled. " + reason);
            reflectionUnavailable = true;
            return false;
        }

        class HeaderCallbackState
        {
            public readonly Action callback;

            public HeaderCallbackState(Action callback)
            {
                this.callback = callback;
            }
        }
    }
}
