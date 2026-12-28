using System;
using UnityEngine;

namespace PiDev.WorldFlow.FloorPlan
{
    [ExecuteAlways]
    public class DrawingPlane : MonoBehaviour
    {
        [HideInInspector] public string id=Guid.NewGuid().ToString("N");
        public Vector2 size=new(30,30);
        public bool vertical;
        public string story,partition;
        public DrawingPlane upper,lower;
        [Min(0)] public float grid=.25f;
        public bool snapPoints=true, snapIntersections=true;
        public Matrix4x4 Matrix=>transform.localToWorldMatrix*(vertical?Matrix4x4.Rotate(Quaternion.Euler(-90,0,0)):Matrix4x4.identity);
        public Vector3 World(Vector2 point,float elevation=0)=>Matrix.MultiplyPoint3x4(new Vector3(point.x,elevation,point.y));
        public Vector2 Project(Vector3 world)
        {
            Vector3 p=Matrix.inverse.MultiplyPoint3x4(world);
            return new Vector2(p.x,p.z);
        }

        public float Ceiling(Vector2 point,float fallback)
        {
            if (upper==null) return fallback;
            var target=upper.Matrix.inverse*Matrix;
            float dy=target.MultiplyVector(Vector3.up).y;
            if (Mathf.Approximately(dy,0)) return fallback;
            float distance=-target.MultiplyPoint3x4(new Vector3(point.x,0,point.y)).y/dy;
            return distance>0?distance:fallback;
        }

        [NonSerialized] internal int revision;
        void OnValidate() => revision++;
    }
}
