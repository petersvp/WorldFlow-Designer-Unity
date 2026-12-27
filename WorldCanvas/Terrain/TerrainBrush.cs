using PiDev.WorldFlow.Noise.Graph;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    public enum VolumeImageMode { Height, ExtrudeAlpha, ExtrudeGrayscale }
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
        public bool erase;
        public BrushBlend blend;
        public Matrix4x4 layerToTip;
        public Bounds bounds;
        public float value, opacity, hardness, turbulence;
        public Color color;
        public Vector4 weights, ids;
    }
}
