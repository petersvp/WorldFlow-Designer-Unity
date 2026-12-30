using UnityEngine;

namespace PiDev.WorldFlow.Core
{
    internal static class GeneratedMeshCollider
    {
        internal static void Bind(MeshFilter filter,Mesh mesh)
        {
            if (mesh!=null && (mesh.vertexCount==0 || mesh.subMeshCount==0)) mesh=null;
            if (!filter.TryGetComponent<MeshCollider>(out var collider))
            {
                if (mesh==null) return;
                collider=filter.gameObject.AddComponent<MeshCollider>();
            }
            if (collider.sharedMesh!=mesh) collider.sharedMesh=mesh;
        }
    }
}
