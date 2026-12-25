namespace PiDev.WorldFlow.Terrain
{
    /// <summary>Marks an object that can provide density-field data.</summary>
    /// <remarks>
    /// Density uses normalized signed semantics from -1 to 1 with a fixed zero isosurface. Values are
    /// not required to be true signed distances. A provider may quantize storage, as the MCTest sbyte
    /// prototype does, while preserving the sign and zero crossing.
    /// </remarks>
    public interface IDensityFieldSource
    {
    }

    /// <summary>Marks an object that can provide biome-map data.</summary>
    public interface IBiomeMapSource
    {
    }
}
