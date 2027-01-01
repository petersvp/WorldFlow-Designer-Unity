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
        enum PlacementPlane { Raycast, XZ, YZ, XY, Normal }
        enum PlacementPhase { Idle, Footprint, Height, Commit }
        enum ShapeMode { Shape, Face, Edge, Vertex }
        const float ToolbarHeight=26f;
        const float BoundsLabelOffset=1f;
        const float BoundsAlpha=.32f;
        const float InactiveShapeAlpha=.08f;
        const float StairStepHandleSize=.075f;
        const float CornerHandleSize=.075f;
        const float EdgeHandleSize=.06f;
        const float FaceHandleSize=.065f;
        const float ShiftSnapMultiplier=.25f;
        static ShapeMode shapeMode;
        static PlacementPlane placementPlane=PlacementPlane.XZ;
        static Plane workPlane;
        static Plane heightPlane;
        static Quaternion orientation;
        static Vector3 surfaceOrigin;
        static GameObject observedSelection;
        static CanvasObject observedOwner;
        const float MinimumExtent=.0001f;
        static VolumeDraft draft;
        static Placement placement;
        static GameObject target;
        static BrushSource selected;
        static string selection;
        static int capture;
        static CanvasElement anchor;
        static Vector3 start, end;
        static SceneView view;
        static PlacementPhase phase;
        static float heightReference, startingHeight;
        static BrushShape Selected => selected!=null ? selected.shapes.entries.Find(s=>s.id==selection) : null;
        static bool HasPlacementHeight(BrushKind kind) =>
            kind is not (BrushKind.ProfileSpin or BrushKind.ProfileExtrusion or BrushKind.Text or BrushKind.Mesh or BrushKind.Convex);
        static float ShapeHeight(BrushShape shape) => shape.kind==BrushKind.Arch?shape.spring+shape.rise:shape.height;

        static void PlaneModes(WfToolbar bar)
        {
            bar.BeginLayout();
            GUILayout.FlexibleSpace();
            void PlaneButton(PlacementPlane plane,string label,string tooltip)
            {
                bool active=placementPlane==plane;
                GUIStyle style=plane==PlacementPlane.XZ?EditorStyles.miniButtonLeft:
                    plane==PlacementPlane.Normal?EditorStyles.miniButtonRight:EditorStyles.miniButtonMid;
                if (bar.Toggle(active,new GUIContent(label,tooltip+" Toggle off for Raycast."),bar.CreateButtonStyle(style))!=active)
                    placementPlane=active?PlacementPlane.Raycast:plane;
            }
            PlaneButton(PlacementPlane.XZ,"XZ","Draw the footprint on the local XZ ground plane.");
            PlaneButton(PlacementPlane.YZ,"YZ","Draw the footprint on the local YZ plane.");
            PlaneButton(PlacementPlane.XY,"XY","Draw the footprint on the local XY plane.");
            PlaneButton(PlacementPlane.Normal,"Nm","Draw on the picked surface-normal plane.");
            GUILayout.FlexibleSpace();
            bar.EndLayout();
        }
        static VolumeDraft Draft
        {
            get
            {
                if (draft==null)
                {
                    draft=ScriptableObject.CreateInstance<VolumeDraft>();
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
            phase=PlacementPhase.Idle;
        }

        public static void Close()
        {
            Cancel();
            if (draft!=null) UnityEngine.Object.DestroyImmediate(draft);
            selected=null;
            selection=null;
            observedSelection=null;
            observedOwner=null;
            shapeMode=ShapeMode.Shape;
        }

        public static void ToolChanged() => Cancel();

        internal static bool IsActiveShape(BrushSource source,BrushShape shape) =>
            selected==source && Selected==shape;

        internal static int ActiveShapeIndex(BrushSource source)
        {
            if (source==null || selected!=source) return -1;
            for (int i=0;i<source.shapes.entries.Count;i++)
                if (source.shapes.entries[i].id==selection) return i;
            return -1;
        }

        internal static bool HasTransformHandleTarget
        {
            get
            {
                if (Tools.current!=Tool.Move && Tools.current!=Tool.Rotate && Tools.current!=Tool.Scale &&
                    Tools.current!=Tool.Transform) return false;
                var context=WorldFlowEditor.context;
                if (context==null || context.Object==null ||
                    context.ActiveCoreObjectTool!=WorldFlowEditorContext.CoreObjectTool.None ||
                    !HasActiveShapeSelection()) return false;
                var shape=Selected;
                return selected!=null && selected.Active && !selected.Locked && shape!=null &&
                    shape.visible && !shape.locked;
            }
        }

        internal static void SetActiveShape(BrushSource source,BrushShape shape)
        {
            if (source==null || shape==null || shape.locked) return;
            Cancel();
            selected=source;
            selection=shape.id;
            observedSelection=Selection.activeGameObject;
            observedOwner=source.Owner;
            SceneView.RepaintAll();
        }

        static void SyncSelection(CanvasObject owner)
        {
            var go=Selection.activeGameObject;
            var layer=WorldFlowEditor.context!=null && WorldFlowEditor.context.Object==owner?WorldFlowEditor.context.Layer:null;
            if (observedSelection==go && observedOwner==owner && selected!=null && selected.Owner==owner &&
                Selected!=null && SourceIsInSelection(selected,go,owner,layer)) return;
            observedSelection=go;
            observedOwner=owner;
            selected=null;
            selection=null;
            if (go==null) return;
            int shapeCount=0;
            BrushSource onlyHost=null;
            BrushShape onlyShape=null;
            foreach (var host in BrushSource.Sources(owner))
            {
                if (!SourceIsInSelection(host,go,owner,layer)) continue;
                foreach (var shape in host.shapes.entries)
                {
                    shapeCount++;
                    onlyHost=host;
                    onlyShape=shape;
                    if (shapeCount>1) return;
                }
            }
            if (shapeCount==1)
            {
                selected=onlyHost;
                selection=onlyShape.id;
            }
        }

        static bool SourceIsInSelection(BrushSource host,GameObject go,CanvasObject owner,CanvasLayer contextLayer)
        {
            if (go==null || host.Owner!=owner) return false;
            var selectedSource=go.GetComponent<BrushSource>();
            if (selectedSource!=null) return host==selectedSource;
            if (host.transform==go.transform || go.transform.IsChildOf(host.transform) || host.transform.IsChildOf(go.transform)) return true;
            var selectedLayer=go.GetComponent<CanvasLayer>();
            if (selectedLayer!=null) return host.Layer==selectedLayer;
            if (go.GetComponent<CanvasObject>()==owner || go==owner.gameObject) return true;
            if (contextLayer!=null && go.transform.IsChildOf(contextLayer.transform)) return host.Layer==contextLayer;
            return go.transform.IsChildOf(owner.transform);
        }

        [DrawGizmo(GizmoType.Selected)]
        static void DrawSelected(BrushSource host,GizmoType type)
        {
            if (UnityEditor.EditorTools.ToolManager.activeContextType==typeof(WorldFlowToolContext)) return;
            foreach (var item in host.shapes.entries) Draw(host.transform,item);
        }

        public static void Panel()
        {
            var owner=WorldFlowEditor.context.Object;
            if (owner==null) return;
            var bar=new WfToolbar(ToolbarHeight) { BackgroundStyle=new GUIStyle(GUIStyle.none) };
            bar.ButtonStyle=bar.CreateButtonStyle(EditorStyles.miniButton);
            void Row(params BrushKind[] kinds)
            {
                bar.BeginLayout();
                GUILayout.FlexibleSpace();
                for (int i=0;i<kinds.Length;i++)
                {
                    var kind=kinds[i];
                    string label=kind switch { BrushKind.ProfileExtrusion=>"Extrude",BrushKind.ProfileSpin=>"Spin",_=>kind.ToString() };
                    var style=i==0?EditorStyles.miniButtonLeft:
                        i==kinds.Length-1?EditorStyles.miniButtonRight:EditorStyles.miniButtonMid;
                    if (bar.Toggle(Draft.shape.kind==kind,WorldFlowIcons.Get("wfHull",label,kind.ToString(),ContentType.Text),bar.CreateButtonStyle(style)))
                        Draft.shape.kind=kind;
                }
                GUILayout.FlexibleSpace();
                bar.EndLayout();
            }
            Row(BrushKind.Box,BrushKind.Cylinder,BrushKind.Wedge,BrushKind.Arch);
            Row(BrushKind.Stairs,BrushKind.Sphere,BrushKind.Cone,BrushKind.Pyramid);
            Row(BrushKind.Gable,BrushKind.Ring,BrushKind.Helix,BrushKind.Convex);
            Row(BrushKind.ProfileExtrusion,BrushKind.ProfileSpin,BrushKind.Text,BrushKind.Mesh);
            PlaneModes(bar);
            placement=(Placement)EditorGUILayout.EnumPopup("Placement",placement);
            if (placement==Placement.Target)
                target=(GameObject)EditorGUILayout.ObjectField("Target",target,typeof(GameObject),true);
            NewShapeSettings(owner);
        }

        public static bool EditPanel()
        {
            var context=WorldFlowEditor.context;
            if (context==null || context.Object==null || TerrainSculpt.HasTerrainToolContext(context) ||
                UnityEditor.EditorTools.ToolManager.activeContextType==typeof(WorldFlowToolContext) &&
                context.ActiveCoreObjectTool!=WorldFlowEditorContext.CoreObjectTool.None) return false;
            SyncSelection(context.Object);
            bool activeShape=Selected!=null && selected!=null;
            if (!activeShape && !HasContextEditableShapes()) return false;
            if (activeShape && context.Object is CSG.ConstructiveSolidObject) DrawCombinedToolbar();
            else DrawModeToolbar();
            if (shapeMode==ShapeMode.Shape && activeShape)
                ActiveShapeSettings(context.Object,!(context.Object is CSG.ConstructiveSolidObject));
            else if (!activeShape) EditorGUILayout.LabelField("No shape selected",EditorStyles.centeredGreyMiniLabel);
            return true;

            void DrawCombinedToolbar()
            {
                using var data=new SerializedObject(selected);
                data.Update();
                var entries=data.FindProperty(nameof(BrushSource.shapes)).FindPropertyRelative(nameof(ShapeCollection.entries));
                int index=selected.shapes.entries.FindIndex(item=>item==Selected);
                if (index<0) { DrawModeToolbar(); return; }
                BrushFields.CsgToolbar(entries.GetArrayElementAtIndex(index),DrawModeButtons);
                if (data.ApplyModifiedProperties()) selected.Refresh();
            }

            void DrawModeToolbar()
            {
                var bar=new WfToolbar(ToolbarHeight) { BackgroundStyle=new GUIStyle(GUIStyle.none) };
                bar.ButtonStyle=bar.CreateButtonStyle(EditorStyles.miniButton);
                bar.BeginLayout();
                GUILayout.FlexibleSpace();
                DrawModeButtons(bar);
                GUILayout.FlexibleSpace();
                bar.EndLayout();
            }

            void DrawModeButtons(WfToolbar bar)
            {
                ModeButton(bar,ShapeMode.Shape,WorldFlowIcons.Get("wfHull","Shape","Shape mode",ContentType.Icon),EditorStyles.miniButtonLeft);
                ModeButton(bar,ShapeMode.Face,WorldFlowIcons.Get("Face","Face","Face mode",ContentType.Icon),EditorStyles.miniButtonMid);
                ModeButton(bar,ShapeMode.Edge,WorldFlowIcons.Get("Edge","Edge","Edge mode",ContentType.Icon),EditorStyles.miniButtonMid);
                ModeButton(bar,ShapeMode.Vertex,WorldFlowIcons.Get("Vertex","Vertex","Vertex mode",ContentType.Icon),EditorStyles.miniButtonRight);
            }

            void ModeButton(WfToolbar bar,ShapeMode mode,GUIContent content,GUIStyle style)
            {
                if (bar.Toggle(shapeMode==mode,content,bar.CreateButtonStyle(style)) && shapeMode!=mode)
                {
                    shapeMode=mode;
                    SceneView.RepaintAll();
                }
            }
        }

        public static bool HasContextEditableShapes()
        {
            var context=WorldFlowEditor.context;
            if (UnityEditor.EditorTools.ToolManager.activeContextType!=typeof(WorldFlowToolContext) ||
                context==null || context.Object==null || context.SelectedObject==null) return false;
            return SelectionShapeCount(context.Object,context.SelectedObject)>0;
        }

        public static bool HasActiveShapeSelection()
        {
            var context=WorldFlowEditor.context;
            if (context==null || context.Object==null || context.SelectedObject==null) return false;
            SyncSelection(context.Object);
            return selected!=null && Selected!=null && selected.Owner==context.Object;
        }

        public static bool HasShapeCollectionSelection()
        {
            var context=WorldFlowEditor.context;
            if (context==null || context.Object==null || context.SelectedObject==null) return false;
            return SelectionShapeCount(context.Object,context.SelectedObject)>1;
        }

        public static bool EditShapesPanel()
        {
            if (TerrainSculpt.HasTerrainToolContext(WorldFlowEditor.context) ||
                UnityEditor.EditorTools.ToolManager.activeContextType==typeof(WorldFlowToolContext) ||
                HasActiveShapeSelection() || !HasShapeCollectionSelection()) return false;
            if (GUILayout.Button("Edit Shapes")) WorldFlowEditor.ActivateContext();
            return true;
        }

        static int SelectionShapeCount(CanvasObject owner,GameObject go)
        {
            int count=0;
            var context=WorldFlowEditor.context;
            var layer=context!=null && context.Object==owner?context.Layer:null;
            foreach (var host in BrushSource.Sources(owner))
                if (SourceIsInSelection(host,go,owner,layer)) count+=host.shapes.entries.Count;
            return count;
        }

        static void ActiveShapeSettings(CanvasObject owner,bool includeShapeToolbar)
        {
            var shape=Selected;
            if (selected==null || selected.Owner!=owner || !selected.Active || shape==null) return;
            using var data=new SerializedObject(selected);
            data.Update();
            var entries=data.FindProperty(nameof(BrushSource.shapes)).FindPropertyRelative(nameof(ShapeCollection.entries));
            int index=selected.shapes.entries.FindIndex(item=>item==shape);
            if (index<0) return;
            using (new EditorGUI.DisabledScope(selected.Locked || shape.locked))
                BrushFields.Fields(entries.GetArrayElementAtIndex(index),owner,true,false,includeShapeToolbar);
            if (data.ApplyModifiedProperties()) selected.Refresh();
            if (shape.error!=null) EditorGUILayout.HelpBox(shape.error,MessageType.Warning);
        }

        static void NewShapeSettings(CanvasObject owner)
        {
            using var data=new SerializedObject(Draft);
            data.Update();
            BrushFields.Fields(data.FindProperty(nameof(VolumeDraft.shape)),owner,false,false);
            data.ApplyModifiedProperties();
        }

        static void Changed(BrushSource source)
        {
            EditorUtility.SetDirty(source);
            PrefabUtility.RecordPrefabInstancePropertyModifications(source);
            source.Refresh();
            SceneView.RepaintAll();
        }

        static BrushShape Copy(BrushShape shape)
        {
            var copy=JsonUtility.FromJson<BrushShape>(JsonUtility.ToJson(shape));
            copy.id=System.Guid.NewGuid().ToString("N");
            return copy;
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
            Selection.activeGameObject=host.gameObject;
            WorldFlowEditor.RefreshContext();
            bool onlyShapeInSelection=SelectionShapeCount(owner,host.gameObject)==1;
            selected=onlyShapeInSelection?host:null;
            selection=onlyShapeInSelection?shape.id:null;
            observedSelection=host.gameObject;
            observedOwner=owner;
            Undo.CollapseUndoOperations(group);
            WorldFlowSubToolOverlay.ShowBrush();
        }

        public static void DrawAll()
        {
            if (Event.current.type!=EventType.Repaint) return;
            var owner=WorldFlowEditor.context.Object;
            if (owner==null || !owner.isEnabled) return;
            SyncSelection(owner);
            foreach (var host in BrushSource.Sources(owner))
            {
                if (Blocked(host.gameObject)) continue;
                foreach (var item in host.shapes.entries)
                {
                    bool highlight=host==selected && item==Selected;
                    if (item.visible || highlight) Draw(host.transform,item,highlight);
                }
            }
        }

        public static void DrawAllBounds()
        {
            var context=WorldFlowEditor.context;
            if (shapeMode!=ShapeMode.Shape || context==null ||
                context.ActiveCoreObjectTool!=WorldFlowEditorContext.CoreObjectTool.None) return;
            var owner=context.Object;
            if (owner==null || !owner.isEnabled) return;
            SyncSelection(owner);
            var shape=Selected;
            if (selected==null || selected.Owner!=owner || !selected.Active || selected.Locked ||
                shape==null || shape.locked || !shape.visible || Blocked(selected.gameObject)) return;
            DrawShapeBounds(selected.transform,shape,selected);
        }

        public static void DrawActiveShapeTransform()
        {
            if (!HasTransformHandleTarget) return;
            var source=selected;
            var shape=Selected;
            if (shape.kind==BrushKind.Box && Tools.current==Tool.Scale) return;
            var host=source.transform;
            Quaternion shapeRotation=Quaternion.Euler(shape.rotation);
            Quaternion worldRotation=host.rotation*shapeRotation;
            Vector3 centerOffset=shape.kind==BrushKind.Box
                ?new Vector3(0,ShapeHeight(shape)*.5f,0)
                :Tools.pivotMode==PivotMode.Center?ShapeCenter(shape):Vector3.zero;
            Vector3 localPivot=shape.position+shapeRotation*Vector3.Scale(shape.scale,centerOffset);
            Vector3 worldPivot=host.TransformPoint(localPivot);
            float handleSize=HandleUtility.GetHandleSize(worldPivot);
            Quaternion handleRotation=Tools.pivotRotation==PivotRotation.Local?worldRotation:Quaternion.identity;
            switch (Tools.current)
            {
                case Tool.Move:
                    EditorGUI.BeginChangeCheck();
                    Vector3 nextPosition=Handles.PositionHandle(worldPivot,handleRotation);
                    if (EditorGUI.EndChangeCheck())
                    {
                        nextPosition=SnapPosition(worldPivot,nextPosition,handleRotation,
                            Tools.pivotRotation==PivotRotation.Global);
                        Undo.RecordObject(source,"Move brush");
                        shape.position=host.InverseTransformPoint(nextPosition)-
                            shapeRotation*Vector3.Scale(shape.scale,centerOffset);
                        Changed(source);
                    }
                    break;
                case Tool.Rotate:
                    EditorGUI.BeginChangeCheck();
                    Quaternion nextHandleRotation=Handles.RotationHandle(handleRotation,worldPivot);
                    if (EditorGUI.EndChangeCheck())
                    {
                        Quaternion nextWorldRotation=Tools.pivotRotation==PivotRotation.Local
                            ?nextHandleRotation
                            :nextHandleRotation*worldRotation;
                        nextWorldRotation=SnapRotation(worldRotation,nextWorldRotation,
                            Tools.pivotRotation==PivotRotation.Local);
                        ApplyShapeRotation(source,shape,worldPivot,nextWorldRotation,centerOffset);
                    }
                    break;
                case Tool.Scale:
                    EditorGUI.BeginChangeCheck();
                    Vector3 nextScale=Handles.ScaleHandle(shape.scale,worldPivot,worldRotation,handleSize);
                    if (EditorGUI.EndChangeCheck())
                    {
                        nextScale=SnapScale(shape.scale,nextScale);
                        Undo.RecordObject(source,"Scale brush");
                        shape.position=host.InverseTransformPoint(worldPivot)-
                            shapeRotation*Vector3.Scale(nextScale,centerOffset);
                        shape.scale=nextScale;
                        Changed(source);
                    }
                    break;
                case Tool.Transform:
                    Vector3 transformedPosition=worldPivot;
                    Quaternion transformedHandleRotation=handleRotation;
                    Vector3 transformedScale=shape.scale;
                    EditorGUI.BeginChangeCheck();
                    Handles.TransformHandle(ref transformedPosition,ref transformedHandleRotation,ref transformedScale);
                    if (EditorGUI.EndChangeCheck())
                    {
                        transformedPosition=SnapPosition(worldPivot,transformedPosition,handleRotation,
                            Tools.pivotRotation==PivotRotation.Global);
                        Quaternion transformedWorldRotation=Tools.pivotRotation==PivotRotation.Local
                            ?transformedHandleRotation
                            :transformedHandleRotation*worldRotation;
                        transformedWorldRotation=SnapRotation(worldRotation,transformedWorldRotation,
                            Tools.pivotRotation==PivotRotation.Local);
                        transformedScale=SnapScale(shape.scale,transformedScale);
                        ApplyShapeTransform(source,shape,transformedPosition,transformedWorldRotation,
                            transformedScale,centerOffset);
                    }
                    break;
            }
        }

        public static bool HandleDelete()
        {
            var e=Event.current;
            if (e.type==EventType.ValidateCommand && e.commandName=="Delete")
            {
                e.Use();
                return true;
            }
            if (e.type==EventType.ExecuteCommand && e.commandName=="Delete")
            {
                DeleteActiveShape();
                e.Use();
                return true;
            }
            return false;
        }

        internal static void DeleteActiveShape()
        {
            var context=WorldFlowEditor.context;
            if (context==null || context.Object==null) return;
            SyncSelection(context.Object);
            var source=selected;
            var shape=Selected;
            if (source==null || shape==null || source.Locked || shape.locked) return;

            int group=Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Delete brush");
            var owner=source.Owner;
            if (source.shapes.entries.Count==1)
            {
                var go=source.gameObject;
                var components=go.GetComponents<Component>();
                bool onlyBrushAndTransform=components.Length==2 &&
                    (components[0]==source || components[1]==source) &&
                    (components[0]==go.transform || components[1]==go.transform);
                if (go.transform.childCount==0 && onlyBrushAndTransform)
                    Undo.DestroyObjectImmediate(go);
                else Undo.DestroyObjectImmediate(source);
            }
            else
            {
                Undo.RecordObject(source,"Delete brush");
                source.shapes.entries.Remove(shape);
                Changed(source);
            }
            Undo.CollapseUndoOperations(group);
            selected=null;
            selection=null;
            observedSelection=null;
            observedOwner=null;
            if (owner!=null) SyncSelection(owner);
            SceneView.RepaintAll();
        }

        internal static void DuplicateActiveSelection()
        {
            WorldFlowEditor.RefreshContext();
            var context=WorldFlowEditor.context;
            if (UnityEditor.EditorTools.ToolManager.activeContextType!=typeof(WorldFlowToolContext) ||
                context==null || context.Object==null ||
                context.ActiveCoreObjectTool!=WorldFlowEditorContext.CoreObjectTool.None ||
                WorldFlowEditor.ActiveCreateTool!=WorldFlowEditorContext.CreateTool.None ||
                TerrainSculpt.HasTerrainToolContext(context) || !HasActiveShapeSelection()) return;
            var source=selected;
            var shape=Selected;
            if (source==null || shape==null || source.Locked || shape.locked) return;
            if (source.shapes.entries.Count==1)
            {
                int choice=EditorUtility.DisplayDialogComplex("Duplicate",
                    "Choose what to duplicate.","Shape","Cancel","Active GameObject");
                if (choice==1) return;
                if (choice==2)
                {
                    DuplicateActiveGameObject(context.SelectedObject);
                    return;
                }
            }
            DuplicateShapeEntry(source,shape);
        }

        static void DuplicateShapeEntry(BrushSource source,BrushShape shape)
        {
            int index=source.shapes.entries.IndexOf(shape);
            if (index<0) return;
            var copy=Copy(shape);
            int group=Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Duplicate brush");
            Undo.RecordObject(source,"Duplicate brush");
            source.shapes.entries.Insert(index+1,copy);
            Changed(source);
            Undo.CollapseUndoOperations(group);
            SetActiveShape(source,copy);
        }

        static void DuplicateActiveGameObject(GameObject gameObject)
        {
            if (gameObject==null) return;
            int group=Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Duplicate GameObject");
            var duplicate=GameObjectUtility.DuplicateGameObject(gameObject);
            Undo.CollapseUndoOperations(group);
            if (duplicate==null) return;
            Selection.activeGameObject=duplicate;
            WorldFlowEditor.RefreshContext();
            SceneView.RepaintAll();
        }

        static Vector3 ShapeCenter(BrushShape shape)
        {
            if (shape.kind==BrushKind.Mesh)
                return shape.mesh!=null?shape.mesh.bounds.center:Vector3.zero;
            var hulls=shape.GetHulls();
            if (hulls==null || hulls.Count==0) return Vector3.zero;
            Matrix4x4 inverse=shape.Placement.inverse;
            var bounds=new Bounds(inverse.MultiplyPoint3x4(hulls[0].vertices[0].position),Vector3.zero);
            foreach (var hull in hulls)
            foreach (var vertex in hull.vertices)
                bounds.Encapsulate(inverse.MultiplyPoint3x4(vertex.position));
            return bounds.center;
        }

        static void ApplyShapeRotation(BrushSource source,BrushShape shape,Vector3 worldPivot,
            Quaternion worldRotation,Vector3 centerOffset)
        {
            Undo.RecordObject(source,"Rotate brush");
            Quaternion localRotation=Quaternion.Inverse(source.transform.rotation)*worldRotation;
            shape.position=source.transform.InverseTransformPoint(worldPivot)-
                localRotation*Vector3.Scale(shape.scale,centerOffset);
            shape.rotation=localRotation.eulerAngles;
            Changed(source);
        }

        static void ApplyShapeTransform(BrushSource source,BrushShape shape,Vector3 worldPivot,
            Quaternion worldRotation,Vector3 scale,Vector3 centerOffset)
        {
            Undo.RecordObject(source,"Transform brush");
            Quaternion localRotation=Quaternion.Inverse(source.transform.rotation)*worldRotation;
            shape.position=source.transform.InverseTransformPoint(worldPivot)-
                localRotation*Vector3.Scale(scale,centerOffset);
            shape.rotation=localRotation.eulerAngles;
            shape.scale=scale;
            Changed(source);
        }

        public static void DrawSourceBounds(BrushSource source)
        {
            if (source==null || !source.Active || source.Locked || Blocked(source.gameObject)) return;
            SyncSelection(source.Owner);
            var shape=Selected;
            if (source!=selected || shape==null || shape.locked || !shape.visible) return;
            DrawShapeBounds(source.transform,shape,source);
        }

        public static void EditScene(SceneView scene)
        {
            var context=WorldFlowEditor.context;
            if (context==null || context.Object==null || context.ActiveCoreObjectTool!=WorldFlowEditorContext.CoreObjectTool.None ||
                shapeMode!=ShapeMode.Shape || !HasContextEditableShapes()) return;
            var e=Event.current;
            int id=GUIUtility.GetControlID("WorldFlow.Volume.ShapeSelection".GetHashCode(),FocusType.Passive);
            if (e.alt || e.button==1) return;
            if (e.type==EventType.Layout) HandleUtility.AddDefaultControl(id);
            if (e.type!=EventType.MouseDown || e.button!=0 || GUIUtility.hotControl!=0 || HandleUtility.nearestControl!=id) return;
            Ray ray=HandleUtility.GUIPointToWorldRay(e.mousePosition);
            float best=float.PositiveInfinity;
            BrushSource hitSource=null;
            BrushShape hitShape=null;
            var layer=context.Layer;
            foreach (var host in BrushSource.Sources(context.Object))
            {
                if (!SourceIsInSelection(host,context.SelectedObject,context.Object,layer) || host.Locked || Blocked(host.gameObject)) continue;
                foreach (var brush in host.shapes.entries)
                {
                    if (!brush.visible || brush.locked) continue;
                    foreach (var face in BrushBoolean.Generate(brush,host.transform.localToWorldMatrix,brush.id,showHulls:true))
                    {
                        if (!face.plane.Raycast(ray,out float distance) || distance>=best) continue;
                        Vector3 point=ray.GetPoint(distance);
                        bool inside=true;
                        Vector3 previous=face.loop[^1].position;
                        foreach (var vertex in face.loop)
                        {
                            if (Vector3.Dot(Vector3.Cross(vertex.position-previous,point-previous),face.plane.normal)<0)
                            { inside=false; break; }
                            previous=vertex.position;
                        }
                        if (!inside) continue;
                        best=distance;
                        hitSource=host;
                        hitShape=brush;
                    }
                }
            }
            if (hitSource==null) return;
            SetActiveShape(hitSource,hitShape);
            e.Use();
            scene.Repaint();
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
            if (phase!=PlacementPhase.Idle && (anchor!=parent || e.type==EventType.Ignore ||
                e.type==EventType.KeyDown && e.keyCode==KeyCode.Escape))
            { Cancel(); if (e.type==EventType.KeyDown) e.Use(); scene.Repaint(); return; }
            if ((phase==PlacementPhase.Footprint || phase==PlacementPhase.Commit) &&
                (capture==0 || GUIUtility.hotControl!=capture))
            { Cancel(); scene.Repaint(); return; }
            if (owner==null || !owner.isEnabled || parent.IsLocked() || ctx.Layer!=null && !ctx.Layer.isEnabled ||
                Blocked(parent.gameObject))
            { Cancel(); return; }
            SyncSelection(owner);
            if (placement==Placement.Target && (target==null || !target.scene.IsValid() || !target.activeInHierarchy ||
                Blocked(target) || target.GetComponentInParent<CanvasElement>() is CanvasElement element && element.IsLocked()))
            { Cancel(); return; }
            Transform frame=placement==Placement.Target?target.transform:parent.transform;
            if (e.alt || e.button==1) { Cancel(); return; }
            if (e.type==EventType.Layout) HandleUtility.AddDefaultControl(id);
            var shape=Draft.shape;
            if (phase==PlacementPhase.Height)
            {
                if (e.type==EventType.MouseMove || e.type==EventType.MouseDrag)
                {
                    UpdateHeight(e.mousePosition);
                    scene.Repaint();
                }
                if (e.type==EventType.MouseDown && e.button==0 && GUIUtility.hotControl==0 && HandleUtility.nearestControl==id)
                {
                    phase=PlacementPhase.Commit;
                    capture=GUIUtility.hotControl=id;
                    e.Use();
                }
                if (e.type==EventType.Repaint) Draw(frame,shape);
                return;
            }
            if (phase==PlacementPhase.Commit)
            {
                if (e.type==EventType.MouseDrag) UpdateHeight(e.mousePosition);
                if (e.type==EventType.MouseUp && e.button==0)
                {
                    UpdateHeight(e.mousePosition);
                    shape.GetHulls();
                    Commit(owner);
                    Cancel();
                    e.Use();
                    scene.Repaint();
                }
                if (e.type==EventType.Repaint) Draw(frame,shape);
                return;
            }
            if (phase==PlacementPhase.Idle && e.type==EventType.MouseDown && e.button==0 &&
                GUIUtility.hotControl==0 && HandleUtility.nearestControl==id)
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
                Vector3 localAxis=placementPlane switch
                {
                    PlacementPlane.XZ=>Vector3.up,
                    PlacementPlane.YZ=>Vector3.right,
                    PlacementPlane.XY=>Vector3.forward,
                    _=>frame.InverseTransformDirection(normal).normalized
                };
                if (localAxis.sqrMagnitude<MinimumExtent) localAxis=Vector3.up;
                if (!found)
                {
                    if (placementPlane is PlacementPlane.Raycast or PlacementPlane.Normal) localAxis=Vector3.up;
                    normal=frame.TransformDirection(localAxis).normalized;
                    if (!new Plane(normal,frame.position).Raycast(ray,out var distance)) return;
                    contact=ray.GetPoint(distance);
                }
                orientation=Quaternion.FromToRotation(Vector3.up,localAxis);
                var worldNormal=frame.TransformDirection(localAxis).normalized;
                workPlane=new Plane(worldNormal,contact);
                var localContact=frame.InverseTransformPoint(contact);
                var heightAxis=orientation*Vector3.up;
                surfaceOrigin=heightAxis*Vector3.Dot(localContact,heightAxis);
                if (!Point(out start)) return;
                view=scene;
                anchor=parent;
                phase=PlacementPhase.Footprint;
                capture=GUIUtility.hotControl=id;
                end=start;
                e.Use();
            }
            if (phase!=PlacementPhase.Footprint) return;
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
                        BeginHeight(e.mousePosition,frame,scene,shape);
                    }
                    else Cancel();
                }
                e.Use();
                scene.Repaint();
            }
            if (e.type==EventType.Repaint && phase==PlacementPhase.Footprint && start!=end) Draw(frame,shape);

            bool Point(out Vector3 point)
            {
                Ray ray=HandleUtility.GUIPointToWorldRay(e.mousePosition);
                point=default;
                Vector3 worldPoint;
                if (placementPlane==PlacementPlane.Raycast)
                {
                    if (!PickSurface(e.mousePosition,ray,out worldPoint))
                    {
                        if (!workPlane.Raycast(ray,out float surfaceDistance)) return false;
                        worldPoint=ray.GetPoint(surfaceDistance);
                    }
                }
                else
                {
                    if (!workPlane.Raycast(ray,out float distance)) return false;
                    worldPoint=ray.GetPoint(distance);
                }
                point=Quaternion.Inverse(orientation)*(frame.InverseTransformPoint(worldPoint)-surfaceOrigin);
                point.y=0;
                if (EditorSnapSettings.gridSnapEnabled || EditorSnapSettings.incrementalSnapActive)
                {
                    var step=EditorSnapSettings.move*CurrentSnapMultiplier;
                    var origin=EditorSnapSettings.incrementalSnapActive && capture!=0 ? start : Vector3.zero;
                    Vector3 xAxis=frame.TransformVector(orientation*Vector3.right);
                    Vector3 zAxis=frame.TransformVector(orientation*Vector3.forward);
                    float sx=(Mathf.Abs(xAxis.x)*step.x+Mathf.Abs(xAxis.y)*step.y+Mathf.Abs(xAxis.z)*step.z)/xAxis.magnitude;
                    float sz=(Mathf.Abs(zAxis.x)*step.x+Mathf.Abs(zAxis.y)*step.y+Mathf.Abs(zAxis.z)*step.z)/zAxis.magnitude;
                    if (sx>0) point.x=origin.x+Mathf.Round((point.x-origin.x)/sx)*sx;
                    if (sz>0) point.z=origin.z+Mathf.Round((point.z-origin.z)/sz)*sz;
                }
                return true;
            }

            bool PickSurface(Vector2 mousePosition,Ray ray,out Vector3 point)
            {
                bool found=HandleUtility.PlaceObject(mousePosition,out point,out _);
                float best=found?Vector3.Distance(ray.origin,point):float.PositiveInfinity;
                foreach (var hit in Physics.RaycastAll(ray,Mathf.Infinity,Physics.AllLayers,QueryTriggerInteraction.Collide))
                {
                    if (hit.distance>=best || Blocked(hit.collider.gameObject)) continue;
                    best=hit.distance;
                    point=hit.point;
                    found=true;
                }
                return found;
            }

            void BeginHeight(Vector2 mousePosition,Transform placementFrame,SceneView sceneView,BrushShape brush)
            {
                Vector3 heightAxis=placementFrame.TransformDirection(orientation*Vector3.up).normalized;
                Vector3 normal=sceneView.camera!=null
                    ?Vector3.ProjectOnPlane(sceneView.camera.transform.forward,heightAxis)
                    :Vector3.ProjectOnPlane(placementFrame.forward,heightAxis);
                if (normal.sqrMagnitude<=MinimumExtent*MinimumExtent && sceneView.camera!=null)
                    normal=Vector3.ProjectOnPlane(sceneView.camera.transform.right,heightAxis);
                if (normal.sqrMagnitude<=MinimumExtent*MinimumExtent)
                    normal=placementFrame.TransformDirection(orientation*Vector3.forward);
                heightPlane=new Plane(normal.normalized,placementFrame.TransformPoint(brush.position));
                startingHeight=ShapeHeight(brush);
                heightReference=TryHeightPoint(mousePosition,placementFrame,out var initialHeight)?initialHeight:0;
                capture=0;
                GUIUtility.hotControl=0;
                phase=PlacementPhase.Height;
            }

            bool UpdateHeight(Vector2 mousePosition)
            {
                if (!HasPlacementHeight(shape.kind)) return false;
                if (!TryHeightPoint(mousePosition,frame,out float localHeight)) return false;
                float height=Mathf.Max(MinimumExtent,startingHeight+localHeight-heightReference);
                if (EditorSnapSettings.gridSnapEnabled || EditorSnapSettings.incrementalSnapActive)
                {
                    Vector3 axis=frame.TransformVector(orientation*Vector3.up);
                    float step=(Mathf.Abs(axis.x)*EditorSnapSettings.move.x+
                        Mathf.Abs(axis.y)*EditorSnapSettings.move.y+
                        Mathf.Abs(axis.z)*EditorSnapSettings.move.z)/axis.magnitude*CurrentSnapMultiplier;
                    if (step>0) height=Mathf.Max(MinimumExtent,Mathf.Round(height/step)*step);
                }
                if (shape.kind==BrushKind.Arch) shape.rise=Mathf.Max(MinimumExtent,height-shape.spring);
                else shape.height=height;
                return true;
            }

            bool TryHeightPoint(Vector2 mousePosition,Transform placementFrame,out float localHeight)
            {
                Ray ray=HandleUtility.GUIPointToWorldRay(mousePosition);
                localHeight=default;
                if (!heightPlane.Raycast(ray,out float distance)) return false;
                var point=Quaternion.Inverse(orientation)*
                    (placementFrame.InverseTransformPoint(ray.GetPoint(distance))-surfaceOrigin);
                localHeight=point.y;
                return true;
            }
        }

        static void DrawShapeBounds(Transform frame,BrushShape shape,BrushSource source)
        {
            if (!HasPlacementHeight(shape.kind))
            {
                DrawCustomShapeBounds(frame,shape,source);
                return;
            }
            float width=Mathf.Max(MinimumExtent,shape.width);
            float height=Mathf.Max(MinimumExtent,ShapeHeight(shape));
            float depth=Mathf.Max(MinimumExtent,shape.depth);
            var bounds=new Bounds(new Vector3(0,height*.5f,0),new Vector3(width,height,depth));
            if (DrawSelectionBoxHandles(frame,shape,bounds,$"{shape.kind} Bounds",out var nextMin,out var nextMax))
            {
                ClampBounds(ref nextMin,ref nextMax,bounds.min,bounds.max);
                float nextHeight=Mathf.Max(MinimumExtent,nextMax.y-nextMin.y);
                Vector3 baseOffset=new((nextMin.x+nextMax.x)*.5f,nextMin.y,(nextMin.z+nextMax.z)*.5f);
                Undo.RecordObject(source,"Edit brush bounds");
                shape.position+=Quaternion.Euler(shape.rotation)*Vector3.Scale(shape.scale,baseOffset);
                shape.width=Mathf.Max(MinimumExtent,nextMax.x-nextMin.x);
                shape.depth=Mathf.Max(MinimumExtent,nextMax.z-nextMin.z);
                if (shape.kind==BrushKind.Arch) shape.rise=Mathf.Max(MinimumExtent,nextHeight-shape.spring);
                else shape.height=nextHeight;
                Changed(source);
            }
            if (shape.kind==BrushKind.Stairs) DrawStairStepHandle(frame,shape,source);
        }

        static void DrawStairStepHandle(Transform frame,BrushShape shape,BrushSource source)
        {
            Vector3 localPosition=new(shape.width*.5f,ShapeHeight(shape)*.5f,0);
            Vector3 worldPosition=frame.TransformPoint(shape.Placement.MultiplyPoint3x4(localPosition));
            Vector3 axis=frame.TransformDirection(Quaternion.Euler(shape.rotation)*Vector3.right).normalized;
            float size=HandleUtility.GetHandleSize(worldPosition)*StairStepHandleSize;
            using (new Handles.DrawingScope(Matrix4x4.identity))
            using (new Handles.DrawingScope(Color.white))
            {
                Handles.Label(worldPosition+axis*size*2,$"Steps {shape.sides}");
                EditorGUI.BeginChangeCheck();
                float step=EditorSnapSettings.gridSnapEnabled?CurrentSnapMultiplier:0f;
                float nextSteps=Handles.ScaleValueHandle(Mathf.Max(1,shape.sides),worldPosition,
                    Quaternion.FromToRotation(Vector3.up,axis),size,Handles.CubeHandleCap,step);
                if (!EditorGUI.EndChangeCheck()) return;
                Undo.RecordObject(source,"Change stair step count");
                shape.sides=Mathf.Max(1,Mathf.RoundToInt(nextSteps));
                Changed(source);
            }
        }

        static float CurrentSnapMultiplier => Event.current.shift?ShiftSnapMultiplier:1f;

        static Vector3 GetMoveSnap(Quaternion handleRotation) => new(
            GetMoveSnapAlong(handleRotation*Vector3.right),
            GetMoveSnapAlong(handleRotation*Vector3.up),
            GetMoveSnapAlong(handleRotation*Vector3.forward));

        static float GetMoveSnapAlong(Vector3 worldDirection)
        {
            if (!EditorSnapSettings.gridSnapEnabled || worldDirection.sqrMagnitude<=MinimumExtent*MinimumExtent)
                return 0f;
            worldDirection.Normalize();
            Vector3 step=EditorSnapSettings.move*CurrentSnapMultiplier;
            return Mathf.Abs(worldDirection.x)*step.x+Mathf.Abs(worldDirection.y)*step.y+
                Mathf.Abs(worldDirection.z)*step.z;
        }

        static Vector3 SnapPosition(Vector3 original,Vector3 moved,Quaternion handleRotation,bool global)
        {
            if (!EditorSnapSettings.gridSnapEnabled) return moved;
            if (global)
                return SnapToSteps(moved,EditorSnapSettings.gridSize*CurrentSnapMultiplier);
            Vector3 delta=Quaternion.Inverse(handleRotation)*(moved-original);
            delta=SnapToSteps(delta,EditorSnapSettings.move*CurrentSnapMultiplier);
            return original+handleRotation*delta;
        }

        static Quaternion SnapRotation(Quaternion original,Quaternion moved,bool localAxes)
        {
            if (!EditorSnapSettings.gridSnapEnabled) return moved;
            float step=EditorSnapSettings.rotate*CurrentSnapMultiplier;
            if (step<=MinimumExtent) return moved;
            Quaternion delta=localAxes?Quaternion.Inverse(original)*moved:moved*Quaternion.Inverse(original);
            delta.ToAngleAxis(out float angle,out Vector3 axis);
            if (angle>180f) angle-=360f;
            angle=Mathf.Round(angle/step)*step;
            delta=Quaternion.AngleAxis(angle,axis);
            return localAxes?original*delta:delta*original;
        }

        static Vector3 SnapScale(Vector3 original,Vector3 moved)
        {
            if (!EditorSnapSettings.gridSnapEnabled) return moved;
            float step=EditorSnapSettings.scale*CurrentSnapMultiplier;
            if (step<=MinimumExtent) return moved;
            Vector3 delta=SnapToSteps(moved-original,Vector3.one*step);
            return original+delta;
        }

        static Vector3 SnapToSteps(Vector3 value,Vector3 steps)
        {
            for (int axis=0;axis<3;axis++)
                if (steps[axis]>MinimumExtent) value[axis]=Mathf.Round(value[axis]/steps[axis])*steps[axis];
            return value;
        }

        static bool DrawSelectionBoxHandles(Transform frame,BrushShape shape,Bounds bounds,string label,
            out Vector3 nextMin,out Vector3 nextMax)
        {
            Vector3 min=bounds.min,max=bounds.max;
            nextMin=min;
            nextMax=max;
            Matrix4x4 shapeToWorld=frame.localToWorldMatrix*shape.Placement;
            Matrix4x4 worldToShape=shapeToWorld.inverse;
            Quaternion handleRotation=frame.rotation*Quaternion.Euler(shape.rotation);
            Quaternion inverseHandleRotation=Quaternion.Inverse(handleRotation);
            Matrix4x4 handlesMatrix=Matrix4x4.Rotate(handleRotation);
            Color wireColor=shape.operation==BrushOperation.Difference ||
                shape.blend==DensityFieldObject.LayerBlendMode.Difference?Color.red:Color.cyan;
            wireColor.a=BoundsAlpha;
            bool changed;
            using (new Handles.DrawingScope(Matrix4x4.identity))
            {
                using (new Handles.DrawingScope(wireColor))
                {
                    for (int x=-1;x<=1;x+=2)
                    for (int y=-1;y<=1;y+=2)
                        Handles.DrawLine(shapeToWorld.MultiplyPoint3x4(new Vector3(x<0?min.x:max.x,y<0?min.y:max.y,min.z)),
                            shapeToWorld.MultiplyPoint3x4(new Vector3(x<0?min.x:max.x,y<0?min.y:max.y,max.z)));
                    for (int x=-1;x<=1;x+=2)
                    for (int z=-1;z<=1;z+=2)
                        Handles.DrawLine(shapeToWorld.MultiplyPoint3x4(new Vector3(x<0?min.x:max.x,min.y,z<0?min.z:max.z)),
                            shapeToWorld.MultiplyPoint3x4(new Vector3(x<0?min.x:max.x,max.y,z<0?min.z:max.z)));
                    for (int y=-1;y<=1;y+=2)
                    for (int z=-1;z<=1;z+=2)
                        Handles.DrawLine(shapeToWorld.MultiplyPoint3x4(new Vector3(min.x,y<0?min.y:max.y,z<0?min.z:max.z)),
                            shapeToWorld.MultiplyPoint3x4(new Vector3(max.x,y<0?min.y:max.y,z<0?min.z:max.z)));
                    Vector3 labelPosition=shapeToWorld.MultiplyPoint3x4(new Vector3(min.x,max.y+BoundsLabelOffset,min.z));
                    Handles.Label(labelPosition,label);
                }
                using (new Handles.DrawingScope(handlesMatrix))
                {
                    EditorGUI.BeginChangeCheck();
                    for (int x=-1;x<=1;x++)
                    for (int y=-1;y<=1;y++)
                    for (int z=-1;z<=1;z++)
                    {
                        int dimensions=(x!=0?1:0)+(y!=0?1:0)+(z!=0?1:0);
                        if (dimensions==0) continue;
                        Vector3 side=new(x,y,z);
                        Vector3 point=new(x<0?min.x:x>0?max.x:(min.x+max.x)*.5f,
                            y<0?min.y:y>0?max.y:(min.y+max.y)*.5f,
                            z<0?min.z:z>0?max.z:(min.z+max.z)*.5f);
                        Vector3 worldPoint=shapeToWorld.MultiplyPoint3x4(point);
                        Vector3 handlePoint=inverseHandleRotation*worldPoint;
                        float handleFactor=dimensions==3?CornerHandleSize:dimensions==2?EdgeHandleSize:FaceHandleSize;
                        float size=HandleUtility.GetHandleSize(worldPoint)*handleFactor;
                        Vector3 moved=handlePoint;
                        Handles.CapFunction cap=dimensions==3?Handles.CubeHandleCap:
                            dimensions==2?Handles.SphereHandleCap:Handles.RectangleHandleCap;
                        using (new Handles.DrawingScope(Color.white))
                        {
                            if (dimensions==3)
                                moved=Handles.FreeMoveHandle(handlePoint,size,GetMoveSnap(handleRotation),cap);
                            else if (dimensions==1)
                            {
                                Vector3 axis=x!=0?shapeToWorld.MultiplyVector(Vector3.right):
                                    y!=0?shapeToWorld.MultiplyVector(Vector3.up):shapeToWorld.MultiplyVector(Vector3.forward);
                                float sideSign=x!=0?side.x:y!=0?side.y:side.z;
                                float snap=GetMoveSnapAlong(axis);
                                moved=Handles.Slider(handlePoint,inverseHandleRotation*(axis*sideSign),size,cap,snap);
                            }
                            else
                            {
                                Vector3 first=x!=0?shapeToWorld.MultiplyVector(Vector3.right):
                                    y!=0?shapeToWorld.MultiplyVector(Vector3.up):shapeToWorld.MultiplyVector(Vector3.forward);
                                Vector3 second=z!=0?shapeToWorld.MultiplyVector(Vector3.forward):
                                    y!=0?shapeToWorld.MultiplyVector(Vector3.up):shapeToWorld.MultiplyVector(Vector3.right);
                                Vector3 normal=Vector3.Cross(first,second).normalized;
                                Vector2 snap=new(GetMoveSnapAlong(first),GetMoveSnapAlong(second));
                                int controlId=GUIUtility.GetControlID(FocusType.Passive);
                                moved=Handles.Slider2D(controlId,handlePoint,inverseHandleRotation*normal,
                                    inverseHandleRotation*first,inverseHandleRotation*second,size,cap,snap);
                            }
                        }
                        Vector3 worldDelta=handleRotation*(moved-handlePoint);
                        Vector3 delta=worldToShape.MultiplyVector(worldDelta);
                        if (x<0) nextMin.x+=delta.x; else if (x>0) nextMax.x+=delta.x;
                        if (y<0) nextMin.y+=delta.y; else if (y>0) nextMax.y+=delta.y;
                        if (z<0) nextMin.z+=delta.z; else if (z>0) nextMax.z+=delta.z;
                    }
                    changed=EditorGUI.EndChangeCheck();
                }
            }
            return changed && (nextMin!=min || nextMax!=max);
        }

        static void DrawCustomShapeBounds(Transform frame,BrushShape shape,BrushSource source)
        {
            Bounds bounds;
            if (shape.kind==BrushKind.Mesh)
            {
                if (shape.mesh==null) return;
                bounds=shape.mesh.bounds;
            }
            else
            {
                var hulls=shape.GetHulls();
                if (hulls.Count==0) return;
                var inverse=shape.Placement.inverse;
                bounds=new Bounds(inverse.MultiplyPoint3x4(hulls[0].vertices[0].position),Vector3.zero);
                foreach (var hull in hulls)
                foreach (var vertex in hull.vertices)
                    bounds.Encapsulate(inverse.MultiplyPoint3x4(vertex.position));
            }
            Vector3 currentSize=bounds.size;
            if (currentSize.x<MinimumExtent || currentSize.y<MinimumExtent || currentSize.z<MinimumExtent) return;
            if (!DrawSelectionBoxHandles(frame,shape,bounds,$"{shape.kind} Bounds",out var nextMin,out var nextMax)) return;
            ClampBounds(ref nextMin,ref nextMax,bounds.min,bounds.max);
            Vector3 nextSize=nextMax-nextMin;
            nextSize.x=Mathf.Max(MinimumExtent,nextSize.x);
            nextSize.y=Mathf.Max(MinimumExtent,nextSize.y);
            nextSize.z=Mathf.Max(MinimumExtent,nextSize.z);
            Vector3 ratio=new(nextSize.x/currentSize.x,nextSize.y/currentSize.y,nextSize.z/currentSize.z);
            Vector3 nextScale=Vector3.Scale(shape.scale,ratio);
            Vector3 positionOffset=Quaternion.Euler(shape.rotation)*
                (Vector3.Scale(shape.scale,(nextMin+nextMax)*.5f)-Vector3.Scale(nextScale,bounds.center));
            Undo.RecordObject(source,"Edit brush bounds");
            shape.position+=positionOffset;
            shape.scale=nextScale;
            Changed(source);
        }

        static void ClampBounds(ref Vector3 min,ref Vector3 max,Vector3 originalMin,Vector3 originalMax)
        {
            for (int axis=0;axis<3;axis++)
            {
                if (max[axis]-min[axis]>=MinimumExtent) continue;
                if (min[axis]!=originalMin[axis]) min[axis]=max[axis]-MinimumExtent;
                else max[axis]=min[axis]+MinimumExtent;
            }
        }

        static bool Blocked(GameObject go) => SceneVisibilityManager.instance.IsHidden(go) ||
            SceneVisibilityManager.instance.IsPickingDisabled(go);

        static void Draw(Transform frame,BrushShape shape,bool highlight=true)
        {
            var color=shape.operation==BrushOperation.Difference ||
                shape.blend==DensityFieldObject.LayerBlendMode.Difference?Color.red:Color.cyan;
            if (!highlight) color.a=InactiveShapeAlpha;
            using var scope=new Handles.DrawingScope(color);
            foreach (var face in BrushBoolean.Generate(shape,frame.localToWorldMatrix,shape.id,showHulls:true))
            {
                Vector3 p=face.loop[^1].position;
                foreach (var v in face.loop) { Handles.DrawLine(p,v.position); p=v.position; }
            }
            float height=ShapeHeight(shape);
            if (highlight) Handles.Label(frame.TransformPoint(shape.position),$"{shape.width:G4} × {height:G4} × {shape.depth:G4}");
        }
    }
}
