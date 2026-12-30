using System;
using System.Collections.Generic;
using PiDev.TileVox.Meshing;
using PiDev.WorldFlow.Core;
using UnityEngine;

namespace PiDev.WorldFlow.FloorPlan
{
    [RequireComponent(typeof(MeshFilter),typeof(MeshRenderer))]
    public class PlanOutput : MonoBehaviour, ISplineProvider, IPolygonProvider, IVolumeProvider
    {
        [NonSerialized] public List<ResolvedPatch> patches=new();
        [NonSerialized] public List<PlanSlot> slots=new();
        [NonSerialized] public BasicPointsVolume volume=new();
        [HideInInspector] public string source;
        [HideInInspector] public Mesh generated;
        [NonSerialized] bool createdHere;
        [NonSerialized] public int revision;

        public IVolume GetVolume()=>volume;

        // Keep the editable provider loop intact. Only the render boundary
        // tessellates, so proxy meshes and polygon builders share provenance.
        static void Append(StructureMesherResult3D result,ResolvedPatch patch,uint slot)
        {
            int n=Mathf.Max(1,patch.tessellation);
            var loop=patch.face.loop;
            if (n==1 && patch.displacement==0)
            {
                result.Ngons.Add(new NgonFace(loop,uint.MaxValue,slot));
                return;
            }
            MeshVertex Detail(MeshVertex v)
            {
                float height=1;
                var map=patch.displacementMap;
                if (map!=null && map.isReadable)
                    height=map.GetPixelBilinear(v.uv0.x*patch.tiling.x,v.uv0.y*patch.tiling.y).r;
                v.position+=v.normal*(patch.displacement*height);
                return v;
            }
            MeshVertex Mix(MeshVertex a,MeshVertex b,float t)
            {
                a.position=Vector3.Lerp(a.position,b.position,t);
                a.uv0=Vector4.Lerp(a.uv0,b.uv0,t);
                a.color=Color.Lerp(a.color,b.color,t);
                a.normal=Vector3.Lerp(a.normal,b.normal,t).normalized;
                return a;
            }
            if (loop.Count==4)
            {
                MeshVertex Grid(int x,int y)
                {
                    float u=(float)x/n,v=(float)y/n;
                    return Detail(Mix(Mix(loop[0],loop[1],u),Mix(loop[3],loop[2],u),v));
                }
                for (int j=0;j<n;j++)
                for (int i=0;i<n;i++)
                    result.Quads.Add(new Face(Grid(i,j),Grid(i+1,j),Grid(i+1,j+1),Grid(i,j+1),uint.MaxValue,slot));
                return;
            }
            foreach (var tri in new NgonFace(loop,uint.MaxValue,slot).Triangulate())
            {
                MeshVertex Point(int x,int y)
                {
                    float u=x+y==0?0:(float)y/(x+y);
                    return Detail(Mix(tri.a,Mix(tri.b,tri.c,u),(float)(x+y)/n));
                }
                for (int y=0;y<n;y++)
                for (int x=0;x<n-y;x++)
                {
                    result.Triangles.Add(new TriangleFace(Point(x,y),Point(x+1,y),Point(x,y+1),uint.MaxValue,slot));
                    if (x+y<n-1) result.Triangles.Add(new TriangleFace(Point(x+1,y),Point(x+1,y+1),Point(x,y+1),uint.MaxValue,slot));
                }
            }
        }

        public static Mesh Render(IEnumerable<ResolvedPatch> surfaces,Material fallback,out Material[] materials)
        {
            var result=new StructureMesherResult3D { Ngons=new List<NgonFace>(),Quads=new List<Face>(),Triangles=new List<TriangleFace>() };
            var palette=new List<Material>();
            foreach (var patch in surfaces)
            {
                if (patch.bypass) continue;
                var face=patch.face;
                var mat=face.material!=null?face.material:fallback;
                int slot=palette.IndexOf(mat);
                if (slot<0) { slot=palette.Count; palette.Add(mat); }
                Append(result,patch,(uint)slot);
            }
            var mesh=MeshUtils.ToUnityTriangleMesh(result,out var ids);
            materials=Array.ConvertAll(ids,i=>palette[(int)i]);
            return mesh;
        }

        public void Build(Material fallback)
        {
            var mesh=Render(patches,fallback,out var materials);
            mesh.name=gameObject.name;
            Release();
            generated=mesh;
            createdHere=true;
            var filter=GetComponent<MeshFilter>();
            filter.sharedMesh=mesh;
            GeneratedMeshCollider.Bind(filter,mesh);
            GetComponent<MeshRenderer>().sharedMaterials=materials;
        }

        public void Release()
        {
            if (generated==null) return;
            if (TryGetComponent<MeshFilter>(out var filter) && filter.sharedMesh==generated)
            {
                GeneratedMeshCollider.Bind(filter,null);
                filter.sharedMesh=null;
            }
#if UNITY_EDITOR
            if (UnityEditor.EditorUtility.IsPersistent(generated)) { generated=null; return; }
#endif
            if (createdHere)
            {
                if (Application.isPlaying) Destroy(generated); else DestroyImmediate(generated);
            }
            createdHere=false;
            generated=null;
        }
        protected virtual void OnDestroy()=>Release();
    }
}
