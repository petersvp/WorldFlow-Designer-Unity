using System;
using PiDev.WorldFlow.Core;
using PiDev.WorldFlow.Terrain;
using PiDev.WorldFlow.Editor.UI;
using UnityEditor;
using UnityEngine;

namespace PiDev.WorldFlow.Editor
{
    class VolumeDraft : ScriptableObject { public BrushShape shape=new(); }

    static class VolumeTool
    {
        enum Placement { Collection, Child, Target }
        static bool creating=true;
        static Plane workPlane;
        static Quaternion orientation;
        static Vector3 surfaceOrigin;
        static GameObject observedSelection;
        const float MinimumExtent=.0001f;
        static VolumeDraft draft;
        static Placement placement;
        static GameObject target;
        static bool autoSetup=true;
        static BrushSource selected;
        static CanvasLayer selectedImage;
        static string selection;
        static int capture;
        static CanvasElement anchor;
        static Vector3 start, end;
        static SceneView view;
        static Vector2 scroll;
        static BrushShape Selected => selected!=null ? selected.shapes.entries.Find(s=>s.id==selection) : null;
        static VolumeDraft Draft
        {
            get
            {
                if (draft==null)
                {
                    draft=ScriptableObject.CreateInstance<VolumeDraft>();
                    draft.hideFlags=HideFlags.DontSave;
                }
                return draft;
            }
        }

        public static void Cancel()
        {
            if (capture!=0 && GUIUtility.hotControl==capture) GUIUtility.hotControl=0;
            capture=0;
            anchor=null;
            view=null;
        }

        public static void Close()
        {
            Cancel();
            if (draft!=null) UnityEngine.Object.DestroyImmediate(draft);
            selected=null;
            selectedImage=null;
            creating=true;
            observedSelection=null;
        }

        public static void ToolChanged()
        {
            Cancel();
            if (Tools.current is Tool.Move or Tool.Rotate or Tool.Scale or Tool.Transform) creating=false;
        }

        static void Select(BrushSource source,BrushShape shape)
        {
            Cancel();
            selected=source;
            selection=shape.id;
            selectedImage=null;
            creating=false;
            WorldFlowSubToolOverlay.ShowBrush();
            SceneView.RepaintAll();
        }

        static void SyncSelection(CanvasObject owner)
        {
            var go=Selection.activeGameObject;
            if (observedSelection==go) return;
            observedSelection=go;
            if (go==null) return;
            foreach (var host in go.GetComponents<BrushSource>())
                if (host.Owner==owner && host.shapes.entries.Count>0)
                {
                    Select(host,host.shapes.entries[0]);
                    break;
                }
        }

        static void PickEntry(CanvasObject owner)
        {
            var menu=new GenericMenu();
            int number=0;
            foreach (var host in BrushSource.Sources(owner))
                foreach (var item in host.shapes.entries)
                {
                    string label=$"{++number}. {host.name} • {item.kind} ({item.operation})";
                    menu.AddItem(new GUIContent(label),host==selected && item==Selected,()=>Select(host,item));
                }
            if (number==0) menu.AddDisabledItem(new GUIContent("No shapes"));
            menu.ShowAsContext();
        }

        [DrawGizmo(GizmoType.Selected)]
        static void DrawSelected(BrushSource host,GizmoType type)
        {
            if (UnityEditor.EditorTools.ToolManager.activeContextType==typeof(WorldFlowToolContext) &&
                WorldFlowEditor.context?.ActiveCoreObjectTool==WorldFlowEditorContext.CoreObjectTool.Volume) return;
            foreach (var item in host.shapes.entries) Draw(host.transform,item);
        }

        public static bool SelectedPanel()
        {
            var go=Selection.activeGameObject;
            if (go==null || !go.TryGetComponent<BrushSource>(out var host) || host.Owner==null ||
                (!host.standalone && host.Owner is TerrainFieldObject)) return false;
            SyncSelection(host.Owner);
            EditPanel(host.Owner);
            return true;
        }

        public static void Panel()
        {
            var owner=WorldFlowEditor.context.Object;
            if (owner==null) return;
            SyncSelection(owner);
            var bar=new WfToolbar(EditorGUIUtility.singleLineHeight);
            bar.BeginLayout();
            if (bar.Toggle(creating,WorldFlowIcons.Get("wfHull","Create","Draw a new shape",ContentType.Text),
                EditorStyles.miniButtonLeft,expandWidth:true) && !creating) { Cancel(); creating=true; }
            if (bar.Toggle(!creating,WorldFlowIcons.Get("wfHull","Edit","Pick an existing shape",ContentType.Text),
                EditorStyles.miniButtonRight,expandWidth:true) && creating) { Cancel(); creating=false; }
            bar.EndLayout();
            if (!creating) { EditPanel(owner); return; }
            using var scrolling=new EditorGUILayout.ScrollViewScope(scroll,GUILayout.MaxHeight(480));
            scroll=scrolling.scrollPosition;
            if (creating)
            {
                void Row(params BrushKind[] kinds)
                {
                    bar.BeginLayout();
                    for (int i=0;i<kinds.Length;i++)
                    {
                        var k=kinds[i];
                        string label=k switch { BrushKind.ProfileExtrusion=>"Extrude",BrushKind.ProfileSpin=>"Spin",_=>k.ToString() };
                        var style=i==0?EditorStyles.miniButtonLeft:i==kinds.Length-1?EditorStyles.miniButtonRight:EditorStyles.miniButtonMid;
                        if (bar.Toggle(Draft.shape.kind==k,WorldFlowIcons.Get("wfHull",label,k.ToString(),ContentType.Text),style,expandWidth:true))
                            Draft.shape.kind=k;
                    }
                    bar.EndLayout();
                }
                Row(BrushKind.Box,BrushKind.Cylinder,BrushKind.Wedge,BrushKind.Arch);
                Row(BrushKind.Stairs,BrushKind.Sphere,BrushKind.Cone,BrushKind.Pyramid);
                Row(BrushKind.Gable,BrushKind.Ring,BrushKind.Helix,BrushKind.Convex);
                Row(BrushKind.ProfileExtrusion,BrushKind.ProfileSpin,BrushKind.Text,BrushKind.Mesh);
                placement=(Placement)EditorGUILayout.EnumPopup("Placement",placement);
                if (placement==Placement.Target)
                    target=(GameObject)EditorGUILayout.ObjectField("Target",target,typeof(GameObject),true);
                autoSetup=EditorGUILayout.Toggle("Auto setup",autoSetup);
                using var data=new SerializedObject(Draft);
                BrushFields.Fields(data.FindProperty("shape"),owner,false);
                data.ApplyModifiedPropertiesWithoutUndo();
                if (Draft.shape.error!=null) EditorGUILayout.HelpBox(Draft.shape.error,MessageType.Warning);
                return;
            }
        }

        static void EditPanel(CanvasObject owner)
        {
            if (EditorGUILayout.DropdownButton(new GUIContent(Selected!=null && selected.Owner==owner
                ? selected.name+" • "+Selected.kind : "Select shape"),FocusType.Passive)) PickEntry(owner);
            using var scrolling=new EditorGUILayout.ScrollViewScope(scroll,GUILayout.MaxHeight(480));
            scroll=scrolling.scrollPosition;
            if (selectedImage!=null && selectedImage==WorldFlowEditor.context.Layer)
            {
                TerrainSculpt.DrawControls();
                return;
            }
            var shape=Selected;
            if (shape==null || selected.Owner!=owner || !selected.Active)
            { EditorGUILayout.HelpBox("Pick a brush or heightmap image in the Scene view.",MessageType.Info); return; }
            using var disabled=new EditorGUI.DisabledScope(selected.Locked);
            using var so=new SerializedObject(selected);
            var entry=so.FindProperty("shapes.entries").GetArrayElementAtIndex(selected.shapes.entries.IndexOf(shape));
            EditorGUILayout.PropertyField(entry.FindPropertyRelative("locked"));
            using var locked=new EditorGUI.DisabledScope(shape.locked);
            BrushFields.Fields(entry,owner,true);
            if (so.ApplyModifiedProperties()) selected.Refresh();
            if (shape.error!=null) EditorGUILayout.HelpBox(shape.error,MessageType.Warning);
            using var row=new EditorGUILayout.HorizontalScope();
            if (GUILayout.Button("Duplicate"))
            {
                var copy=Copy(shape);
                var host=selected;
                if (host.standalone)
                {
                    host=Undo.AddComponent<BrushSource>(selected.gameObject);
                    host.binding=selected.binding;
                    host.standalone=true;
                    Register(host,owner);
                }
                Undo.RecordObject(host,"Duplicate brush");
                host.shapes.entries.Add(copy);
                selected=host;
                selection=copy.id;
                Changed(host);
            }
            if (GUILayout.Button("Delete"))
            {
                Undo.RecordObject(selected,"Delete brush");
                selected.shapes.entries.Remove(shape);
                Changed(selected);
                if (selected.standalone) Undo.DestroyObjectImmediate(selected);
                selected=null;
            }
        }

        static BrushShape Copy(BrushShape shape)
        {
            var copy=JsonUtility.FromJson<BrushShape>(JsonUtility.ToJson(shape));
            copy.id=Guid.NewGuid().ToString("N");
            copy.order=DateTime.UtcNow.Ticks;
            return copy;
        }

        static void Changed(BrushSource source)
        {
            EditorUtility.SetDirty(source);
            PrefabUtility.RecordPrefabInstancePropertyModifications(source);
            source.Refresh();
            SceneView.RepaintAll();
        }

        static BrushSource Collection(GameObject go)
        {
            foreach (var host in go.GetComponents<BrushSource>()) if (!host.standalone) return host;
            return Undo.AddComponent<BrushSource>(go);
        }

        static void Register(BrushSource host,CanvasObject owner)
        {
            if (host.transform.IsChildOf(owner.transform)) return;
            var root=Collection(owner.gameObject);
            Undo.RecordObject(root,"Register brush");
            root.external.Add(host);
            Changed(root);
        }

        static void Commit(CanvasObject owner)
        {
            int group=Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Create volume");
            var shape=Copy(Draft.shape);
            shape.bound=autoSetup;
            GameObject go=anchor.gameObject;
            if (placement==Placement.Child)
            {
                go=new GameObject(shape.kind.ToString());
                Undo.RegisterCreatedObjectUndo(go,"Create volume");
                go.transform.SetParent(anchor.transform,false);
                go.layer=anchor.gameObject.layer;
                go.transform.SetLocalPositionAndRotation(shape.position,Quaternion.Euler(shape.rotation));
                shape.position=shape.rotation=Vector3.zero;
            }
            if (placement==Placement.Target) go=target;
            var host=placement==Placement.Collection?Collection(go):Undo.AddComponent<BrushSource>(go);
            Undo.RecordObject(host,"Create volume");
            host.standalone=placement!=Placement.Collection;
            if (placement==Placement.Target) { host.binding=anchor; Register(host,owner); }
            host.shapes.entries.Add(shape);
            Changed(host);
            selected=host;
            selectedImage=null;
            selection=shape.id;
            creating=false;
            Undo.CollapseUndoOperations(group);
            WorldFlowSubToolOverlay.ShowBrush();
        }

        public static void Scene(SceneView scene)
        {
            WorldFlowEditor.RefreshContext();
            var ctx=WorldFlowEditor.context;
            var owner=ctx.Object;
            var parent=ctx.Layer!=null?(CanvasElement)ctx.Layer:owner;
            int id=GUIUtility.GetControlID("WorldFlow.Volume".GetHashCode(),FocusType.Passive);
            Event e=Event.current;
            if (view!=null && view!=scene) return;
            if (capture!=0 && (GUIUtility.hotControl!=capture || anchor!=parent || e.type==EventType.Ignore ||
                e.type==EventType.KeyDown && e.keyCode==KeyCode.Escape))
            { Cancel(); if (e.type==EventType.KeyDown) e.Use(); scene.Repaint(); return; }
            if (owner==null || !owner.isEnabled || parent.IsLocked() || ctx.Layer!=null && !ctx.Layer.isEnabled ||
                Blocked(parent.gameObject))
            { Cancel(); return; }
            SyncSelection(owner);
            if (e.type==EventType.Repaint)
                foreach (var host in BrushSource.Sources(owner))
                {
                    if (Blocked(host.gameObject)) continue;
                    foreach (var item in host.shapes.entries)
                    {
                        bool highlight=host==selected && item==Selected;
                        if (item.visible || highlight) Draw(host.transform,item,highlight);
                    }
                }
            if (!creating) { TransformScene(owner,id); return; }
            if (placement==Placement.Target && (target==null || !target.scene.IsValid() || !target.activeInHierarchy ||
                Blocked(target) || target.GetComponentInParent<CanvasElement>() is CanvasElement element && element.IsLocked()))
            { Cancel(); return; }
            Transform frame=placement==Placement.Target?target.transform:parent.transform;
            if (e.alt || e.button==1) { Cancel(); return; }
            if (e.type==EventType.Layout) HandleUtility.AddDefaultControl(id);
            if (e.type==EventType.MouseDown && e.button==0 && GUIUtility.hotControl==0 && HandleUtility.nearestControl==id)
            {
                var ray=HandleUtility.GUIPointToWorldRay(e.mousePosition);
                bool found=HandleUtility.PlaceObject(e.mousePosition,out var contact,out var normal);
                float best=found?Vector3.Distance(ray.origin,contact):float.PositiveInfinity;
                foreach (var hit in Physics.RaycastAll(ray,Mathf.Infinity,Physics.AllLayers,QueryTriggerInteraction.Collide))
                {
                    if (hit.distance>=best || Blocked(hit.collider.gameObject)) continue;
                    best=hit.distance;
                    contact=hit.point;
                    normal=hit.normal;
                    found=true;
                }
                if (!found)
                {
                    normal=frame.up;
                    if (!new Plane(normal,frame.position).Raycast(ray,out var distance)) return;
                    contact=ray.GetPoint(distance);
                }
                if (normal.sqrMagnitude<MinimumExtent) normal=frame.up;
                if (owner is TerrainFieldObject ? Draft.shape.blend==DensityFieldObject.LayerBlendMode.Difference :
                    Draft.shape.operation==BrushOperation.Difference) normal=-normal;
                workPlane=new Plane(normal,contact);
                var axis=frame.localToWorldMatrix.transpose.MultiplyVector(normal).normalized;
                orientation=Quaternion.FromToRotation(Vector3.up,axis);
                surfaceOrigin=axis*Vector3.Dot(frame.InverseTransformPoint(contact),axis);
                if (!Point(out start)) return;
                view=scene;
                anchor=parent;
                capture=GUIUtility.hotControl=id;
                end=start;
                e.Use();
            }
            if (capture==0) return;
            var shape=Draft.shape;
            if (e.type==EventType.MouseDrag || e.type==EventType.MouseUp && e.button==0)
            {
                if (Point(out var hit)) end=hit;
                shape.position=surfaceOrigin+orientation*((start+end)*.5f);
                shape.rotation=orientation.eulerAngles;
                shape.width=Mathf.Abs(start.x-end.x);
                shape.depth=Mathf.Abs(start.z-end.z);
                if (e.type==EventType.MouseUp)
                {
                    if (shape.width>MinimumExtent && shape.depth>MinimumExtent)
                    {
                        shape.GetHulls();
                        if (shape.error==null) Commit(owner);
                    }
                    Cancel();
                }
                e.Use();
                scene.Repaint();
            }
            if (e.type==EventType.Repaint && start!=end) Draw(frame,shape);

            bool Point(out Vector3 point)
            {
                Ray ray=HandleUtility.GUIPointToWorldRay(e.mousePosition);
                point=default;
                if (!workPlane.Raycast(ray,out float distance)) return false;
                point=Quaternion.Inverse(orientation)*(frame.InverseTransformPoint(ray.GetPoint(distance))-surfaceOrigin);
                point.y=0;
                if (EditorSnapSettings.gridSnapEnabled || EditorSnapSettings.incrementalSnapActive)
                {
                    var step=EditorSnapSettings.move;
                    var origin=EditorSnapSettings.incrementalSnapActive && capture!=0 ? start : Vector3.zero;
                    float sx=step.x/frame.TransformVector(orientation*Vector3.right).magnitude;
                    float sz=step.z/frame.TransformVector(orientation*Vector3.forward).magnitude;
                    if (sx>0) point.x=origin.x+Mathf.Round((point.x-origin.x)/sx)*sx;
                    if (sz>0) point.z=origin.z+Mathf.Round((point.z-origin.z)/sz)*sz;
                }
                return true;
            }
        }

        static void TransformScene(CanvasObject owner,int id)
        {
            var e=Event.current;
            var mode=Tools.current;
            var shape=Selected;
            if (selectedImage!=null && selectedImage==WorldFlowEditor.context.Layer && !Blocked(selectedImage.gameObject))
            {
                Transform tr=selectedImage.transform;
                EditorGUI.BeginChangeCheck();
                var p=tr.position; var q=tr.rotation; var s=tr.localScale;
                if (mode==Tool.Move) p=Handles.PositionHandle(p,q);
                if (mode==Tool.Rotate) q=Handles.RotationHandle(q,p);
                if (mode==Tool.Scale) s=Handles.ScaleHandle(s,p,q,HandleUtility.GetHandleSize(p));
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(tr,"Transform heightmap");
                    tr.SetPositionAndRotation(p,q);
                    tr.localScale=s;
                    PrefabUtility.RecordPrefabInstancePropertyModifications(tr);
                }
            }
            if (shape!=null && selected.Owner==owner && selected.Active && !selected.Locked && !shape.locked && shape.visible && !Blocked(selected.gameObject))
            {
                Transform frame=selected.transform;
                var p=frame.TransformPoint(shape.position);
                var q=frame.rotation*Quaternion.Euler(shape.rotation);
                var s=shape.scale;
                EditorGUI.BeginChangeCheck();
                if (mode==Tool.Move) p=Handles.PositionHandle(p,Tools.pivotRotation==PivotRotation.Local?q:Quaternion.identity);
                if (mode==Tool.Rotate) q=Handles.RotationHandle(q,p);
                if (mode==Tool.Scale) s=Handles.ScaleHandle(s,p,q,HandleUtility.GetHandleSize(p));
                if (mode==Tool.Transform) Handles.TransformHandle(ref p,ref q,ref s);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(selected,"Transform volume");
                    shape.position=frame.InverseTransformPoint(p);
                    shape.rotation=(Quaternion.Inverse(frame.rotation)*q).eulerAngles;
                    shape.scale=s;
                    Changed(selected);
                }
            }
            if (e.alt) return;
            if (e.type==EventType.Layout) HandleUtility.AddDefaultControl(id);
            if (e.type!=EventType.MouseDown || e.button!=0 || GUIUtility.hotControl!=0 || HandleUtility.nearestControl!=id) return;
            Ray ray=HandleUtility.GUIPointToWorldRay(e.mousePosition);
            float best=float.PositiveInfinity;
            selected=null;
            selectedImage=null;
            foreach (var host in BrushSource.Sources(owner))
            {
                if (host.Locked || Blocked(host.gameObject)) continue;
                foreach (var brush in host.shapes.entries)
                {
                    if (!brush.visible || brush.locked) continue;
                    foreach (var face in BrushBoolean.Generate(brush,host.transform.localToWorldMatrix,brush.id,showHulls:true))
                    {
                        if (!face.plane.Raycast(ray,out float d) || d>=best) continue;
                        var p=ray.GetPoint(d);
                        bool hit=true;
                        Vector3 a=face.loop[^1].position;
                        foreach (var v in face.loop)
                        {
                            if (Vector3.Dot(Vector3.Cross(v.position-a,p-a),face.plane.normal)<0) { hit=false; break; }
                            a=v.position;
                        }
                        if (hit) { best=d; selected=host; selection=brush.id; }
                    }
                }
            }
            foreach (var layer in owner.GetComponentsInChildren<CanvasLayer>())
            {
                if (!layer.isEnabled || !layer.isActiveAndEnabled || layer.IsLocked() || layer.GetComponentInParent<CanvasObject>()!=owner ||
                    Blocked(layer.gameObject)) continue;
                Bounds bounds;
                switch (layer)
                {
                    case ImageHeightfieldLayer height: bounds=height.imageBounds; break;
                    case HeightmapDensityFieldLayer density: bounds=density.ProjectionBounds; break;
                    case HeightFieldHermiteLayer hermite: bounds=hermite.ProjectionBounds; break;
                    default: continue;
                }
                var m=layer.transform.worldToLocalMatrix;
                Ray local=new Ray(m.MultiplyPoint3x4(ray.origin),m.MultiplyVector(ray.direction));
                if (!bounds.IntersectRay(local,out float t)) continue;
                float distance=Vector3.Distance(ray.origin,layer.transform.TransformPoint(local.GetPoint(t)));
                if (distance<best) { best=distance; selectedImage=layer; }
            }
            if (selectedImage!=null) { selected=null; Selection.activeGameObject=selectedImage.gameObject; }
            e.Use();
            WorldFlowSubToolOverlay.ShowBrush();
            SceneView.RepaintAll();
        }

        static bool Blocked(GameObject go) => SceneVisibilityManager.instance.IsHidden(go) ||
            SceneVisibilityManager.instance.IsPickingDisabled(go);

        static void Draw(Transform frame,BrushShape shape,bool highlight=true)
        {
            var color=shape.operation==BrushOperation.Difference ||
                shape.blend==DensityFieldObject.LayerBlendMode.Difference?Color.red:Color.cyan;
            if (!highlight) color.a=.4f;
            using var scope=new Handles.DrawingScope(color);
            foreach (var face in BrushBoolean.Generate(shape,frame.localToWorldMatrix,shape.id,showHulls:true))
            {
                Vector3 p=face.loop[^1].position;
                foreach (var v in face.loop) { Handles.DrawLine(p,v.position); p=v.position; }
            }
            if (highlight) Handles.Label(frame.TransformPoint(shape.position),$"{shape.width:G4} × {shape.height:G4} × {shape.depth:G4}");
        }
    }
}
