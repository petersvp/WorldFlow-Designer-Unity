using System.Collections.Generic;
using PiDev.WorldFlow.Core;
using PiDev.WorldFlow.Editor.UI;
using PiDev.WorldFlow.Terrain;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEngine;

namespace PiDev.WorldFlow.Editor
{
    [InitializeOnLoad]
    static partial class TerrainSculpt
    {
        const int PreviewSide = 17, MapSide = 512;
        const float FieldWidth = 48, MinRadius = .001f;
        static bool lower, eraseShape, reduceLod;
        static bool lod => channel==Channel.Lod;
        static int capture, group;
        static readonly List<Vector3> samples=new();
        static readonly List<int> indices=new();
        static readonly List<int> faces=new();
        static readonly float[] elevations=new float[PreviewSide*PreviewSide];
        static Vector3 lastPoint;
        static float lastRadius,lastDelta;
        static int revision;
        static Mesh tip;
        static Material material;
        static readonly Vector3[] points = new Vector3[PreviewSide*PreviewSide];

        static TerrainSculpt()
        {
            AssemblyReloadEvents.beforeAssemblyReload += Release;
            EditorApplication.projectChanged += RefreshBrushes;
            Selection.selectionChanged += Release;
            EditorApplication.playModeStateChanged += _ => Release();
        }

        public static void Release()
        {
            if (capture != 0 && GUIUtility.hotControl == capture) GUIUtility.hotControl = 0;
            capture = 0;
            lastRadius=0;
            ClearThumbnails();
            ClearBrushPreviews();
            ClearMask();
            samples.Clear();
            indices.Clear();
            if (tip != null) Object.DestroyImmediate(tip);
            if (material != null) Object.DestroyImmediate(material);
        }

        static bool Paint(CanvasLayer layer) => layer is HeightfieldPaintLayer ||
            layer is PaintDensityFieldLayer || layer is PaintHermiteLayer;

        static VolumeFieldSettings VolumeSettings(TerrainFieldObject owner) =>
            owner is DensityFieldObject d ? d.densityFieldSettings : ((DualContouringObject)owner).dualContouringSettings;

        static Texture2D Map(TerrainFieldObject owner) => owner is HeightfieldObject h ?
            h.heightfieldSettings.lodMap : VolumeSettings(owner).resolutionMap;

        static GUIContent Label(string text,string hint) => WorldFlowIcons.Get("wfSurface",text,hint,ContentType.Text);

        public static void StartSculpt(TerrainFieldObject owner)
        {
            if (owner==null || owner.IsLocked()) return;
            var type=owner is HeightfieldObject ? typeof(HeightfieldPaintLayer) :
                owner is DensityFieldObject ? typeof(PaintDensityFieldLayer) : typeof(PaintHermiteLayer);
            CanvasLayer layer=null;
            var selected=Selection.activeGameObject;
            if (selected!=null) layer=selected.GetComponentInParent<CanvasLayer>();
            if (layer==null || layer.GetType()!=type || layer.GetComponentInParent<TerrainFieldObject>()!=owner)
            {
                layer=null;
                foreach (var candidate in owner.GetComponentsInChildren<CanvasLayer>())
                    if (candidate.GetType()==type && candidate.GetComponentInParent<TerrainFieldObject>()==owner &&
                        candidate.isEnabled && candidate.isActiveAndEnabled && !candidate.IsLocked())
                    { layer=candidate; break; }
            }
            if (layer==null) layer=WorldFlowCanvasEditor.CreateCanvasLayer(owner,"Sculpt",type);
            if (layer==null) return;
            Selection.activeGameObject=layer.gameObject;
            WorldFlowEditor.RefreshContext();
            if (ToolManager.activeToolType!=typeof(WorldFlowTool)) ToolManager.SetActiveTool<WorldFlowTool>();
            WorldFlowSubToolOverlay.ShowBrush();
            SceneView.RepaintAll();
        }

        public static bool DrawControls()
        {
            var context = WorldFlowEditor.context;
            if (context == null || context.Object is not TerrainFieldObject owner) return false;
            if (context.Layer is ImageHeightfieldLayer or HeightmapDensityFieldLayer or HeightFieldHermiteLayer)
            {
                ImageControls(context.Layer);
                return true;
            }
            if (!Paint(context.Layer)) return false;
            DrawBrush(context.Layer,owner,false);
            return true;
        }

        static void DrawLod(WfToolbar bar,TerrainFieldObject owner)
        {
            if (Map(owner)==null)
            {
                if (GUILayout.Button(Label("New LOD map","Create a writable linear texture asset")))
                {
                    var path = EditorUtility.SaveFilePanelInProject("LOD Map",owner.name+" LOD","asset","Choose a map location");
                    if (path.Length > 0 && AssetDatabase.LoadMainAssetAtPath(path)==null)
                    {
                        var map = new Texture2D(MapSide,MapSide,TextureFormat.RGBA32,false,true) {wrapMode=TextureWrapMode.Clamp};
                        map.SetPixels32(new Color32[MapSide*MapSide]);
                        map.Apply();
                        AssetDatabase.CreateAsset(map,path);
                        Undo.RecordObject(owner,"Assign LOD map");
                        if (owner is HeightfieldObject h) h.heightfieldSettings.lodMap=map;
                        else VolumeSettings(owner).resolutionMap=map;
                        EditorUtility.SetDirty(owner);
                        owner.RequestMeshing();
                    }
                }
                return;
            }
            if (!Map(owner).isReadable || !AssetDatabase.GetAssetPath(Map(owner)).EndsWith(".asset"))
            {
                bar.Label("Assign a readable texture .asset to paint");
                return;
            }
            bar.BeginLayout();
            const string add="Detail", remove="Reduce";
            if (bar.Toggle(!reduceLod,Label(add,"Drag to paint. Shift reverses direction."),bar.CreateButtonStyle(EditorStyles.miniButtonLeft))) reduceLod=false;
            if (bar.Toggle(reduceLod,Label(remove,"Drag to paint. Shift reverses direction."),bar.CreateButtonStyle(EditorStyles.miniButtonRight))) reduceLod=true;
            bar.EndLayout();
        }

        public static void SceneGUI(SceneView scene)
        {
            var e = Event.current;
            int id = GUIUtility.GetControlID(typeof(TerrainSculpt).GetHashCode(),FocusType.Passive);
            if (capture != 0 && (e.rawType == EventType.MouseUp || e.type == EventType.Ignore))
            {
                if (GUIUtility.hotControl == capture) GUIUtility.hotControl = 0;
                Undo.CollapseUndoOperations(group);
                capture = 0;
                return;
            }
            var context = WorldFlowEditor.context;
            if (context == null || context.Object is not TerrainFieldObject owner || owner == null || e.alt) return;
            float r=radius, power=lod ? 1 : owner is HeightfieldObject ? strength : densityStrength;
            if (!float.IsFinite(r) || r<MinRadius || !float.IsFinite(power)) return;
            var layer = context.Layer;
            if (owner.IsLocked() || layer == null || !layer.isEnabled || !layer.isActiveAndEnabled || layer.IsLocked() || !Paint(layer) || layer.GetComponentInParent<TerrainFieldObject>() != owner) return;
            var map = lod ? Map(owner) : null;
            if (lod && (map == null || !map.isReadable || !AssetDatabase.GetAssetPath(map).EndsWith(".asset"))) return;
            if (e.type==EventType.ContextClick && (GUIUtility.hotControl==0 || GUIUtility.hotControl==id))
            { e.Use(); return; }
            if (e.type == EventType.Layout) { HandleUtility.AddDefaultControl(id); return; }
            if (e.type == EventType.MouseMove) { scene.Repaint(); return; }
            if (e.type != EventType.Repaint && e.type != EventType.MouseDown && e.type != EventType.MouseDrag) return;
            var t = owner.transform;
            bool volume=!lod && owner is not HeightfieldObject;
            bool planar=volume && stroke!=Stroke.Raycast;
            var ray=HandleUtility.GUIPointToWorldRay(e.mousePosition);
            Vector3 hit,normal;
            if (planar && capture==id)
            {
                if (!strokePlane.Raycast(ray,out float distance)) return;
                hit=ray.GetPoint(distance);
                normal=strokePlane.normal;
            }
            else
            {
                bool placed=HandleUtility.PlaceObject(e.mousePosition,out hit,out normal);
                if (!placed) normal=t.up;
                if (planar)
                    normal=stroke switch { Stroke.XZ=>t.up, Stroke.YZ=>t.right, Stroke.XY=>t.forward, _=>normal };
                if (!placed)
                {
                    if (volume && !planar) return;
                    if (!new Plane(normal,t.position).Raycast(ray,out float distance)) return;
                    hit=ray.GetPoint(distance);
                }
            }
            var p=t.InverseTransformPoint(hit);
            bool erase=e.button==1 || (channel==Channel.Shape && eraseShape);
            bool sampleHeight=!volume && channel==Channel.Shape && setHeight && e.shift && !erase;
            float amount=((lod ? reduceLod : lower) ^ e.shift ? -1 : 1)*Mathf.Abs(power);
            var rotation=volume && snap ? Quaternion.FromToRotation(Vector3.up,t.InverseTransformDirection(normal)) : Quaternion.identity;
            if (e.type == EventType.Repaint)
            {
                using var scope = new Handles.DrawingScope(new Color(0,1,1,.4f),t.localToWorldMatrix);
                Handles.DrawWireDisc(p,rotation*Vector3.up,r);
                if (!lod && layer is HeightfieldPaintLayer height)
                {
                    float delta=channel!=Channel.Shape || erase || sampleHeight ? 0 : setHeight ? targetHeight-p.y : amount;
                    Preview(scene,owner,p,r,delta*height.alpha*opacity);
                }
                else if (volume)
                {
                    using var shape=new Handles.DrawingScope(t.localToWorldMatrix*Matrix4x4.TRS(p,rotation,new Vector3(1,aspect,1)));
                    Handles.DrawWireDisc(Vector3.zero,Vector3.forward,r);
                    Handles.DrawWireDisc(Vector3.zero,Vector3.right,r);
                }
                return;
            }
            if (e.button!=0 && e.button!=1) return;
            if (sampleHeight && capture==0)
            {
                if (e.type==EventType.MouseDown && GUIUtility.hotControl==0 && HandleUtility.nearestControl==id)
                {
                    targetHeight=p.y;
                    WorldFlowSubToolOverlay.ShowBrush();
                    e.Use();
                }
                return;
            }
            if (opacity<=0 || (!erase && channel==Channel.Materials && Capacity(owner.commonSettings)==0) ||
                (volume && (source==Source.NoiseFlow && brush.graph==null || source==Source.Image && brush.texture==null))) return;
            if (e.type == EventType.MouseDown)
            {
                if (GUIUtility.hotControl != 0 || HandleUtility.nearestControl != id) return;
                GUIUtility.hotControl = capture = id;
                if (planar) strokePlane=new Plane(normal,hit);
                lastDab=Vector3.positiveInfinity;
                Undo.IncrementCurrentGroup();
                group = Undo.GetCurrentGroup();
                Undo.RegisterCompleteObjectUndo(lod ? (Object)map : layer,"WorldFlow brush");
            }
            if (capture != id || GUIUtility.hotControl != id) return;
            e.Use();
            if (lod)
            {
                PaintMap(owner,map,p,r,erase ? -1 : amount);
                return;
            }
            if (!volume) p.y=0;
            if ((p-lastDab).sqrMagnitude<r*r*spacing*spacing) return;
            lastDab=p;
            var activeBrush=brush;
            if (volume && source!=Source.Image) activeBrush.texture=null;
            if (!volume || source!=Source.NoiseFlow) activeBrush.graph=null;
            var size=new Vector3(r,volume ? r*aspect : r,r);
            var tipToOwner=Matrix4x4.TRS(p,rotation,size);
            var tipToLayer=layer.transform.worldToLocalMatrix*t.localToWorldMatrix*tipToOwner;
            var toTip=tipToLayer.inverse;
            if (!volume) toTip.SetRow(1,Vector4.zero);
            var settings=owner.commonSettings;
            bool fixedChannels=settings.materialMode==MeshingMaterialMode.FixedChannelSplatting;
            int slot=settings.materialMode==MeshingMaterialMode.MaterialSlots ? selectedSlot : materialId;
            slot=Mathf.Clamp(slot,0,Mathf.Max(0,Capacity(settings)-1));
            Vector4 mix=fixedChannels ? weights : new Vector4(1,0,0,0);
            if (fixedChannels)
                for (int i=Capacity(settings);i<4;i++) mix[i]=0;
            bool absolute=!volume && setHeight;
            var dab=new TerrainDab {
                layerToTip=toTip, bounds=TipBounds(tipToLayer),
                action=channel==Channel.Color ? BrushAction.Color : channel==Channel.Materials ? BrushAction.Material :
                    absolute ? BrushAction.SetHeight : BrushAction.Raise,
                erase=erase, value=absolute ? targetHeight : amount,
                hardness=hardness, opacity=opacity, turbulence=volume ? turbulence : 0,
                color=color, blend=blend,
                ids=fixedChannels ? new Vector4(0,1,2,3) : Vector4.one*slot, weights=mix
            };
            if (!erase && channel==Channel.Materials && Vector4.Dot(mix,Vector4.one)<=0) return;
            SculptVolume data;
            float step;
            Vector3 offset;
            if (layer is HeightfieldPaintLayer h)
            {
                data=h.paint;
                var grid=((HeightfieldObject)owner).heightfieldSettings;
                step=grid.meshSampleSpacing;
                offset=new Vector3(grid.chunkingOffset.x,0,grid.chunkingOffset.y);
            }
            else
            {
                data=layer is PaintDensityFieldLayer d ? d.paint : ((PaintHermiteLayer)layer).paint;
                var grid=VolumeSettings(owner);
                step=grid.voxelSize;
                offset=grid.chunkingOffset;
            }
            if (!data.Resolve(dab,!volume,step,offset,Mask(activeBrush))) return;
            TerrainBakeQueue.TrackStroke(layer,owner);
            EditorUtility.SetDirty(layer);
            var dirty=TipBounds(tipToOwner);
            dirty.Expand(2*step);
            owner.RequestMeshing(dirty);
            scene.Repaint();
        }

        static Bounds TipBounds(Matrix4x4 m)
        {
            Vector3 extents=default;
            for (int i=0;i<3;i++) extents[i]=((Vector3)m.GetRow(i)).magnitude;
            return new Bounds(m.MultiplyPoint3x4(Vector3.zero),2*extents);
        }

        static void PaintMap(TerrainFieldObject owner,Texture2D map,Vector3 p,float r,float amount)
        {
            Bounds b;
            if (owner is HeightfieldObject h)
            {
                var range = h.heightfieldSettings.terrainBounds;
                b = new Bounds(range.center,range.extents*2);
            }
            else b = VolumeSettings(owner).terrainBounds;
            if (b.size.x<=0 || b.size.z<=0) return;
            var scale = new Vector2(map.width/b.size.x,map.height/b.size.z);
            var center = Vector2.Scale(new Vector2(p.x-b.min.x,p.z-b.min.z),scale);
            var lo = Vector2Int.Max(Vector2Int.zero,Vector2Int.FloorToInt(center-scale*r));
            var hi = Vector2Int.Min(new Vector2Int(map.width,map.height),Vector2Int.CeilToInt(center+scale*r));
            var imageBrush=brush;
            imageBrush.graph=null;
            var mask=Mask(imageBrush);
            for (int y=lo.y;y<hi.y;y++)
            for (int x=lo.x;x<hi.x;x++)
            {
                var q=new Vector3((x+.5f-center.x)/scale.x,0,(y+.5f-center.y)/scale.y)/r;
                if (q.sqrMagnitude>=1) continue;
                float t=Mathf.Clamp01((1-q.magnitude)/Mathf.Max(.0001f,1-hardness));
                float w=opacity*t*t*(3-2*t)*(mask==null ? 1 : mask(q));
                if (w>0) map.SetPixel(x,y,Color.white*Mathf.Clamp01(map.GetPixel(x,y).r+w*amount));
            }
            map.Apply();
            EditorUtility.SetDirty(map);
            owner.RequestMeshing();
        }

        static void Rasterize(Vector3 a,Vector3 b,Vector3 c,Vector3 center,float radius)
        {
            const int last=PreviewSide-1;
            float scale=last/(2*radius);
            float left=center.x-radius,bottom=center.z-radius;
            float x0=Mathf.Min(a.x,Mathf.Min(b.x,c.x)),x1=Mathf.Max(a.x,Mathf.Max(b.x,c.x));
            float z0=Mathf.Min(a.z,Mathf.Min(b.z,c.z)),z1=Mathf.Max(a.z,Mathf.Max(b.z,c.z));
            if (x1<left || x0>center.x+radius || z1<bottom || z0>center.z+radius) return;
            b-=a; c-=a;
            float det=b.x*c.z-b.z*c.x;
            if (det==0) return;
            int xmin=Mathf.Max(0,Mathf.CeilToInt((x0-left)*scale));
            int xmax=Mathf.Min(last,Mathf.FloorToInt((x1-left)*scale));
            int zmin=Mathf.Max(0,Mathf.CeilToInt((z0-bottom)*scale));
            int zmax=Mathf.Min(last,Mathf.FloorToInt((z1-bottom)*scale));
            const float tolerance=.00001f;
            for (int z=zmin;z<=zmax;z++)
            for (int x=xmin;x<=xmax;x++)
            {
                float dx=left+x/scale-a.x,dz=bottom+z/scale-a.z;
                float u=(dx*c.z-dz*c.x)/det,v=(dz*b.x-dx*b.z)/det;
                if (u>=-tolerance && v>=-tolerance && u+v<=1+tolerance)
                    elevations[z*PreviewSide+x]=a.y+b.y*u+c.y*v-center.y;
            }
        }

        static void Preview(SceneView scene,TerrainFieldObject owner,Vector3 p,float r,float delta)
        {
            if (tip == null)
            {
                var shader = Shader.Find("Hidden/Internal-Colored");
                if (shader == null) return;
                material = new Material(shader) { hideFlags=HideFlags.HideAndDontSave, color=new Color(0,1,1,.4f) };
                material.SetInt("_SrcBlend",(int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                material.SetInt("_DstBlend",(int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                material.SetInt("_ZWrite",0);
                material.SetInt("_Cull",0);
                tip = new Mesh {hideFlags=HideFlags.HideAndDontSave, name="Height brush preview"};
                material.SetInt("_ZTest",(int)UnityEngine.Rendering.CompareFunction.Always);
            }
            if (lastRadius!=r || lastDelta!=delta || lastPoint!=p || revision!=owner.SurfaceRevision)
            {
                lastRadius=r; lastDelta=delta; lastPoint=p; revision=owner.SurfaceRevision;
                System.Array.Fill(elevations,float.NaN);
                bool surface=false;
                foreach (var source in owner.PreviewSources(p,r))
                {
                    surface=true;
                    source.mesh.GetVertices(samples);
                    if (source.displacement!=null)
                    {
                        var texels=source.displacement.GetPixelData<Color>(0);
                        for (int i=0;i<samples.Count;i++)
                        {
                            var v=samples[i];
                            v.y=texels[i].a;
                            samples[i]=v;
                        }
                    }
                    for (int slot=0;slot<source.mesh.subMeshCount;slot++)
                    {
                        source.mesh.GetTriangles(indices,slot);
                        for (int j=0;j<indices.Count;j+=3)
                            Rasterize(samples[indices[j]],samples[indices[j+1]],samples[indices[j+2]],p,r);
                    }
                }
                faces.Clear();
                for (int i=0;i<points.Length;i++)
                {
                    Vector2 v = new Vector2(i%PreviewSide,i/PreviewSide)*(2f/(PreviewSide-1))-Vector2.one;
                    float w=Mathf.Clamp01(1-v.magnitude);
                    if (w<=0 || (surface && float.IsNaN(elevations[i]))) { points[i]=default; continue; }
                    points[i]=new Vector3(v.x*r,(surface ? elevations[i] : 0)+delta*w*w*(3-2*w),v.y*r);
                    if (i%PreviewSide==0 || i<PreviewSide) continue;
                    Add(i-PreviewSide-1,i-1,i-PreviewSide);
                    Add(i-PreviewSide,i-1,i);
                }
                tip.vertices=points;
                tip.SetTriangles(faces,0);

                void Add(int a,int b,int c)
                {
                    if (points[a]==default || points[b]==default || points[c]==default) return;
                    faces.Add(a); faces.Add(b); faces.Add(c);
                }
            }
            Graphics.DrawMesh(tip,owner.transform.localToWorldMatrix*Matrix4x4.Translate(p),material,0,scene.camera);
        }
    }
}
