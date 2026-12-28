using System.Collections.Generic;
using PiDev.WorldFlow.Core;
using UnityEngine;

namespace PiDev.WorldFlow.FloorPlan
{
    [ExecuteAlways]
    public class FloorPlanObject : CanvasObject, IVolumeProvider, IPolygonProvider, ISplineProvider
    {
        public OpeningMode openings=OpeningMode.Bridge;
        [System.NonSerialized] bool changed;
        void OnValidate() => changed=true;
        void Update()
        {
            if (!changed) return;
            changed=false;
            RefreshPlans();
        }
        public void RefreshPlans()
        {
            foreach (var plan in GetComponentsInChildren<DrawingPlan>()) plan.dirty=true;
        }

        public IVolume GetVolume()
        {
            var hulls=new List<ConvexHullPoints>();
            foreach (var plan in GetComponentsInChildren<DrawingPlan>())
            {
                if (plan.Owner!=this) continue;
                var m=transform.worldToLocalMatrix*plan.Plane.Matrix;
                foreach (var h in plan.GetVolume().GetHulls())
                {
                    var copy=new ConvexHullPoints { vertices=new() };
                    foreach (var v in h.vertices) copy.vertices.Add(m.MultiplyPoint3x4(v.position));
                    hulls.Add(copy);
                }
            }
            return new BasicPointsVolume { hulls=hulls.ToArray() };
        }
    }
}
