using System.Collections.Generic;
using PiDev.WorldFlow.Core;
using PiDev.WorldFlow.Terrain;
using UnityEditor;
using UnityEditor.EditorTools;
using UnityEngine;

namespace PiDev.WorldFlow.Editor
{
    [InitializeOnLoad]
    static partial class TerrainSculpt
    {
        const int PreviewSide = 17;
        const float FieldWidth = 48, MinRadius = .001f, MinBrushRadius = .05f;
        static bool lower, eraseShape;
        static float lodTarget=1;
        static bool paintVolume;
        static bool SpatialMap(TerrainFieldObject owner)=>owner is not HeightfieldObject &&
            owner.volumeLodMap && (!owner.planarLodMap || paintVolume);
        static bool lod => channel==Channel.Lod;
        static int capture, group;
        static TerrainFieldObject strokeOwner;
        internal static bool Drawing(TerrainFieldObject owner) => capture!=0 && strokeOwner==owner;

        static void EndStrokeBuffers()
        {
            RecordGesture();
            if (previewOwner!=null && strokeOwner==previewOwner && !previewOwner.McPreviewLost)
            {
                if (previewOwner.HasMcPreview) TerrainLivePreview.QueuePendingRebuild(previewOwner);
                return;
            }
            EndGpuStroke();
            if (strokeOwner!=null) strokeOwner.SetStrokeActive(false);
            strokeOwner=null;
        }
        static Vector2 lastDabMouse;
        static readonly List<Vector3> samples=new();
        static readonly List<(float entry,MeshFilter filter)> pickCandidates=new();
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
            AssemblyReloadEvents.beforeAssemblyReload += FlushGpuStroke;
            UnityEditor.SceneManagement.EditorSceneManager.sceneSaving += (scene,_)=>
            {
                FlushGpuStroke();
                TerrainLivePreview.LogPendingRebuilds(scene);
            };
            EditorApplication.playModeStateChanged += _=>FlushGpuStroke();
            Undo.undoRedoEvent += CancelGpuStroke;
            AssemblyReloadEvents.beforeAssemblyReload += TerrainStrokeUndo.ClearHistory;
            EditorApplication.projectChanged += RefreshBrushes;
            Selection.selectionChanged += SelectionChanged;
            EditorApplication.playModeStateChanged += _ => Release();
        }

        public static void Disengage()
        {
            Release();
            samples.TrimExcess();
            indices.TrimExcess();
            pickCandidates.TrimExcess();
            faces.Clear();
            faces.TrimExcess();
            choices.Clear();
            labels.Clear();
            RefreshBrushes();
        }

        public static void Release()
        {
            FinishSculptSession();
            EndStrokeBuffers();
            if (capture != 0 && GUIUtility.hotControl == capture) GUIUtility.hotControl = 0;
            capture = 0;
            lastRadius=0;
            ClearThumbnails();
            ClearBrushPreviews();
            ClearMask();
            pickCandidates.Clear();
            samples.Clear();
            indices.Clear();
            if (tip != null) Object.DestroyImmediate(tip);
            if (material != null) Object.DestroyImmediate(material);
        }

        static bool Paint(CanvasLayer layer) => layer is HeightfieldPaintLayer ||
            layer is PaintDensityFieldLayer || layer is PaintHermiteLayer;

        internal static bool IsSculptContext(WorldFlowEditorContext context) =>
            context!=null && context.Object is TerrainFieldObject &&
            context.Layer is HeightfieldPaintLayer or PaintDensityFieldLayer or PaintHermiteLayer;

        internal static bool HasTerrainToolContext(WorldFlowEditorContext context) =>
            IsSculptContext(context) || context!=null && context.Object is TerrainFieldObject &&
                context.Layer is ImageHeightfieldLayer or HeightmapDensityFieldLayer or HeightFieldHermiteLayer;

        static bool Editable(CanvasLayer layer,TerrainFieldObject owner) =>
            CanSculpt(layer,owner) && layer.isEnabled;

        static bool CanSculpt(CanvasLayer layer,TerrainFieldObject owner)
        {
            if (owner==null || layer==null || !layer.isActiveAndEnabled ||
                layer.IsLocked() || layer.GetComponentInParent<TerrainFieldObject>()!=owner) return false;
            return (owner is DualContouringObject && layer is PaintHermiteLayer) ||
                   (owner is DensityFieldObject && layer is PaintDensityFieldLayer) ||
                   (owner is HeightfieldObject && layer is HeightfieldPaintLayer);
        }

        static void SelectionChanged()
        {
            Release();
            WorldFlowEditor.RefreshContext();
        }

        static VolumeFieldSettings VolumeSettings(TerrainFieldObject owner) =>
            owner is DensityFieldObject d ? d.densityFieldSettings : ((DualContouringObject)owner).dualContouringSettings;



        static GUIContent Label(string text,string hint) => WorldFlowIcons.Get("wfSurface",text,hint,ContentType.Text);

        public static void StartSculpt(TerrainFieldObject owner)
        {
            if (owner==null || owner.IsLocked()) return;
            var type=owner is HeightfieldObject ? typeof(HeightfieldPaintLayer) :
                owner is DensityFieldObject ? typeof(PaintDensityFieldLayer) : typeof(PaintHermiteLayer);
            CanvasLayer layer=null;
            var selected=Selection.activeGameObject;
            if (selected!=null) layer=selected.GetComponentInParent<CanvasLayer>();
            if (!CanSculpt(layer,owner))
            {
                layer=null;
                foreach (var candidate in owner.GetComponentsInChildren<CanvasLayer>())
                {
                    if (!CanSculpt(candidate,owner)) continue;
                    if (layer==null || candidate.isEnabled) layer=candidate;
                    if (candidate.isEnabled) break;
                }
            }
            if (layer==null) layer=WorldFlowCanvasEditor.CreateCanvasLayer(owner,"Sculpt",type);
            ActivatePaint(owner,layer);
        }

        static void ActivatePaint(TerrainFieldObject owner,CanvasLayer layer)
        {
            if (!CanSculpt(layer,owner)) return;
            if (!layer.isEnabled)
            {
                using var serialized=new SerializedObject(layer);
                serialized.FindProperty(nameof(CanvasLayer.isEnabled)).boolValue=true;
                serialized.ApplyModifiedProperties();
            }
            Selection.activeGameObject=layer.gameObject;
            EngageBrush(owner,layer);
        }

        static void EngageBrush(TerrainFieldObject owner,CanvasLayer layer)
        {
            WorldFlowEditor.RefreshContext();
            if (ToolManager.activeContextType==typeof(WorldFlowToolContext))
                WorldFlowEditor.SetActiveCoreObjectTool(WorldFlowEditorContext.CoreObjectTool.None);
            if (ToolManager.activeToolType!=typeof(WorldFlowTool)) ToolManager.SetActiveTool<WorldFlowTool>();
            if (ChunkDebug.Enabled) ChunkDebug.Log(owner,$"Brush engaged • {layer.GetType().Name} • {layer.name}");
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
            if (ToolManager.activeToolType!=typeof(WorldFlowTool))
            {
                EditorGUILayout.HelpBox("To sculpt, you must be in WorldFlow Mode.",MessageType.Info);
                if (GUILayout.Button("Start sculpting"))
                    EngageBrush(owner,context.Layer);
                return true;
            }
            DrawBrush(context.Layer,owner,false);
            return true;
        }

        static void DrawLod(TerrainFieldObject owner)
        {
            if (owner is not HeightfieldObject && owner.planarLodMap && owner.volumeLodMap)
                paintVolume=EditorGUILayout.Toggle("Paint volumetric map",paintVolume);
            var range=owner is HeightfieldObject h ? h.heightfieldSettings.lodRange : VolumeSettings(owner).lodRange;
            float step=owner is HeightfieldObject height ? height.heightfieldSettings.meshSampleSpacing : VolumeSettings(owner).voxelSize;
            float oldMin=range.minSpacing>0 ? range.minSpacing : step;
            float oldMax=range.maxSpacing>0 ? range.maxSpacing : step*(1<<owner.commonSettings.maxLOD);
            float minimum=EditorGUILayout.FloatField("Min spacing (u)",oldMin);
            float maximum=EditorGUILayout.FloatField("Max spacing (u)",oldMax);
            if (float.IsFinite(minimum) && float.IsFinite(maximum) && (minimum!=oldMin || maximum!=oldMax))
            {
                Undo.RecordObject(owner,"LOD spacing");
                if (minimum!=oldMin) range.minSpacing=Mathf.Clamp(minimum,0,step);
                if (maximum!=oldMax) range.maxSpacing=maximum<=0 ? 0 : Mathf.Max(maximum,step);
                EditorUtility.SetDirty(owner);
            }
            lodTarget=EditorGUILayout.Slider(Label("Target LOD","−1 uses maximum spacing, 0 uses base spacing, +1 uses minimum spacing."),lodTarget,-1,1);
        }

        public static void SceneGUI(SceneView scene)
        {
            var e = Event.current;
            int id = GUIUtility.GetControlID(typeof(TerrainSculpt).GetHashCode(),FocusType.Passive);
            bool end=capture!=0 && ((e.rawType==EventType.MouseUp && e.button==0) || e.type==EventType.Ignore);
            try
            {
                if (!end || (e.type==EventType.MouseUp && capture==id && GUIUtility.hotControl==id))
                    HandleBrush(scene,e,id);
            }
            finally
            {
                if (end)
                {
                    if (GUIUtility.hotControl==capture) GUIUtility.hotControl=0;
                    if (gpuStroke==null || lod)
                    {
                        Undo.FlushUndoRecordObjects();
                        Undo.CollapseUndoOperations(group);
                    }
                    EndStrokeBuffers();
                    capture=0;
                }
            }
        }

        static void HandleBrush(SceneView scene,Event e,int id)
        {
            var context = WorldFlowEditor.context;
            if (context == null || context.Object is not TerrainFieldObject owner || owner == null || e.alt) return;
            if (lod && !owner.CanPaintLod) return;
            float r=radius, power=lod ? 1 : owner is HeightfieldObject ? strength : densityStrength;
            if (!float.IsFinite(r) || r<MinBrushRadius || !float.IsFinite(power)) return;
            var layer = context.Layer;
            if (!Editable(layer,owner)) return;
            if (e.type == EventType.Layout) { HandleUtility.AddDefaultControl(id); return; }
            if (e.type == EventType.MouseMove) { scene.Repaint(); return; }
            if (e.type != EventType.Repaint && e.type != EventType.MouseDown && e.type != EventType.MouseDrag &&
                e.type != EventType.MouseUp) return;
            if (e.type!=EventType.Repaint && e.button!=0) return;
            var t = owner.transform;
            bool spatialLod=lod && SpatialMap(owner);
            bool volume=!lod && owner is not HeightfieldObject;
            bool planar=volume && stroke!=Stroke.Raycast;
            var shapeTip=volume ? volumeTip : VolumeTip.Spheroid;
            bool extruding=shapeTip!=VolumeTip.Spheroid;
            bool imageTip=shapeTip==VolumeTip.ExtrudeImage || (!extruding && source==Source.Image);
            bool noiseTip=volume && !extruding && source==Source.NoiseFlow;
            var ray=HandleUtility.GUIPointToWorldRay(e.mousePosition);
            double inputStart=Time.realtimeSinceStartupAsDouble;
            Vector3 hit,normal;
            Vector3 planeNormal=t.up;
            if (planar && capture==id)
            {
                if (!strokePlane.Raycast(ray,out float distance)) return;
                hit=ray.GetPoint(distance);
                normal=strokeSurfaceNormal;
            }
            else
            {
                bool placed=owner is HeightfieldObject
                    ? HandleUtility.PlaceObject(e.mousePosition,out hit,out normal)
                    : (volume && !planar && capture==id && owner.PickMcStroke(ray,r,out hit,out normal)) ||
                        PickVolume(owner,ray,out hit,out normal);
                if (!placed) normal=t.up;
                if (planar)
                    planeNormal=stroke switch { Stroke.XZ=>t.up, Stroke.YZ=>t.right, Stroke.XY=>t.forward, _=>normal };
                if (!placed)
                {
                    if ((volume && (!planar || stroke==Stroke.Normal)) || spatialLod)
                    {
                        if (capture==id && e.type==EventType.MouseDrag) lastDab=Vector3.positiveInfinity;
                        return;
                    }
                    if (!new Plane(planeNormal,t.position).Raycast(ray,out float distance)) return;
                    hit=ray.GetPoint(distance);
                }
            }
            var p=t.InverseTransformPoint(hit);
            double picked=Time.realtimeSinceStartupAsDouble;
            bool erase=e.control || (channel==Channel.Shape && eraseShape);
            bool sampleHeight=!volume && channel==Channel.Shape && setHeight && e.shift && !erase;
            float amount=lod ? (e.shift ? -lodTarget : lodTarget) : ((lower ^ e.shift) ? -1 : 1)*Mathf.Abs(power);
            var twist=extruding && shapeTip!=VolumeTip.Cylinder ? Quaternion.AngleAxis(brushAngle,Vector3.up) : Quaternion.identity;
            var rotation=volume && snap ? Quaternion.FromToRotation(Vector3.up,t.InverseTransformDirection(normal))*twist : twist;
            float shift=extruding ? brushOffset+TerrainExtrusion.CenterOffset(brushAnchor,brushDepth) : 0;
            var size=new Vector3(r,extruding ? brushDepth*.5f : volume ? r*aspect : r,r);
            if (e.type == EventType.Repaint)
            {
                using var scope = new Handles.DrawingScope(new Color(0,1,1,.4f),t.localToWorldMatrix);
                if (extruding)
                {
                    var center=p+rotation*Vector3.up*shift;
                    using var preview=new Handles.DrawingScope(t.localToWorldMatrix*Matrix4x4.TRS(center,rotation,size));
                    PreviewExtrusion(shapeTip);
                    return;
                }
                Handles.DrawWireDisc(p,rotation*Vector3.up,r);
                if (!lod && layer is HeightfieldPaintLayer height)
                {
                    float delta=channel!=Channel.Shape || erase || sampleHeight ? 0 : setHeight ? targetHeight-p.y : amount;
                    Preview(scene,owner,p,r,delta*height.alpha*opacity);
                }
                else if (spatialLod)
                {
                    Handles.DrawWireDisc(p,Vector3.forward,r);
                    Handles.DrawWireDisc(p,Vector3.right,r);
                }
                else if (volume)
                {
                    using var shape=new Handles.DrawingScope(t.localToWorldMatrix*Matrix4x4.TRS(p,rotation,new Vector3(1,aspect,1)));
                    Handles.DrawWireDisc(Vector3.zero,Vector3.forward,r);
                    Handles.DrawWireDisc(Vector3.zero,Vector3.right,r);
                }
                return;
            }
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
                (noiseTip && brush.graph==null) || (volume && imageTip && brush.texture==null)) return;
            if (e.type == EventType.MouseDown)
            {
                if (GUIUtility.hotControl != 0 || HandleUtility.nearestControl != id) return;
                if (previewOwner==null || previewOwner!=owner || previewLayer!=layer || owner.McPreviewLost ||
                    (channel==Channel.Color && !owner.HasMcPreview))
                    FinishSculptSession();
                GUIUtility.hotControl = capture = id;
                strokeOwner=owner;
                owner.SetStrokeActive(true);
                if (planar)
                {
                    strokePlane=new Plane(planeNormal,hit);
                    strokeSurfaceNormal=normal;
                }
                lastDab=Vector3.positiveInfinity;
                Undo.IncrementCurrentGroup();
                group = Undo.GetCurrentGroup();
            }
            if (capture != id || GUIUtility.hotControl != id) return;
            bool release=e.type==EventType.MouseUp;
            var mouse=e.mousePosition;
            e.Use();
            if (lod)
            {
                if (release && mouse==lastDabMouse) return;
                if (!spatialLod) p.y=0;
                bool initial=!float.IsFinite(lastDab.x);
                float distance=initial ? 0 : Vector3.Distance(lastDab,p);
                float stride=Mathf.Max(MinRadius,r*spacing);
                if (!initial && distance<stride) return;
                int steps=initial ? 1 : Mathf.Max(1,Mathf.FloorToInt(distance/stride));
                if (spatialLod && steps>1)
                    steps=Mathf.Clamp(Mathf.CeilToInt(Vector2.Distance(lastDabMouse,mouse)*EditorGUIUtility.pixelsPerPoint),1,steps);
                Undo.RecordObject(owner,"WorldFlow brush");
                for (int j=1;j<=steps;j++)
                {
                    Vector3 point=p;
                    if (j<steps)
                    {
                        float f=(float)j/steps;
                        if (spatialLod)
                        {
                            var sampleRay=HandleUtility.GUIPointToWorldRay(Vector2.Lerp(lastDabMouse,mouse,f));
                            if (!PickVolume(owner,sampleRay,out var surface,out _)) continue;
                            point=t.InverseTransformPoint(surface);
                        }
                        else point=Vector3.Lerp(lastDab,p,f);
                    }
                    PaintMap(layer,owner,point,r,erase ? 0 : amount);
                }
                // Finish the LOD map diff before the bake changes generated chunk references.
                Undo.FlushUndoRecordObjects();
                TerrainBakeQueue.StartStroke(owner);
                lastDab=p;
                lastDabMouse=mouse;
                return;
            }
            if (!volume) p.y=0;
            bool first=!float.IsFinite(lastDab.x);
            if (release && (first || mouse==lastDabMouse)) return;
            float interval=Mathf.Max(MinRadius,r*spacing);
            float travel=first ? 0 : Vector3.Distance(lastDab,p);
            if (!first && travel<interval) return;
            var activeBrush=brush;
            if (volume && !imageTip) activeBrush.texture=null;
            if (!noiseTip) activeBrush.graph=null;
            var ownerToLayer=layer.transform.worldToLocalMatrix*t.localToWorldMatrix;
            var settings=owner.commonSettings;
            bool fixedChannels=settings.materialMode==MeshingMaterialMode.FixedChannelSplatting;
            int slot=settings.materialMode==MeshingMaterialMode.MaterialSlots ? selectedSlot : materialId;
            slot=Mathf.Clamp(slot,0,Mathf.Max(0,Capacity(settings)-1));
            Vector4 mix=fixedChannels ? weights : new Vector4(1,0,0,0);
            if (fixedChannels)
                for (int i=Capacity(settings);i<4;i++) mix[i]=0;
            bool absolute=!volume && setHeight;
            var dab=new TerrainDab {
                tip=shapeTip, threshold=brushThreshold,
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
            bool gpu=volume && BeginGpuStroke(data,layer,owner,step,offset,activeBrush);
            var mask=gpu ? null : Mask(activeBrush);
            int count=first ? 1 : Mathf.Max(1,Mathf.FloorToInt(travel/interval));
            bool raycast=volume && !planar;
            // A depth discontinuity can be kilometers long but only a pixel wide.
            if (raycast && count>1)
                count=Mathf.Clamp(Mathf.CeilToInt(Vector2.Distance(lastDabMouse,mouse)*EditorGUIUtility.pixelsPerPoint),1,count);
            int resolved=0;
            Bounds dirty=default;
            if (!gpu) Undo.RecordObject(layer,"WorldFlow brush");
            for (int i=1;i<=count;i++)
            {
                float fraction=(float)i/count;
                var center=p;
                var orientation=rotation;
                if (i<count)
                {
                    if (raycast)
                    {
                        var intermediate=HandleUtility.GUIPointToWorldRay(Vector2.Lerp(lastDabMouse,mouse,fraction));
                        if (!owner.PickMcStroke(intermediate,r,out var point,out var face) &&
                            !PickVolume(owner,intermediate,out point,out face)) continue;
                        center=t.InverseTransformPoint(point);
                        if (snap) orientation=Quaternion.FromToRotation(Vector3.up,t.InverseTransformDirection(face))*twist;
                    }
                    else center=Vector3.Lerp(lastDab,p,fraction);
                }
                var tipToOwner=Matrix4x4.TRS(center+orientation*Vector3.up*shift,orientation,size);
                var tipToLayer=ownerToLayer*tipToOwner;
                dab.layerToTip=tipToLayer.inverse;
                if (!volume) dab.layerToTip.SetRow(1,Vector4.zero);
                dab.bounds=TipBounds(tipToLayer,shapeTip);
                if (gpu && !gpuStroke.Dab(dab,activeBrush.texture,gpuNoise,activeBrush.alpha,
                    activeBrush.texture!=null && activeBrush.texture.format==TextureFormat.R16))
                {
                    // Finish the bounded GPU working set before handling oversized edits.
                    FlushGpuStroke();
                    gpu=false;
                    mask=Mask(activeBrush);
                    Undo.RecordObject(layer,"WorldFlow brush");
                }
                if (!gpu && !data.Resolve(dab,!volume,step,offset,mask)) continue;
                var box=TipBounds(tipToOwner,shapeTip);
                if (resolved++==0) dirty=box;
                else dirty.Encapsulate(box);
            }
            lastDab=p;
            lastDabMouse=mouse;
            if (ChunkDebug.Enabled)
            {
                string action=dab.action==BrushAction.Raise && amount<0 ? "Lower" : dab.action.ToString();
                ChunkDebug.Log(owner,$"Brush {action} • {resolved}/{count} dabs resolved at {p}");
            }
            if (resolved==0) return;
            BakeTrace.Log($"Brush {dab.action} gpu={gpu} dabs={resolved} pick={(picked-inputStart)*1000:F2}ms prepare+resolve={(Time.realtimeSinceStartupAsDouble-picked)*1000:F2}ms");
            dirty.Expand(2*step);
            if (gpu)
            {
                if (!gpuStroke.HasDirtyPages) return;
                SubmitGpuStroke(dirty,dab.action==BrushAction.Color,raycast ? ray : (Ray?)null);
                scene.Repaint();
                return;
            }
            EditorUtility.SetDirty(layer);
            if (dab.action==BrushAction.Color) TerrainBakeQueue.PaintColors(layer,owner,dirty,group);
            else TerrainBakeQueue.RequestStroke(layer,owner,dirty);
            scene.Repaint();
        }

        // Pick both sides of cave walls. Retain the triangle path for collider-free chunks.
        static bool PickVolume(TerrainFieldObject owner,Ray ray,out Vector3 hit,out Vector3 normal)
        {
            const float parallelTolerance=1e-6f;
            owner.CollectSculptHits(ray,pickCandidates);
            float nearest=float.PositiveInfinity;
            normal=hit=default;
            foreach (var (entry,filter) in pickCandidates)
            {
                if (entry>nearest) break;
                var mesh=filter.sharedMesh;
                if (mesh==null) continue;
                if (filter.TryGetComponent<MeshCollider>(out var collider) && collider.enabled &&
                    !collider.convex && collider.sharedMesh==mesh)
                {
                    bool backfaces=Physics.queriesHitBackfaces;
                    try
                    {
                        Physics.queriesHitBackfaces=true;
                        if (collider.Raycast(ray,out var contact,nearest))
                        {
                            nearest=contact.distance;
                            normal=Vector3.Dot(ray.direction,contact.normal)>0 ? -contact.normal : contact.normal;
                        }
                    }
                    finally { Physics.queriesHitBackfaces=backfaces; }
                    continue;
                }
                if (!mesh.isReadable) continue;
                var inverse=filter.transform.worldToLocalMatrix;
                var origin=inverse.MultiplyPoint3x4(ray.origin);
                // Keep the world ray parameter even under nonuniform scaling.
                var direction=inverse.MultiplyVector(ray.direction);
                float tolerance=parallelTolerance*direction.magnitude;
                mesh.GetVertices(samples);
                for (int slot=0;slot<mesh.subMeshCount;slot++)
                {
                    mesh.GetTriangles(indices,slot);
                    for (int i=0;i<indices.Count;i+=3)
                    {
                        var a=samples[indices[i]];
                        var ab=samples[indices[i+1]]-a;
                        var ac=samples[indices[i+2]]-a;
                        var n=Vector3.Cross(ab,ac);
                        float det=Vector3.Dot(direction,n);
                        if (det*det<=tolerance*tolerance*n.sqrMagnitude) continue;
                        var offset=origin-a;
                        float distance=-Vector3.Dot(offset,n)/det;
                        if (distance<0 || distance>=nearest) continue;
                        var cross=Vector3.Cross(offset,direction);
                        float u=-Vector3.Dot(cross,ac)/det;
                        float v=Vector3.Dot(cross,ab)/det;
                        if (u<0 || v<0 || u+v>1) continue;
                        nearest=distance;
                        normal=inverse.transpose.MultiplyVector(det>0 ? -n : n).normalized;
                    }
                }
            }
            if (!float.IsFinite(nearest)) return false;
            hit=ray.GetPoint(nearest);
            return true;
        }

        static Bounds TipBounds(Matrix4x4 m,VolumeTip shape)
        {
            Vector3 extents=default;
            for (int i=0;i<3;i++)
            {
                Vector3 row=m.GetRow(i);
                extents[i]=shape switch
                {
                    VolumeTip.Spheroid=>row.magnitude,
                    VolumeTip.Cylinder=>Mathf.Sqrt(row.x*row.x+row.z*row.z)+Mathf.Abs(row.y),
                    _=>Mathf.Abs(row.x)+Mathf.Abs(row.y)+Mathf.Abs(row.z)
                };
            }
            return new Bounds(m.MultiplyPoint3x4(Vector3.zero),2*extents);
        }

        static void PaintMap(CanvasLayer layer,TerrainFieldObject owner,Vector3 p,float r,float amount)
        {
            var volume=owner is HeightfieldObject ? null : VolumeSettings(owner);
            bool spatial=SpatialMap(owner);
            float step=volume!=null ? volume.voxelSize : ((HeightfieldObject)owner).heightfieldSettings.meshSampleSpacing;
            float pitch=owner.LodMapPitch;
            var imageBrush=brush;
            imageBrush.graph=null;
            if (opacity<=0 || !owner.lodPaint.Dab(p-owner.LodMapOrigin,r,pitch,spatial,amount,hardness,Mask(imageBrush),opacity)) return;
            EditorUtility.SetDirty(owner);
            float reach=r+pitch;
            if (volume is DensityFieldSettings d && d.meshingMode==DensityFieldObject.MeshingMode.OctreeMarchingCubesTransvoxel)
            {
                // A stride change can propagate one transition face per level.
                float finest=d.lodRange.Finest(step,out int baseLevel);
                int depth=d.lodRange.Levels(finest,baseLevel,owner.commonSettings.maxLOD);
                reach+=d.chunkSize*(depth+1);
            }
            var extent=Vector3.one*reach;
            if (!spatial && volume!=null)
            {
                p.y=volume.terrainBounds.center.y;
                extent.y=volume.terrainBounds.extents.y;
            }
            var changed=new Bounds(p,extent*2);
            TerrainBakeQueue.TrackLodStroke(owner,changed,group);
            TerrainBakeQueue.RequestStroke(layer,owner,changed,start:false);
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
