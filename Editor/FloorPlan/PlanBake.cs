using System.Linq;
using PiDev.WorldFlow.FloorPlan;
using UnityEditor;
using UnityEngine;

namespace PiDev.WorldFlow.Editor
{
    internal static class PlanBake
    {
        internal static void Bake(DrawingPlan plan)
        {
            string path=EditorUtility.SaveFilePanelInProject("Bake FloorPlan",plan.name+" Bake","asset","Choose a new mesh asset.");
            if (string.IsNullOrEmpty(path)) return;
            path=AssetDatabase.GenerateUniqueAssetPath(path);
            plan.Rebuild();
            int group=Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Bake FloorPlan");
            GameObject root=null;
            foreach (var output in plan.outputs.Values)
            foreach (var partition in output.patches.Where(p=>!p.bypass).GroupBy(p=>p.partition))
            {
                var fallback=plan.defaultMaterial;
                if (fallback==null) fallback=AssetDatabase.GetBuiltinExtraResource<Material>("Default-Material.mat");
                var mesh=PlanOutput.Render(partition,fallback,out var palette);
                mesh.name=output.name+" "+partition.Key;
                if (root==null)
                {
                    AssetDatabase.CreateAsset(mesh,path);
                    root=new GameObject(plan.name+" Bake");
                    Undo.RegisterCreatedObjectUndo(root,"Bake FloorPlan");
                    root.transform.SetParent(plan.transform,false);
                    root.transform.localRotation=output.transform.localRotation;
                }
                else AssetDatabase.AddObjectToAsset(mesh,path);
                var go=new GameObject(mesh.name,typeof(MeshFilter),typeof(MeshRenderer)) { layer=output.gameObject.layer };
                go.transform.SetParent(root.transform,false);
                go.GetComponent<MeshFilter>().sharedMesh=mesh;
                if (mesh.vertexCount>0) go.AddComponent<MeshCollider>().sharedMesh=mesh;
                go.GetComponent<MeshRenderer>().sharedMaterials=palette;
                Undo.RegisterCreatedObjectUndo(go,"Bake plan patch");
            }
            if (root!=null)
            {
                Undo.RecordObject(plan,"Use baked FloorPlan");
                plan.enabled=false;
                PrefabUtility.RecordPrefabInstancePropertyModifications(plan);
                Selection.activeGameObject=root;
            }
            Undo.CollapseUndoOperations(group);
        }
    }
}
