using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    /// <summary>Stores direct edits to Hermite terrain data.</summary>
    public class PaintHermiteLayer : HermiteLayerBase
    {
        [HideInInspector] public SculptVolume paint=new();
        public VolumeSculptData edits = new();

        /// <summary>Paint signed lattice samples. MergeConstraints uses crossings between
        /// painted endpoints. Submit the stroke bounds to the owner after editing.</summary>
        public void SetVoxel(Vector3Int voxel, float density, float influence = 1) =>
            edits.SetVoxel(voxel,density,influence);

        void OnValidate() { edits?.Invalidate(); paint.Invalidate(); }
    }
}
