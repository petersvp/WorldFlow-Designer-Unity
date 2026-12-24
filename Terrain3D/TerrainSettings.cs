using System;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    public enum MeshingOriginMode
    {
        // Uses the default origin defined by the terrain representation.
        Default,

        // Uses the position of an explicitly assigned transform.
        OriginObject,

        // Uses the position of the active camera.
        ActiveCamera,
    }

    public enum UpdateMode
    {
        None,
        OnAwake,
        EveryFrame,
        Manual,
    }

    [Serializable]
    public class MeshingOriginSettings
    {
        [Tooltip("Defines the spatial reference point for mesh generation and adaptive refinement.")]
        public MeshingOriginMode meshOriginMode = MeshingOriginMode.Default;

        [Tooltip("The reference transform used when Meshing Origin Mode is OriginObject.")]
        public Transform meshOriginTransform;

        [Tooltip("Maximum meshing distance from the meshing origin. Used to limit infinite domains and origin-relative meshing.")]
        [Min(0.001f)]
        public float meshGenerationRadius = 500f;
    }

    [Serializable]
    public class TerrainLODSettings
    {
        [Tooltip("Maximum number of coarser LOD levels beyond the base sampling resolution. Each level doubles the sample spacing. Zero disables multiresolution LOD.")]
        [Min(0)]
        public int maxLOD = 4;
    }

    [Serializable]
    public class TerrainRuntimeSettings
    {
        [Tooltip("If true, the underlying terrain representation may change frequently at runtime.")]
        public bool terrainIsRuntimeDynamic;

        [Tooltip("Defines when automatic runtime mesh regeneration is performed.")]
        public UpdateMode updateMode = UpdateMode.None;
    }

    [Serializable]
    public class TerrainCommonSettings
    {
        [Header("Meshing Origin")]
        public MeshingOriginSettings meshingOrigin = new();

        [Header("LOD Settings")]
        public TerrainLODSettings lod = new();

        [Header("Runtime Settings")]
        public TerrainRuntimeSettings runtime = new();
    }

    [Serializable]
    public class AdaptiveMeshingSettings
    {
        [Tooltip("Maximum permitted geometric approximation error for adaptive meshing algorithms.")]
        [Min(0f)]
        public float maxGeometricError = 0.1f;
    }

    [Serializable]
    public class VolumetricMeshingSettings
    {
        [Tooltip("Base distance between density or Hermite samples in local space.")]
        [Min(0.001f)]
        public float voxelSize = 1f;

        [Tooltip("Distance from the meshing origin at which the first coarser LOD begins. Each subsequent LOD transition distance doubles.")]
        [Min(0.001f)]
        public float lodBaseDistance = 64f;

        [Tooltip("Base chunk size in local space. Used for meshing.")]
        [Min(0.001f)]
        public float chunkSize = 32f;

        [Tooltip("Offsets the chunking region when Meshing Origin Mode is Default.")]
        public Vector3 chunkingOffset = Vector3.zero;
    }

    [Serializable]
    public class HeightfieldSettings
    {
        [Header("Heightfield Settings")]

        [Tooltip("Base heightfield domain. Use Clipping Volumes/Shapes to customize the actual shape.")]
        public HeightfieldObject.HeightfieldDomainType meshType = HeightfieldObject.HeightfieldDomainType.Quad;

        [Tooltip("Size of the Quad heightfield domain in local space.")]
        public Vector2 domainSize = new Vector2(100, 100);

        [Tooltip("Radius of the spherical heightfield domain in local space.")]
        [Min(0.001f)]
        public float domainRadius = 50f;

        [Header("Meshing Settings")]

        [Tooltip("The meshing algorithm used to generate the heightfield mesh.")]
        public HeightfieldObject.MeshingMode meshingMode = HeightfieldObject.MeshingMode.UniformGrid;

        [Tooltip("Base geometric sampling resolution, expressed as the distance between samples in local space.")]
        [Min(0.001f)]
        public float meshSampleSpacing = 1f;

        public AdaptiveMeshingSettings adaptiveMeshing = new();

        [Header("Clipping Settings")]

        [Tooltip("The default behavior when clipping shapes are present.\nInclusive: Show geometry inside the shapes.\nExclusive: Hide geometry inside the shapes.")]
        public HeightfieldObject.DefaultClippingMode defaultClippingMode = HeightfieldObject.DefaultClippingMode.Inclusive;

        [Tooltip("Controls visibility when clipping mode is Inclusive and no clipping shapes are present. Enabled: Hide the entire patch. Disabled: Show the entire patch.")]
        public bool inclusiveIsStrict = false;

        [Header("Chunking Settings")]
        public float chunkSize = 512f;
        public Vector2 chunkingOffset = Vector2.zero;
    }

    [Serializable]
    public class DensityFieldSettings
    {
        [Header("Meshing Settings")]

        [Tooltip("The algorithm used to extract geometry from the density field.")]
        public DensityFieldObject.MeshingMode meshingMode = DensityFieldObject.MeshingMode.MarchingCubes;

        public VolumetricMeshingSettings volumetricMeshing = new();
    }

    [Serializable]
    public class DualContouringSettings
    {
        [Header("Meshing Settings")]

        [Tooltip("The algorithm used to extract geometry from Hermite data.")]
        public DualContouringObject.MeshingMode meshingMode = DualContouringObject.MeshingMode.DualContouring;

        public AdaptiveMeshingSettings adaptiveMeshing = new();
        public VolumetricMeshingSettings volumetricMeshing = new();
    }
}
