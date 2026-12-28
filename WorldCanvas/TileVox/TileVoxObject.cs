using PiDev.TileVox;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using PiDev.WorldFlow.Core;
using PiDev.WorldFlow.Terrain;

namespace PiDev.WorldFlow.TileVox
{
    /// <summary>Canvas object for TileVox maps and related block-meshed voxel data.</summary>
    public class TileVoxObject : CanvasObject
    {
        public TileMapAsset tileMap;
        [Min(1)] public int chunkSize = 16;
        public List<Material> materials = new();
        public bool collisions;
        [SerializeField,HideInInspector] Transform root;
        [System.Serializable]
        class Output
        {
            public Vector3Int key;
            public MeshFilter filter;
            public Mesh surface, collision;
        }
        [SerializeField,HideInInspector] List<Output> outputs = new();
        static readonly Vector3Int[] directions = { Vector3Int.right, Vector3Int.left,
            Vector3Int.up, Vector3Int.down, Vector3Int.forward, Vector3Int.back };

        static T Part<T>(Tile.MeshComponents<T> mesh,int side) where T:new() => side switch
        {
            0 => mesh.positiveX, 1 => mesh.negativeX, 2 => mesh.positiveY,
            3 => mesh.negativeY, 4 => mesh.positiveZ, 5 => mesh.negativeZ, _ => mesh.center
        };

        public IEnumerable<int> BakeChunks(Camera camera)
        {
            if (ChunkDebug.Enabled) ChunkDebug.Log(this,"TileVox mesher start");
            if (tileMap == null || chunkSize <= 0) yield break;
            var cells = new Dictionary<Vector3Int,Tile>();
            var layers = GetComponentsInChildren<PaintTileVoxLayer>();
            for (int i=layers.Length-1;i>=0;i--)
            {
                var layer = layers[i];
                if (!layer.isEnabled || !layer.isActiveAndEnabled || layer.GetComponentInParent<CanvasObject>() != this) continue;
                foreach (var cell in layer.cells)
                {
                    if (cell.tile<0) cells.Remove(cell.position);
                    else if (cell.tile<tileMap.tiles.Count && tileMap.tiles[cell.tile]!=null)
                        cells[cell.position]=tileMap.tiles[cell.tile];
                }
            }
            var chunks = new Dictionary<Vector3Int,List<Vector3Int>>();
            foreach (var p in cells.Keys)
            {
                var key = Vector3Int.FloorToInt((Vector3)p/chunkSize);
                if (!chunks.TryGetValue(key,out var list)) chunks.Add(key,list=new());
                list.Add(p);
            }
            var keys = new List<Vector3Int>(chunks.Keys);
            if (ChunkDebug.Enabled) ChunkDebug.Keys(this,"TileVox requested",keys);
            var dimensions = tileMap.bounds.size;
            if (camera != null)
            {
                var focus = transform.InverseTransformPoint(camera.transform.position);
                float Distance(Vector3Int k) => (Vector3.Scale((Vector3)k*chunkSize,dimensions)-focus).sqrMagnitude;
                keys.Sort((a,b)=>Distance(a).CompareTo(Distance(b)));
            }
            var slots = materials.Count>0 ? materials.ToArray() : new[]{tileMap.appearanceSettings.material};
            var lookup = new Dictionary<Vector3Int,Output>();
            for (int i=outputs.Count-1;i>=0;i--)
            {
                var o=outputs[i];
                if (o.filter!=null && chunks.ContainsKey(o.key)) { lookup[o.key]=o; continue; }
                if (o.filter!=null && o.filter.transform.parent==root && o.filter.sharedMesh==o.surface)
                    DestroyImmediate(o.filter.gameObject);
                if (o.surface!=null) DestroyImmediate(o.surface);
                if (o.collision!=null) DestroyImmediate(o.collision);
                outputs.RemoveAt(i);
            }
            foreach (var key in keys)
            {
                if (ChunkDebug.Enabled) ChunkDebug.Log(this,$"TileVox meshing C({key.x},{key.y},{key.z})");
                var positions=new List<Vector3>();
                var normals=new List<Vector3>();
                var tangents=new List<Vector4>();
                var colors=new List<Color>();
                var uv=new List<Vector4>();
                var indices=new List<int>[slots.Length];
                for (int i=0;i<indices.Length;i++) indices[i]=new();
                var hull=new List<Vector3>();
                foreach (var p in chunks[key])
                {
                    var tile=cells[p];
                    var offset=Vector3.Scale(p,dimensions);
                    for (int side=-1;side<directions.Length;side++)
                    {
                        if (side>=0 && cells.TryGetValue(p+directions[side],out var neighbor) &&
                            neighbor.tileMode==TileMode.Volume && Part(neighbor.mainMesh,side^1).triangles.Count>0) continue;
                        foreach (var triangle in Part(tile.mainMesh,side).triangles)
                        {
                            if (triangle.face.isMarkedForDeletion) continue;
                            var batch=indices[Mathf.Clamp(triangle.face.materialId,0,slots.Length-1)];
                            Add(triangle.a); Add(triangle.b); Add(triangle.c);
                            void Add(Tile.Vertex v)
                            {
                                batch.Add(positions.Count);
                                positions.Add(offset+v.position);
                                normals.Add(v.normal); tangents.Add(v.tangent); colors.Add(v.color); uv.Add(v.uv);
                                if (collisions && !tile.hasCustomCollider) hull.Add(offset+v.position);
                            }
                        }
                        if (collisions && tile.hasCustomCollider)
                            foreach (var tri in Part(tile.collisionMesh,side).triangles)
                            {
                                hull.Add(offset+tri.a); hull.Add(offset+tri.b); hull.Add(offset+tri.c);
                            }
                    }
                }
                if (!lookup.TryGetValue(key,out var output))
                {
                    if (root==null)
                    {
                        root=new GameObject("[Meshes]").transform;
                        root.SetParent(transform,false);
                    }
                    var child=new GameObject($"C({key.x},{key.y},{key.z})");
                    child.transform.SetParent(root,false);
                    output=new Output { key=key, filter=child.AddComponent<MeshFilter>() };
                    child.AddComponent<MeshRenderer>();
                    outputs.Add(output);
                }
                if (output.filter.sharedMesh!=null && output.filter.sharedMesh!=output.surface) continue;
                if (output.surface==null) output.surface=new Mesh {name=output.filter.name,indexFormat=IndexFormat.UInt32};
                var mesh=output.surface;
                mesh.Clear();
                mesh.SetVertices(positions); mesh.SetNormals(normals); mesh.SetTangents(tangents);
                mesh.SetColors(colors); mesh.SetUVs(0,uv);
                mesh.subMeshCount=slots.Length;
                for (int i=0;i<indices.Length;i++) mesh.SetTriangles(indices[i],i);
                output.filter.sharedMesh=mesh;
                output.filter.GetComponent<MeshRenderer>().sharedMaterials=slots;
                var collider=output.filter.GetComponent<MeshCollider>();
                if (collider!=null && collider.sharedMesh==output.collision) collider.sharedMesh=null;
                if (hull.Count>0)
                {
                    if (collider==null) collider=output.filter.gameObject.AddComponent<MeshCollider>();
                    if (output.collision==null) output.collision=new Mesh {name=mesh.name+" collision",indexFormat=IndexFormat.UInt32};
                    var order=new int[hull.Count];
                    for (int i=0;i<order.Length;i++) order[i]=i;
                    output.collision.Clear();
                    output.collision.SetVertices(hull);
                    output.collision.SetTriangles(order,0);
                    collider.sharedMesh=output.collision;
                }
                yield return 1;
            }
        }
    }
}
