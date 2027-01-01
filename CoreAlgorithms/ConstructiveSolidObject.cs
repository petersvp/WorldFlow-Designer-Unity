using System;
using System.Collections.Generic;
using System.Linq;
using PiDev.WorldFlow.Core;
using PiDev.TileVox.Meshing;
using UnityEngine;
using UnityEngine.Rendering;

namespace PiDev.WorldFlow.CSG
{
    [ExecuteAlways]
    public class ConstructiveSolidObject : CanvasObject, IPolygonProvider
    {
        public enum EvaluationMode { GpuChunks, CpuPolygons }
        public EvaluationMode evaluation;
        [Min(.01f)] public float chunkSize=16;
        [Range(1,16)] public int concurrentChunks=4;
        [Range(1,32)] public int roundsPerUpdate=16;
        [Range(1,4096)] public int jobsPerRound=256;
        [Range(1,128)] public int scratchMegabytes=16;
        public Material defaultMaterial;
        public struct ChunkProgress
        {
            public Vector3Int key;
            public Mesh mesh;
            public int passes;
            public uint operations,pending;
            public string state,error;
        }
        [NonSerialized] GpuBrushChunks gpu;
        [NonSerialized] BoundsInt? window;
        [NonSerialized] public string evaluationStatus;
        public int ChunkCount=>gpu!=null?gpu.Count:0;
        public int PendingChunks=>gpu!=null?gpu.Pending:0;
        /// <summary>Owner-local integer chunk coordinates, exclusive upper bound.
        /// Pass null to evaluate the full authored region. No caps at streaming borders.</summary>
        public void SetChunkWindow(BoundsInt? region)
        {
            if (Nullable.Equals(window,region)) return;
            window=region;
            dirty=true;
        }
        // Borrowed scene meshes can be replaced on the next publication.
        // Use Evaluate for ordered polygon loops and adjacency.
        public IEnumerable<ChunkProgress> GetChunkProgress()=>gpu!=null?gpu.Progress():Array.Empty<ChunkProgress>();
        [NonSerialized] public List<BrushFace> polygons = new();
        [NonSerialized] public List<BrushFace> intersections = new();
        [NonSerialized] public bool dirty=true;
        [Serializable]
        class Output
        {
            public Vector3Int key;
            public MeshFilter filter;
            public MeshRenderer renderer;
            public Mesh authored;
            [NonSerialized] public Mesh runtime;
            [NonSerialized] public Material[] originalMaterials;
            [NonSerialized] public Vector3 originalPosition;
            [NonSerialized] public bool temporary,overridden,createdHere;
        }

        [SerializeField,HideInInspector] Transform meshRoot;
        [SerializeField,HideInInspector] List<Output> outputs=new();
        [NonSerialized] readonly Dictionary<Vector3Int,Output> lookup=new();
        [NonSerialized] bool temporaryRoot;
        [NonSerialized] List<Island> islands=new();

        // Connected operand bounds include cutters, even when a cutter hides
        // its target entirely. Moving it can split an island or join two.
        class Island
        {
            public Bounds bounds;
            public readonly List<(int order, BrushShape shape, List<BrushFace> faces)> inputs=new();
            public List<BrushFace> result=new(), contacts=new();

            public void Evaluate(bool contactsOnly)
            {
                bool surface=false;
                int last=contactsOnly?inputs.FindLastIndex(item=>item.shape.metadataOnly):inputs.Count-1;
                for (int i=0;i<=last;i++)
                {
                    var (_,shape,faces)=inputs[i];
                    if (shape.metadataOnly) BrushBoolean.Combine(result,faces,false,surface,contacts);
                    else
                    {
                        if (shape.kind==BrushKind.Mesh) surface=shape.surfaceOnly;
                        result=BrushBoolean.Combine(result,faces,shape.operation==BrushOperation.Difference,surface);
                    }
                }
                if (contactsOnly) return;
                for (int i=0;i<result.Count;i++) result[i]=result[i].Fragment(new(result[i].loop));
                BrushBoolean.Stitch(result);
            }
        }

        void OnEnable()
        {
            lookup.Clear();
            if (meshRoot!=null && meshRoot.parent!=transform) meshRoot=null;
            for (int i=outputs.Count-1;i>=0;i--)
            {
                var view=outputs[i];
                if (meshRoot==null || view.filter==null || view.renderer==null ||
                    view.filter.transform.parent!=meshRoot || view.renderer.gameObject!=view.filter.gameObject)
                {
                    outputs.RemoveAt(i);
                    continue;
                }
                lookup[view.key]=view;
                GeneratedMeshCollider.Bind(view.filter,view.filter.sharedMesh);
            }
            dirty=true;
        }
        void OnValidate() => dirty=true;
        void LateUpdate()
        {
            if (gpu!=null && gpu.Pending>0 && (meshRoot==null || meshRoot.parent!=transform))
            {
                gpu.Dispose();
                gpu=null;
                dirty=false;
                evaluationStatus="Cancelled because [Meshes] was removed or moved.";
                return;
            }
            if (dirty) Rebuild();
            if (gpu!=null && gpu.Pending>0) gpu.Tick();
        }
        void OnDisable()
        {
            gpu?.Dispose();
            gpu=null;
            for (int i=outputs.Count-1;i>=0;i--)
            {
                var view=outputs[i];
                if (!view.overridden) continue;
                if (view.temporary) { RemoveOutput(view); continue; }
                if (view.filter!=null)
                {
                    view.filter.transform.localPosition=view.originalPosition;
                    view.filter.sharedMesh=view.authored;
                    GeneratedMeshCollider.Bind(view.filter,view.authored);
                }
                if (view.renderer!=null) view.renderer.sharedMaterials=view.originalMaterials;
                if (view.runtime!=null) Destroy(view.runtime);
                view.runtime=null;
                view.originalMaterials=null;
                view.overridden=false;
            }
            if (temporaryRoot && meshRoot!=null)
            {
                Destroy(meshRoot.gameObject);
                meshRoot=null;
                temporaryRoot=false;
            }
        }

        void MarkOutputDirty()
        {
#if UNITY_EDITOR
            if (Application.IsPlaying(gameObject)) return;
            UnityEditor.EditorUtility.SetDirty(this);
            if (gameObject.scene.IsValid()) UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(gameObject.scene);
#endif
        }

        static void ReleaseOwned(UnityEngine.Object item)
        {
            if (item==null) return;
#if UNITY_EDITOR
            if (UnityEditor.EditorUtility.IsPersistent(item)) return;
#endif
            if (Application.isPlaying) Destroy(item); else DestroyImmediate(item);
        }

        void RemoveOutput(Output view)
        {
            outputs.Remove(view);
            lookup.Remove(view.key);
            if (view.filter!=null && meshRoot!=null && view.filter.transform.parent==meshRoot)
                ReleaseOwned(view.filter.gameObject);
            ReleaseOwned(view.runtime);
            if (view.createdHere) ReleaseOwned(view.authored);
            MarkOutputDirty();
        }

        internal void PruneOutputs(ICollection<Vector3Int> keys)
        {
            for (int i=outputs.Count-1;i>=0;i--)
            {
                var view=outputs[i];
                if (keys!=null && keys.Contains(view.key)) continue;
                SetOutput(view.key,default,null,null);
            }
        }

        void PrepareOutputRoot()
        {
            if (meshRoot!=null)
            {
                if (meshRoot.parent!=transform) throw new InvalidOperationException("CSG [Meshes] was moved outside its owner.");
                return;
            }
            if (transform.Find("[Meshes]")!=null) throw new InvalidOperationException("An unrelated [Meshes] child occupies the CSG output path.");
            meshRoot=new GameObject("[Meshes]") { layer=gameObject.layer }.transform;
            meshRoot.SetParent(transform,false);
            temporaryRoot=Application.IsPlaying(gameObject);
        }

        internal void SetOutput(Vector3Int key,Vector3 position,Mesh mesh,Material[] materials)
        {
            bool playing=Application.IsPlaying(gameObject);
            if (lookup.TryGetValue(key,out var view) && (view.filter==null || view.renderer==null))
            {
                RemoveOutput(view);
                view=null;
            }
            if (mesh==null)
            {
                if (view==null) return;
                if (!playing || view.temporary) { RemoveOutput(view); return; }
            }
            if (view==null)
            {
                if (meshRoot==null || meshRoot.parent!=transform)
                {
                    Terrain.BakeTrace.Log($"WorldFlow CSG output dropped chunk={key} because [Meshes] is missing.");
                    ReleaseOwned(mesh);
                    return;
                }
                var child=new GameObject(mesh.name) { layer=gameObject.layer };
                child.transform.SetParent(meshRoot,false);
                view=new Output { key=key,filter=child.AddComponent<MeshFilter>(),
                    renderer=child.AddComponent<MeshRenderer>(),temporary=playing };
                outputs.Add(view);
                lookup.Add(key,view);
            }
            var filter=view.filter;
            Mesh previous=null;
            if (playing)
            {
                if (!view.overridden)
                {
                    view.originalMaterials=view.renderer.sharedMaterials;
                    view.originalPosition=filter.transform.localPosition;
                    view.overridden=true;
                }
                previous=view.runtime;
                view.runtime=mesh;
            }
            else
            {
                if (view.createdHere) previous=view.authored;
                view.authored=mesh;
                view.createdHere=true;
            }
            if (mesh!=null)
            {
                filter.name=mesh.name;
                filter.transform.localPosition=position;
                view.renderer.sharedMaterials=materials;
            }
            filter.sharedMesh=mesh;
            GeneratedMeshCollider.Bind(filter,mesh);
            ReleaseOwned(previous);
            MarkOutputDirty();
        }

        IEnumerable<(BrushSource source,BrushShape shape)> Operands() =>
            from source in BrushSource.Sources(this)
            from shape in source.shapes.entries
            where shape.visible
            select (source,shape);

        public void Evaluate()=>EvaluateOperands(Operands(),false);

        void EvaluateOperands(IEnumerable<(BrushSource source,BrushShape shape)> operands,bool contactsOnly)
        {
            polygons=new();
            intersections.Clear();
            if (!isEnabled) return;
            var next=new List<Island>();
            int order=0;
            bool haveMesh=false;
            foreach (var (source,shape) in operands)
            {
                var matrix=transform.worldToLocalMatrix*source.transform.localToWorldMatrix;
                var faces=BrushBoolean.Generate(shape,matrix,shape.id);
                if (faces.Count==0) continue;
                if (shape.kind==BrushKind.Mesh)
                {
                    if (haveMesh || (!shape.metadataOnly && shape.surfaceOnly && order!=0))
                    { shape.error="Use one mesh. Put an open surface first."; continue; }
                    if (!shape.metadataOnly) haveMesh=true;
                }
                var island=new Island { bounds=BrushBoolean.BoundsOf(faces) };
                island.inputs.Add((order++,shape,faces));
                for (int i=next.Count-1;i>=0;i--)
                {
                    if (!island.bounds.Intersects(next[i].bounds)) continue;
                    island.bounds.Encapsulate(next[i].bounds);
                    island.inputs.AddRange(next[i].inputs);
                    next.RemoveAt(i);
                }
                next.Add(island);
            }
            foreach (var island in next)
            {
                if (contactsOnly && !island.inputs.Exists(item=>item.shape.metadataOnly)) continue;
                island.inputs.Sort((a,b)=>a.order.CompareTo(b.order));
                var cached=islands.Find(old=>old.inputs.SequenceEqual(island.inputs));
                if (cached==null) island.Evaluate(contactsOnly);
                else { island.result=cached.result; island.contacts=cached.contacts; }
                intersections.AddRange(island.contacts);
                if (contactsOnly) continue;
                int offset=polygons.Count;
                foreach (var f in island.result)
                {
                    var face=f.Fragment(f.loop);
                    foreach (int neighbor in f.neighbors) face.neighbors.Add(offset+neighbor);
                    polygons.Add(face);
                }
            }
            if (!contactsOnly) islands=next;
        }

        public void Rebuild()
        {
            dirty=false;
            if (!isEnabled)
            {
                Terrain.BakeTrace.Log("CSG rebuild skipped because the object is disabled.");
                gpu?.Dispose();
                gpu=null;
                PruneOutputs(null);
                polygons.Clear(); intersections.Clear(); islands.Clear();
                evaluationStatus="Disabled";
                return;
            }
            var operands=Operands().ToList();
            bool meshOperand=operands.Exists(item=>!item.shape.metadataOnly && item.shape.kind==BrushKind.Mesh);
            bool useGpu=evaluation==EvaluationMode.GpuChunks && !meshOperand;
            Terrain.BakeTrace.Log(
                $"CSG route evaluation={evaluation} operands={operands.Count} meshOperand={meshOperand} solver={(useGpu?"GPU":"CPU")}");
            Material fallback=defaultMaterial;
            if (fallback==null && GraphicsSettings.currentRenderPipeline!=null)
                fallback=GraphicsSettings.currentRenderPipeline.defaultMaterial;
#if UNITY_EDITOR
            if (fallback==null) fallback=UnityEditor.AssetDatabase.GetBuiltinExtraResource<Material>("Default-Material.mat");
#endif
            if (useGpu)
            {
                polygons.Clear(); intersections.Clear(); islands.Clear();
                if (gpu!=null && gpu.Size!=chunkSize) { gpu.Dispose(); gpu=null; }
                if (gpu==null)
                {
                    var shader=Resources.Load<ComputeShader>("wfCSG/BrushBoolean");
                    if (shader==null || !SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback)
                    {
                        evaluationStatus="GPU solver unavailable. Select CPU Polygons to evaluate this object.";
                        Terrain.BakeTrace.Error(evaluationStatus,this);
                        return;
                    }
                    gpu=new GpuBrushChunks(this,shader);
                }
                evaluationStatus="GPU convex chunks";
                gpu.UpdateInputs(operands,fallback,window);
                if (gpu.Pending>0) PrepareOutputRoot();
                // Probes read the solid at their position in authoring order.
                // Never send them to the render solver or publish CPU polygons.
                int lastProbe=operands.FindLastIndex(item=>item.shape.metadataOnly);
                if (lastProbe>=0)
                {
                    EvaluateOperands(operands.Take(lastProbe+1),true);
                    evaluationStatus+=" + CPU contacts";
                }
                return;
            }
            gpu?.Dispose();
            gpu=null;
            evaluationStatus=meshOperand?"CPU polygons (mesh operand)":"CPU polygons";
            EvaluateOperands(operands,false);
            var materials=new List<Material>();
            var result=new StructureMesherResult3D { Ngons=new List<NgonFace>() };
            foreach (var f in polygons)
            {
                Material material=f.material!=null?f.material:fallback;
                int slot=materials.IndexOf(material);
                if (slot<0) { slot=materials.Count; materials.Add(material); }
                result.Ngons.Add(new NgonFace(f.loop,uint.MaxValue,(uint)slot));
            }
            if (polygons.Count==0) { PruneOutputs(null); return; }
            PruneOutputs(new[] { Vector3Int.zero });
            PrepareOutputRoot();
            var mesh=MeshUtils.ToUnityTriangleMesh(result,out var ids);
            mesh.name="WorldFlow CSG";
            SetOutput(Vector3Int.zero,Vector3.zero,mesh,Array.ConvertAll(ids,id=>materials[(int)id]));
        }
    }
}
