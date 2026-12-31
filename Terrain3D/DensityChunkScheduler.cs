using System;
using System.Collections.Generic;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    internal readonly struct DensityChunkWork
    {
        public readonly Vector3Int key;
        public readonly Bounds bounds;
        public readonly int priority;
        public readonly float distanceSquared;

        public DensityChunkWork(Vector3Int key, Bounds bounds, int priority, float distanceSquared)
        {
            this.key = key;
            this.bounds = bounds;
            this.priority = priority;
            this.distanceSquared = distanceSquared;
        }
    }

    // Builds an ordered dirty-chunk plan. This planner does not evaluate density
    // or submit work; density meshing is currently disconnected.
    internal static class DensityChunkScheduler
    {
        const int DabPriority = 0;
        const int VisiblePriority = 1;
        const int DirtyPriority = 2;

        public static List<DensityChunkWork> Plan(DensityFieldObject owner, Camera camera,
            IReadOnlyList<Bounds> dirtyRegions, Bounds? dabRegion = null)
        {
            var settings = owner.densityFieldSettings;
            float voxel = settings.voxelSize;
            if (!(voxel > 0) || !(settings.chunkSize > 0))
                throw new ArgumentException("Density chunk scheduling requires positive voxel and chunk sizes.");

            int cells = Math.Max(1, Mathf.RoundToInt(settings.chunkSize / voxel));
            float side = cells * voxel;
            if (!settings.TryGetWindow(side, out var first, out var counts))
                return new List<DensityChunkWork>();

            Plane[] planes = camera != null ? GeometryUtility.CalculateFrustumPlanes(camera) : null;
            Vector3 cameraFocus = camera != null
                ? owner.transform.InverseTransformPoint(camera.transform.position)
                : Vector3.zero;
            Matrix4x4 localToWorld = owner.transform.localToWorldMatrix;
            var result = new List<DensityChunkWork>();
            for (int z = 0; z < counts.z; z++)
            for (int y = 0; y < counts.y; y++)
            for (int x = 0; x < counts.x; x++)
            {
                var key = first + new Vector3Int(x, y, z);
                var min = settings.chunkingOffset + (Vector3)key * side;
                var chunkBounds = new Bounds(min + Vector3.one * (side * 0.5f), Vector3.one * side);
                bool dab = dabRegion.HasValue && dabRegion.Value.Intersects(chunkBounds);
                if (!dab && !OverlapsAny(dirtyRegions, chunkBounds)) continue;

                var worldBounds = TransformBounds(localToWorld, chunkBounds);
                bool visible = planes != null && GeometryUtility.TestPlanesAABB(planes, worldBounds);
                Vector3 focus = dab ? dabRegion.Value.center : camera != null ? cameraFocus : chunkBounds.center;
                int priority = dab ? DabPriority : visible ? VisiblePriority : DirtyPriority;
                result.Add(new DensityChunkWork(key, chunkBounds, priority, (chunkBounds.center - focus).sqrMagnitude));
            }

            result.Sort((a, b) =>
            {
                int compare = a.priority.CompareTo(b.priority);
                if (compare != 0) return compare;
                compare = a.distanceSquared.CompareTo(b.distanceSquared);
                if (compare != 0) return compare;
                if (a.key.z != b.key.z) return a.key.z.CompareTo(b.key.z);
                if (a.key.y != b.key.y) return a.key.y.CompareTo(b.key.y);
                return a.key.x.CompareTo(b.key.x);
            });
            return result;
        }

        static bool OverlapsAny(IReadOnlyList<Bounds> regions, Bounds chunk)
        {
            if (regions == null) return true;
            for (int i = 0; i < regions.Count; i++)
                if (regions[i].Intersects(chunk)) return true;
            return false;
        }

        static Bounds TransformBounds(Matrix4x4 matrix, Bounds bounds)
        {
            Vector3 center = matrix.MultiplyPoint3x4(bounds.center);
            Vector3 extents = bounds.extents;
            Vector3 worldExtents;
            worldExtents.x = Mathf.Abs(matrix.m00) * extents.x + Mathf.Abs(matrix.m01) * extents.y + Mathf.Abs(matrix.m02) * extents.z;
            worldExtents.y = Mathf.Abs(matrix.m10) * extents.x + Mathf.Abs(matrix.m11) * extents.y + Mathf.Abs(matrix.m12) * extents.z;
            worldExtents.z = Mathf.Abs(matrix.m20) * extents.x + Mathf.Abs(matrix.m21) * extents.y + Mathf.Abs(matrix.m22) * extents.z;
            return new Bounds(center, worldExtents * 2);
        }
    }
}
