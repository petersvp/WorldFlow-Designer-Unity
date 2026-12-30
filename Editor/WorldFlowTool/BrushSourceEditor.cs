using PiDev.WorldFlow.Core;
using PiDev.WorldFlow.Terrain;
using PiDev.WorldFlow.Editor.UI;
using UnityEditor;
using UnityEngine;

namespace PiDev.WorldFlow.Editor
{
    internal static class BrushFields
    {
        internal static void Fields(SerializedProperty p,CanvasObject owner,bool placed)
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
            if (placed) { Field("bound"); Field("visible"); Field("order"); }
            if (owner is TerrainFieldObject)
            {
                var bar=new WfToolbar(EditorGUIUtility.singleLineHeight);
                bar.BeginLayout();
                void Op(string label,DensityFieldObject.LayerBlendMode mode)
                {
                    var style=mode==DensityFieldObject.LayerBlendMode.Union?EditorStyles.miniButtonLeft:
                        mode==DensityFieldObject.LayerBlendMode.Difference?EditorStyles.miniButtonMid:EditorStyles.miniButtonRight;
                    if (!bar.Button(WorldFlowIcons.Get("wfHull",label,label,ContentType.Text),style)) return;
                    P("blend").intValue=(int)mode;
                    P("heightBlend").intValue=(int)(mode==DensityFieldObject.LayerBlendMode.Union?HeightfieldObject.LayerBlendMode.Max:
                        mode==DensityFieldObject.LayerBlendMode.Intersection?HeightfieldObject.LayerBlendMode.Min:HeightfieldObject.LayerBlendMode.Difference);
                }
                Op("Union",DensityFieldObject.LayerBlendMode.Union);
                Op("Difference",DensityFieldObject.LayerBlendMode.Difference);
                Op("Intersect",DensityFieldObject.LayerBlendMode.Intersection);
                bar.EndLayout();
                Field("main");
                if (P("main").boolValue) { Field(owner is HeightfieldObject?"heightBlend":"blend"); Field("bevel"); }
                Field("paintColor"); if (P("paintColor").boolValue) Field("color");
                Field("paintLod"); if (P("paintLod").boolValue) Field("lod");
                Field("clip");
            }
            else
            {
                var operation=P("operation");
                var bar=new WfToolbar(EditorGUIUtility.singleLineHeight);
                bar.BeginLayout();
                if (bar.Toggle(operation.intValue==0,WorldFlowIcons.Get("wfHull","Union","Add solid",ContentType.Text),
                    EditorStyles.miniButtonLeft,expandWidth:true)) operation.intValue=(int)BrushOperation.Union;
                if (bar.Toggle(operation.intValue==1,WorldFlowIcons.Get("wfHull","Difference","Subtract solid",ContentType.Text),
                    EditorStyles.miniButtonRight,expandWidth:true)) operation.intValue=(int)BrushOperation.Difference;
                bar.EndLayout();
                Field("metadataOnly"); Field("material"); Field("faceSettings");
            }
            if (placed) { Field("position"); Field("rotation"); Field("scale"); Field("kind"); }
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
    }
}
