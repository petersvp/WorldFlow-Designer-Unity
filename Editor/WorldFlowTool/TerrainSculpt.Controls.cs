using PiDev.WorldFlow.Core;
using PiDev.WorldFlow.Editor.UI;
using PiDev.WorldFlow.Noise.Graph;
using PiDev.WorldFlow.Terrain;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using static PiDev.WorldFlow.Terrain.TerrainCommonSettings;

namespace PiDev.WorldFlow.Editor
{
    static partial class TerrainSculpt
    {
        enum Channel { Shape, Color, Materials, Lod }
        enum Stroke { Raycast, XZ, YZ, XY, Normal }
        enum Source { Spheroid, Image, NoiseFlow }
        const float BarHeight=26, SwatchWidth=30, VolumeRadius=128, MaxRadius=1280, MaxHeight=1000,
            MinAspect=.05f, MaxAspect=4, MaxStrength=100, Percent=100;
        const int ThumbnailSize=64;
        static Channel channel;
        static Stroke stroke;
        static Source source;
        static VolumeTip volumeTip;
        static ExtrusionAnchor brushAnchor;
        static float brushDepth=4, brushOffset, brushAngle, brushThreshold=.5f;
        const float HalfTurn=180;
        static TerrainBrush brush;
        static BrushBlend blend;
        static bool setHeight, snap=true;
        static float radius=2, strength=1, densityStrength=1, opacity=1, targetHeight, aspect=1, turbulence, hardness=.45f, spacing=.15f;
        static Color color=Color.white;
        static Vector4 weights=new(1,0,0,0);
        static int selectedSlot, materialId;
        static Plane strokePlane;
        static Vector3 strokeSurfaceNormal;
        static Vector3 lastDab;
        static readonly Texture2D[] thumbnails=new Texture2D[HeightfieldPaletteSize];
        static readonly Texture2DArray[] arrays=new Texture2DArray[HeightfieldPaletteSize];
        static readonly uint[] versions=new uint[HeightfieldPaletteSize];
        static readonly int[] slices=new int[HeightfieldPaletteSize];

        static void ClearThumbnails()
        {
            for (int i=0;i<thumbnails.Length;i++)
            {
                if (thumbnails[i]!=null) Object.DestroyImmediate(thumbnails[i]);
                thumbnails[i]=null;
                arrays[i]=null;
            }
        }

        static Texture Albedo(TerrainCommonSettings settings,int index,bool slots)
        {
            int array=slots ? index : 0, slice=slots ? 0 : index;
            var a=settings.texture2DArrays.Count>array ? settings.texture2DArrays[array] : null;
            if (a==null || a.depth<=slice)
            {
                if (!slots || settings.materials[index]==null) return null;
                var m=settings.materials[index];
                return m.HasProperty("_BaseMap") ? m.GetTexture("_BaseMap") : m.mainTexture;
            }
            if (arrays[index]!=a || versions[index]!=a.updateCount || slices[index]!=slice || thumbnails[index]==null)
            {
                if (thumbnails[index]!=null) Object.DestroyImmediate(thumbnails[index]);
                int mip=0;
                while (mip+1<a.mipmapCount && (Mathf.Max(a.width,a.height)>>mip)>ThumbnailSize) ++mip;
                var preview=new Texture2D(Mathf.Max(1,a.width>>mip),Mathf.Max(1,a.height>>mip),
                    a.graphicsFormat,TextureCreationFlags.None) {hideFlags=HideFlags.HideAndDontSave};
                Graphics.CopyTexture(a,slice,mip,preview,0,0);
                thumbnails[index]=preview;
                arrays[index]=a;
                slices[index]=slice;
                versions[index]=a.updateCount;
            }
            return thumbnails[index];
        }

        static void Modes(WfToolbar bar,bool volume)
        {
            if (bar.Toggle(channel==Channel.Shape,Label(volume ? "Density" : "Height","Sculpt the surface"),bar.CreateButtonStyle(EditorStyles.miniButtonLeft))) channel=Channel.Shape;
            if (bar.Toggle(channel==Channel.Color,Label("Color","Paint vertex tint"),bar.CreateButtonStyle(EditorStyles.miniButtonMid))) channel=Channel.Color;
            if (bar.Toggle(channel==Channel.Materials,Label("Materials","Paint material weights"),bar.CreateButtonStyle(EditorStyles.miniButtonMid))) channel=Channel.Materials;
            if (bar.Toggle(lod,Label("LOD","Paint the resolution map"),bar.CreateButtonStyle(EditorStyles.miniButtonRight))) channel=Channel.Lod;
        }

        static int Capacity(TerrainCommonSettings settings)
        {
            if (settings.materialMode==MeshingMaterialMode.SingleMaterial) return 0;
            if (settings.materialMode==MeshingMaterialMode.MaterialSlots)
                return Mathf.Min(HeightfieldPaletteSize,settings.materials.Count);
            int count=settings.materialMode==MeshingMaterialMode.FixedChannelSplatting ? HeightfieldInfluences : HeightfieldPaletteSize;
            for (int i=0;i<Mathf.Min(2,settings.texture2DArrays.Count);i++)
                if (settings.texture2DArrays[i]!=null) count=Mathf.Min(count,settings.texture2DArrays[i].depth);
            return count;
        }

        static void Palette(WfToolbar bar,TerrainCommonSettings settings)
        {
            int count=Capacity(settings);
            if (count==0) { bar.Label("Choose splatting or assign material slots"); return; }
            if (settings.materialMode==MeshingMaterialMode.IndexedMaterialBlending)
            {
                bar.Label("Array picker not implemented · ID");
                materialId=Mathf.Clamp(EditorGUILayout.IntField(materialId,GUILayout.Width(FieldWidth)),0,count-1);
                return;
            }
            bool slots=settings.materialMode==MeshingMaterialMode.MaterialSlots;
            selectedSlot=Mathf.Clamp(selectedSlot,0,count-1);
            int first=0;
            if (slots && count>HeightfieldInfluences)
            {
                int page=selectedSlot/HeightfieldInfluences;
                if (bar.Button(Label("‹","Previous slots"))) page=Mathf.Max(0,page-1);
                if (bar.Button(Label("›","Next slots"))) page=Mathf.Min((count-1)/HeightfieldInfluences,page+1);
                first=page*HeightfieldInfluences;
                if (selectedSlot/HeightfieldInfluences!=page) selectedSlot=first;
            }
            for (int i=first;i<Mathf.Min(count,first+HeightfieldInfluences);i++)
            {
                var tex=Albedo(settings,i,slots);
                string name=slots ? i.ToString() : "RGBA"[i].ToString();
                var label=tex!=null ? new GUIContent(tex,name) : Label(name,name);
                bool on=slots ? selectedSlot==i : weights[i]==1 && Vector4.Dot(weights,Vector4.one)==1;
                if (bar.Toggle(on,label,width:SwatchWidth))
                {
                    if (slots) selectedSlot=i;
                    else { weights=Vector4.zero; weights[i]=1; }
                }
            }
        }

        static void PlaneModes(WfToolbar bar)
        {
            void PlaneButton(Stroke plane,string name,GUIStyle style)
            {
                bool active=stroke==plane;
                string hint=plane==Stroke.Normal ? "Surface normal" : name+" plane";
                if (bar.Toggle(active,Label(name,hint+". Toggle off for Raycast."),bar.CreateButtonStyle(style))!=active)
                    stroke=active ? Stroke.Raycast : plane;
            }
            PlaneButton(Stroke.XZ,"XZ",EditorStyles.miniButtonLeft);
            PlaneButton(Stroke.YZ,"YZ",EditorStyles.miniButtonMid);
            PlaneButton(Stroke.XY,"XY",EditorStyles.miniButtonMid);
            PlaneButton(Stroke.Normal,"Nm",EditorStyles.miniButtonRight);
        }

        static void ShapeModes(WfToolbar bar,bool volume)
        {
            if (bar.Toggle(!eraseShape && !lower && (volume || !setHeight),Label(volume ? "Fill" : "Raise","Shift reverses direction"),bar.CreateButtonStyle(EditorStyles.miniButtonLeft)))
                eraseShape=lower=setHeight=false;
            if (bar.Toggle(!eraseShape && lower && (volume || !setHeight),Label(volume ? "Carve" : "Lower","Shift reverses direction"),bar.CreateButtonStyle(EditorStyles.miniButtonMid)))
            { lower=true; eraseShape=setHeight=false; }
            if (!volume && bar.Toggle(!eraseShape && setHeight,Label("Set","Shift-click to sample terrain height"),bar.CreateButtonStyle(EditorStyles.miniButtonMid)))
            { setHeight=true; eraseShape=false; }
            if (bar.Toggle(eraseShape,Label("Erase","Remove this layer’s shape edits"),bar.CreateButtonStyle(EditorStyles.miniButtonRight))) eraseShape=true;
        }

        // Slider limits are drag hints. Only an explicit numeric edit replaces the typed value.
        static float RangeField(string name,float value,float min,float max,float floor=float.NegativeInfinity,
            float logScale=0)
        {
            using var row=new EditorGUILayout.HorizontalScope();
            EditorGUILayout.PrefixLabel(name);
            EditorGUI.BeginChangeCheck();
            float position=Mathf.Clamp(value,min,max);
            if (logScale>0)
            {
                position=Mathf.Log(1+(position-min)/logScale);
                float limit=Mathf.Log(1+(max-min)/logScale);
                float dragged=GUILayout.HorizontalSlider(position,0,limit);
                if (EditorGUI.EndChangeCheck()) value=dragged>=limit ? max : min+logScale*(Mathf.Exp(dragged)-1);
            }
            else
            {
                float dragged=GUILayout.HorizontalSlider(position,min,max);
                if (EditorGUI.EndChangeCheck()) value=dragged;
            }
            float typed=EditorGUILayout.FloatField(value,GUILayout.Width(FieldWidth));
            return float.IsFinite(typed) ? Mathf.Max(floor,typed) : value;
        }

        public static void DrawInspector(CanvasLayer layer)
        {
            var owner=layer.GetComponentInParent<TerrainFieldObject>(true);
            if (owner==null) return;
            var settings=owner.commonSettings;
            bool volume=owner is not HeightfieldObject;
            if (!volume)
            {
                var m=settings.materials.Count>0 ? settings.materials[0] : null;
                if (m==null || m.GetTag("WorldFlowHeightDisplacement",false)!="VertexHeightNormal")
                    EditorGUILayout.HelpBox("Height edits rebuild meshes. For fast displacement assign WorldFlow/Uniform Grid to slot 0 with Single Material and Uniform Grid or Geometry Clipmaps.",MessageType.Info);
                else if (settings.materialMode!=MeshingMaterialMode.SingleMaterial ||
                    ((HeightfieldObject)owner).heightfieldSettings.meshingMode is not
                    (HeightfieldObject.MeshingMode.GeometryClipmaps or HeightfieldObject.MeshingMode.UniformGrid))
                    EditorGUILayout.HelpBox("This mode rebuilds meshes. Fast displacement uses Single Material with Uniform Grid or Geometry Clipmaps.",MessageType.Info);
            }
            if (!Paint(layer)) return;
            EditorGUI.BeginChangeCheck();
            DrawBrush(layer,owner,true);
            if (EditorGUI.EndChangeCheck())
            {
                WorldFlowSubToolOverlay.ShowBrush();
                SceneView.RepaintAll();
            }
        }

        static void DrawBrush(CanvasLayer layer,TerrainFieldObject owner,bool inspector)
        {
            if (!CanSculpt(layer,owner))
            {
                EditorGUILayout.HelpBox(layer.IsLocked() ? "Unlock the layer or its parent to sculpt." :
                    "Sculpting requires an active paint layer on a matching terrain.",MessageType.Info);
                return;
            }
            if (!layer.isEnabled)
            {
                EditorGUILayout.HelpBox("This layer is hidden. Enable it to preview and paint.",MessageType.Info);
                if (GUILayout.Button("Enable and sculpt")) ActivatePaint(owner,layer);
                return;
            }
            bool volume=owner is not HeightfieldObject;
            var settings=owner.commonSettings;
            var bar=new WfToolbar(BarHeight) { BackgroundStyle=new GUIStyle(GUIStyle.none) };
            bar.ButtonStyle=bar.CreateButtonStyle(EditorStyles.miniButton);
            EditorGUI.BeginChangeCheck();
            bar.BeginLayout();
            GUILayout.FlexibleSpace();
            Modes(bar,volume);
            GUILayout.FlexibleSpace();
            bar.EndLayout();
            bool activate=EditorGUI.EndChangeCheck();
            volume &= !lod;
            if (volume || channel==Channel.Shape)
            {
                bar.BeginLayout();
                GUILayout.FlexibleSpace();
                EditorGUI.BeginChangeCheck();
                if (channel==Channel.Shape) ShapeModes(bar,volume);
                if (volume)
                {
                    if (channel==Channel.Shape) GUILayout.Space(EditorGUIUtility.standardVerticalSpacing);
                    PlaneModes(bar);
                }
                activate |= EditorGUI.EndChangeCheck();
                GUILayout.FlexibleSpace();
                bar.EndLayout();
            }
            if (lod)
            {
                using var data=new SerializedObject(owner);
                EditorGUILayout.PropertyField(data.FindProperty("lodMode"));
                data.ApplyModifiedProperties();
                if (!owner.CanPaintLod) return;
                DrawLod(owner);
            }
            else if (channel==Channel.Shape)
            {
                if (!eraseShape)
                {
                    if (volume) densityStrength=EditorGUILayout.Slider("Density",densityStrength,0,1);
                    else if (setHeight) targetHeight=RangeField("Target Y (u)",targetHeight,-MaxHeight,MaxHeight);
                    else strength=RangeField("Units / dab",strength,0,MaxStrength,0);
                }
            }
            else if (channel==Channel.Color)
            {
                color=EditorGUILayout.ColorField("Tint",color);
                if (inspector) blend=(BrushBlend)EditorGUILayout.EnumPopup("Blend",blend);
            }
            else
            {
                bar.BeginLayout();
                Palette(bar,settings);
                bar.EndLayout();
                if (settings.materialMode==MeshingMaterialMode.FixedChannelSplatting)
                    for (int i=0;i<Capacity(settings);i++)
                        weights[i]=EditorGUILayout.Slider("XYZW"[i]+" / "+"RGBA"[i],weights[i],0,1);
            }
            if (activate && ToolManager.activeToolType!=typeof(WorldFlowTool))
            {
                Selection.activeGameObject=layer.gameObject;
                StartSculpt(owner);
            }
            if (volume && !inspector)
            {
                EditorGUI.BeginChangeCheck();
                volumeTip=(VolumeTip)EditorGUILayout.EnumPopup("Shape",volumeTip);
                if (EditorGUI.EndChangeCheck()) brushDetails=true;
                if (volumeTip==VolumeTip.ExtrudeImage && brush.texture==null)
                    EditorGUILayout.HelpBox("Choose a brush mask to extrude.",MessageType.Info);
            }
            DrawBrushPalette(volume,inspector);
            if (inspector) return;
            // Quarter travel is about 2 units, halfway about 18, then accelerate.
            const float RadiusLogScale=.25f;
            radius=RangeField("Radius (u)",radius,MinBrushRadius,MaxRadius,MinBrushRadius,RadiusLogScale);
            opacity=EditorGUILayout.Slider("Opacity (%)",opacity*Percent,0,Percent)/Percent;
            if (!volume || volumeTip==VolumeTip.Spheroid)
                hardness=EditorGUILayout.Slider("Hardness",hardness,0,1);
            spacing=RangeField("Spacing / radius",spacing,MinAspect,1,MinRadius);
            EditorGUILayout.HelpBox(lod ? "Negative is coarser, positive is finer. Shift flips the sign. Ctrl+left-click resets to zero." :
                channel==Channel.Shape && setHeight && !volume && !eraseShape ? "Shift-click samples height. Ctrl+left-click erases." :
                channel==Channel.Shape ? "Shift reverses raise/lower or fill/carve. Ctrl+left-click erases." :
                "Ctrl+left-click erases this channel to reveal the layer below.",MessageType.None);
            EditorGUILayout.Space();
        }

        static void DrawBrushSource(bool volume)
        {
            bool round=volume && volumeTip==VolumeTip.Spheroid;
            if (round) source=(Source)EditorGUILayout.EnumPopup("Source",source);
            if (round && source==Source.NoiseFlow)
                brush.graph=(NFLGraphNodeResult)EditorGUILayout.ObjectField("NoiseFlow result",brush.graph,typeof(NFLGraphNodeResult),false);
            else if (!volume || volumeTip==VolumeTip.ExtrudeImage || (round && source==Source.Image))
            {
                brush.texture=(Texture2D)EditorGUILayout.ObjectField("Mask",brush.texture,typeof(Texture2D),false);
                brush.alpha=EditorGUILayout.Toggle("Use alpha",brush.alpha);
            }
            if (volume)
            {
                if (round) aspect=RangeField("Depth / radius",aspect,MinAspect,MaxAspect,MinRadius);
                else
                {
                    if (volumeTip==VolumeTip.ExtrudeImage)
                        brushThreshold=EditorGUILayout.Slider("Threshold",brushThreshold,0,1);
                    brushDepth=RangeField("Depth (u)",brushDepth,MinRadius,VolumeRadius,MinRadius);
                    brushAnchor=(ExtrusionAnchor)EditorGUILayout.EnumPopup("Anchor",brushAnchor);
                    brushOffset=RangeField("Offset (u)",brushOffset,-VolumeRadius,VolumeRadius);
                    if (volumeTip!=VolumeTip.Cylinder)
                        brushAngle=RangeField("Rotation (°)",brushAngle,-HalfTurn,HalfTurn);
                }
                snap=EditorGUILayout.Toggle(new GUIContent("Align to normal","Follow the surface normal. Plane strokes keep the initial surface orientation."),snap);
                turbulence=EditorGUILayout.Slider("Turbulence",turbulence,0,1);
            }
        }

        static void ImageControls(CanvasLayer layer)
        {
            using var data=new SerializedObject(layer);
            void Field(string name) => EditorGUILayout.PropertyField(data.FindProperty(name));
            Field("heightmap");
            Field("biomeMap");
            if (layer is ImageHeightfieldLayer)
            {
                Field("channel");
                Field("elevation");
            }
            else
            {
                Field("imageMode");
                var elevation=data.FindProperty("elevation");
                elevation.floatValue=RangeField("Elevation (u)",elevation.floatValue,-MaxHeight,MaxHeight);
                if (data.FindProperty("imageMode").enumValueIndex!=0)
                {
                    Field("anchor");
                    var depth=data.FindProperty("depth");
                    depth.floatValue=RangeField("Depth (u)",depth.floatValue,MinRadius,VolumeRadius,MinRadius);
                    Field("threshold");
                }
                Field("imageBounds");
            }
            data.ApplyModifiedProperties();
        }
    }
}
