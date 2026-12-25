using System;
using System.Collections.Generic;
using PiDev.WorldFlow;
using PiDev.WorldFlow.Core;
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

    /// <summary>
    /// Selects how mesh output binds renderer materials and texture-array resources.
    /// This is downstream of terrain-layer blend modes, which combine terrain data before meshing.
    /// </summary>
    /// <remarks>
    /// Heightfield material modes configure renderer inputs. Voxel terrain modes may additionally
    /// encode material data in vertex UV channels. Terrain layer assets and their packed texture-array
    /// data will be authored later with a Unity packer node editor.
    /// </remarks>
    public enum MeshingMaterialMode
    {
        /// <summary>
        /// Renders the entire mesh as one submesh using materials[0] directly. No per-vertex material
        /// metadata is required. When texture arrays are supplied, all of them are passed to the
        /// material's shader as additional inputs, allowing the material to use packed terrain data.
        /// </summary>
        SingleMaterial,

        /// <summary>
        /// Assigns discrete material IDs to triangles and partitions geometry into submeshes or
        /// independent GPU draw groups. Each submesh material slot maps to materials[i]. When texture
        /// arrays are supplied, textureArrays[i] is paired with materials[i].
        /// </summary>
        MaterialSlots,

        /// <summary>
        /// Generates material blending weights using fixed channels, where each channel corresponds to
        /// a predefined material. Uses materials[0] as the renderer material and passes every texture
        /// array to its shader. Each array is an independently packed data input, such as RGB roughness
        /// data or packed normal, height, and ambient-occlusion data. Supports single-pass rendering
        /// with a compatible shader. This mode affects mesh data, not layer blending.
        /// </summary>
        FixedChannelSplatting,

        /// <summary>
        /// Generates material IDs and corresponding blending weights, allowing a limited number of
        /// local material influences from a larger material palette. Uses materials[0] as the renderer
        /// material and passes every texture array to its shader. Each array is an independently packed
        /// data input with its own interpretation. Supports single-pass rendering with a compatible
        /// shader. This mode affects mesh data, not layer blending.
        /// </summary>
        IndexedMaterialBlending,
    }

    [System.Flags]
    public enum MeshingVertexChannels
    {
        None = 0,
        Normal = 1 << 0,
        Tangent = 1 << 1,
        Color = 1 << 2,
        TexCoord0 = 1 << 3,
        TexCoord1 = 1 << 4,
        TexCoord2 = 1 << 5,
        TexCoord3 = 1 << 6,
        TexCoord4 = 1 << 7,
        TexCoord5 = 1 << 8,
        TexCoord6 = 1 << 9,
        TexCoord7 = 1 << 10,
    }

    public enum ClippingMode
    {
        Inclusive,
        Exclusive,
    }

    /// <summary>Volume cutter selection and masking behavior for one terrain object.</summary>
    [Serializable]
    public class ClippingSettings
    {
        [Tooltip("Basic point-hull volumes used as terrain cutters. Each volume may contain multiple convex hulls.")]
        public BasicPointsVolume[] clippingVolumes;

        /// <summary>Inclusive keeps terrain inside hulls. Exclusive keeps terrain outside hulls.</summary>
        [Tooltip("When clipping hulls are present, Inclusive shows terrain inside them. Exclusive shows terrain outside them. When clippingVolumes is null, empty, or contains no hulls, inclusiveClippingIsStrict determines whether terrain is shown.")]
        public ClippingMode defaultClippingMode = ClippingMode.Inclusive;

        /// <summary>With Inclusive mode and no hulls, true hides all terrain. False shows all terrain until a hull is added.</summary>
        [Tooltip("When defaultClippingMode is Inclusive and clippingVolumes is null, empty, or contains no hulls, enabled hides the entire terrain. Disabled shows everything until a hull is added, then the hulls mask the terrain.")]
        public bool inclusiveClippingIsStrict;

    }

    /// <summary>Shared settings for a terrain object's meshing and rendering inputs.</summary>
    [Serializable]
    public class TerrainCommonSettings
    {
        [Tooltip("Defines the spatial reference point for mesh generation and adaptive refinement.")]
        public MeshingOriginMode meshOriginMode = MeshingOriginMode.Default;

        [Tooltip("Defines downstream mesh material binding and data packing. Terrain-layer blend modes are evaluated before this pipeline.")]
        public MeshingMaterialMode materialMode = MeshingMaterialMode.FixedChannelSplatting;

        /// <summary>
        /// Material inputs for the selected meshing mode. SingleMaterial uses entry zero directly.
        /// MaterialSlots maps entries to generated submeshes. The two splatting modes use entry zero
        /// as the renderer material.
        /// </summary>
        [Tooltip("Material inputs. SingleMaterial uses Materials[0], MaterialSlots maps entries to submeshes, and both splatting modes use Materials[0] as the renderer material.")]
        public List<Material> materials = new();

        /// <summary>
        /// Texture-array inputs. SingleMaterial and both splatting modes pass all entries to the
        /// renderer shader. MaterialSlots pairs textureArrays[i] with materials[i]. In splatting
        /// modes, each entry is a separately packed data input rather than one array per material.
        /// </summary>
        [Tooltip("Texture-array inputs. MaterialSlots pairs TextureArrays[i] with Materials[i]. SingleMaterial and both splatting modes pass all arrays to the renderer shader, where each splatting array carries its own packed data type.")]
        public List<Texture2DArray> texture2DArrays = new();

        // Position is always generated.
        // Material modes implicitly enable their required vertex channels.
        // Additional channels are independently configurable.
        // TEXCOORD channels may carry material weights, material IDs,
        // texture coordinates or custom surface metadata.
        // Color is reserved for actual vertex color data.
        // Material blending must not require additional rendering passes.
        [Tooltip("Vertex attributes generated and forwarded to the material shader.")]
        public MeshingVertexChannels vertexChannels =
            MeshingVertexChannels.Normal |
            MeshingVertexChannels.Tangent |
            MeshingVertexChannels.Color |
            MeshingVertexChannels.TexCoord0 |
            MeshingVertexChannels.TexCoord1 |
            MeshingVertexChannels.TexCoord2;

        [Tooltip("The reference transform used when Meshing Origin Mode is OriginObject.")]
        public Transform meshOriginTransform;

        [Tooltip("Maximum radius of generated terrain around the selected meshing origin. For InfinitePlane this limits the active generated region around the origin while the underlying terrain function remains unbounded.")]
        [Min(0.001f)]
        public float meshGenerationRadius = 500f;

        [Tooltip("When the selected meshing mode supports multiresolution LOD, sets the maximum number of coarser levels beyond the base sampling resolution. Each level doubles the sample spacing. Zero disables multiresolution LOD.")]
        [Min(0)]
        public int maxLOD = 4;

        [Tooltip("If true, the underlying terrain representation may change frequently at runtime.")]
        public bool terrainIsRuntimeDynamic;

        [Tooltip("Defines when automatic runtime mesh regeneration is performed.")]
        public UpdateMode updateMode = UpdateMode.None;
    }

    /// <remarks>
    /// Clipping hulls and their mask behavior are stored in the terrain object's ClippingSettings.
    /// </remarks>
    [Serializable]
    public class HeightfieldSettings
    {
        [Tooltip("Selects the heightfield terrain coordination mode. Quad uses terrainBounds as its underlying footprint volume. Sphere uses sphereCenter and sphereRadius. Its Scene view visualization is a terrain-aligned cylinder. InfinitePlane is an unbounded terrain function whose generated region is limited by meshGenerationRadius around the selected meshing origin.")]
        public HeightfieldObject.HeightfieldDomainType domainType = HeightfieldObject.HeightfieldDomainType.Quad;

        [Tooltip("Terrain-object-local bounding box volume, including its Y extent. When domainType is Quad, this volume defines the footprint under the hood and is intended to be read as a volume in the Scene view.")]
        public Range3DF terrainBounds = new Range3DF(Vector3.zero, new Vector3(50f, 50f, 50f));

        [Tooltip("Terrain-object-local center. Used only when domainType is Sphere. This value is not derived from terrainBounds. Sphere mode is visualized as a terrain-aligned cylinder in the Scene view.")]
        public Vector3 sphereCenter = Vector3.zero;

        [Tooltip("Terrain-object-local radius. Used only when domainType is Sphere. This value is not derived from terrainBounds. Sphere mode is visualized as a terrain-aligned cylinder in the Scene view.")]
        [Min(0.001f)]
        public float sphereRadius = 50f;

        [Tooltip("The meshing algorithm used to generate the heightfield mesh. The selected mode determines which sampling, error, and chunking settings below apply.")]
        public HeightfieldObject.MeshingMode meshingMode = HeightfieldObject.MeshingMode.UniformGrid;

        [Tooltip("Terrain-object-local sample spacing. UniformGrid uses this as its grid spacing. QuadTree, GeometryClipmaps, and ConcurrentBinaryTrees use it as their base sampling scale.")]
        [Min(0.001f)]
        public float meshSampleSpacing = 1f;

        [Tooltip("When meshingMode is AdaptiveDelaunayTriangulation, controls the maximum permitted geometric approximation error that drives refinement.")]
        [Min(0f)]
        public float maxGeometricError = 0.1f;

        [Tooltip("When the selected heightfield meshing mode emits chunked geometry, sets each chunk's size in terrain-object-local units.")]
        public float chunkSize = 512f;

        [Tooltip("When the selected heightfield meshing mode emits chunked geometry, offsets the chunk layout in terrain-object-local units.")]
        public Vector2 chunkingOffset = Vector2.zero;
    }

    [Serializable]
    public class DensityFieldSettings
    {
        [Tooltip("The algorithm used to extract geometry from the density field.")]
        public DensityFieldObject.MeshingMode meshingMode = DensityFieldObject.MeshingMode.MarchingCubes;

        [Tooltip("Base distance between density samples in local space.")]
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
    public class DualContouringSettings
    {
        [Tooltip("The algorithm used to extract geometry from Hermite data.")]
        public DualContouringObject.MeshingMode meshingMode = DualContouringObject.MeshingMode.DualContouring;

        [Tooltip("Maximum permitted geometric approximation error for adaptive meshing algorithms.")]
        [Min(0f)]
        public float maxGeometricError = 0.1f;

        [Tooltip("Base distance between Hermite samples in local space.")]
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
}
