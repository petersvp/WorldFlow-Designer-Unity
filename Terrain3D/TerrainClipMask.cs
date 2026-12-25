using System;
using System.Collections.Generic;
using PiDev.WorldFlow.Core;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    /// <summary>Union of convex cutters in terrain space. Scene transforms are applied only to
    /// scene sources. The GPU mask and the bake consume the same outward-facing half spaces.</summary>
    internal class TerrainClipMask : IDisposable
    {
        const int VectorStride = 4 * sizeof(float);
        const float RelativeTolerance = 1e-6f;

        internal class Hull
        {
            public Bounds bounds;
            public readonly List<Vector4> planes = new();
            public readonly List<Vector3> points = new();
        }

        readonly List<Core.Volume> sources = new();
        readonly List<Hull> cache = new();
        readonly List<Vector4> packed = new();
        readonly List<(int a, int b, int c)> faces = new();
        readonly HashSet<(int a, int b)> horizon = new();
        ComputeBuffer buffer;
        bool dirty;
        public bool Changed { get; private set; }
        public int Count { get; private set; }
        public bool Inclusive { get; private set; }
        public Hull this[int index] => cache[index];

        public bool Resolve(TerrainFieldObject owner)
        {
            var settings = owner.clippingSettings;
            bool inclusive = settings.defaultClippingMode == ClippingMode.Inclusive;
            Changed = Inclusive != inclusive;
            Inclusive = inclusive;
            int previous = Count;
            Count = 0;
            if (settings.clippingVolumes != null)
                foreach (var volume in settings.clippingVolumes)
                    Add(volume, Matrix4x4.identity);

            owner.GetComponentsInChildren(false, sources);
            foreach (var source in sources)
            {
                if (!source.isActiveAndEnabled || source.GetComponentInParent<CanvasObject>() != owner) continue;
                bool enabled = true;
                for (Transform t = source.transform; t != owner.transform; t = t.parent)
                    if (t.TryGetComponent<CanvasLayer>(out var layer) && (!layer.isActiveAndEnabled || !layer.isEnabled))
                    {
                        enabled = false;
                        break;
                    }
                if (enabled) Add(source.volume, owner.transform.worldToLocalMatrix * source.transform.localToWorldMatrix);
            }
            Changed |= previous != Count;
            dirty |= Changed;
            return Count > 0 || !Inclusive || !settings.inclusiveClippingIsStrict;
        }

        void Add(BasicPointsVolume volume, Matrix4x4 toTerrain)
        {
            if (volume?.hulls == null) return;
            foreach (var source in volume.hulls)
            {
                var vertices = source?.vertices;
                if (vertices == null || vertices.Count == 0) continue;
                if (Count == cache.Count) cache.Add(new Hull());
                Hull hull = cache[Count++];
                bool changed = hull.points.Count != vertices.Count || hull.planes.Count == 0;
                if (hull.points.Count != vertices.Count) hull.points.Clear();
                for (int i = 0; i < vertices.Count; i++)
                {
                    Vector3 p = toTerrain.MultiplyPoint3x4(vertices[i].position);
                    if (i == hull.points.Count) hull.points.Add(p);
                    else if (!hull.points[i].Equals(p))
                    {
                        hull.points[i] = p;
                        changed = true;
                    }
                }
                if (!changed) continue;
                Changed = true;
                BuildHull(hull);
            }
        }

        // Grow a tetrahedron by replacing the visible faces with a fan over their boundary.
        // Coordinates for plane tests are relative to the box center, including in the shader.
        void BuildHull(Hull hull)
        {
            const string invalid = "A terrain cutter needs at least four non-coplanar points per hull.";
            hull.planes.Clear();
            var points = hull.points;
            hull.bounds = new Bounds(points[0], Vector3.zero);
            foreach (var p in points) hull.bounds.Encapsulate(p);
            float tolerance = hull.bounds.size.magnitude * RelativeTolerance;
            int b = -1, c = -1, d = -1;
            float best = tolerance;
            for (int i = 1; i < points.Count; i++)
            {
                float distance = (points[i] - points[0]).magnitude;
                if (distance > best) { best = distance; b = i; }
            }
            if (b < 0) throw new ArgumentException(invalid);
            Vector3 axis = (points[b] - points[0]) / best;
            best = tolerance;
            for (int i = 1; i < points.Count; i++)
            {
                float distance = Vector3.Cross(axis, points[i] - points[0]).magnitude;
                if (distance > best) { best = distance; c = i; }
            }
            if (c < 0) throw new ArgumentException(invalid);
            Vector3 normal = Vector3.Cross(axis, points[c] - points[0]) / best;
            best = tolerance;
            for (int i = 1; i < points.Count; i++)
            {
                float distance = Mathf.Abs(Vector3.Dot(normal, points[i] - points[0]));
                if (distance > best) { best = distance; d = i; }
            }
            if (d < 0) throw new ArgumentException(invalid);
            Vector3 interior = (points[0] + points[b] + points[c] + points[d]) * 0.25f;
            faces.Clear();
            Face(0, b, c);
            Face(0, c, d);
            Face(0, d, b);
            Face(b, d, c);
            for (int i = 1; i < points.Count; i++)
            {
                if (i == b || i == c || i == d) continue;
                horizon.Clear();
                for (int j = faces.Count - 1; j >= 0; --j)
                {
                    var (x, y, z) = faces[j];
                    Vector3 n = Vector3.Cross(points[y] - points[x], points[z] - points[x]);
                    if (Vector3.Dot(n, points[i] - points[x]) <= tolerance * n.magnitude) continue;
                    Edge(x, y);
                    Edge(y, z);
                    Edge(z, x);
                    faces.RemoveAt(j);
                }
                foreach (var edge in horizon) Face(edge.a, edge.b, i);
            }
            foreach (var (x, y, z) in faces)
            {
                Vector3 n = Vector3.Cross(points[y] - points[x], points[z] - points[x]);
                if (n.sqrMagnitude == 0) continue;
                n /= n.magnitude;
                float distance = Vector3.Dot(n, points[x] - hull.bounds.center);
                bool duplicate = false;
                foreach (var plane in hull.planes)
                    if ((n - (Vector3)plane).sqrMagnitude <= RelativeTolerance * RelativeTolerance &&
                        Mathf.Abs(distance - plane.w) <= tolerance)
                    {
                        duplicate = true;
                        break;
                    }
                if (!duplicate) hull.planes.Add(new Vector4(n.x, n.y, n.z, distance));
            }

            void Face(int x, int y, int z)
            {
                Vector3 n = Vector3.Cross(points[y] - points[x], points[z] - points[x]);
                faces.Add(Vector3.Dot(n, interior - points[x]) > 0 ? (y, x, z) : (x, y, z));
            }

            void Edge(int x, int y)
            {
                if (!horizon.Remove((y, x))) horizon.Add((x, y));
            }
        }

        // Per hull: center + plane count, extents, then float4(normal, distance).
        public void Bind(Material material, MaterialPropertyBlock block)
        {
            if (Count == 0)
            {
                material.DisableKeyword("WF_CLIPPING");
                return;
            }
            if (!material.HasProperty("_WfClipMask"))
                throw new NotSupportedException("The resident material must support WorldFlow hull clipping.");
            if (dirty || buffer == null)
            {
                packed.Clear();
                for (int i = 0; i < Count; ++i)
                {
                    Hull hull = cache[i];
                    Vector3 center = hull.bounds.center;
                    packed.Add(new Vector4(center.x, center.y, center.z, hull.planes.Count));
                    packed.Add(hull.bounds.extents);
                    packed.AddRange(hull.planes);
                }
                if (buffer == null || buffer.count < packed.Count)
                {
                    buffer?.Dispose();
                    buffer = null;
                    buffer = new ComputeBuffer(packed.Count, VectorStride);
                }
                buffer.SetData(packed);
                dirty = false;
            }
            material.EnableKeyword("WF_CLIPPING");
            block.SetBuffer("_WfHulls", buffer);
            block.SetInteger("_WfHullCount", Count);
            block.SetInteger("_WfInclusive", Inclusive ? 1 : 0);
        }

        public void Dispose() => buffer?.Dispose();
    }
}
