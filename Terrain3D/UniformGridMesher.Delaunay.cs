using System;
using System.Collections.Generic;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    internal partial class TerrainMesher
    {
        int[] Triangulate(Vertex[] data, List<Chunk> patches)
        {
            using var tin = new DelaunayBake(data,vertices,previousCircle,errorLimit);
            tin.SetBiomeError(hasBiomes,biomeError);
            int offset = 0;
            foreach (var patch in patches)
            {
                tin.dataBase = patch.vertexBase - offset;
                int first = tin.output.Count;
                Finish(tin.Refine(patch, this));
                for (int i=first; i<tin.output.Count; ++i) tin.output[i] -= tin.dataBase;
                offset += (patch.cells.x+1)*(patch.cells.y+1);
            }
            return tin.output.ToArray();
        }

        // Clockwise faces in XZ. A directed edge stores its opposite vertex. The opposite
        // direction belongs to the neighbor. No reverse entry means a constrained boundary.
        class DelaunayBake : IDisposable
        {
            struct Candidate { public int index; public float error; }
            const string CandidateKernel = "FindCandidate";
            const int FaceStride = sizeof(int) * 3;
            const int CandidateStride = sizeof(int) + sizeof(float);
            readonly Vertex[] data;
            public int dataBase;
            readonly ComputeShader search;
            readonly int kernel;
            readonly Vector4 circle;
            readonly float limit;
            readonly Dictionary<(int, int), int> edges = new();
            readonly HashSet<Vector3Int> changed = new();
            readonly HashSet<int> inserted = new();
            readonly Stack<(int, int)> checks = new();
            readonly List<Vector3Int> batch = new();
            readonly List<(float error, int index, Vector3Int face)> queue = new();
            public readonly List<int> output = new();
            ComputeBuffer faces, results;
            Candidate[] candidates;
            Vector3Int last;

            public DelaunayBake(Vertex[] data, ComputeBuffer buffer, Vector4 circle, float limit)
            {
                this.data = data;
                this.circle = circle;
                this.limit = limit;
                search = Resources.Load<ComputeShader>("wfTerrain/Delaunay");
                if (search == null) throw new InvalidOperationException("Missing wfTerrain/Delaunay.");
                kernel = search.FindKernel(CandidateKernel);
                search.SetBuffer(kernel, "_Vertices", buffer);
                search.SetVector("_Circle", circle);
            }

            public void SetBiomeError(bool enabled, float error)
            {
                search.SetInt("_HasBiomes", enabled ? 1 : 0);
                search.SetFloat("_BiomeError", error);
            }

            public IEnumerable<int> Refine(Chunk chunk, TerrainMesher mesher)
            {
                edges.Clear();
                inserted.Clear();
                changed.Clear();
                int w = chunk.cells.x, h = chunk.cells.y;
                int row = w + 1, start = chunk.vertexBase;
                int a = start, b = start + h * row, c = start + w, d = b + w;
                Add(a,b,c);
                Add(c,b,d);
                inserted.Add(a); inserted.Add(b); inserted.Add(c); inserted.Add(d);
                // Constrain the complete shared lattice, including partial last cells.
                Boundary(a,c,1);
                Boundary(b,d,1);
                Boundary(a,b,row);
                Boundary(c,d,row);
                if (circle.w != 0)
                {
                    for (int z = 1; z < h; ++z)
                    for (int x = 1; x < w; ++x)
                    {
                        int i = start + z * row + x;
                        if (Inside(i) && (!Inside(i-1) || !Inside(i+1) || !Inside(i-row) || !Inside(i+row)))
                            Insert(i);
                    }
                }
                search.SetInt("_Row", row);
                search.SetInt("_Base", start);
                while (changed.Count > 0)
                {
                    batch.Clear();
                    batch.AddRange(changed);
                    changed.Clear();
                    queue.Clear();
                    int capacity = Math.Min(batch.Count, MaxGroups);
                    Reserve(ref faces, capacity, FaceStride);
                    Reserve(ref results, capacity, CandidateStride);
                    if (candidates == null || candidates.Length < capacity) candidates = new Candidate[capacity];
                    search.SetBuffer(kernel, "_Faces", faces);
                    search.SetBuffer(kernel, "_Candidates", results);
                    for (int first = 0; first < batch.Count; first += capacity)
                    {
                        int n = Math.Min(capacity, batch.Count - first);
                        faces.SetData(batch, first, 0, n);
                        mesher.Submit(search, kernel, n, kernelName: CandidateKernel);
                        foreach (var wait in mesher.Readback(results,candidates,n,CandidateStride)) yield return wait;
                        for (int i = 0; i < n; ++i)
                            if (candidates[i].error > limit/(1<<mesher.baseLod) && candidates[i].error > mesher.DelaunayLimit(data[candidates[i].index-dataBase],limit))
                                queue.Add((candidates[i].error, candidates[i].index, batch[first+i]));
                    }
                    queue.Sort((x,y) => x.error != y.error ? y.error.CompareTo(x.error) : x.index.CompareTo(y.index));
                    foreach (var candidate in queue)
                    {
                        // An earlier insertion may already have retriangulated this cavity.
                        var f = candidate.face;
                        if (!edges.TryGetValue((f.x,f.y), out int opposite) || opposite != f.z) continue;
                        last = f;
                        Insert(candidate.index);
                    }
                }
                foreach (var edge in edges)
                {
                    var (x,y) = edge.Key;
                    int z = edge.Value;
                    if (x < y && x < z && Inside(x) && Inside(y) && Inside(z))
                    {
                        output.Add(x); output.Add(y); output.Add(z);
                    }
                }
            }

            void Boundary(int start, int end, int stride)
            {
                int n = (end - start) / stride;
                if (n <= 1) return;
                int mid = start + n / 2 * stride;
                Insert(mid);
                Boundary(start, mid, stride);
                Boundary(mid, end, stride);
            }

            bool Inside(int i)
            {
                if (circle.w == 0) return true;
                var p = data[i-dataBase].uv;
                float x = p.x - circle.x, z = p.y - circle.y;
                return x*x + z*z <= circle.z;
            }

            double Side(int x, int y, int z)
            {
                var a = data[x-dataBase].uv;
                var b = data[y-dataBase].uv;
                var c = data[z-dataBase].uv;
                return ((double)b.y-a.y)*(c.x-(double)a.x) - ((double)b.x-a.x)*(c.y-(double)a.y);
            }

            double Squared(int i, int j)
            {
                double x = (double)data[i-dataBase].uv.x - data[j-dataBase].uv.x;
                double z = (double)data[i-dataBase].uv.y - data[j-dataBase].uv.y;
                return x*x + z*z;
            }

            void Add(int a, int b, int c)
            {
                edges.Add((a,b),c);
                edges.Add((b,c),a);
                edges.Add((c,a),b);
                last = Canonical(a,b,c);
                changed.Add(last);
            }

            static Vector3Int Canonical(int a, int b, int c) =>
                a < b && a < c ? new Vector3Int(a,b,c) :
                b < c ? new Vector3Int(b,c,a) : new Vector3Int(c,a,b);

            void Remove(int a, int b, int c)
            {
                edges.Remove((a,b));
                edges.Remove((b,c));
                edges.Remove((c,a));
                changed.Remove(Canonical(a,b,c));
            }

            void Insert(int p)
            {
                if (!inserted.Add(p)) return;
                int a = last.x, b = last.y, c = last.z;
                int remaining = edges.Count;
                while (true)
                {
                    if (--remaining < 0) throw new InvalidOperationException("Delaunay point location failed.");
                    if (Side(a,b,p) < 0) (a,b,c) = (b,a,edges[(b,a)]);
                    else if (Side(b,c,p) < 0) (a,b,c) = (c,b,edges[(c,b)]);
                    else if (Side(c,a,p) < 0) (a,b,c) = (a,c,edges[(a,c)]);
                    else break;
                }
                if (Side(b,c,p) == 0) (a,b,c) = (b,c,a);
                else if (Side(c,a,p) == 0) (a,b,c) = (c,a,b);
                Remove(a,b,c);
                if (Side(a,b,p) != 0) Connect(a,b);
                else if (edges.TryGetValue((b,a), out int other))
                {
                    Remove(b,a,other);
                    Connect(a,other);
                    Connect(other,b);
                }
                Connect(b,c);
                Connect(c,a);
                while (checks.Count > 0)
                {
                    var (u,v) = checks.Pop();
                    if (!edges.TryGetValue((v,u), out int q) ||
                        !edges.TryGetValue((u,v), out int opposite) || opposite != p) continue;
                    // In-circle determinant for clockwise XZ. Leave cocircular diagonals stable.
                    double det = Squared(u,q)*Side(q,v,p) - Squared(v,q)*Side(q,u,p) + Squared(p,q)*Side(q,u,v);
                    if (det <= 0 || Side(u,q,p) <= 0 || Side(q,v,p) <= 0) continue;
                    Remove(u,v,p);
                    Remove(v,u,q);
                    Connect(u,q);
                    Connect(q,v);
                }

                void Connect(int x, int y)
                {
                    Add(x,y,p);
                    checks.Push((x,y));
                }
            }

            public void Dispose()
            {
                faces?.Dispose();
                results?.Dispose();
            }
        }
    }
}
