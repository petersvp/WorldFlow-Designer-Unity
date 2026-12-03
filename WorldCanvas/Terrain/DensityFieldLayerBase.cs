using WorldFlow.Core;

namespace WorldFlow.Terrain
{
    /// <summary>Abstract layer that provides density and optional biome-map data.</summary>
    public abstract class DensityFieldLayerBase : CanvasLayer, IDensityFieldSource, IBiomeMapSource
    {
    }
}
