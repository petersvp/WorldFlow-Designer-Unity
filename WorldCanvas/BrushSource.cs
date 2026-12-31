using System;
using System.Collections.Generic;
using UnityEngine;

namespace PiDev.WorldFlow.Core
{
    [ExecuteAlways]
    public class BrushSource : MonoBehaviour, IVolumeProvider, IPolygonProvider
    {
        const int HierarchyHashSeed=17;
        const int HierarchyHashMultiplier=31;
        [HideInInspector] public ShapeCollection shapes = new();
        [HideInInspector] public bool standalone;
        [HideInInspector] public CanvasElement binding;
        [HideInInspector] public List<BrushSource> external = new();
        [NonSerialized] CanvasObject previous;
        [NonSerialized] Matrix4x4 last;
        [NonSerialized] Dictionary<string,(IList<ConvexHullPoints> hulls,Bounds bounds)> regions=new();
        [NonSerialized] int sibling,hierarchyPath;
        [NonSerialized] bool dirty = true;

        public CanvasElement Layer => binding != null ? binding : GetComponentInParent<CanvasLayer>(true);
        public CanvasObject Owner => (binding != null ? binding.transform : transform).GetComponentInParent<CanvasObject>(true);
        public bool Active => isActiveAndEnabled && Owner != null && Owner.isEnabled &&
            (Layer is not CanvasLayer layer || layer.isEnabled && layer.isActiveAndEnabled);
        public bool Locked => Owner == null || Owner.IsLocked() || (Layer != null && Layer.IsLocked());

        public IVolume GetVolume()
        {
            var hulls=new List<ConvexHullPoints>();
            foreach (var shape in shapes.entries) hulls.AddRange(shape.GetHulls());
            return new BasicPointsVolume { hulls=hulls.ToArray() };
        }

        public static IEnumerable<BrushSource> Sources(CanvasObject owner)
        {
            foreach (var source in owner.GetComponentsInChildren<BrushSource>())
            {
                if (source.Owner==owner && source.Active) yield return source;
                foreach (var item in source.external)
                    if (item!=null && item.Owner==owner && item.Active && !item.transform.IsChildOf(owner.transform))
                        yield return item;
            }
        }

        void OnEnable() => dirty=true;
        void OnValidate() => dirty=true;
        void OnTransformParentChanged() => dirty=true;
        void OnDisable() => Invalidate();
        void Invalidate()
        {
            if (previous is FloorPlan.FloorPlanObject plan && plan!=null) plan.RefreshPlans();
            if (previous is CSG.ConstructiveSolidObject csg && csg!=null) csg.dirty=true;
            if (previous is Terrain.TerrainFieldObject terrain && terrain!=null)
                foreach (var region in regions.Values) terrain.RequestMeshing(region.bounds);
            regions.Clear();
        }

        void Update()
        {
            CanvasObject owner=Active?Owner:null;
            Matrix4x4 m=owner!=null?owner.transform.worldToLocalMatrix*transform.localToWorldMatrix:default;
            if (!dirty && previous==owner && last==m && sibling==LayerOrder && hierarchyPath==HierarchyPathHash) return;
            Refresh();
        }

        int LayerOrder => Layer is CanvasLayer layer ? layer.transform.GetSiblingIndex() : -1;

        // Track the full ancestor path so sibling reordering invalidates authored CSG order.
        int HierarchyPathHash
        {
            get
            {
                int hash=HierarchyHashSeed;
                for (Transform current=transform;current!=null;current=current.parent)
                    hash=unchecked(hash*HierarchyHashMultiplier+current.GetSiblingIndex());
                return hash;
            }
        }

        public void Refresh()
        {
            var owner=Active?Owner:null;
            var matrix=owner!=null?owner.transform.worldToLocalMatrix*transform.localToWorldMatrix:default;
            int currentSibling=LayerOrder;
            int currentHierarchy=HierarchyPathHash;
            if (previous!=owner || last!=matrix || sibling!=currentSibling || hierarchyPath!=currentHierarchy) Invalidate();
            dirty=false;
            previous=owner;
            last=matrix;
            sibling=currentSibling;
            hierarchyPath=currentHierarchy;
            if (previous is CSG.ConstructiveSolidObject csg) csg.dirty=true;
            if (previous is FloorPlan.FloorPlanObject plan) plan.RefreshPlans();
            if (previous is not Terrain.TerrainFieldObject terrain) return;
            var next=new Dictionary<string,(IList<ConvexHullPoints>,Bounds)>();
            foreach (var shape in shapes.entries)
            {
                if (!shape.visible || !(shape.main || shape.paintColor || shape.paintLod || shape.clip!=BrushClip.None)) continue;
                var hulls=shape.GetHulls();
                if (hulls.Count==0) continue;
                if (regions.TryGetValue(shape.id,out var old) && old.hulls==hulls)
                {
                    next[shape.id]=old;
                    regions.Remove(shape.id);
                    continue;
                }
                var bounds=new Bounds(last.MultiplyPoint3x4(hulls[0].vertices[0].position),Vector3.zero);
                foreach (var hull in hulls)
                foreach (var vertex in hull.vertices)
                    bounds.Encapsulate(last.MultiplyPoint3x4(vertex.position));
                next[shape.id]=(hulls,bounds);
                terrain.RequestMeshing(bounds);
            }
            foreach (var old in regions.Values) terrain.RequestMeshing(old.bounds);
            regions=next;
        }
    }
}
