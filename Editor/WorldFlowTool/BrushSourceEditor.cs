using System;
using PiDev.WorldFlow.Core;
using PiDev.WorldFlow.Terrain;
using PiDev.WorldFlow.Editor.UI;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEditorInternal;
using UnityEngine;

namespace PiDev.WorldFlow.Editor
{
    internal static class BrushFields
    {
        const float ToolbarHeight=26f;

        static WfToolbar Toolbar()
        {
            var bar=new WfToolbar(ToolbarHeight) { BackgroundStyle=new GUIStyle(GUIStyle.none) };
            bar.ButtonStyle=bar.CreateButtonStyle(EditorStyles.miniButton);
            return bar;
        }

        static GUIStyle ButtonStyle(WfToolbar bar,GUIStyle style) => bar.CreateButtonStyle(style);

        internal static void Fields(SerializedProperty p,CanvasObject owner,bool placed,bool includeTransform=true,bool includeShapeToolbar=true)
        {
            SerializedProperty P(string key)=>p.FindPropertyRelative(key);
            void Field(string key,string label=null)
            {
                var value=P(key);
                EditorGUILayout.PropertyField(value,new GUIContent(label??value.displayName),true);
            }
            void Hint(string key,float max,string label=null,float factor=1)
            {
                var value=P(key);
                using var row=new EditorGUILayout.HorizontalScope();
                float v=value.floatValue/factor;
                EditorGUI.BeginChangeCheck();
                float typed=EditorGUILayout.FloatField(label??value.displayName,v);
                if (EditorGUI.EndChangeCheck()) value.floatValue=typed*factor;
                EditorGUI.BeginChangeCheck();
                float slider=GUILayout.HorizontalSlider(Mathf.Clamp(v,0,max),0,max,GUILayout.Width(70));
                if (EditorGUI.EndChangeCheck()) value.floatValue=slider*factor;
            }
            if (placed && includeShapeToolbar)
            {
                if (owner is CSG.ConstructiveSolidObject) CsgToolbar(p);
                else VisibilityToolbar(p);
            }
            if (owner is TerrainFieldObject)
            {
                var bar=Toolbar();
                bar.BeginLayout();
                GUILayout.FlexibleSpace();
                void Op(string label,DensityFieldObject.LayerBlendMode mode,GUIStyle style)
                {
                    bool active=P("blend").intValue==(int)mode;
                    if (bar.Toggle(active,WorldFlowIcons.Get("wfHull",label,label,ContentType.Text),ButtonStyle(bar,style))==active) return;
                    P("blend").intValue=(int)mode;
                    P("heightBlend").intValue=(int)(mode==DensityFieldObject.LayerBlendMode.Union?HeightfieldObject.LayerBlendMode.Max:
                        mode==DensityFieldObject.LayerBlendMode.Intersection?HeightfieldObject.LayerBlendMode.Min:HeightfieldObject.LayerBlendMode.Difference);
                }
                Op("Union",DensityFieldObject.LayerBlendMode.Union,EditorStyles.miniButtonLeft);
                Op("Difference",DensityFieldObject.LayerBlendMode.Difference,EditorStyles.miniButtonMid);
                Op("Intersect",DensityFieldObject.LayerBlendMode.Intersection,EditorStyles.miniButtonRight);
                GUILayout.FlexibleSpace();
                bar.EndLayout();
                Field("main");
                if (P("main").boolValue) { Field(owner is HeightfieldObject?"heightBlend":"blend"); Field("bevel"); }
                Field("paintColor"); if (P("paintColor").boolValue) Field("color");
                Field("paintLod"); if (P("paintLod").boolValue) Field("lod");
                Field("clip");
            }
            else
            {
                if (!(placed && owner is CSG.ConstructiveSolidObject))
                {
                    var operation=P("operation");
                    var bar=Toolbar();
                    bar.BeginLayout();
                    GUILayout.FlexibleSpace();
                    if (bar.Toggle(operation.intValue==(int)BrushOperation.Union,WorldFlowIcons.Get("wfHull","Union","Add solid",ContentType.Text),
                        ButtonStyle(bar,EditorStyles.miniButtonLeft))) operation.intValue=(int)BrushOperation.Union;
                    if (bar.Toggle(operation.intValue==(int)BrushOperation.Difference,WorldFlowIcons.Get("wfHull","Difference","Subtract solid",ContentType.Text),
                        ButtonStyle(bar,EditorStyles.miniButtonRight))) operation.intValue=(int)BrushOperation.Difference;
                    GUILayout.FlexibleSpace();
                    bar.EndLayout();
                }
                Field("metadataOnly"); Field("material"); Field("faceSettings");
            }
            if (placed && includeTransform) { Field("position"); Field("rotation"); Field("scale"); }
            if (placed) Field("kind");
            BrushKind kind=(BrushKind)P("kind").intValue;
            if (kind==BrushKind.Convex) { Field("corners"); return; }
            const float sizeHint=10;
            bool radial=kind is BrushKind.Cone or BrushKind.Cylinder or BrushKind.Ring or BrushKind.Helix ||
                kind==BrushKind.Stairs && P("layout").intValue==(int)StairLayout.Radial;
            if (kind==BrushKind.Stairs) Field("layout");
            if (radial) { Hint("width",sizeHint,"Radius X",2); Hint("depth",sizeHint,"Radius Z",2); }
            else if (kind is not (BrushKind.ProfileSpin or BrushKind.Mesh))
            {
                if (kind is not (BrushKind.Text or BrushKind.ProfileExtrusion)) Hint("width",sizeHint);
                Hint("depth",sizeHint,kind==BrushKind.Stairs?"Run":"Depth");
            }
            if (kind is not (BrushKind.ProfileSpin or BrushKind.ProfileExtrusion or BrushKind.Mesh or BrushKind.Arch or BrushKind.Text))
                Hint("height",sizeHint,kind==BrushKind.Stairs?"Rise":"Height");
            if (kind is not (BrushKind.Box or BrushKind.Gable or BrushKind.Wedge or BrushKind.Mesh))
                Field("sides",kind==BrushKind.Stairs?"Steps":kind==BrushKind.Text?"Curve steps":"Segments");
            if (radial || kind is BrushKind.Sphere or BrushKind.ProfileSpin)
            {
                Field("start");
                if (kind!=BrushKind.Helix) Hint("arc",360);
            }
            if (kind is BrushKind.Ring or BrushKind.Helix || kind==BrushKind.Stairs && radial) Field("inner","Inner radii");
            switch (kind)
            {
                case BrushKind.Mesh: Field("mesh"); Field("materials"); Field("surfaceOnly"); break;
                case BrushKind.Cone: Field("top","Top radii"); break;
                case BrushKind.Pyramid: Field("top","Top size"); Field("offset"); break;
                case BrushKind.Gable: Field("ridgeOffset"); Field("direction","Quarter turns"); break;
                case BrushKind.Wedge: Field("direction","Quarter turns"); Field("slopeStart","Start fraction"); Field("slopeEnd","End fraction"); break;
                case BrushKind.Sphere: Field("latitude","Latitude steps"); Field("latitudeStart"); Field("latitudeEnd"); break;
                case BrushKind.Stairs: Field("descending"); break;
                case BrushKind.Helix: Field("thickness"); Field("turns"); Field("clockwise"); break;
                case BrushKind.Arch: Field("border"); Field("spring"); Field("rise"); if (P("border").boolValue) Field("thickness"); break;
                case BrushKind.ProfileSpin: Field("profile"); Field("axis"); Field("pitch"); break;
                case BrushKind.ProfileExtrusion: Field("profile"); Field("extrusion"); Field("endScale"); Field("offset"); Field("twist"); break;
                case BrushKind.Text:
                    EditorGUI.BeginChangeCheck();
                    Field("text"); Field("font");
                    var axes=P("outlines").FindPropertyRelative("axes");
                    for (int i=0;i<axes.arraySize;i++)
                    {
                        var axis=axes.GetArrayElementAtIndex(i);
                        var value=axis.FindPropertyRelative("value");
                        EditorGUILayout.Slider(value,axis.FindPropertyRelative("minimum").floatValue,
                            axis.FindPropertyRelative("maximum").floatValue,axis.FindPropertyRelative("tag").stringValue);
                    }
                    bool changed=EditorGUI.EndChangeCheck();
                    if (axes.arraySize>0 && GUILayout.Button("Reset font axes"))
                    {
                        for (int i=0;i<axes.arraySize;i++)
                        {
                            var axis=axes.GetArrayElementAtIndex(i);
                            axis.FindPropertyRelative("value").floatValue=axis.FindPropertyRelative("defaultValue").floatValue;
                        }
                        changed=true;
                    }
                    if (GUILayout.Button("Refresh font outlines") || changed)
                        GlyphOutlineReader.Update(P("outlines"),P("font").objectReferenceValue as Font,P("text").stringValue);
                    string message=P("outlines").FindPropertyRelative("message").stringValue;
                    if (!placed && !string.IsNullOrEmpty(message)) EditorGUILayout.HelpBox(message,MessageType.Warning);
                    Field("style"); Field("fontSize"); Field("spacing");
                    break;
            }
        }

        internal static void CsgToolbar(SerializedProperty p,Action<WfToolbar> drawModes=null)
        {
            var visible=p.FindPropertyRelative("visible");
            var operation=p.FindPropertyRelative("operation");
            var bar=Toolbar();
            bar.BeginLayout();
            GUILayout.FlexibleSpace();
            drawModes?.Invoke(bar);
            GUIContent eye=WorldFlowIcons.GetRasterizedSvg("wfEye",string.Empty,
                visible.boolValue?"Hide shape":"Show shape",ContentType.Icon,16);
            bool nextVisible=bar.Toggle(visible.boolValue,eye,ButtonStyle(bar,EditorStyles.miniButton),22f);
            if (nextVisible!=visible.boolValue) visible.boolValue=nextVisible;
            if (bar.Toggle(operation.intValue==(int)BrushOperation.Union,
                WorldFlowIcons.Get("wfAdd","Union","Add solid",ContentType.Icon),
                ButtonStyle(bar,EditorStyles.miniButtonLeft),22f)) operation.intValue=(int)BrushOperation.Union;
            if (bar.Toggle(operation.intValue==(int)BrushOperation.Difference,
                WorldFlowIcons.Get("wfSubtract","Difference","Subtract solid",ContentType.Icon),
                ButtonStyle(bar,EditorStyles.miniButtonRight),22f)) operation.intValue=(int)BrushOperation.Difference;
            GUILayout.FlexibleSpace();
            bar.EndLayout();
        }

        static void VisibilityToolbar(SerializedProperty p)
        {
            var visible=p.FindPropertyRelative("visible");
            var bar=Toolbar();
            bar.BeginLayout();
            GUILayout.FlexibleSpace();
            GUIContent eye=WorldFlowIcons.GetRasterizedSvg("wfEye",string.Empty,
                visible.boolValue?"Hide shape":"Show shape",ContentType.Icon,16);
            bool nextVisible=bar.Toggle(visible.boolValue,eye,ButtonStyle(bar,EditorStyles.miniButton),22f);
            if (nextVisible!=visible.boolValue) visible.boolValue=nextVisible;
            GUILayout.FlexibleSpace();
            bar.EndLayout();
        }
    }

    [CustomEditor(typeof(BrushSource))]
    internal class BrushSourceComponentEditor : UnityEditor.Editor
    {
        const int MaxVisibleBrushRows=8;
        const float BrushDragHandleWidth=16f;
        const float BrushRowInset=2f;
        const float BrushRowPadding=4f;

        ReorderableList brushList;
        SerializedProperty entriesProperty;
        BrushSource listSource;
        Vector2 listScroll;
        bool reorderPending;

        void OnSceneGUI()
        {
            if (ToolManager.activeContextType==typeof(WorldFlowToolContext)) return;
            VolumeTool.DrawSourceBounds((BrushSource)target);
        }

        public override void OnInspectorGUI()
        {
            var source=(BrushSource)target;
            if (source==null) return;
            serializedObject.Update();
            var entries=serializedObject.FindProperty("shapes").FindPropertyRelative("entries");
            entriesProperty=entries;
            EnsureList(source,entries);
            brushList.draggable=!source.Locked;
            EnsureSingleBrushActive(source);
            SyncListSelection(source,entries.arraySize);

            EditorGUILayout.LabelField("Brushes",EditorStyles.boldLabel);
            EditorGUILayout.LabelField("Drag to reorder. Child Brush Sources follow hierarchy order.",EditorStyles.miniLabel);
            DrawBrushList(entries);

            bool listChanged=serializedObject.ApplyModifiedProperties();
            if (listChanged || reorderPending)
            {
                source.Refresh();
                reorderPending=false;
                SceneView.RepaintAll();
            }
            serializedObject.Update();
            entries=serializedObject.FindProperty("shapes").FindPropertyRelative("entries");
            entriesProperty=entries;
            SyncListSelection(source,entries.arraySize);

            int selectedIndex=brushList.index;
            if (selectedIndex>=0 && selectedIndex<entries.arraySize)
                DrawSelectedBrush(source,entries,selectedIndex);
            else EditorGUILayout.LabelField("Select a brush to edit its settings.",EditorStyles.centeredGreyMiniLabel);

            if (serializedObject.ApplyModifiedProperties())
            {
                source.Refresh();
                SceneView.RepaintAll();
            }

            selectedIndex=brushList.index;
            DrawActions(source,selectedIndex);
        }

        void EnsureList(BrushSource source,SerializedProperty entries)
        {
            if (brushList!=null && listSource==source) return;
            listSource=source;
            listScroll=Vector2.zero;
            reorderPending=false;
            brushList=new ReorderableList(serializedObject,entries,true,false,false,false)
            {
                displayAdd=false,
                displayRemove=false,
                headerHeight=0,
                footerHeight=0,
                elementHeight=EditorGUIUtility.singleLineHeight+BrushRowPadding,
                drawElementCallback=DrawBrushRow,
                onSelectCallback=SelectBrush,
                onReorderCallback=_=>reorderPending=true
            };
        }

        void DrawBrushList(SerializedProperty entries)
        {
            if (entries.arraySize==0)
            {
                EditorGUILayout.LabelField("No brushes",EditorStyles.centeredGreyMiniLabel);
                return;
            }

            float contentHeight=brushList.GetHeight();
            float visibleHeight=Mathf.Min(contentHeight,brushList.elementHeight*MaxVisibleBrushRows);
            Rect viewport=GUILayoutUtility.GetRect(0,visibleHeight,GUILayout.ExpandWidth(true));
            Rect content=new(0,0,viewport.width,contentHeight);
            listScroll=GUI.BeginScrollView(viewport,listScroll,content,false,contentHeight>visibleHeight);
            brushList.DoList(new Rect(0,0,content.width,contentHeight));
            GUI.EndScrollView();
        }

        void DrawBrushRow(Rect rect,int index,bool active,bool focused)
        {
            var entries=entriesProperty;
            if (index<0 || index>=entries.arraySize) return;
            var entry=entries.GetArrayElementAtIndex(index);
            var kind=(BrushKind)entry.FindPropertyRelative("kind").intValue;
            var row=new Rect(rect.x+BrushDragHandleWidth,rect.y+BrushRowInset,
                rect.width-BrushDragHandleWidth-BrushRowInset,EditorGUIUtility.singleLineHeight);
            var lockRect=new Rect(row.xMax-row.height,row.y,row.height,row.height);
            EditorGUI.LabelField(new Rect(row.x,row.y,row.width-row.height,row.height),$"{index+1}. {kind}");
            using (new EditorGUI.DisabledScope(listSource.Locked))
                EditorGUI.PropertyField(lockRect,entry.FindPropertyRelative("locked"),GUIContent.none);
        }

        void SelectBrush(ReorderableList list)
        {
            var source=(BrushSource)target;
            if (source==null || list.index<0 || list.index>=source.shapes.entries.Count) return;
            VolumeTool.SetActiveShape(source,source.shapes.entries[list.index]);
            Repaint();
        }

        void EnsureSingleBrushActive(BrushSource source)
        {
            if (source.shapes.entries.Count!=1 || Selection.activeGameObject!=source.gameObject) return;
            var shape=source.shapes.entries[0];
            if (!shape.locked && !VolumeTool.IsActiveShape(source,shape)) VolumeTool.SetActiveShape(source,shape);
        }

        void SyncListSelection(BrushSource source,int count)
        {
            int activeIndex=ActiveIndex(source);
            if (activeIndex>=0) brushList.index=activeIndex;
            else if (count==1) brushList.index=0;
            else if (brushList.index>=count) brushList.index=-1;
        }

        static int ActiveIndex(BrushSource source) => VolumeTool.ActiveShapeIndex(source);

        static void DrawSelectedBrush(BrushSource source,SerializedProperty entries,int index)
        {
            var entry=entries.GetArrayElementAtIndex(index);
            var shape=source.shapes.entries[index];
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField($"{index+1}. {shape.kind}",EditorStyles.boldLabel);
                using (new EditorGUI.DisabledScope(source.Locked || shape.locked))
                    BrushFields.Fields(entry,source.Owner,true);
                if (shape.error!=null) EditorGUILayout.HelpBox(shape.error,MessageType.Warning);
            }
        }

        void DrawActions(BrushSource source,int selectedIndex)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                using (new EditorGUI.DisabledScope(source.Locked))
                    if (GUILayout.Button("Add Brush",EditorStyles.miniButton)) AddBrush(source);
                using (new EditorGUI.DisabledScope(source.Locked || selectedIndex<0 || selectedIndex>=source.shapes.entries.Count))
                {
                    if (GUILayout.Button("Duplicate",EditorStyles.miniButton)) DuplicateBrush(source,selectedIndex);
                    if (GUILayout.Button("Remove",EditorStyles.miniButton)) RemoveBrush(source,selectedIndex);
                }
            }
        }

        void AddBrush(BrushSource source)
        {
            Change(source,"Add brush",()=>source.shapes.entries.Add(new BrushShape()));
            serializedObject.Update();
            brushList.index=-1;
            EnsureSingleBrushActive(source);
            SyncListSelection(source,source.shapes.entries.Count);
            Repaint();
        }

        void DuplicateBrush(BrushSource source,int index)
        {
            BrushShape copy=null;
            Change(source,"Duplicate brush",()=>
            {
                copy=JsonUtility.FromJson<BrushShape>(JsonUtility.ToJson(source.shapes.entries[index]));
                copy.id=Guid.NewGuid().ToString("N");
                source.shapes.entries.Insert(index+1,copy);
            });
            serializedObject.Update();
            brushList.index=index+1;
            VolumeTool.SetActiveShape(source,copy);
            Repaint();
        }

        void RemoveBrush(BrushSource source,int index)
        {
            Change(source,"Remove brush",()=>source.shapes.entries.RemoveAt(index));
            serializedObject.Update();
            VolumeTool.HasActiveShapeSelection();
            brushList.index=ActiveIndex(source);
            Repaint();
        }

        static void Change(BrushSource source,string undoName,Action action)
        {
            Undo.RecordObject(source,undoName);
            action();
            EditorUtility.SetDirty(source);
            PrefabUtility.RecordPrefabInstancePropertyModifications(source);
            source.Refresh();
        }
    }
}
