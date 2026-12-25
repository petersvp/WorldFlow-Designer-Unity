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

    /// <summary>Inline volume cutters and masking behavior for one terrain object.</summary>
    /// <remarks>
    /// BasicPointsVolume values stored here use the terrain object's local coordinate space. Scene cutter
    /// sources on descendant GameObjects instead use their own GameObject local space and full hierarchy
    /// transform. A mesher must preserve the layer child hierarchy while resolving those scene sources.
    /// Heightfields and density fields combine inline hulls and active Volume descendants into
    /// one union. Disabled layers exclude their cutters. Each nonempty hull needs four or more
    /// non-coplanar points. Resident rendering masks fragments without changing grid connectivity.
    /// Baking splits triangles against the same planes after readback and leaves cut edges open.
    /// </remarks>
    [Serializable]
    public class ClippingSettings
    {
        [Tooltip("Inline basic point-hull cutters in this terrain object's local space. Each volume may contain multiple convex hulls.")]
        public BasicPointsVolume[] clippingVolumes;

        /// <summary>Inclusive keeps terrain inside hulls. Exclusive keeps terrain outside hulls.</summary>
        [Tooltip("Inclusive keeps the union of inline and active scene hulls. Exclusive removes it. With no hulls, Inclusive Clipping Is Strict controls visibility in Inclusive mode.")]
        public ClippingMode defaultClippingMode = ClippingMode.Inclusive;

        /// <summary>With Inclusive mode and no hulls, true hides all terrain. False shows all terrain until a hull is added.</summary>
        [Tooltip("In Inclusive mode, hide the terrain when there are no inline or active scene hulls. Otherwise show everything until a hull is added.")]
        public bool inclusiveClippingIsStrict;

    }

    /// <summary>Shared settings for a terrain object's meshing and rendering inputs.</summary>
    /// <remarks>
    /// Every terrain mesher processes chunks independently. Heightfields and density fields bind texture arrays as
    /// _WfTextureArray0, _WfTextureArray1, etc. The supplied URP shader interprets array 0 as
    /// albedo and array 1 as optional linear tangent-space XYZ normals encoded in RGB [0,1].
    /// Additional arrays are available to custom shaders. MaterialSlots binds only array i as
    /// _WfTextureArray0 on draw i. SingleMaterial and MaterialSlots sample slice zero.
    /// UV0 is local XZ. Density uses object-local triplanar projections in the shared shader.
    /// Fixed splatting UV1 stores weights for slices 0..3. Indexed UV1 stores
    /// the four strongest weights, UV2 their integer slice IDs (0..15). Slots use the largest
    /// summed corner weight per triangle, breaking ties by lowest ID. Color is white.
    /// Biomes start at material zero and compose bottom-up with layer alpha and image height
    /// alpha, independently of height arithmetic. Zero-sum maps leave previous weights intact.
    /// </remarks>
    [Serializable]
    public class TerrainCommonSettings
    {
        public const int HeightfieldPaletteSize = 16;
        public const int HeightfieldInfluences = 4;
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

        [Tooltip("OnAwake requests generation on enable. EveryFrame rebuilds resident modes or rebakes density each frame. Adaptive Delaunay requires OnAwake or an explicit request. None and Manual permit explicit requests only.")]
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

        [Tooltip("Minimum vertical half-size of the resident draw bounds in local units. Cover the full elevation range, including procedural displacement.")]
        [Min(0f)]
        public float residentVerticalExtent = 1000f;

        [Tooltip("Local elevation error for QuadTree, ConcurrentBinaryTrees and adaptive Delaunay refinement. Zero retains all measurable detail.")]
        [Min(0f)]
        public float maxGeometricError = 0.1f;

        [Range(0f, 1f), Tooltip("Maximum material weight variation for adaptive heightfield simplification. Lower values retain more biome detail.")]
        public float maxBiomeError = 0.05f;

        [Min(0.001f), Tooltip("Distance in local XZ before QuadTree and ConcurrentBinaryTrees may coarsen. Each subsequent level doubles the distance.")]
        public float lodBaseDistance = 32f;

        [Min(4), Tooltip("Half-width of each snapped clipmap level in samples, rounded up to even. The last ring covers the remaining domain.")]
        public int clipmapHalfExtent = 64;

        [Min(1), Tooltip("Width of the height and normal transition to the next coarser ring in samples.")]
        public int clipmapMorphWidth = 8;

        [Tooltip("Reuse static samples across automatic clipmap updates. Mark dynamic fields or images as dynamic to disable reuse. Explicitly request meshing after changing layer inputs.")]
        public bool reuseClipmapSamples = true;

        [Tooltip("When the selected heightfield meshing mode emits chunked geometry, sets each chunk's size in terrain-object-local units.")]
        public float chunkSize = 512f;

        [Tooltip("When the selected heightfield meshing mode emits chunked geometry, offsets the chunk layout in terrain-object-local units.")]
        public Vector2 chunkingOffset = Vector2.zero;
    }

    [Serializable]
    public abstract class VolumeFieldSettings
    {
        [Tooltip("Enable indirect GPU rendering. Dual Marching Cubes stays baked pending hardware profiling.")]
        public bool resident;
        public virtual bool UseResident => resident;

        [Min(1), Tooltip("Shared GPU pool in triangles, rounded up to 16-triangle pages. Each nonempty chunk uses whole pages. Overflow hides the affected batch. Increase capacity and request a full rebuild.")]
        public int residentTriangleCapacity = 65536;

        [Tooltip("First chunk relative to Chunking Offset, inclusive. Chunk (0,0,0) begins at that offset.")]
        public Vector3Int firstChunk = new(-1,-1,-1);

        [Tooltip("Finite chunk window. Generation radius additionally culls distant chunks. Chunk size must be an integer multiple of voxel size.")]
        public Vector3Int chunkCounts = new(2,2,2);

        [Tooltip("Readable linear XZ resolution map over the chunk window. Red 0 permits maxLOD, red 1 forces base resolution. Each chunk uses its highest requested detail.")]
        public Texture2D resolutionMap;

        [Min(0.0001f), Tooltip("Height difference in local units at which a height-based density saturates to +/-1.")]
        public float densityBand = 2f;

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
    public class DensityFieldSettings : VolumeFieldSettings
    {
        public override bool UseResident => resident && meshingMode != DensityFieldObject.MeshingMode.DualMarchingCubes;

        [Min(0), Tooltip("Maximum RMS tangent-plane fit residual for an adaptive dual-grid leaf.")]
        public float dualError = 0.02f;

        [Tooltip("The algorithm used to extract geometry from the density field.")]
        public DensityFieldObject.MeshingMode meshingMode = DensityFieldObject.MeshingMode.MarchingCubes;
    }

    [Serializable]
    public class DualContouringSettings : VolumeFieldSettings
    {
        [Tooltip("The algorithm used to extract geometry from Hermite data.")]
        public DualContouringObject.MeshingMode meshingMode = DualContouringObject.MeshingMode.DualContouring;

        [Tooltip("Maximum RMS plane distance in terrain-local units for adaptive leaf collapse.")]
        [Min(0f)]
        public float maxGeometricError = 0.1f;

        [Range(0,180), Tooltip("Use face normals when the face differs from the averaged Hermite normal by more than this angle. Zero gives flat shading, 180 gives smooth shading.")]
        public float creaseAngle = 45f;
    }
}
