using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    /// <summary>Generates Hermite terrain data from heightfield input.</summary>
    public class HeightFieldHermiteLayer : HermiteLayerBase
    {
        [Tooltip("Linear 2D image. Red selects elevation within layer-local Y bounds, alpha controls coverage.")]
        public Texture heightmap;
        public Texture biomeMap;
        public VolumeImageMode imageMode;
        [Tooltip("Offset from the image bounds along layer-local Y, in units.")]
        public float elevation;
        public ExtrusionAnchor anchor;
        [Tooltip("Full thickness along local Y, in units.")]
        [Min(.001f)] public float depth = 1;
        [Range(0,1)] public float threshold = .5f;
        [Tooltip("Image bounds in layer-local space. Move, rotate or scale the layer to place the image.")]
        public Bounds imageBounds = new(Vector3.zero, Vector3.one * 64f);
        public Bounds ProjectionBounds
        {
            get
            {
                var box=imageBounds;
                float shift=imageMode==VolumeImageMode.Height ? 0 : TerrainExtrusion.CenterOffset(anchor,depth);
                box.center+=Vector3.up*(elevation+shift);
                return box;
            }
        }
    }
}
