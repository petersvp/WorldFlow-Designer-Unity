using System;
using System.Collections.Generic;
using PiDev.VoxelCore;
using PiDev.TileVox;
using PiDev.TileVox.Meshing;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    /// <summary>Stores direct density-field painting edits.</summary>
    public class PaintDensityFieldLayer : DensityFieldLayerBase
    {
        [HideInInspector] public SculptVolume paint=new();
        public VolumeSculptData edits = new();
        public void SetVoxel(Vector3Int voxel, float density, float influence = 1) =>
            edits.SetVoxel(voxel,density,influence);

        /// <summary>Import a CPU MCTest-style mesher's inclusive sample range. Its range describes
        /// cell origins, so include the far corner and the implicit values from the accessor.
        /// For matching sample locations set Chunking Offset to the source voxel-center offset.</summary>
        public void Import<T>(MarchingCubesMesher3D<T> source) where T : unmanaged, IVoxelDensityProvider
        {
            if (source == null || source.data == null) throw new ArgumentNullException(nameof(source));
            if (source.isoLevel != 0) throw new ArgumentException("WorldFlow density uses a fixed zero isosurface.");
            var range = source.range;
            range.maxX++;
            range.maxY++;
            range.maxZ++;
            foreach (var (x,y,z) in range)
            {
                sbyte d = source.data[x,y,z].Density;
                SetVoxel(new Vector3Int(x,y,z), d / -(float)sbyte.MinValue);
            }
        }

        void OnValidate() { edits?.Invalidate(); paint.Invalidate(); }
    }
}
