using System.Collections.Generic;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEngine;
using WorldFlow;
using WorldFlow.Canvas.CSG;
using WorldFlow.Canvas.FloorPlan;
using WorldFlow.Canvas.Luminator;
using WorldFlow.Core;
using WorldFlow.Terrain;
using WorldFlow.TileVox;

namespace WorldFlow.Editor
{
    [CustomEditor(typeof(WorldFlowCanvas))]
    public class WorldFlowCanvasEditor : UnityEditor.Editor
    {
        static readonly Color BoundsColor = new Color(0.25f, 0.8f, 1f, 1f);
        readonly BoxBoundsHandle boundsHandle = new BoxBoundsHandle();

        public override void OnInspectorGUI()
        {
            serializedObject.Update();

            SerializedProperty infinite = serializedObject.FindProperty("infinite");
            EditorGUILayout.PropertyField(infinite);

            if (!infinite.boolValue)
                EditorGUILayout.PropertyField(serializedObject.FindProperty("canvasBounds"), true);

            EditorGUILayout.PropertyField(serializedObject.FindProperty("objects"), true);
            serializedObject.ApplyModifiedProperties();

            DrawObjectCreationButtons((WorldFlowCanvas)target);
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

        static void DrawObjectCreationButtons(WorldFlowCanvas canvas)
        {
            EditorGUILayout.Space();
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.LabelField("Create Canvas Object", EditorStyles.boldLabel);

            EditorGUILayout.BeginHorizontal();
            DrawCreateButton<NoiseGraphDensityFieldLayer>(canvas, "Density Terrain", "Base");
            DrawCreateButton<NoiseGraphHeightfieldLayer>(canvas, "Heightfield Terrain", "Base");
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.BeginHorizontal();
            DrawCreateButton<NoiseGraphHermiteLayer>(canvas, "Hermite Terrain", "Base");
            DrawCreateButton<NoiseGraphTileVoxLayer>(canvas, "TileVox", "Base");
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.BeginHorizontal();
            DrawCreateButton<BuildingLayer>(canvas, "Building", "Building");
            DrawCreateButton<CSGBrushLayer>(canvas, "CSG Brushes", "Brushes");
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.BeginHorizontal();
            DrawCreateButton<LuminatorVolumeLayer>(canvas, "Luminator Volume", "Volume");
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.EndVertical();
        }

        static void DrawCreateButton<TLayer>(WorldFlowCanvas canvas, string objectName, string layerName)
            where TLayer : CanvasLayer
        {
            if (GUILayout.Button(objectName, GUILayout.Height(24f)))
                CreateCanvasObject<TLayer>(canvas, objectName, layerName);
        }

        static void CreateCanvasObject<TLayer>(WorldFlowCanvas canvas, string objectName, string layerName)
            where TLayer : CanvasLayer
        {
            Undo.IncrementCurrentGroup();
            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Create " + objectName);

            var objectGameObject = new GameObject(objectName);
            Undo.RegisterCreatedObjectUndo(objectGameObject, "Create " + objectName);
            Undo.SetTransformParent(objectGameObject.transform, canvas.transform, "Parent Canvas Object");
            Undo.RecordObject(objectGameObject.transform, "Set Canvas Object Transform");
            objectGameObject.transform.localPosition = Vector3.zero;
            objectGameObject.transform.localRotation = Quaternion.identity;
            objectGameObject.transform.localScale = Vector3.one;

            var canvasObject = Undo.AddComponent<CanvasObject>(objectGameObject);
            var layerGameObject = new GameObject(layerName);
            Undo.RegisterCreatedObjectUndo(layerGameObject, "Create " + layerName + " Layer");
            Undo.SetTransformParent(layerGameObject.transform, objectGameObject.transform, "Parent Canvas Layer");
            Undo.RecordObject(layerGameObject.transform, "Set Canvas Layer Transform");
            layerGameObject.transform.localPosition = Vector3.zero;
            layerGameObject.transform.localRotation = Quaternion.identity;
            layerGameObject.transform.localScale = Vector3.one;
            var layer = Undo.AddComponent<TLayer>(layerGameObject);

            Undo.RecordObject(canvas, "Add Canvas Object");
            if (canvas.objects == null) canvas.objects = new List<CanvasObject>();
            canvas.objects.Add(canvasObject);

            Undo.RecordObject(canvasObject, "Add Initial Canvas Layer");
            if (canvasObject.layers == null) canvasObject.layers = new List<CanvasLayer>();
            canvasObject.layers.Add(layer);

            EditorUtility.SetDirty(canvas);
            EditorUtility.SetDirty(canvasObject);
            PrefabUtility.RecordPrefabInstancePropertyModifications(canvas);
            PrefabUtility.RecordPrefabInstancePropertyModifications(canvasObject);
            Undo.CollapseUndoOperations(undoGroup);

            Selection.activeGameObject = objectGameObject;
            EditorGUIUtility.PingObject(objectGameObject);
        }
    }

    [CustomEditor(typeof(CanvasObject))]
    public class CanvasObjectEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            DrawPropertiesExcluding(serializedObject, "m_Script", "layers");
            serializedObject.ApplyModifiedProperties();

            DrawLayerHierarchy((CanvasObject)target);
        }

        static void DrawLayerHierarchy(CanvasObject canvasObject)
        {
            EditorGUILayout.Space();
            EditorGUILayout.BeginVertical(EditorStyles.helpBox);
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            GUILayout.Label("Layers", EditorStyles.boldLabel);
            GUILayout.FlexibleSpace();
            int count = canvasObject.layers == null ? 0 : canvasObject.layers.Count;
            GUILayout.Label(count.ToString(), EditorStyles.centeredGreyMiniLabel);
            EditorGUILayout.EndHorizontal();

            if (count == 0)
            {
                EditorGUILayout.LabelField("No layers", EditorStyles.centeredGreyMiniLabel);
            }
            else
            {
                for (int i = 0; i < canvasObject.layers.Count; i++)
                    DrawLayerRow(i, canvasObject.layers[i]);
            }

            EditorGUILayout.EndVertical();
        }

        static void DrawLayerRow(int index, CanvasLayer layer)
        {
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            GUILayout.Space(12f);
            GUILayout.Label((index + 1).ToString("00"), EditorStyles.centeredGreyMiniLabel, GUILayout.Width(24f));

            if (layer == null)
            {
                GUILayout.Label("Missing Layer", EditorStyles.miniLabel);
                GUILayout.FlexibleSpace();
                EditorGUILayout.EndHorizontal();
                return;
            }

            GameObject layerGameObject = layer.gameObject;
            GUIContent icon = EditorGUIUtility.ObjectContent(layerGameObject, layer.GetType());
            if (GUILayout.Button(new GUIContent(icon.image), EditorStyles.toolbarButton, GUILayout.Width(22f)))
                SelectLayer(layerGameObject);

            GUIStyle nameStyle = new GUIStyle(EditorStyles.toolbarButton)
            {
                alignment = TextAnchor.MiddleLeft,
                fontStyle = Selection.activeGameObject == layerGameObject ? FontStyle.Bold : FontStyle.Normal
            };
            if (GUILayout.Button(layerGameObject.name, nameStyle))
                SelectLayer(layerGameObject);

            GUILayout.Label(layer.GetType().Name, EditorStyles.centeredGreyMiniLabel);
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
        }

        static void SelectLayer(GameObject layerGameObject)
        {
            Selection.activeGameObject = layerGameObject;
            EditorGUIUtility.PingObject(layerGameObject);
        }
    }
}
