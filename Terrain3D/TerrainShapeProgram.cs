using System.Collections.Generic;
using PiDev.WorldFlow.Core;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    internal partial class TerrainMesher
    {
        readonly List<Vector4> shapeCode=new();
        ComputeBuffer shapeBuffer;
        bool shapeTint;

        // Header: end, operation, field enabled, bevel. Then tint + opacity and
        // repeated center/count, extent and centered outward half-spaces.
        Vector4 PackShapes(CanvasElement layer,Bounds region,bool planar,bool all=false)
        {
            int begin=shapeCode.Count;
            foreach (var brush in mask.brushes)
            {
                if (!all && brush.layer!=layer) continue;
                var shape=brush.shape;
                int start=shapeCode.Count;
                foreach (var hull in brush.pieces)
                {
                    Bounds b=hull.bounds;
                    if (planar)
                    {
                        var center=b.center;
                        center.y=region.center.y;
                        b.center=center;
                    }
                    else b.Expand(2*voxel);
                    if (!region.Intersects(b)) continue;
                    if (start==shapeCode.Count)
                    {
                        shapeCode.Add(default);
                        Color color=shape.color;
                        shapeCode.Add(new Vector4(color.r,color.g,color.b,shape.paintColor?color.a:0));
                        shapeTint|=shape.paintColor;
                    }
                    Vector3 p=hull.bounds.center;
                    shapeCode.Add(new Vector4(p.x,p.y,p.z,hull.planes.Count));
                    Vector3 extent=hull.bounds.extents;
                    shapeCode.Add(new Vector4(extent.x,extent.y,extent.z,hull.planes.Count-hull.partitions.Count));
                    for (int i=0;i<hull.planes.Count;i++)
                        if (!hull.partitions.Contains(i)) shapeCode.Add(hull.planes[i]);
                    for (int i=0;i<hull.planes.Count;i++)
                        if (hull.partitions.Contains(i)) shapeCode.Add(hull.planes[i]);
                }
                if (start!=shapeCode.Count)
                    shapeCode[start]=new Vector4(shapeCode.Count,planar?(int)shape.heightBlend:(int)shape.blend,shape.main?1:0,shape.bevel);
            }
            return new Vector4(begin,shapeCode.Count,0,0);
        }

        bool ShapeInstruction(CanvasElement layer,Bounds region,bool planar,ref int ops)
        {
            var range=PackShapes(layer,region,planar);
            if (range.x==range.y) return true;
            if (ops==ProgramLimit) return false;
            int i=ops++*LayerStride;
            layerCode[i]=new Vector4((int)LayerOp.Shapes,0,0,0);
            layerCode[i+1]=range;
            return true;
        }

        void BindShapes(int kernel)
        {
            Reserve(ref shapeBuffer,Mathf.Max(1,shapeCode.Count),sizeof(float)*4);
            if (shapeCode.Count>0) shapeBuffer.SetData(shapeCode);
            shader.SetBuffer(kernel,"_BrushShapes",shapeBuffer);
            shader.SetVector("_BrushRange",new Vector4(0,shapeCode.Count,0,0));
        }

        void HeightShapes(CanvasElement layer,Bounds region,bool surface)
        {
            if (mask.brushes.Count==0) return;
            shapeCode.Clear();
            shapeTint=false;
            PackShapes(layer,region,true,surface);
            if (shapeCode.Count==0 || surface && !shapeTint) return;
            int kernel=ResolveKernel(surface?"BrushSurface":"BrushHeight");
            BindShapes(kernel);
            if (surface) { shader.SetBuffer(kernel,"_Vertices",vertices); paintedTint=true; }
            else shader.SetBuffer(kernel,"_Heights",heights);
            Dispatch(kernel);
        }
    }
}
