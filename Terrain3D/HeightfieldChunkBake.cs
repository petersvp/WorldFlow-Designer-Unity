using System;
using System.Collections.Generic;
using UnityEngine;
using Mode = PiDev.WorldFlow.Terrain.HeightfieldObject.MeshingMode;

namespace PiDev.WorldFlow.Terrain
{
    internal partial class TerrainMesher
    {
        // Ring trim strips can share a physical chunk. Collect all of its patches,
        // including cached ones, before replacing that chunk's single mesh.
        Vector3Int HeightKey(Chunk patch)
        {
            double ratio = previousChunkRatio / (double)patch.scale;
            return new Vector3Int((int)Math.Floor(patch.start.x/ratio),0,(int)Math.Floor(patch.start.y/ratio));
        }

        public List<(Vector3Int key, int indices)> adaptiveCounts;

        HeightfieldObject heightOwner;
        public int CurrentVertexCount { get; private set; }
        public bool fixedSurface;
        public Func<Vector3Int,Color[],Bounds,bool> refreshSurface;
        public const int MapWidth = 256;

        bool CanDisplace(TerrainCommonSettings settings,Vertex[] data)
        {
            if (paintedTint || tagged || restrictView || mask.Count>0 || (mode!=Mode.UniformGrid && mode!=Mode.GeometryClipmaps) ||
                settings.materialMode!=MeshingMaterialMode.SingleMaterial || settings.materials.Count==0 ||
                settings.materials[0]==null || settings.materials[0].GetTag("WorldFlowHeightDisplacement",false)!="VertexHeightNormal" ||
                !SystemInfo.SupportsTextureFormat(TextureFormat.RGBAFloat)) return false;
            if (previousDomain==HeightfieldObject.HeightfieldDomainType.Quad)
                foreach (var v in data)
                    if (v.position.y+origin.y<bounds.min.y || v.position.y+origin.y>bounds.max.y) return false;
            return true;
        }
        IEnumerable<int> ReadHeightChunks(TerrainCommonSettings settings, Action<Vector3Int,Mesh> assign)
        {
            using var worker=deferred ? new ChunkMeshWorker(this,settings) : null;
            var producer=ScheduleHeight(settings,assign,worker);
            foreach (var step in worker==null ? producer : worker.Pump(producer,assign)) yield return step;
        }

        IEnumerable<int> ScheduleHeight(TerrainCommonSettings settings,Action<Vector3Int,Mesh> assign,ChunkMeshWorker worker)
        {
            const int MaxApplyGroup=32;
            var ready=new List<(Vector3Int key,Vertex[] data,int[] indices,bool preserve,int vertexBase)>(MaxApplyGroup);
            var selected = new Dictionary<Vector3Int,List<Chunk>>();
            foreach (var patch in work)
            {
                var key = HeightKey(patch);
                if (!selected.ContainsKey(key)) selected.Add(key,new List<Chunk>());
            }
            foreach (var patch in chunks)
                if (selected.TryGetValue(HeightKey(patch),out var list)) list.Add(patch);

            float size = previousChunkRatio*previousSpacing;
            var queue = new List<(double score,Vector3Int key)>();
            foreach (var key in selected.Keys)
            {
                var center = new Vector3(previousAnchor.x+(key.x+0.5f)*size,bounds.center.y,previousAnchor.y+(key.z+0.5f)*size);
                var box = new Bounds(center,new Vector3(size,bounds.size.y,size));
                if (restrictView && !Visible(box)) continue;
                if (previousCircle.w>0 && box.SqrDistance(new Vector3(previousCircle.x,center.y,previousCircle.y))>previousCircle.z) continue;
                queue.Add((Priority(box),key));
            }
            queue.Sort((a,b)=>a.score.CompareTo(b.score));
            scheduled = queue.Count;
            bool delaunay = mode == Mode.AdaptiveDelaunayTriangulation;
            var previousBrush=brush;
            for (int cursor=0;cursor<queue.Count;cursor++)
            {
                while (worker!=null && worker.Full) yield return 0;
                if (brush!=previousBrush && brush.HasValue)
                {
                    previousBrush=brush;
                    var point=brush.Value;
                    var wanted=new Vector3Int(Mathf.FloorToInt((point.x-previousAnchor.x)/size),0,
                        Mathf.FloorToInt((point.z-previousAnchor.y)/size));
                    int next=queue.FindIndex(cursor,entry=>entry.key==wanted);
                    if (next>cursor) (queue[cursor],queue[next])=(queue[next],queue[cursor]);
                }
                // Padded tile area bounds the field dispatch as well as both output buffers.
                const int AdaptiveScratchWords=4;
                int sampleBytes=VertexStride+IndicesPerCell*sizeof(int)+sizeof(float)+
                    (Adaptive ? AdaptiveScratchWords*sizeof(uint) : 0);
                long batchSamples=Math.Min(TerrainGpuBudget/sampleBytes,SystemInfo.maxGraphicsBufferSize/VertexStride);
                int first=cursor, width=0, depth=0;
                work.Clear();
                vertexCount=indexCount=0;
                for (;cursor<queue.Count;cursor++)
                {
                    var patches=selected[queue[cursor].key];
                    foreach (var patch in patches)
                    {
                        width=Math.Max(width,patch.cells.x);
                        depth=Math.Max(depth,patch.cells.y);
                    }
                    long samples=(long)(width+2*halo+1)*(depth+2*halo+1)*(work.Count+patches.Count);
                    if (cursor>first && (delaunay || samples>batchSamples)) break;
                    foreach (var patch in patches)
                    {
                        var c=patch;
                        c.vertexBase=vertexCount;
                        c.indexBase=indexCount;
                        c.slot=work.Count;
                        vertexCount+=(c.cells.x+1)*(c.cells.y+1);
                        indexCount+=c.cells.x*c.cells.y*IndicesPerCell;
                        work.Add(c);
                    }
                }
                --cursor;
                AllocateHeight(work);
                descriptors.SetData(work);
                DispatchHeight(heightOwner,true,previousGrid,previousChunkRatio,previousSpacing,previousAnchor,previousFootprint,previousCircle);
                var batchData=new Vertex[vertexCount];
                var batchIndices=delaunay ? null : new int[indexCount];
                var commands=Adaptive ? new uint[work.Count*CommandWords] : null;
                // Start every transfer before yielding to the editor.
                using var vr=Readback(vertices,batchData,vertexCount,VertexStride).GetEnumerator();
                using var ir=delaunay ? null : Readback(indices,batchIndices,indexCount,sizeof(int)).GetEnumerator();
                using var cr=Adaptive ? ReadCommands(commands,commands.Length).GetEnumerator() : null;
                bool vPending=vr.MoveNext(), iPending=ir!=null && ir.MoveNext(), cPending=cr!=null && cr.MoveNext();
                while (vPending || iPending || cPending)
                {
                    yield return 0;
                    if (vPending) vPending=vr.MoveNext();
                    if (iPending) iPending=ir.MoveNext();
                    if (cPending) cPending=cr.MoveNext();
                }

                int slot=0;
                for (int j=first;j<=cursor;j++)
                {
                    var item=queue[j];
                    int begin=slot;
                    slot+=selected[item.key].Count;
                    int baseVertex=work[begin].vertexBase;
                    int countVertices=(slot<work.Count ? work[slot].vertexBase : vertexCount)-baseVertex;
                    CurrentVertexCount=countVertices;
                    var data=batchData;
                    if (first!=cursor)
                    {
                        data=new Vertex[countVertices];
                        Array.Copy(batchData,baseVertex,data,0,countVertices);
                    }
                    bool preserve=CanDisplace(settings,data);
                    if (preserve && !FullChunkBake && refreshSurface != null)
                    {
                        var pixels = new Color[((data.Length+MapWidth-1)/MapWidth)*MapWidth];
                        var extent = new Bounds((Vector3)data[0].position+origin,Vector3.zero);
                        for (int i=0;i<data.Length;i++)
                        {
                            var v=data[i];
                            pixels[i]=new Color(v.normal.x,v.normal.y,v.normal.z,v.position.y+origin.y);
                            extent.Encapsulate((Vector3)v.position+origin);
                        }
                        if (refreshSurface(item.key,pixels,extent))
                        {
                            ++completed;
                            if (deferred) yield return 1;
                            continue;
                        }
                    }
                    int[] triangles;
                    if (delaunay)
                    {
                        using var tin = new DelaunayBake(data,vertices,previousCircle,errorLimit);
                        tin.SetBiomeError(hasBiomes,biomeError);
                        foreach (var patch in work)
                            foreach (var wait in tin.Refine(patch,this)) yield return wait;
                        triangles = tin.output.ToArray();
                    }
                    else
                    {
                        int used=0;
                        for (int k=begin;k<slot;k++)
                        {
                            var patch=work[k];
                            int capacity=patch.cells.x*patch.cells.y*IndicesPerCell;
                            int word=k*CommandWords;
                            int count=Adaptive ? checked((int)commands[word]) : capacity;
                            if (Adaptive && (commands[word+1]!=1 || count%3!=0 || count>capacity))
                                throw new InvalidOperationException("Invalid adaptive terrain draw command.");
                            used+=count;
                        }
                        if (Adaptive) adaptiveCounts?.Add((item.key,used));
                        triangles=first==cursor && used==indexCount ? batchIndices : new int[used];
                        if (triangles!=batchIndices)
                        {
                            int dst=0;
                            for (int k=begin;k<slot;k++)
                            {
                                var patch=work[k];
                                int count=Adaptive ? (int)commands[k*CommandWords] : patch.cells.x*patch.cells.y*IndicesPerCell;
                                Array.Copy(batchIndices,patch.indexBase,triangles,dst,count);
                                dst+=count;
                            }
                        }
                    }
                    if (worker!=null)
                    {
                        ready.Add((item.key,data,triangles,preserve,baseVertex));
                        if (ready.Count==MaxApplyGroup)
                        {
                            while (worker.Full) yield return 0;
                            worker.SubmitHeight(ready);
                        }
                        continue;
                    }
                    if (baseVertex!=0)
                        for (int t=0;t<triangles.Length;t++) triangles[t]-=baseVertex;
                    fixedSurface=preserve;
                    var mesh=BuildMesh(settings,data,triangles);
                    mesh.name=ChunkName(item.key);
                    assign(item.key,mesh);
                    completed++;
                }
                if (ready.Count>0)
                {
                    while (worker.Full) yield return 0;
                    worker.SubmitHeight(ready);
                }
            }
        }
    }
}
