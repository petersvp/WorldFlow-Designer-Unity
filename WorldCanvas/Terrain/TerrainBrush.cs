using PiDev.WorldFlow.Noise.Graph;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    public enum VolumeImageMode { Height, ExtrudeAlpha, ExtrudeGrayscale }
    public enum ExtrusionAnchor { Center, Base, Top }
    public enum VolumeTip { Spheroid, Cylinder, Box, ExtrudeImage }

    public static class TerrainExtrusion
    {
        public static float CenterOffset(ExtrusionAnchor anchor,float depth) =>
            anchor==ExtrusionAnchor.Base ? depth*.5f : anchor==ExtrusionAnchor.Top ? -depth*.5f : 0;
    }
    public enum BrushAction { Raise, SetHeight, Color, Material }
    public enum BrushBlend { Paint, Multiply, Add }

    public struct TerrainBrush
    {
        public Texture2D texture;
        public bool alpha;
        public NFLGraphNodeResult graph;
    }

    public struct TerrainDab
    {
        public BrushAction action;
        public VolumeTip tip;
        public float threshold;
        public bool erase;
        public BrushBlend blend;
        public Matrix4x4 layerToTip;
        public Bounds bounds;
        public float value, opacity, hardness, turbulence;
        public Color color;
        public Vector4 weights, ids;
    }
}
