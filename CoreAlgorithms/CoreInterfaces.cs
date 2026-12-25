using System.Collections.Generic;
using PiDev.WorldFlow;
using UnityEngine.Splines;

namespace PiDev.WorldFlow.Core
{
    /// <summary>Polygon metadata grouped under a consumer-defined tag.</summary>
    public class TaggedPolygons
    {
        public string tag;
        public IList<IPolygon> polygons;
    }
    public class TaggedSplines
    {
        public string tag;
        public IList<ISplineContainer> splines;
    }
    public class TaggedVolumes
    {
        public string tag;
        public IList<IVolume> volumes;
    }

    /// <summary>Exposes tagged spline collections for attachment and builder workflows.</summary>
    public interface ISplineProvider
    {
    }

    /// <summary>Exposes tagged polygons for custom meshing workflows.</summary>
    public interface IPolygonProvider
    {
        
    }

    /// <summary>Builds or modifies content from supplied spline data.</summary>
    public interface ISplineBuilder
    {
        public bool BuildSplineFeatures(); // ... TODO
    }

    /// <summary>Builds or modifies content from supplied polygon data.</summary>
    public interface IPolygonBuilder
    {
        public bool BypassMeshGeneration { get; }
        public bool BuildPolygonFeatures(); // ... TODO
    }

    /// <summary>Exposes a volume for operations on compatible Canvas layers.</summary>
    public interface IVolumeProvider
    {
        /// <summary>Returns serializable or runtime volume data implementing IVolume.</summary>
        IVolume GetVolume();
    }

    /// <summary>Builds or modifies content from supplied volume data.</summary>
    public interface IVolumeBuilder
    {
        public bool BypassMeshGeneration { get; }
        public bool BuildVolumeFeatures(); // ... TODO
    }

    /// <summary>Holds node-based configuration for a Canvas feature.</summary>
    public class NodeConfig
    {
    }

    /// <summary>Holds component-based configuration for a Canvas feature.</summary>
    public class ComponentConfig
    {
    }
}
