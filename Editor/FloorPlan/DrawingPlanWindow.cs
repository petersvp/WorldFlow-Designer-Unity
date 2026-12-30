using UnityEditor;
using UnityEngine;
using PiDev.WorldFlow.FloorPlan;

namespace PiDev.WorldFlow.Editor
{
    public class DrawingPlanWindow : EditorWindow
    {
        const float Sidebar=300, ZoomSpeed=.05f, MinZoom=.1f, MaxZoom=5000, StartZoom=25;
        static DrawingPlanWindow active;
        [SerializeField] DrawingPlan drawing;
        Vector2 pan;
        float zoom=StartZoom;

        [MenuItem("Window/WorldFlow/FloorPlan")]
        static void ShowWindow()=>Open(Selection.activeGameObject!=null?Selection.activeGameObject.GetComponentInChildren<DrawingPlan>():null);
        internal static void Open(DrawingPlan plan)
        {
            var window=GetWindow<DrawingPlanWindow>("FloorPlan");
            window.drawing=plan;
            FloorPlanTool.Select(plan);
            window.Show();
        }
        internal static void Refresh() { if (active!=null) active.Repaint(); }
        void OnEnable()
        {
            active=this;
            wantsMouseMove=true;
            Undo.undoRedoPerformed+=Repaint;
            if (drawing!=null) FloorPlanTool.Select(drawing);
        }
        void OnDisable()
        {
            Undo.undoRedoPerformed-=Repaint;
            FloorPlanTool.Cancel();
            active=null;
        }

        void OnGUI()
        {
            using (new EditorGUILayout.VerticalScope(GUILayout.Width(Sidebar)))
                FloorPlanTool.Panel(true);
            drawing=FloorPlanTool.plan;
            Rect area=new(Sidebar,0,Mathf.Max(0,position.width-Sidebar),position.height);
            GUI.BeginGroup(area);
            try
            {
                Rect canvas=new(Vector2.zero,area.size);
                EditorGUI.DrawRect(canvas,new Color(.11f,.12f,.14f));
                if (drawing==null) return;
                Vector2 ScreenPoint(Vector2 p)=>canvas.center+pan+new Vector2(p.x,-p.y)*zoom;
                Vector2 Local(Vector2 p)=>Vector2.Scale(p-canvas.center-pan,new Vector2(1,-1))/zoom;
                var e=Event.current;
                if (canvas.Contains(e.mousePosition))
                {
                    if (e.type==EventType.ScrollWheel)
                    {
                        Vector2 pivot=Local(e.mousePosition);
                        zoom=Mathf.Clamp(zoom*Mathf.Exp(-e.delta.y*ZoomSpeed),MinZoom,MaxZoom);
                        pan+=e.mousePosition-ScreenPoint(pivot);
                        e.Use(); Repaint();
                    }
                    if (e.type==EventType.MouseDrag && e.button==2 && GUIUtility.hotControl==0)
                    { pan+=e.delta; e.Use(); Repaint(); }
                }
                if (e.type==EventType.Repaint)
                {
                    const float MinGridPixels=6;
                    float step=drawing.Plane.grid*zoom;
                    if (step>=MinGridPixels)
                    {
                        using var grid=new Handles.DrawingScope(new Color(1,1,1,.08f));
                        var origin=ScreenPoint(Vector2.zero);
                        for (float x=Mathf.Repeat(origin.x,step);x<canvas.width;x+=step)
                            Handles.DrawLine(new Vector2(x,0),new Vector2(x,canvas.height));
                        for (float y=Mathf.Repeat(origin.y,step);y<canvas.height;y+=step)
                            Handles.DrawLine(new Vector2(0,y),new Vector2(canvas.width,y));
                    }
                }
                FloorPlanTool.Canvas(this,canvas,ScreenPoint,Local,false);
            }
            finally { GUI.EndGroup(); }
        }
    }

    [CustomEditor(typeof(DrawingPlan))]
    public class DrawingPlanEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            var plan=(DrawingPlan)target;
            if (GUILayout.Button("Drawing editor")) DrawingPlanWindow.Open(plan);
            if (GUILayout.Button("Draw in Scene")) FloorPlanTool.Open(plan.gameObject);
            using var disabled=new EditorGUI.DisabledScope(!plan.Editable);
            if (DrawDefaultInspector()) plan.Changed();
        }
    }
}
