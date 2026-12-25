using System;
using System.Collections.Generic;
using PiDev.VoxelCore;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    [Serializable]
    public class VolumeSculptData : ISerializationCallbackReceiver
    {
        [Serializable]
        public struct Sample
        {
            public Vector3Int voxel;
            [Range(-1,1)] public float density;
            [Range(0,1)] public float influence;
        }

        [Tooltip("Lattice edits relative to Chunking Offset, in base voxel units. Last edit wins.")]
        [SerializeField] List<Sample> samples = new();
        [NonSerialized] World3D<short, Vector2> field;
        [NonSerialized] Dictionary<Vector3Int, int> lookup;

        internal World3D<short, Vector2> Field
        {
            get
            {
                if (field != null) return field;
                const int size = 16;
                field = new World3D<short, Vector2>(_ => new SparseChunk3D<short, Vector2>(size, default), size);
                lookup = new();
                for (int i = 0; i < samples.Count; i++) Store(i);
                return field;
            }
        }

        void Store(int index)
        {
            var sample = samples[index];
            var p = sample.voxel;
            lookup[p] = index;
            field[p.x,p.y,p.z] = new Vector2(sample.density, sample.influence);
        }

        internal void CopyTo(Vector2[] target, Vector3Int first, Vector3Int size)
        {
            Array.Clear(target, 0, target.Length);
            var source = Field;
            foreach (var p in lookup.Keys)
            {
                var q = p - first;
                if (q.x < 0 || q.y < 0 || q.z < 0 || q.x >= size.x || q.y >= size.y || q.z >= size.z) continue;
                target[q.x + size.x * (q.y + size.y*q.z)] = source[p.x,p.y,p.z];
            }
        }

        /// <summary>Set a signed lattice value. Influence zero erases it. Request the affected
        /// local bounds on the owner once after applying a stroke.</summary>
        public void SetVoxel(Vector3Int voxel, float density, float influence = 1)
        {
            _ = Field;
            var sample = new Sample { voxel = voxel, density = Mathf.Clamp(density,-1,1),
                influence = Mathf.Clamp01(influence) };
            if (lookup.TryGetValue(voxel, out int index)) samples[index] = sample;
            else { index = samples.Count; samples.Add(sample); }
            Store(index);
        }

        public void Invalidate() => field = null;
        public void OnBeforeSerialize() { }
        public void OnAfterDeserialize() => Invalidate();
    }
}
