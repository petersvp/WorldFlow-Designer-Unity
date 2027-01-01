using System;
using System.Collections.Generic;
using PiDev.WorldFlow.Core;
using UnityEngine;
using UnityEngine.Rendering;

namespace PiDev.WorldFlow.CSG
{
    internal class GpuBrushChunks : IDisposable
    {
        const float Guard=8e-6f;
        const long Megabyte=1024L*1024;
        const int StepsPerLane=16;
        internal class Part
        {
            public Terrain.TerrainClipMask.Hull hull;
            public Matrix4x4 matrix;
            public Bounds bounds;
            public int first;
            public bool add;
            public Material material;
            public List<BrushFaceSettings> settings;
        }

        class Chunk
        {
            public Vector3Int key;
            public List<Part> input;
            public GpuBrushWork work;
            public bool queued,obsolete;
            public Mesh mesh;
            public int passes;
            public uint operations;
            public string error;
        }

        readonly ConstructiveSolidObject owner;
        readonly ComputeShader shader;
        readonly Dictionary<Vector3Int,Chunk> chunks=new();
        readonly Queue<Chunk> queue=new();
        readonly List<Chunk> active=new();
        readonly float size;
        Material fallback;
        int memory;
        bool disposed;
        internal int Count=>chunks.Count;
        internal int Pending=>queue.Count+active.Count;
        internal float Size=>size;

        public GpuBrushChunks(ConstructiveSolidObject owner,ComputeShader shader)
        {
            this.owner=owner;
            this.shader=shader;
            size=owner.chunkSize;
        }

        Vector3 Center(Vector3Int key)=>((Vector3)key+Vector3.one*.5f)*size;

        public void UpdateInputs(IEnumerable<(BrushSource source,BrushShape shape)> operands,Material material,BoundsInt? window)
        {
            var next=new Dictionary<Vector3Int,List<Part>>();
            Vector3Int minSolid=default,maxSolid=default;
            int shapeCount=0,hullCount=0,planeCount=0;
            foreach (var (source,shape) in operands)
            {
                shapeCount++;
                if (shape.metadataOnly) continue;
                if (shape.operation==BrushOperation.Difference && next.Count==0) continue;
                shape.GetHulls();
                if (shape.error!=null) continue;
                Matrix4x4 m=owner.transform.worldToLocalMatrix*source.transform.localToWorldMatrix*shape.Placement;
                if (m.determinant==0) continue;
                int first=0;
                foreach (var hull in shape.solids)
                {
                    hullCount++;
                    planeCount+=hull.planes.Count;
                    var box=new Bounds(m.MultiplyPoint3x4(hull.points[0]),Vector3.zero);
                    foreach (var p in hull.points) box.Encapsulate(m.MultiplyPoint3x4(p));
                    var part=new Part { hull=hull,matrix=m,first=first,bounds=box,material=shape.material,
                        add=shape.operation==BrushOperation.Union,settings=shape.faceSettings };
                    first+=hull.planes.Count;
                    box.Expand(size*Guard*2);
                    var low=Vector3Int.FloorToInt(box.min/size);
                    var high=Vector3Int.FloorToInt(box.max/size);
                    if (window.HasValue)
                    {
                        low=Vector3Int.Max(low,window.Value.min);
                        high=Vector3Int.Min(high,window.Value.max-Vector3Int.one);
                    }
                    if (low.x>high.x || low.y>high.y || low.z>high.z) continue;
                    if (part.add)
                    {
                        minSolid=next.Count==0?low:Vector3Int.Min(minSolid,low);
                        maxSolid=next.Count==0?high:Vector3Int.Max(maxSolid,high);
                    }
                    else
                    {
                        low=Vector3Int.Max(low,minSolid);
                        high=Vector3Int.Min(high,maxSolid);
                    }
                    var inverse=m.inverse;
                    var toLocalNormal=inverse.transpose;
                    for (int z=low.z;z<=high.z;z++)
                    for (int y=low.y;y<=high.y;y++)
                    for (int x=low.x;x<=high.x;x++)
                    {
                        var key=new Vector3Int(x,y,z);
                        if (!next.TryGetValue(key,out var list) && !part.add) continue;
                        // Cull diagonal AABB overreach. Project the entire
                        // guarded chunk onto each transformed hull normal.
                        Vector3 local=inverse.MultiplyPoint3x4(Center(key))-hull.bounds.center;
                        bool outside=false;
                        foreach (var p in hull.planes)
                        {
                            Vector3 n=toLocalNormal.MultiplyVector(p);
                            float radius=(Mathf.Abs(n.x)+Mathf.Abs(n.y)+Mathf.Abs(n.z))*size*(.5f+Guard);
                            if (Vector3.Dot(p,local)<=p.w+radius) continue;
                            outside=true;
                            break;
                        }
                        if (outside) continue;
                        if (list==null) next.Add(key,list=new());
                        list.Add(part);
                    }
                }
            }
            // Compare ordered, local input snapshots. Both vacated chunks and
            // newly touched chunks are covered, including fully erased ones.
            owner.PruneOutputs(next.Keys);
            var removed=new List<Vector3Int>();
            foreach (var pair in chunks)
                if (!next.ContainsKey(pair.Key)) { Retire(pair.Value); removed.Add(pair.Key); }
            foreach (var key in removed) chunks.Remove(key);
            bool force=fallback!=material || memory!=owner.scratchMegabytes;
            memory=owner.scratchMegabytes;
            fallback=material;
            foreach (var pair in next)
            {
                if (!chunks.TryGetValue(pair.Key,out var chunk))
                {
                    chunk=new Chunk { key=pair.Key };
                    chunks.Add(pair.Key,chunk);
                }
                else if (!force && Same(chunk.input,pair.Value)) continue;
                chunk.input=pair.Value;
                chunk.error=null;
                if (chunk.work!=null) chunk.obsolete=true;
                else Schedule(chunk);
            }
            PiDev.WorldFlow.Terrain.BakeTrace.Log(
                $"CSG GPU input shapes={shapeCount} hulls={hullCount} planes={planeCount} chunks={next.Count} pending={Pending} keys=[{string.Join(",",next.Keys)}]");
        }

        static bool Same(List<Part> a,List<Part> b)
        {
            if (a.Count!=b.Count) return false;
            for (int i=0;i<a.Count;i++)
                if (a[i].hull!=b[i].hull || a[i].matrix!=b[i].matrix || a[i].add!=b[i].add ||
                    a[i].material!=b[i].material || a[i].first!=b[i].first) return false;
            return true;
        }

        void Schedule(Chunk chunk)
        {
            if (chunk.queued) return;
            chunk.queued=true;
            queue.Enqueue(chunk);
        }

        void Wake()
        {
#if UNITY_EDITOR
            if (!disposed && owner!=null && !Application.IsPlaying(owner.gameObject))
                UnityEditor.EditorApplication.QueuePlayerLoopUpdate();
#endif
        }

        public void Tick()
        {
            for (int i=active.Count-1;i>=0;i--)
            {
                var chunk=active[i];
                var work=chunk.work;
                if (work.waiting) continue;
                if (chunk.obsolete || work.complete || work.error!=null)
                {
                    if (!chunk.obsolete)
                    {
                        if (work.error==null && work.BeginReadback()) continue;
                        if (work.error==null) Publish(chunk);
                        else
                        {
                            chunk.error=work.error;
                            PiDev.WorldFlow.Terrain.BakeTrace.Error($"WorldFlow CSG {chunk.key}: {work.error}",owner);
                        }
                    }
                    work.Dispose();
                    chunk.work=null;
                    active.RemoveAt(i);
                    if (chunk.obsolete && chunk.input!=null) Schedule(chunk);
                }
            }
            while (queue.Count>0 && active.Count<owner.concurrentChunks)
            {
                var chunk=queue.Dequeue();
                chunk.queued=false;
                if (chunk.input==null) continue;
                chunk.obsolete=false;
                chunk.work=new GpuBrushWork(shader,size,Wake);
                chunk.work.Prepare(Center(chunk.key),chunk.input,fallback);
                active.Add(chunk);
            }
            foreach (var chunk in active)
            {
                var work=chunk.work;
                if (work.waiting) continue;
                work.Dispatch(owner.jobsPerRound,StepsPerLane,owner.roundsPerUpdate,memory*Megabyte);
                if (work.error!=null) Wake();
            }
        }

        void Publish(Chunk chunk)
        {
            uint triangles=chunk.work.completedTriangles;
            uint solidCells=chunk.work.solidCells;
            uint candidateFaces=chunk.work.candidateFaces;
            uint operations=chunk.work.operations;
            uint pending=chunk.work.pending;
            uint phase=chunk.work.phase;
            int passes=chunk.work.passes;
            Mesh mesh=chunk.work.Publish("CSG "+chunk.key,out var materials);
            chunk.passes=chunk.work.passes;
            chunk.operations=chunk.work.operations;
            owner.SetOutput(chunk.key,Center(chunk.key),mesh,materials);
            chunk.mesh=mesh;
            PiDev.WorldFlow.Terrain.BakeTrace.Log(
                $"CSG GPU publish chunk={chunk.key} phase={phase} passes={passes} operations={operations} pending={pending} solidCells={solidCells} candidateFaces={candidateFaces} triangles={triangles} vertices={(mesh!=null?mesh.vertexCount:0)} materials={materials.Length}");
#if UNITY_EDITOR
            if (!Application.IsPlaying(owner.gameObject)) UnityEditor.SceneView.RepaintAll();
#endif
        }

        internal IEnumerable<ConstructiveSolidObject.ChunkProgress> Progress()
        {
            foreach (var chunk in chunks.Values)
            {
                var w=chunk.work;
                yield return new ConstructiveSolidObject.ChunkProgress {
                    key=chunk.key,mesh=chunk.mesh,passes=w!=null?w.passes:chunk.passes,
                    operations=w!=null?w.operations:chunk.operations,
                    pending=w!=null?w.pending:0,
                    state=chunk.error!=null?"Error":chunk.queued?"Queued":w==null?"Ready":chunk.obsolete?"Superseded":
                        w.phase switch { 0=>"Cells",1=>"Faces",2=>"Visibility",_=>"Publishing" },
                    error=chunk.error
                };
            }
        }

        void Retire(Chunk chunk)
        {
            chunk.input=null;
            chunk.obsolete=true;
        }

        public void Dispose()
        {
            disposed=true;
            foreach (var chunk in active) chunk.work.Dispose();
            foreach (var chunk in chunks.Values) Retire(chunk);
            chunks.Clear(); active.Clear(); queue.Clear();
        }
    }
}
