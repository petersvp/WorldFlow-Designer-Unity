using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    public class HeightfieldPaintLayer : HeightfieldLayerBase
    {
        [HideInInspector] public SculptVolume paint=new();
        public Bounds Footprint() => paint.Footprint;
        void OnValidate() => paint.Invalidate();
    }
}
