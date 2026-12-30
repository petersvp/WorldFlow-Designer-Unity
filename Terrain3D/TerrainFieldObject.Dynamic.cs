using System;
using System.Collections.Generic;
using PiDev.WorldFlow.Core;
using PiDev.WorldFlow.Noise.Graph;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    public abstract partial class TerrainFieldObject
    {
        [NonSerialized] readonly List<CanvasLayer> dynamicLayers=new();
        [NonSerialized] readonly List<Core.Volume> dynamicCutters=new();
        [NonSerialized] int? lastInputs;

        // Public settings can be changed directly by scripts. Keep the sampled
        // inputs separate from generated children, material blocks and GPU state.
        int InputSignature()
        {
            var hash=new HashCode();
            var common=commonSettings;
            hash.Add(isEnabled);
            hash.Add(transform.localToWorldMatrix);
            hash.Add(common.meshOriginMode);
            hash.Add(common.meshGenerationRadius);
            hash.Add(common.materialMode);
            hash.Add(common.vertexChannels);
            hash.Add(common.maxLOD); hash.Add(lodMode); hash.Add(planarLodMap); hash.Add(volumeLodMap);
            if (CanPaintLod) hash.Add(lodPaint.Revision);
            hash.Add(common.updateMode);
            if (common.meshOriginMode==MeshingOriginMode.OriginObject && common.meshOriginTransform!=null)
                hash.Add(common.meshOriginTransform.position);
            else if (common.meshOriginMode==MeshingOriginMode.ActiveCamera && common.updateMode!=UpdateMode.EveryFrame)
            {
                var camera=Camera.main;
                if (camera!=null) hash.Add(camera.transform.position);
            }
            foreach (var m in common.materials) hash.Add(m!=null ? m.GetInstanceID() : 0);
            foreach (var array in common.texture2DArrays) TextureInput(array);
            if (this is HeightfieldObject height)
            {
                var s=height.heightfieldSettings;
                hash.Add(s.meshingMode); hash.Add(s.domainType);
                hash.Add(s.terrainBounds.center); hash.Add(s.terrainBounds.extents);
                hash.Add(s.sphereCenter); hash.Add(s.sphereRadius);
                hash.Add(s.meshSampleSpacing); hash.Add(s.residentVerticalExtent);
                hash.Add(s.maxGeometricError); hash.Add(s.maxBiomeError);
                hash.Add(s.clipmapHalfExtent); hash.Add(s.clipmapMorphWidth);
                hash.Add(s.chunkSize); hash.Add(s.chunkingOffset); hash.Add(s.lodBaseDistance);
                hash.Add(s.lodRange.minSpacing); hash.Add(s.lodRange.maxSpacing);
            }
            else if (VolumeSettings!=null)
            {
                var s=VolumeSettings;
                hash.Add(s.terrainBounds); hash.Add(s.chunkSize); hash.Add(s.chunkingOffset);
                hash.Add(s.voxelSize); hash.Add(s.densityBand); hash.Add(s.lodBaseDistance);
                hash.Add(s.materialBoundaries); hash.Add(s.colorBoundaries);
                hash.Add(s.UseResident); hash.Add(s.residentTriangleCapacity);
                hash.Add(s.lodRange.minSpacing); hash.Add(s.lodRange.maxSpacing);
                if (s is DensityFieldSettings density) hash.Add(density.highQualityDensity);
                if (s is DensityFieldSettings d) { hash.Add(d.meshingMode); hash.Add(d.dualError); }
                if (s is DualContouringSettings dc)
                {
                    hash.Add(dc.meshingMode); hash.Add(dc.maxGeometricError); hash.Add(dc.creaseAngle);
                }
            }

            hash.Add(clippingSettings.defaultClippingMode);
            hash.Add(clippingSettings.precision);
            hash.Add(clippingSettings.inclusiveClippingIsStrict);
            if (clippingSettings.clippingVolumes!=null)
                foreach (var hull in clippingSettings.clippingVolumes) Cutter(hull);
            GetComponentsInChildren(false,dynamicCutters);
            foreach (var cutter in dynamicCutters)
            {
                if (!cutter.isActiveAndEnabled) continue;
                hash.Add(cutter.transform.localToWorldMatrix);
                Cutter(cutter.volume);
            }
            GetComponentsInChildren(false,dynamicLayers);
            foreach (var layer in dynamicLayers)
            {
                if (!layer.isActiveAndEnabled || !layer.isEnabled) continue;
                hash.Add(layer.GetInstanceID());
                hash.Add(layer.transform.localToWorldMatrix);
                if (layer is HeightfieldLayerBase h)
                {
                    hash.Add(h.alpha); hash.Add(h.smoothness); hash.Add(h.blendMode);
                    Palette(h.biomeChannels);
                }
                if (layer is VolumeFieldLayer v)
                {
                    hash.Add(v.alpha); hash.Add(v.smoothness); hash.Add(v.Operation);
                    hash.Add(v.surfaceTint); hash.Add(v.materialId);
                    if (v is HermiteLayerBase hermite) hash.Add(hermite.constraintWeight);
                    Palette(v.biomeChannels);
                }
                switch (layer)
                {
                    case NoiseGraphHeightfieldLayer g:
                        Graph(g.heightMap); Graph(g.biomeMap); hash.Add(g.useBiomeMaps);
                        hash.Add(g.planeScale); hash.Add(g.heightScale); hash.Add(g.dataOffset); hash.Add(g.tagChannel);
                        break;
                    case NoiseGraphDensityFieldLayer d:
                        Graph(d.field); Graph(d.biomeMap); hash.Add(d.domain); hash.Add(d.frequency);
                        hash.Add(d.amplitude); hash.Add(d.bias); hash.Add(d.dataOffset); hash.Add(d.tagChannel);
                        break;
                    case NoiseGraphHermiteLayer c:
                        Graph(c.field); Graph(c.biomeMap); hash.Add(c.domain); hash.Add(c.frequency);
                        hash.Add(c.amplitude); hash.Add(c.bias); hash.Add(c.dataOffset); hash.Add(c.tagChannel);
                        break;
                    case ImageHeightfieldLayer image:
                        TextureInput(image.heightmap); TextureInput(image.biomeMap); hash.Add(image.imageBounds);
                        hash.Add(image.channel); hash.Add(image.elevation);
                        break;
                    case HeightmapDensityFieldLayer map:
                        TextureInput(map.heightmap); TextureInput(map.biomeMap); hash.Add(map.imageBounds);
                        hash.Add(map.imageMode); hash.Add(map.depth); hash.Add(map.threshold);
                        hash.Add(map.elevation); hash.Add(map.anchor);
                        break;
                    case HeightFieldHermiteLayer field:
                        TextureInput(field.heightmap); TextureInput(field.biomeMap); hash.Add(field.imageBounds);
                        hash.Add(field.imageMode); hash.Add(field.depth); hash.Add(field.threshold);
                        hash.Add(field.elevation); hash.Add(field.anchor);
                        break;
                    case HeightfieldPaintLayer paint:
                        hash.Add(paint.paint.Revision);
                        break;
                    case PaintDensityFieldLayer sculpt: hash.Add(sculpt.edits.Revision); hash.Add(sculpt.paint.Revision); break;
                    case PaintHermiteLayer constraints: hash.Add(constraints.edits.Revision); hash.Add(constraints.paint.Revision); break;
                }
            }
            return hash.ToHashCode();

            void TextureInput(Texture texture)
            {
                if (texture==null) { hash.Add(0); return; }
                hash.Add(texture.GetInstanceID()); hash.Add(texture.updateCount);
            }
            void Graph(NFLGraphNodeResult result)
            {
                if (result==null) { hash.Add(0); return; }
                hash.Add(result.GetInstanceID()); hash.Add(result.Revision);
                if (result.Graph!=null) hash.Add(result.Graph.scale);
            }
            void Palette(HeightfieldLayerBase.BiomeChannels channels)
            {
                hash.Add(channels.encoding); hash.Add(channels.red); hash.Add(channels.green);
                hash.Add(channels.blue); hash.Add(channels.alpha);
            }
            void Cutter(BasicPointsVolume volume)
            {
                if (volume?.hulls==null) return;
                foreach (var hull in volume.hulls)
                    if (hull?.vertices!=null)
                        foreach (var vertex in hull.vertices) hash.Add(vertex.position);
            }
        }
    }
}
