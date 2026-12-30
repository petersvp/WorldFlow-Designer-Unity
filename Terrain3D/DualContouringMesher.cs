using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    internal partial class TerrainMesher
    {
        const int EdgesPerPoint=3, HermiteStride=4*sizeof(float);
        ComputeBuffer contourNodes,hermiteEdges;

        // A node occupies six float4s, exactly the output vertex stride. Once
        // collapse decisions are complete the same allocation becomes the leaf
        // vertex array. The connectivity kernels only read that second layout.
        void BuildContour(TerrainFieldObject owner)
        {
            int cells = Volume(storageSize);
            shapeCode.Clear();
            Vector3 span=(Vector3)storageSize*voxel;
            PackShapes(null,new Bounds(fieldMin+(Vector3)storageMin*voxel+span*.5f,span),false,true);
            Reserve(ref contourNodes,cells,VertexStride);
            Reserve(ref hermiteEdges,checked(samples*EdgesPerPoint),HermiteStride);
            int edges=ResolveKernel("HermiteEdges");
            BindShapes(edges);
            shader.SetBuffer(edges,"_Values",field);
            shader.SetBuffer(edges,"_HermiteEdges",hermiteEdges);
            foreach (var r in nodeRegions)
            {
                var size=r.size+Vector3Int.one;
                SetTriple("_NodeMin",r.min);
                SetTriple("_NodeSize",size);
                Run(edges,Volume(size));
            }
            int side = 1 << maxLevel;
            shader.SetInt("_MaxSide",side);
            shader.SetFloat("_ContourError",contour.maxGeometricError);
            shader.SetFloat("_CreaseCos",Mathf.Cos(contour.creaseAngle*Mathf.Deg2Rad));
            bool gathered=maxLevel==0;
            if (gathered) RunNodes(NodeKernel("HermiteCells",field));
            foreach (var layer in densityLayers)
            {
                if (!(layer is HermiteLayerBase h) ||
                    h.blendMode != DualContouringObject.LayerBlendMode.MergeConstraints ||
                    h.constraintWeight <= 0) continue;
                if (!gathered)
                {
                    RunNodes(NodeKernel("HermiteCells",field));
                    gathered=true;
                }
                Reserve(ref dualField,checked(samples*fieldWords),FieldStride);
                foreach (var r in nodeRegions)
                    EvaluateDensity(owner,dualField,r.min-Vector3Int.one,r.size+Vector3Int.one*3,h);
                shader.SetFloat("_ConstraintWeight",h.alpha*h.constraintWeight);
                RunNodes(NodeKernel("MergeHermite",dualField));
            }
            if (maxLevel > 0)
            {
                UploadLevels();
                const int BrickSide=4;
                int reduce=NodeKernel("ReduceHermite",field);
                shader.SetBuffer(reduce,"_Lods",levelsBuffer);
                // Only cross-brick dependencies require a new dispatch.
                for (int stride=1;stride<side;stride*=BrickSide)
                {
                    int width=Mathf.Min(BrickSide,side/stride);
                    shader.SetInt("_LeafStride",stride);
                    shader.SetInt("_BrickSide",width);
                    shader.SetInt("_GatherLeaves",stride==1 && !gathered ? 1 : 0);
                    foreach (var r in nodeRegions)
                    {
                        SetTriple("_NodeMin",r.min);
                        SetTriple("_NodeSize",r.size/(stride*width));
                        Run(reduce,Volume(r.size/stride));
                    }
                }
                return;
            }
            RunNodes(NodeKernel("ContourVertices",field));

            int NodeKernel(string name, ComputeBuffer source)
            {
                int k = ResolveKernel(name);
                if (name=="HermiteCells" || name=="ReduceHermite") shader.SetBuffer(k,"_HermiteEdges",hermiteEdges);
                shader.SetBuffer(k,"_Values",source);
                shader.SetBuffer(k,"_Cells",contourNodes);
                return k;
            }
        }
    }
}
