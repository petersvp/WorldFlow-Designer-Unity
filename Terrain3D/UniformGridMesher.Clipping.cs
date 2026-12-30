using System.Collections.Generic;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    internal partial class TerrainMesher
    {
        // Only the MeshFilter path needs physical cut edges. A triangle inside one convex hull
        // is final. Pass only its outside fragments to subsequent hulls so overlaps emit once.
        void ClipBake(ref Vertex[] data, ref int[] triangles, int used, List<int> clippedSlots, bool cutHeight,bool edgeTags)
        {
            const int Triangle = 3;
            const int heightHull = -1, cameraHull = -2, volumeHull = -3;
            const int boxPlanes=6;
            Vertex[] grid = data;
            var cuts = new List<Vertex>();
            Vertex Get(int index) => index < grid.Length ? grid[index] : cuts[index - grid.Length];

            Vector3 TerrainPosition(int index)
            {
                var vertex = Get(index);
                return new Vector3(vertex.uv.x, vertex.position.y + origin.y, vertex.uv.y);
            }
            var result = new List<int>();
            var pending = new List<int>();
            var remainder = new List<int>();
            var polygon = new List<int>();
            var inside = new List<int>();
            var outside = new List<int>();
            var intersections = new Dictionary<(int hull, int plane, int from, int to), int>();

            for (int i = 0; i < used; i += Triangle)
            {
                pending.Clear();
                pending.Add(triangles[i]);
                pending.Add(triangles[i + 1]);
                pending.Add(triangles[i + 2]);
                if (densityOutput && LegacyMcTest && clipVolume)
                    for (int plane=0;plane<boxPlanes && pending.Count>0;plane++) CutPlane(volumeHull,plane);
                if (cutHeight)
                {
                    CutPlane(heightHull,0);
                    CutPlane(heightHull,1);
                }
                if (restrictView)
                    for (int plane=0;plane<viewPlanes.Length && pending.Count>0;plane++)
                        CutPlane(cameraHull,plane);
                for (int h = 0; h < mask.Count && pending.Count > 0; h++)
                {
                    remainder.Clear();
                    for (int j = 0; j < pending.Count; j += Triangle)
                        Split(h, pending[j], pending[j + 1], pending[j + 2]);
                    (pending, remainder) = (remainder, pending);
                }
                if (mask.Count == 0 || !mask.Inclusive) result.AddRange(pending);
                // Resident clipping discards fragments after slot selection. Every baked
                // fragment inherits its original triangle's slot for the same result.
                if (clippedSlots != null && clippedSlots.Count * Triangle < result.Count)
                {
                    int slot = DominantSlot(grid[triangles[i]], grid[triangles[i+1]], grid[triangles[i+2]]);
                    while (clippedSlots.Count * Triangle < result.Count) clippedSlots.Add(slot);
                }
            }

            // Drop rejected grid samples and temporary intersection vertices from the final bounds.
            int[] remap = new int[grid.Length + cuts.Count];
            int count = 0;
            triangles = result.ToArray();
            for (int i = 0; i < triangles.Length; i++)
            {
                int old = triangles[i];
                if (remap[old] == 0) remap[old] = ++count;
                triangles[i] = remap[old] - 1;
            }
            data = new Vertex[count];
            for (int i = 0; i < remap.Length; i++)
                if (remap[i] != 0) data[remap[i] - 1] = Get(i);

            // XZ is bounded by GridXZ during sampling. Intersect the two
            // remaining faces before applying the independent cutter union.
            void CutPlane(int hull,int plane)
            {
                remainder.Clear();
                float Distance(int index)
                {
                    Vector3 p=TerrainPosition(index);
                    if (hull==cameraHull) return -viewPlanes[plane].GetDistanceToPoint(priorityMatrix.MultiplyPoint3x4(p));
                    if (hull==volumeHull)
                    {
                        int axis=plane/2;
                        return (plane&1)==0 ? bounds.min[axis]-p[axis] : p[axis]-bounds.max[axis];
                    }
                    return plane==0 ? bounds.min.y-p.y : p.y-bounds.max.y;
                }
                for (int j=0; j<pending.Count; j+=Triangle)
                {
                    inside.Clear();
                    int from = pending[j+Triangle-1];
                    float start = Distance(from);
                    for (int k=0; k<Triangle; ++k)
                    {
                        int to = pending[j+k];
                        float end = Distance(to);
                        if ((start < 0 && end > 0) || (start > 0 && end < 0))
                        {
                            inside.Add(start < 0 ? Cut(hull,plane,from,to,start,end)
                                : Cut(hull,plane,to,from,end,start));
                        }
                        if (end <= 0) inside.Add(to);
                        from = to;
                        start = end;
                    }
                    Fan(inside,remainder);
                }
                (pending,remainder) = (remainder,pending);
            }

            void Split(int h, int a, int b, int c)
            {
                var hull = mask[h];
                Vector3 center = hull.bounds.center;
                Vector3 pa = TerrainPosition(a) - center;
                Vector3 pb = TerrainPosition(b) - center;
                Vector3 pc = TerrainPosition(c) - center;
                Vector3 extent = hull.bounds.extents;
                Vector3 low = Vector3.Min(pa, Vector3.Min(pb, pc));
                Vector3 high = Vector3.Max(pa, Vector3.Max(pb, pc));
                if (low.x > extent.x || low.y > extent.y || low.z > extent.z ||
                    high.x < -extent.x || high.y < -extent.y || high.z < -extent.z)
                {
                    remainder.Add(a);
                    remainder.Add(b);
                    remainder.Add(c);
                    return;
                }

                // Reject against all planes before splitting. A distant face of a rotated
                // cutter can exclude the whole triangle even when its box overlaps.
                bool contained = true;
                foreach (var plane in hull.planes)
                {
                    bool inA = Vector3.Dot(plane, pa) <= plane.w;
                    bool inB = Vector3.Dot(plane, pb) <= plane.w;
                    bool inC = Vector3.Dot(plane, pc) <= plane.w;
                    if (!inA && !inB && !inC)
                    {
                        remainder.Add(a);
                        remainder.Add(b);
                        remainder.Add(c);
                        return;
                    }
                    contained &= inA && inB && inC;
                }
                if (contained)
                {
                    if (mask.Inclusive)
                    {
                        result.Add(a);
                        result.Add(b);
                        result.Add(c);
                    }
                    return;
                }
                if (hull.mode==Core.BrushClip.CullInside)
                {
                    remainder.Add(a); remainder.Add(b); remainder.Add(c);
                    return;
                }
                bool touching=hull.mode==Core.BrushClip.CullTouching;
                polygon.Clear();
                polygon.Add(a);
                polygon.Add(b);
                polygon.Add(c);
                for (int p = 0; p < hull.planes.Count; p++)
                {
                    Vector4 plane = hull.planes[p];
                    inside.Clear();
                    outside.Clear();
                    int from = polygon[polygon.Count - 1];
                    float start = Distance(from);
                    bool anyOutside = false;
                    foreach (int to in polygon)
                    {
                        float end = Distance(to);
                        anyOutside |= end > 0;
                        if ((start < 0 && end > 0) || (start > 0 && end < 0))
                        {
                            // Always interpolate from inside to outside, even on reversed shared edges.
                            int cut = start < 0 ? Cut(h, p, from, to, start, end) : Cut(h, p, to, from, end, start);
                            inside.Add(cut);
                            outside.Add(cut);
                        }
                        if (end <= 0) inside.Add(to);
                        if (end >= 0) outside.Add(to);
                        from = to;
                        start = end;
                    }
                    if (!anyOutside) continue;
                    if (!touching) Fan(outside, remainder);
                    if (inside.Count==0 && touching)
                    {
                        remainder.Add(a); remainder.Add(b); remainder.Add(c);
                        return;
                    }
                    if (!touching && inside.Count < Triangle) return;
                    (inside, polygon) = (polygon, inside);

                    float Distance(int index) =>
                        Vector3.Dot(plane, TerrainPosition(index) - center) - plane.w;
                }
                if (mask.Inclusive)
                {
                    if (touching) { result.Add(a); result.Add(b); result.Add(c); }
                    else Fan(polygon, result);
                }
            }

            int Cut(int hull, int plane, int a, int b, float start, float end)
            {
                var key = (hull, plane, a, b);
                if (intersections.TryGetValue(key, out int index)) return index;
                float t = start / (start - end);
                Vertex x = Get(a), y = Get(b);
                index = grid.Length + cuts.Count;
                Vertex cut = new Vertex
                {
                    position = Vector4.LerpUnclamped(x.position, y.position, t),
                    normal = Vector4.LerpUnclamped(x.normal, y.normal, t),
                    tangent = Vector4.LerpUnclamped(x.tangent, y.tangent, t),
                    uv = Vector4.LerpUnclamped(x.uv, y.uv, t)
                };
                if (hull == heightHull) cut.position.y = (plane == 0 ? bounds.min.y : bounds.max.y)-origin.y;
                if (hull==volumeHull)
                {
                    int axis=plane/2;
                    cut.position[axis]=((plane&1)==0 ? bounds.min[axis] : bounds.max[axis])-origin[axis];
                }
                if (edgeTags) cut.position.w=t<=.5f ? x.position.w : y.position.w;
                InterpolateBiome(ref cut, x, y, t);
                cuts.Add(cut);
                intersections.Add(key, index);
                return index;
            }

            static void Fan(List<int> polygon, List<int> output)
            {
                for (int i = 2; i < polygon.Count; i++)
                {
                    output.Add(polygon[0]);
                    output.Add(polygon[i - 1]);
                    output.Add(polygon[i]);
                }
            }
        }
    }
}
