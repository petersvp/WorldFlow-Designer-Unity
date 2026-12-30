using System;
using System.Collections.Generic;
using PiDev.WorldFlow.Noise;
using PiDev.WorldFlow.Noise.Graph;
using UnityEngine;
using UnityEngine.Rendering;

namespace PiDev.WorldFlow.Terrain
{
    internal partial class TerrainMesher
    {
        const int HeightTileSide = 256;
        public int Subdivision { get; private set; } = 1;
        public bool deferred;
        public int completed;
        public int scheduled;
        public Vector3 focus;
        public Plane[] viewPlanes;
        public Matrix4x4 priorityMatrix;
        public Vector3? brush;
        public bool restrictView;
        bool ownsBakeShader;
        Texture2D heightLodMap;
        Vector4 lodRect;
        TerrainLodPaint heightPaint;
        float heightPitch;
        int heightRevision;
        void ReleaseLodTexture()
        {
            if (heightLodMap==null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(heightLodMap);
            else UnityEngine.Object.DestroyImmediate(heightLodMap);
            heightLodMap=null;
        }

        public void ConfigureView(TerrainFieldObject owner,Camera camera,List<Bounds> edits)
        {
            priorityMatrix = owner.transform.localToWorldMatrix;
            brush = edits != null && edits.Count > 0 ? edits[edits.Count-1].center : (Vector3?)null;
            restrictView = false;
            if (owner is HeightfieldObject height)
            {
                var settings = height.heightfieldSettings;
                var pin = owner.commonSettings.meshOriginTransform;
                if (pin != null && owner.commonSettings.meshOriginMode != MeshingOriginMode.ActiveCamera)
                {
                    camera = pin.GetComponent<Camera>();
                    if (camera==null) focus=owner.transform.InverseTransformPoint(pin.position);
                }
                restrictView = camera != null && settings.domainType == HeightfieldObject.HeightfieldDomainType.CameraArc &&
                    (settings.meshingMode == HeightfieldObject.MeshingMode.GeometryClipmaps ||
                     settings.meshingMode == HeightfieldObject.MeshingMode.UniformGrid);
            }
            if (camera!=null) focus=owner.transform.InverseTransformPoint(camera.transform.position);
            viewPlanes = camera != null ? GeometryUtility.CalculateFrustumPlanes(camera) : null;
        }

        float DelaunayLimit(Vertex sample,float error)
        {
            Vector2 xz = new(sample.uv.x,sample.uv.y);
            float distance = (xz-new Vector2(origin.x,origin.z)).magnitude;
            int level=baseLod;
            while (level < levels && distance >= lodDistance*(1<<(level-baseLod))) ++level;
            if (heightLodMap != null && heightLodMap.isReadable)
            {
                float u=(xz.x-lodRect.x)/lodRect.z,v=(xz.y-lodRect.y)/lodRect.w;
                if (u>=0 && u<=1 && v>=0 && v<=1)
                    level=TerrainLodRange.Bias(level,heightLodMap.GetPixelBilinear(u,v).r,levels);
            }
            return error*(1<<level)/(1<<baseLod);
        }

        // Full attribute equality preserves hard normals, tint seams, material cuts and UV splits.
        static (Vertex[] vertices,int[] indices) IndexSurface(Vertex[] input)
        {
            var lookup = new Dictionary<(Vector4,Vector4,Vector4,Vector4,Vector4,Vector4),int>();
            var output = new int[input.Length];
            int count = 0;
            for (int i=0;i<input.Length;i++)
            {
                var v = input[i];
                var key = (v.position,v.normal,v.tangent,v.uv,v.weights,v.ids);
                if (!lookup.TryGetValue(key,out int index))
                {
                    index = count++;
                    lookup.Add(key,index);
                    input[index] = v;
                }
                output[i] = index;
            }
            Array.Resize(ref input,count);
            return (input,output);
        }

        Dictionary<NFLGraphNodeResult,NFLGraphRegisterGpuProgram> ownedPrograms;

        int BindTerrainSamples(NFLGraphNodeResult result,int kernel,int count,out int node)
        {
            var previous=result.CachedProgram;
            try { return result.BindSamples(shader,kernel,count,out node); }
            finally
            {
                if (result.CachedProgram!=null && result.CachedProgram!=previous)
                {
                    ownedPrograms ??= new();
                    ownedPrograms[result]=result.CachedProgram;
                }
            }
        }

        void OwnBakeShader()
        {
            if (!chunkBake || ownsBakeShader) return;
            shader = UnityEngine.Object.Instantiate(shader);
            shader.hideFlags = HideFlags.HideAndDontSave;
            ownsBakeShader = true;
        }

        void ReleaseBakeShader()
        {
            if (!ownsBakeShader || shader == null) return;
            if (Application.isPlaying) UnityEngine.Object.Destroy(shader);
            else UnityEngine.Object.DestroyImmediate(shader);
            shader = null;
            ownsBakeShader = false;
        }

        public static void Finish(IEnumerable<int> steps)
        {
            foreach (int unused in steps) { }
        }

        public IEnumerable<int> Readback<T>(ComputeBuffer source,T[] target,int count,int stride) where T : struct
        {
            using var transfer=new BakeTrace($"count={count} stride={stride} bytes={(long)count*stride}");
            if (!deferred || !SystemInfo.supportsAsyncGPUReadback)
            {
                source.GetData(target,0,0,count);
                transfer.Result($"sync count={count}");
                yield break;
            }
            bool done = false, failed = false;
            AsyncGPUReadback.Request(source,checked(count*stride),0,request =>
            {
                failed = request.hasError;
                if (!failed) Unity.Collections.NativeArray<T>.Copy(request.GetData<T>(),target,count);
                done = true;
            });
            while (!done) yield return 0;
            transfer.Result($"async count={count} failed={failed}");
            if (failed) throw new InvalidOperationException("GPU terrain readback failed.");
        }

        IEnumerable<int> ReadCommands(uint[] target,int words)
        {
            using var transfer=new BakeTrace($"words={words} bytes={(long)words*sizeof(uint)}");
            if (!deferred || !SystemInfo.supportsAsyncGPUReadback)
            {
                drawArgs.GetData(target,0,0,words);
                transfer.Result($"sync words={words}");
                yield break;
            }
            bool done = false, failed = false;
            AsyncGPUReadback.Request(drawArgs,checked(words*sizeof(uint)),0,request =>
            {
                failed = request.hasError;
                if (!failed) Unity.Collections.NativeArray<uint>.Copy(request.GetData<uint>(),target,words);
                done = true;
            });
            while (!done) yield return 0;
            transfer.Result($"async words={words} failed={failed}");
            if (failed) throw new InvalidOperationException("GPU terrain count readback failed.");
        }

        bool Visible(Bounds box)
        {
            if (viewPlanes == null) return true;
            Vector3 e = box.extents, size = Vector3.zero;
            for (int i=0;i<3;i++)
                size[i] = Mathf.Abs(priorityMatrix[i,0])*e.x+Mathf.Abs(priorityMatrix[i,1])*e.y+Mathf.Abs(priorityMatrix[i,2])*e.z;
            return GeometryUtility.TestPlanesAABB(viewPlanes,new Bounds(priorityMatrix.MultiplyPoint3x4(box.center),size*2));
        }

        double Priority(Bounds box)
        {
            if (brush.HasValue)
            {
                var point=brush.Value;
                if (!densityOutput) point.y=box.center.y;
                if (box.Contains(point)) return -1;
            }
            double distance = box.SqrDistance(focus);
            return Visible(box) ? distance/(1+distance) : 1+distance;
        }

        void PrioritizeDensity(int first=0)
        {
            using var priorityTrace=new BakeTrace($"first={first} jobs={bakeJobs.Count} brush={brush}");
            if (!deferred) { priorityTrace.Result("not deferred"); return; }
            var scores = new Dictionary<Vector3Int,double>();
            var size = Vector3.one*(OutputSide*voxel);
            for (int i=first;i<bakeJobs.Count;i++)
            {
                var b=bakeJobs[i];
                var key = b.start/OutputSide;
                if (scores.ContainsKey(key)) continue;
                var box=new Bounds(fieldMin+(Vector3)(key*OutputSide)*voxel+size*0.5f,size);
                scores.Add(key,!FullChunkBake && brush.HasValue ? box.SqrDistance(brush.Value) : Priority(box));
            }
            bakeJobs.Sort(first,bakeJobs.Count-first,Comparer<DensityChunk>.Create((a,b) =>
            {
                var x=a.start/OutputSide; var y=b.start/OutputSide;
                int order=scores[x].CompareTo(scores[y]);
                if (order!=0) return order;
                if (x.z!=y.z) return x.z.CompareTo(y.z);
                return x.y!=y.y ? x.y.CompareTo(y.y) : x.x.CompareTo(y.x);
            }));
            priorityTrace.Result($"ranked={scores.Count} firstKey={(first<bakeJobs.Count?bakeJobs[first].start/OutputSide:default)}");
        }

        // Probe one bounded window of off-screen work at a time. Never exclude a
        // chunk on a negative prediction and never split the pieces of one output.
        const int ProbeWindow = 256, Corners = 8;
        ComputeBuffer probeOrigins, probes;
        IEnumerable<int> ProbeVolume(int start,Action<int> advance)
        {
            using var probeTrace=new BakeTrace($"start={start} jobs={bakeJobs.Count}");
            advance(bakeJobs.Count);
            if (Subdivision!=1 || !deferred || !FullChunkBake || viewPlanes==null) { probeTrace.Result($"disabled next={bakeJobs.Count}"); yield break; }
            PiDev.WorldFlow.Noise.Graph.NFLGraphNodeResult graph=null;
            foreach (var layer in densityLayers)
            {
                if (layer is NoiseGraphDensityFieldLayer d && d.domain==NoiseGraphDensityFieldLayer.Domain.Volume)
                {
                    graph=d.field;
                    SetProbe(d.frequency,d.amplitude,d.bias,d.dataOffset);
                    break;
                }
                if (layer is NoiseGraphHermiteLayer h && h.domain==NoiseGraphDensityFieldLayer.Domain.Volume)
                {
                    graph=h.field;
                    SetProbe(h.frequency,h.amplitude,h.bias,h.dataOffset);
                    break;
                }
            }
            if (graph==null) { probeTrace.Result($"no graph next={bakeJobs.Count}"); yield break; }
            var size=Vector3.one*(n*voxel);
            var positions=new List<Vector3Int>(ProbeWindow);
            int end=start;
            while (end<bakeJobs.Count && positions.Count<ProbeWindow)
            {
                var key=bakeJobs[end].start/n;
                if (Visible(new Bounds(fieldMin+(Vector3)(key*n)*voxel+size*.5f,size)))
                {
                    if (end==start) { advance(start+1); probeTrace.Result($"skip next={start+1}"); yield break; }
                    break;
                }
                positions.Add(key*n);
                do { ++end; } while (end<bakeJobs.Count && bakeJobs[end].start/n==key);
            }
            advance(end);
            if (positions.Count<2) { probeTrace.Result($"positions={positions.Count} next={end}"); yield break; }
            int total=positions.Count*Corners;
            Reserve(ref probeOrigins,positions.Count,3*sizeof(int));
            Reserve(ref probes,total,sizeof(float));
            probeOrigins.SetData(positions);
            int kernel=ResolveKernel("ProbeVolume");
            shader.SetBuffer(kernel,"_ProbeOrigins",probeOrigins);
            shader.SetBuffer(kernel,"_Probes",probes);
            int batch=BindTerrainSamples(graph,kernel,total,out int node);
            shader.SetInt("_Node",node);
            for (int first=0;first<total;first+=batch)
            {
                int count=Math.Min(batch,total-first);
                shader.SetInt("_First",first);
                shader.SetInt("_Count",count);
                Submit(shader,kernel,(count+Threads-1)/Threads);
            }
            var values=new float[total];
            foreach (var wait in Readback(probes,values,total,sizeof(float))) yield return wait;
            var ranks=new Dictionary<Vector3Int,int>();
            for (int i=0;i<positions.Count;i++)
            {
                bool mixed=false;
                for (int j=1;j<Corners;j++)
                    mixed |= (values[i*Corners+j]>0)!=(values[i*Corners]>0);
                ranks.Add(positions[i]/n,i+(mixed ? 0 : positions.Count));
            }
            bakeJobs.Sort(start,end-start,Comparer<DensityChunk>.Create((a,b)=>
                ranks[a.start/n].CompareTo(ranks[b.start/n])));
                probeTrace.Result($"ranked={ranks.Count} next={end}");

            void SetProbe(float frequency,float amplitude,float bias,Vector3 offset)
            {
                shader.SetFloat("_Frequency",frequency);
                shader.SetFloat("_Amplitude",amplitude);
                shader.SetFloat("_Bias",bias);
                shader.SetVector("_Offset",offset);
            }
        }

        public string ChunkName(Vector3Int key)
        {
            if (Subdivision == 1) return $"C({key.x},{key.y},{key.z})";
            return FormattableString.Invariant($"Cs({key.x/(double)Subdivision},{key.y/(double)Subdivision},{key.z/(double)Subdivision})");
        }
    }
}
