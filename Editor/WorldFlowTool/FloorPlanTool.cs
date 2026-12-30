using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;
using PiDev.WorldFlow.Core;
using PiDev.WorldFlow.FloorPlan;
using PiDev.WorldFlow.Editor.UI;
using static PiDev.WorldFlow.FloorPlan.SketchGeometry;

namespace PiDev.WorldFlow.Editor
{
    internal static partial class FloorPlanTool
    {
        const float StoreyHeight=3, PickPixels=9, PointPixels=5, PanelHeight=480;
        internal static DrawingPlan plan;
        static SketchPath path=SketchPath.Polygon;
        static SketchMode generation;
        static readonly List<Vector2> draft=new();
        static bool drawing;
        static string selected;
        static int reference=-1,point=-1,segment=-1,capture,undo;
        static EditorWindow surface;
        static Vector2 scroll,origin,initialA,initialB;
        static Sketch Current=>plan!=null?plan.sketches.Find(s=>s.id==selected):null;

        internal static void Open(GameObject parent)
        {
            var owner=parent.GetComponentInParent<CanvasElement>();
            if (owner!=null && owner.IsLocked()) return;
            var found=parent.GetComponentInChildren<DrawingPlan>();
            if (found==null) found=AddPlane(parent.transform,false,null);
            Select(found);
            Selection.activeGameObject=parent;
            WorldFlowEditor.SetActiveCoreObjectTool(WorldFlowEditorContext.CoreObjectTool.FloorPlan);
        }

        static DrawingPlan AddPlane(Transform parent,bool vertical,DrawingPlan previous)
        {
            var go=new GameObject(vertical?"Elevation":"Floor Plane");
            Undo.RegisterCreatedObjectUndo(go,"Add drawing plane");
            go.transform.SetParent(parent,false);
            var result=Undo.AddComponent<DrawingPlan>(go);
            Undo.RecordObject(result.Plane,"Configure plane");
            result.Plane.vertical=vertical;
            if (previous!=null && !vertical)
            {
                go.transform.localPosition=previous.transform.localPosition+Vector3.up*StoreyHeight;
                go.transform.localRotation=previous.transform.localRotation;
                result.Plane.lower=previous.Plane;
                Undo.RecordObject(previous.Plane,"Set upper plane");
                previous.Plane.upper=result.Plane;
                PrefabUtility.RecordPrefabInstancePropertyModifications(previous.Plane);
                previous.Changed();
            }
            return result;
        }

        internal static void Select(DrawingPlan next)
        {
            if (plan==next) return;
            Cancel();
            plan=next;
            selected=null; point=segment=reference=-1;
            Repaint();
        }

        internal static void Cancel()
        {
            if (capture!=0 && GUIUtility.hotControl==capture) GUIUtility.hotControl=0;
            capture=0; surface=null;
            draft.Clear();
            drawing=false;
        }

        static void Repaint()
        {
            SceneView.RepaintAll();
            DrawingPlanWindow.Refresh();
        }

        static void Changed()
        {
            EditorUtility.SetDirty(plan);
            PrefabUtility.RecordPrefabInstancePropertyModifications(plan);
            plan.Changed();
            Repaint();
        }

        static void Add(IEnumerable<Vector2> points,SketchPath kind)
        {
            Undo.RecordObject(plan,"Draw FloorPlan sketch");
            var sketch=new Sketch { name=generation+" "+(plan.sketches.Count+1),path=kind,mode=generation };
            foreach (var p in points) sketch.points.Add(new SketchPoint { position=p });
            plan.sketches.Add(sketch);
            selected=sketch.id; reference=point=segment=-1;
            Cancel();
            Changed();
        }

        static void Commit()
        {
            if (draft.Count<(path is SketchPath.Polygon or SketchPath.ClosedSpline?3:2)) return;
            Add(draft,path);
        }

        internal static void Panel(bool window=false)
        {
            if (!window && (plan==null || plan.Owner!=WorldFlowEditor.context.Object))
            { EditorGUILayout.HelpBox("Use Draw on the active building.",MessageType.Info); return; }
            using var scrolling=new EditorGUILayout.ScrollViewScope(scroll,GUILayout.MaxHeight(window?Screen.height:PanelHeight));
            scroll=scrolling.scrollPosition;
            var next=(DrawingPlan)EditorGUILayout.ObjectField("Plane",plan,typeof(DrawingPlan),true);
            if (next!=plan) Select(next);
            if (plan==null) return;
            using var disabled=new EditorGUI.DisabledScope(!plan.Editable);
            var bar=new WfToolbar(EditorGUIUtility.singleLineHeight);
            bool Button(string name)=>bar.Button(WorldFlowIcons.Get("wfFloorPlan",name,name,ContentType.Text));
            bar.Begin(EditorGUILayout.GetControlRect());
            bool upper=Button("+ Floor"),vertical=Button("+ Elevation");
            if (!window && Button("Window")) DrawingPlanWindow.Open(plan);
            bar.End();
            if (upper || vertical) Select(AddPlane(plan.transform.parent,vertical,plan));
            if (plan.transform.parent!=null)
            {
                var planes=plan.transform.parent.GetComponentsInChildren<DrawingPlan>();
                int index=Array.IndexOf(planes,plan);
                if (index>=0 && planes.Length>1)
                {
                    int choice=EditorGUILayout.Popup("Active",index,Array.ConvertAll(planes,p=>p.name+" • "+p.transform.localPosition.y.ToString("G4")));
                    if (index!=choice) Select(planes[choice]);
                }
            }
            using (var planeData=new SerializedObject(plan.Plane))
            {
                foreach (string property in new[]{"size","grid","upper","lower"})
                    EditorGUILayout.PropertyField(planeData.FindProperty(property));
                if (planeData.ApplyModifiedProperties()) { plan.Changed(); Repaint(); }
            }
            path=(SketchPath)EditorGUILayout.EnumPopup("Path",path);
            generation=(SketchMode)EditorGUILayout.EnumPopup("Build",generation);
            bar.Begin(EditorGUILayout.GetControlRect());
            if (Button("Select")) Cancel();
            if (Button("Draw")) { Cancel(); drawing=true; }
            if (Button("Finish")) Commit();
            if (Button("Cancel")) Cancel();
            bar.End();
            EditorGUILayout.HelpBox(drawing?"Click points. Return or double-click finishes. Escape cancels.":"Drag points or segments. Shift-click a segment to insert a point.",MessageType.None);
            if (GUILayout.Button("Import SVG / DWG / DXF reference"))
            {
                string file=EditorUtility.OpenFilePanelWithFilters("Reference drawing","",new[]{"Drawing","svg,dwg,dxf"});
                if (!string.IsNullOrEmpty(file))
                {
                    try
                    {
                        var entities=ReferenceImporter.Read(file);
                        Undo.RecordObject(plan,"Import drawing reference");
                        reference=plan.references.Count;
                        plan.references.AddRange(entities);
                        Changed();
                    }
                    catch (Exception ex) { Debug.LogError("Reference import failed. "+ex.Message,plan); }
                }
            }
            using var data=new SerializedObject(plan);
            if (plan.references.Count>0)
            {
                reference=EditorGUILayout.IntSlider("Entity",Mathf.Clamp(reference,0,plan.references.Count-1),0,plan.references.Count-1);
                var entity=data.FindProperty("references").GetArrayElementAtIndex(reference);
                EditorGUILayout.PropertyField(entity,new GUIContent(plan.references[reference].source),true);
                if (GUILayout.Button("Convert selected entity"))
                {
                    var r=plan.references[reference];
                    var pts=new List<Vector2>();
                    for (int i=0;i<r.points.Count;i++) pts.Add(r.Point(i));
                    Add(pts,r.closed?SketchPath.Polygon:SketchPath.Polyline);
                    GUIUtility.ExitGUI();
                }
            }
            if (plan.sketches.Count>0)
            {
                int index=plan.sketches.IndexOf(Current);
                int choice=EditorGUILayout.Popup("Sketch",index,plan.sketches.ConvertAll(s=>s.name).ToArray());
                if (choice!=index && choice>=0) { selected=plan.sketches[choice].id; point=segment=-1; Repaint(); }
                if (choice>=0)
                {
                    var prop=data.FindProperty("sketches").GetArrayElementAtIndex(choice);
                    EditorGUILayout.PropertyField(prop.FindPropertyRelative("locked"));
                    using var locked=new EditorGUI.DisabledScope(Current.locked);
                    bar.Begin(EditorGUILayout.GetControlRect());
                    bool back=Button("Send back"),front=Button("Bring front"),remove=Button("Delete");
                    bar.End();
                    if (back || front || remove)
                    {
                        var items=data.FindProperty("sketches");
                        if (remove) items.DeleteArrayElementAtIndex(choice);
                        else items.MoveArrayElement(choice,back?0:items.arraySize-1);
                        data.ApplyModifiedProperties();
                        Changed();
                        GUIUtility.ExitGUI();
                    }
                    EditorGUILayout.PropertyField(prop,true);
                }
            }
            EditorGUILayout.PropertyField(data.FindProperty("proxy"));
            EditorGUILayout.PropertyField(data.FindProperty("partitions"));
            if (data.ApplyModifiedProperties()) { plan.Changed(); Repaint(); }
            foreach (var message in plan.diagnostics) EditorGUILayout.HelpBox(message,MessageType.Warning);
            EditorGUILayout.LabelField($"Outputs {plan.outputs.Count}   Adjacencies {plan.rooms.connections.Count}   Cuts {plan.continuity.Count}");
            if (GUILayout.Button("Bake independent meshes")) PlanBake.Bake(plan);
        }

        internal static void Scene(SceneView scene)
        {
            if (plan==null || !plan.isActiveAndEnabled || plan.Owner!=WorldFlowEditor.context.Object ||
                SceneVisibilityManager.instance.IsHidden(plan.gameObject) || SceneVisibilityManager.instance.IsPickingDisabled(plan.gameObject)) return;
            var plane=plan.Plane;
            Vector2 ScreenPoint(Vector2 p)=>HandleUtility.WorldToGUIPoint(plane.World(p));
            Vector2 Local(Vector2 p)
            {
                Ray ray=HandleUtility.GUIPointToWorldRay(p);
                var surfacePlane=new Plane(plane.Matrix.inverse.transpose.MultiplyVector(Vector3.up),plane.World(Vector2.zero));
                return surfacePlane.Raycast(ray,out float distance)?plane.Project(ray.GetPoint(distance)):new Vector2(float.PositiveInfinity,0);
            }
            Handles.BeginGUI();
            try { Canvas(scene,new Rect(Vector2.zero,scene.position.size),ScreenPoint,Local,true); }
            finally { Handles.EndGUI(); }
        }

        internal static void Canvas(EditorWindow window,Rect area,Func<Vector2,Vector2> screen,Func<Vector2,Vector2> local,bool scene)
        {
            var e=Event.current;
            int id=GUIUtility.GetControlID("FloorPlan.Path".GetHashCode(),FocusType.Passive);
            if (surface!=null && surface!=window) return;
            if (capture!=0 && (GUIUtility.hotControl!=capture || e.type==EventType.Ignore)) { Cancel(); return; }
            if (e.type==EventType.KeyDown && !EditorGUIUtility.editingTextField)
            {
                if (e.keyCode==KeyCode.Escape)
                {
                    if (capture!=0) Undo.RevertAllDownToGroup(undo);
                    Cancel(); e.Use(); Repaint(); return;
                }
                if (drawing && e.keyCode==KeyCode.Return) { Commit(); e.Use(); return; }
            }
            if (plan==null) return;
            if (e.type==EventType.Layout && scene && plan.Editable && !e.alt) HandleUtility.AddDefaultControl(id);
            if (e.type is EventType.Layout or EventType.Used) return;
            var lines=Visible(plan);
            var plane=plan.Plane;
            Vector2 mouse=e.mousePosition;
            Vector2 raw=local(mouse);
            float radius=(local(mouse+Vector2.right*PickPixels)-raw).magnitude;
            bool valid=!float.IsInfinity(raw.x) && !float.IsNaN(raw.x);
            Vector2 snapped=e.control || !valid?raw:Snap(plane,lines,raw,radius,capture!=0?selected:null).position;
            if (e.type==EventType.Repaint)
            {
                using var scope=new Handles.DrawingScope(Color.white);
                Vector2 half=plane.size*.5f;
                void Line(Vector2 a,Vector2 b)=>Handles.DrawLine(screen(a),screen(b));
                Handles.color=Color.gray;
                Vector2 corner=new(half.x,-half.y);
                Line(-half,corner); Line(corner,half); Line(half,-corner); Line(-corner,-half);
                foreach (var line in lines)
                {
                    Handles.color=line.sketch==null?(reference>=0 && reference<plan.references.Count && plan.references[reference].entity==line.id?Color.yellow:Color.gray):
                        line.sketch.id==selected?Color.cyan:Color.white;
                    Line(line.a,line.b);
                }
                if (Current!=null)
                foreach (var p in Current.points)
                    EditorGUI.DrawRect(new Rect(screen(p.position)-Vector2.one*PointPixels/2,Vector2.one*PointPixels),Color.cyan);
                Handles.color=Color.green;
                for (int i=1;i<draft.Count;i++) Line(draft[i-1],draft[i]);
                if (drawing && draft.Count>0 && area.Contains(mouse) && valid) Line(draft[^1],snapped);
                return;
            }
            if (e.type==EventType.MouseMove && drawing) window.Repaint();
            if (capture!=0 && e.type==EventType.MouseUp && e.button==0)
            {
                GUIUtility.hotControl=capture=0; surface=null;
                Undo.CollapseUndoOperations(undo);
                e.Use(); return;
            }
            if (e.alt || e.button!=0 || !plan.Editable || !valid) return;
            if (capture!=0 && e.type==EventType.MouseDrag)
            {
                var sketch=Current;
                if (sketch==null || sketch.locked) { Cancel(); return; }
                Undo.RecordObject(plan,"Edit FloorPlan path");
                if (point>=0) sketch.points[point].position=snapped;
                else
                {
                    sketch.points[segment].position=initialA+snapped-origin;
                    sketch.points[(segment+1)%sketch.points.Count].position=initialB+snapped-origin;
                }
                Changed(); e.Use(); return;
            }
            if (e.type!=EventType.MouseDown || !area.Contains(mouse) || GUIUtility.hotControl!=0 || scene && HandleUtility.nearestControl!=id) return;
            if (drawing)
            {
                if (Mathf.Abs(snapped.x)>plane.size.x/2 || Mathf.Abs(snapped.y)>plane.size.y/2) return;
                if (draft.Count>=3 && snapped==draft[0]) Commit();
                else
                {
                    if (draft.Count==0 || draft[^1]!=snapped) draft.Add(snapped);
                    if (path==SketchPath.Line && draft.Count==2 || e.clickCount>1) Commit();
                }
                e.Use(); Repaint(); return;
            }
            selected=null; point=segment=-1;
            float best=PickPixels;
            foreach (var s in plan.sketches)
            {
                if (!s.visible || s.locked) continue;
                for (int i=0;i<s.points.Count;i++)
                {
                    float d=Vector2.Distance(screen(s.points[i].position),mouse);
                    if (d>best) continue;
                    selected=s.id; point=i; best=d;
                }
            }
            if (point<0)
            foreach (var edge in lines)
            {
                if (edge.sketch!=null && edge.sketch.locked) continue;
                float d=HandleUtility.DistancePointToLineSegment(mouse,screen(edge.a),screen(edge.b));
                if (d>best) continue;
                best=d; selected=edge.sketch?.id; segment=edge.index;
                if (edge.sketch==null) reference=plan.references.FindIndex(r=>r.entity==edge.id);
            }
            if (Current!=null)
            {
                var s=Current;
                if (e.shift && segment>=0)
                {
                    Undo.RecordObject(plan,"Insert plan point");
                    s.points.Insert(segment+1,new SketchPoint { position=raw });
                    if (s.path==SketchPath.Line) s.path=SketchPath.Polyline;
                    Changed();
                }
                else
                {
                    Undo.IncrementCurrentGroup();
                    undo=Undo.GetCurrentGroup();
                    surface=window; GUIUtility.hotControl=capture=id;
                    origin=snapped;
                    if (segment>=0)
                    {
                        initialA=s.points[segment].position;
                        initialB=s.points[(segment+1)%s.points.Count].position;
                    }
                }
            }
            e.Use(); Repaint();
        }
    }
}
