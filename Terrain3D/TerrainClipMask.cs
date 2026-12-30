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
            public BrushClip mode;
            public Bounds bounds;
            public readonly List<Vector4> planes = new();
            public readonly List<Vector3> points = new();
            public readonly HashSet<int> partitions=new();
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
        BrushClip defaultClip;

        public enum Coverage { Skip, Keep, Boundary }

        public Coverage Classify(Bounds box)
        {
            if (Count==0) return Coverage.Keep;
            bool crosses=false;
            for (int i=0;i<Count;i++)
            {
                var hull=cache[i];
                if (!hull.bounds.Intersects(box)) continue;
                var delta=box.center-hull.bounds.center;
                var e=box.extents;
                bool inside=true,outside=false;
                foreach (var p in hull.planes)
                {
                    float d=Vector3.Dot(delta,(Vector3)p)-p.w;
                    float r=Mathf.Abs(p.x)*e.x+Mathf.Abs(p.y)*e.y+Mathf.Abs(p.z)*e.z;
                    if (d>r+RelativeTolerance) { outside=true; break; }
                    if (d+r>0) inside=false;
                }
                if (inside && !outside) return Inclusive ? Coverage.Keep : Coverage.Skip;
                crosses|=!outside;
            }
            if (crosses) return Coverage.Boundary;
            return Inclusive ? Coverage.Skip : Coverage.Keep;
        }

        public bool Resolve(TerrainFieldObject owner)
        {
            var settings = owner.clippingSettings;
            defaultClip=settings.precision==ClippingPrecision.Fast ? BrushClip.CullInside : BrushClip.Exact;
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
            brushes.Clear();
            owner.lodPaint.BeginShapes();
            foreach (var source in BrushSource.Sources(owner))
            foreach (var shape in source.shapes.entries)
            {
                if (!shape.bound || !shape.visible || !(shape.main || shape.paintColor || shape.paintLod || shape.clip!=BrushClip.None)) continue;
                var points=shape.GetHulls();
                if (points.Count==0) continue;
                Matrix4x4 matrix=owner.transform.worldToLocalMatrix*source.transform.localToWorldMatrix;
                if (matrix.determinant==0) continue;
                if (shape.clip!=BrushClip.None)
                    Add(new BasicPointsVolume { hulls=new List<ConvexHullPoints>(points).ToArray() },matrix,shape.clip);
                if (!shape.main && !shape.paintColor && !shape.paintLod) continue;
                var pieces=new List<Hull>();
                foreach (var part in points)
                {
                    var hull=new Hull();
                    foreach (var v in part.vertices) hull.points.Add(matrix.MultiplyPoint3x4(v.position));
                    BuildHull(hull);
                    if (shape.paintLod) owner.lodPaint.AddShape(hull,shape.lod);
                    pieces.Add(hull);
                }
                if (shape.main || shape.paintColor)
                {
                    if (pieces.Count>1 && owner.VolumeSettings!=null) MarkPartitions(pieces);
                    brushes.Add((source.Layer is CanvasLayer ? source.Layer : null,shape,pieces));
                }
            }
            brushes.Sort((a,b)=>a.shape.order.CompareTo(b.shape.order));
            owner.lodPaint.EndShapes();
            Changed |= previous != Count;
            dirty |= Changed;
            return Count > 0 || !Inclusive || !settings.inclusiveClippingIsStrict;
        }

        internal readonly List<(CanvasElement layer,BrushShape shape,List<Hull> pieces)> brushes=new();

        // Matching opposite loops bound a partition, not an exposed surface.
        // Keep these planes as membership tests but exclude them from bevels.
        static void MarkPartitions(List<Hull> pieces)
        {
            var candidates=new Dictionary<(Vector3Int,int),List<(Hull hull,int plane)>>();
            Bounds bounds=pieces[0].bounds;
            foreach (var piece in pieces) bounds.Encapsulate(piece.bounds);
            float epsilon=bounds.size.magnitude*RelativeTolerance;
            foreach (var hull in pieces)
            for (int i=0;i<hull.planes.Count;i++)
            {
                var plane=hull.planes[i];
                Vector3 center=default;
                int count=0;
                foreach (var p in hull.points)
                    if (Mathf.Abs(Vector3.Dot(p-hull.bounds.center,plane)-plane.w)<=epsilon)
                    { center+=p-bounds.center; count++; }
                if (count<3) continue;
                var key=(Vector3Int.RoundToInt(center/(count*epsilon)),count);
                if (!candidates.TryGetValue(key,out var bucket)) candidates.Add(key,bucket=new());
                foreach (var (other,index) in bucket)
                {
                    if (((Vector3)other.planes[index]+(Vector3)plane).sqrMagnitude>RelativeTolerance) continue;
                    bool match=true;
                    foreach (var p in hull.points)
                    {
                        if (Mathf.Abs(Vector3.Dot(p-hull.bounds.center,plane)-plane.w)>epsilon) continue;
                        bool found=false;
                        foreach (var q in other.points) if ((p-q).sqrMagnitude<=epsilon*epsilon) { found=true; break; }
                        if (!found) { match=false; break; }
                    }
                    if (!match) continue;
                    hull.partitions.Add(i);
                    other.partitions.Add(index);
                    break;
                }
                bucket.Add((hull,i));
            }
        }

        void Add(BasicPointsVolume volume, Matrix4x4 toTerrain,BrushClip mode=BrushClip.None)
        {
            if (mode==BrushClip.None) mode=defaultClip;
            if (volume?.hulls == null) return;
            foreach (var source in volume.hulls)
            {
                var vertices = source?.vertices;
                if (vertices == null || vertices.Count == 0) continue;
                if (Count == cache.Count) cache.Add(new Hull());
                Hull hull = cache[Count++];
                Changed |= hull.mode!=mode;
                hull.mode=mode;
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
        internal void BuildHull(Hull hull)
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
            Upload();
            material.EnableKeyword("WF_CLIPPING");
            block.SetBuffer("_WfHulls", buffer);
            block.SetInteger("_WfHullCount", Count);
            block.SetInteger("_WfInclusive", Inclusive ? 1 : 0);
        }

        public void Bind(ComputeShader shader,int kernel,bool boundary)
        {
            if (Count!=0) Upload();
            else if (buffer==null) buffer=new ComputeBuffer(1,VectorStride);
            shader.SetBuffer(kernel,"_WfHulls",buffer);
            shader.SetInt("_WfHullCount",boundary ? Count : 0);
            shader.SetInt("_WfInclusive",Inclusive ? 1 : 0);
        }

        void Upload()
        {
            if (dirty || buffer == null)
            {
                packed.Clear();
                for (int i = 0; i < Count; ++i)
                {
                    Hull hull = cache[i];
                    Vector3 center = hull.bounds.center;
                    packed.Add(new Vector4(center.x, center.y, center.z, hull.planes.Count));
                    Vector4 extent=hull.bounds.extents;
                    extent.w=(int)hull.mode;
                    packed.Add(extent);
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
        }

        public void Dispose() => buffer?.Dispose();
    }
}
