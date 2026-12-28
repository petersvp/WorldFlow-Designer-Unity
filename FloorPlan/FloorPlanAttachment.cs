using System;
using UnityEngine;
using PiDev.WorldFlow.Core;

namespace PiDev.WorldFlow.FloorPlan
{
    public interface IPlanReceiver { void SetInput(PlanSlot slot); }
    public enum AnchorFailure { Highlight, Detach, ClosestInterval }

    [Serializable]
    public class FloorPlanAttachment
    {
        public string slot="Main", segment, point;
        [Range(0,1)] public float parameter;
        public Vector3 offset;
        public MonoBehaviour builder;
        public GameObject associated, prefab;
        public BrushSource cutter;
        public OpeningMode opening=OpeningMode.Bridge;
        public bool exclusive;
        public AnchorFailure failure;
        [NonSerialized] public string warning;
        [SerializeField,HideInInspector] internal GameObject instance;

        internal bool Bind(PlanSlot input,Transform parent)
        {
            warning=null;
            if (input==null)
            {
                warning="Unresolved anchor on "+slot;
                if (instance!=null) instance.SetActive(false);
                if (failure==AnchorFailure.Detach && builder!=null && builder is IPlanReceiver missing) missing.SetInput(null);
                return false;
            }
            if (prefab!=null && instance==null)
            {
                instance=UnityEngine.Object.Instantiate(prefab,parent,false);
            }
            var go=instance!=null?instance:associated;
            if (go!=null && input.path.Count>0 && !parent.IsChildOf(go.transform))
            {
                if (instance!=null) instance.SetActive(true);
                int count=input.path.Count;
                float t=Mathf.InverseLerp(input.start,input.end,parameter)*(count-1);
                int i=Mathf.Min(Mathf.FloorToInt(t),count-1);
                Vector3 p=Vector3.Lerp(input.path[i],input.path[Mathf.Min(i+1,count-1)],t-i);
                Vector3 world=input.plan.Plane.Matrix.MultiplyPoint3x4(p+offset);
                if (go.transform.position!=world) go.transform.position=world;
            }
            if (builder==null) return false;
            if (builder is IPlanReceiver receiver) receiver.SetInput(input);
            if (builder is ISplineBuilder spline && spline.BuildSplineFeatures() && exclusive) return true;
            if (builder is IPolygonBuilder polygon && polygon.BuildPolygonFeatures()) return polygon.BypassMeshGeneration;
            return false;
        }
    }
}
