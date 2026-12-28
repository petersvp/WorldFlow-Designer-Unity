using System;
using System.Collections.Generic;
using PiDev.WorldFlow.Core;
using UnityEngine;

namespace PiDev.WorldFlow.FloorPlan
{
    [ExecuteAlways,RequireComponent(typeof(DrawingPlane))]
    public class DrawingPlan : CanvasElement, ISplineProvider, IPolygonProvider, IVolumeProvider
    {
        public List<Sketch> sketches=new();
        public List<DwgReferenceDrawing> references=new();
        public Material defaultMaterial;
        public PlanPartition partitions;
        public bool proxy;
        [NonSerialized] public bool dirty=true;
        [NonSerialized] public RoomAdjacencyGraph rooms=new();
        [NonSerialized] public List<ContinuityResult> continuity=new();
        [NonSerialized] public Dictionary<string,PlanOutput> outputs=new();
        [NonSerialized] public List<string> diagnostics=new();
        [SerializeField,HideInInspector] List<GameObject> instances=new();
        [NonSerialized] DrawingPlane plane;
        [NonSerialized] Matrix4x4 last;
        [NonSerialized] bool active, notify;
        [NonSerialized] int revision;

        public DrawingPlane Plane
        {
            get { if (plane==null) plane=GetComponent<DrawingPlane>(); return plane; }
        }
        public CanvasObject Owner=>GetComponentInParent<CanvasObject>(true);
        public bool Editable
        {
            get
            {
                var layer=GetComponentInParent<CanvasLayer>();
                if (layer!=null && (!layer.isEnabled || layer.IsLocked())) return false;
                return Owner==null || Owner.isEnabled && !Owner.IsLocked();
            }
        }

        public IVolume GetVolume()
        {
            var hulls=new List<ConvexHullPoints>();
            foreach (var output in outputs.Values)
                if (output!=null && output.volume.hulls!=null) hulls.AddRange(output.volume.hulls);
            return new BasicPointsVolume { hulls=hulls.ToArray() };
        }

        public void Changed()
        {
            dirty=true;
            var owner=Owner;
            if (owner==null) return;
            foreach (var plan in owner.GetComponentsInChildren<DrawingPlan>())
                if (plan.Plane.upper==Plane || plan.Plane.lower==Plane || Plane.upper==plan.Plane || Plane.lower==plan.Plane)
                    plan.dirty=true;
        }

        void OnEnable()
        {
            outputs.Clear();
            foreach (Transform child in transform)
                if (child.TryGetComponent<PlanOutput>(out var output) && !string.IsNullOrEmpty(output.source))
                {
                    outputs[output.source+"/"+output.GetType().Name]=output;
                    child.gameObject.SetActive(true);
                }
            notify=dirty=true;
        }
        void OnValidate() => notify=dirty=true;
        void OnTransformParentChanged() => notify=dirty=true;
        void LateUpdate()
        {
            var layer=GetComponentInParent<CanvasLayer>();
            bool enabledNow=(layer==null || layer.isEnabled && layer.isActiveAndEnabled) && (Owner==null || Owner.isEnabled);
            if (enabledNow!=active || (!enabledNow && outputs.Count!=0)) { active=enabledNow; dirty=true; if (!active) Clear(); }
            if (!active) return;
            if (notify || last!=Plane.Matrix || revision!=Plane.revision)
            {
                notify=false;
                last=Plane.Matrix;
                revision=Plane.revision;
                Changed();
            }
            if (dirty) Rebuild();
        }

        public void Rebuild()
        {
            dirty=false;
            continuity.Clear();
            diagnostics.Clear();
            var planner=new PlanPlanner(this);
            planner.Build();
            var stale=new List<string>();
            foreach (var item in outputs)
                if (!planner.live.Contains(item.Key)) { Remove(item.Value); stale.Add(item.Key); }
            foreach (var key in stale) outputs.Remove(key);
            var retained=new HashSet<GameObject>();
            foreach (var sketch in sketches)
            foreach (var attachment in sketch.attachments)
                if (sketch.visible && attachment.instance!=null && attachment.prefab!=null) retained.Add(attachment.instance);
            foreach (var item in instances) if (item!=null && !retained.Contains(item)) Dispose(item);
            instances.Clear();
            instances.AddRange(retained);
        }

        internal PlanOutput Output(Sketch sketch,Type type)
        {
            string key=sketch.id+"/"+type.Name;
            if (!outputs.TryGetValue(key,out var output) || output==null)
            {
                var go=new GameObject(sketch.name+" "+type.Name) { layer=gameObject.layer };
                go.transform.SetParent(transform,false);
                output=(PlanOutput)go.AddComponent(type);
                outputs[key]=output;
            }
            output.transform.localRotation=Plane.vertical?Quaternion.Euler(-90,0,0):Quaternion.identity;
            output.source=sketch.id;
            return output;
        }

        void OnDisable()
        {
            if (plane!=null) Changed();
            if (enabled) return;
            foreach (var output in outputs.Values)
                if (output!=null) output.gameObject.SetActive(false);
            foreach (var instance in instances)
                if (instance!=null) instance.SetActive(false);
        }
        void Clear()
        {
            foreach (var output in outputs.Values) Remove(output);
            outputs.Clear();
            foreach (var go in instances) if (go!=null) Dispose(go);
            instances.Clear();
        }
        static void Remove(PlanOutput output)
        {
            if (output==null) return;
            output.Release();
            Dispose(output.gameObject);
        }
        static void Dispose(UnityEngine.Object obj)
        {
            if (Application.isPlaying) Destroy(obj); else DestroyImmediate(obj);
        }
    }
}
