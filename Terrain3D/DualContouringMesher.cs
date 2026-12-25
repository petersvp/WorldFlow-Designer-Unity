using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    internal partial class TerrainMesher
    {
        ComputeBuffer contourNodes;

        // A node occupies six float4s, exactly the output vertex stride. Once
        // collapse decisions are complete the same allocation becomes the leaf
        // vertex array. The connectivity kernels only read that second layout.
        void BuildContour(TerrainFieldObject owner)
        {
            int cells = Volume(grid);
            Reserve(ref contourNodes,cells,VertexStride);
            int side = 1 << maxLevel;
            shader.SetInt("_MaxSide",side);
            shader.SetFloat("_ContourError",contour.maxGeometricError);
            shader.SetFloat("_CreaseCos",Mathf.Cos(contour.creaseAngle*Mathf.Deg2Rad));
            RunNodes(NodeKernel("HermiteCells",field));
            foreach (var layer in densityLayers)
            {
                if (!(layer is HermiteLayerBase h) ||
                    h.blendMode != DualContouringObject.LayerBlendMode.MergeConstraints ||
                    h.constraintWeight <= 0) continue;
                Reserve(ref dualField,samples,FieldStride);
                foreach (var r in nodeRegions)
                    EvaluateDensity(owner,dualField,r.min-Vector3Int.one,r.size+Vector3Int.one*3,h);
                shader.SetFloat("_ConstraintWeight",h.alpha*h.constraintWeight);
                RunNodes(NodeKernel("MergeHermite",dualField));
            }
            if (maxLevel > 0)
            {
                Reserve(ref levelsBuffer,lods.Length,sizeof(int));
                levelsBuffer.SetData(lods);
                int collapse = NodeKernel("CollapseHermite",field);
                shader.SetBuffer(collapse,"_Lods",levelsBuffer);
                for (int step=2; step<=side; step*=2)
                {
                    shader.SetInt("_Size",step);
                    RunNodes(collapse,step);
                }
            }
            RunNodes(NodeKernel("ContourVertices",field));

            int NodeKernel(string name, ComputeBuffer source)
            {
                int k = shader.FindKernel(name);
                shader.SetBuffer(k,"_Values",source);
                shader.SetBuffer(k,"_Cells",contourNodes);
                return k;
            }
        }
    }
}
