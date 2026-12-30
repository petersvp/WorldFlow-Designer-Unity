using System;
using PiDev.WorldFlow.Noise.Graph;
using PiDev.WorldFlow.Terrain;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace PiDev.WorldFlow.Editor
{
    static partial class TerrainSculpt
    {
        const int ImageResolution=512, NoiseResolution=48;
        static Texture2D maskImage;
        static NFLGraphNodeResult maskGraph;
        static float[] maskSamples;
        static int maskSide,maskRevision;
        static uint maskVersion;
        static bool maskAlpha, maskVolume;
        static float maskScale;
        static Vector3[] extrusionLines;
        static float previewThreshold;
        static int previewGeneration;
        static bool previewPending;

        static void ClearMask()
        {
            ++previewGeneration;
            previewPending=false;
            maskImage=null;
            maskGraph=null;
            maskSamples=null;
            extrusionLines=null;
        }

        // Snapshot a GPU-only source once per brush change. Dragging and subsequent
        // terrain rebuilds do not depend on texture readability or graph execution.
        static Func<Vector3,float> Mask(TerrainBrush input)
        {
            var graph=input.graph;
            var image=input.texture;
            if (graph==null && image==null) return null;
            bool noise=graph!=null;
            float scale=noise && graph.Graph!=null ? graph.Graph.scale : 1;
            if (maskSamples!=null && maskImage==image && maskGraph==graph && maskAlpha==input.alpha &&
                (noise ? maskRevision==graph.Revision && scale==maskScale : maskVersion==image.updateCount))
                return SampleMask;

            int side=noise ? NoiseResolution : ImageResolution;
            var rt=noise ? NFLGraphNodeResult.Create3DTarget(side,side,side) :
                RenderTexture.GetTemporary(side,side,0,RenderTextureFormat.ARGBFloat,RenderTextureReadWrite.Linear);
            var active=RenderTexture.active;
            try
            {
                if (noise)
                {
                    if (!graph.Render3D(rt,Vector3.zero,Vector3.one*(2*scale),Vector3.zero,transient:true))
                        throw new InvalidOperationException("The selected NoiseFlow brush could not render.");
                }
                else Graphics.Blit(image,rt);
                var read=AsyncGPUReadback.Request(rt);
                read.WaitForCompletion();
                if (read.hasError) throw new InvalidOperationException("Could not read the brush mask.");
                bool red=noise || image.format==TextureFormat.R16;
                int depth=noise ? side : 1;
                var values=new float[side*side*depth];
                for (int slice=0;slice<read.layerCount;slice++)
                {
                    var pixels=read.GetData<Color>(slice);
                    for (int i=0;i<pixels.Length;i++)
                    {
                        var c=pixels[i];
                        values[slice*pixels.Length+i]=Mathf.Clamp01(red ? c.r : input.alpha ? c.a : c.grayscale);
                    }
                }
                maskSamples=values;
                extrusionLines=null;
                maskSide=side;
                maskVolume=noise;
                maskGraph=graph;
                maskImage=image;
                maskAlpha=input.alpha;
                maskScale=scale;
                if (noise) maskRevision=graph.Revision;
                else maskVersion=image.updateCount;
                return SampleMask;
            }
            finally
            {
                RenderTexture.active=active;
                if (noise) UnityEngine.Object.DestroyImmediate(rt);
                else RenderTexture.ReleaseTemporary(rt);
            }
        }

        static void PreviewExtrusion(VolumeTip shape)
        {
            if (shape==VolumeTip.Box)
            {
                Handles.DrawWireCube(Vector3.zero,Vector3.one*2);
                return;
            }
            if (shape==VolumeTip.Cylinder)
            {
                Handles.DrawWireDisc(Vector3.up,Vector3.up,1);
                Handles.DrawWireDisc(Vector3.down,Vector3.up,1);
                Side(Vector3.left);
                Side(Vector3.right);
                Side(Vector3.forward);
                Side(Vector3.back);
                return;
            }
            if (brush.texture==null) return;
            if (maskSamples==null || maskVolume || maskImage!=brush.texture ||
                maskVersion!=brush.texture.updateCount || maskAlpha!=brush.alpha)
            {
                if (!previewPending) RequestExtrusionPreview(brush.texture,brush.alpha);
                Handles.DrawWireCube(Vector3.zero,Vector3.one*2);
                return;
            }
            if (extrusionLines==null || previewThreshold!=brushThreshold)
            {
                previewThreshold=brushThreshold;
                var lines=new System.Collections.Generic.List<Vector3>();
                int edgeCount=0;
                const float cell=2f/PreviewPixels;
                for (int z=0;z<PreviewPixels;z++)
                for (int x=0;x<PreviewPixels;x++)
                {
                    if (!Inside(x,z)) continue;
                    var a=new Vector3(x*cell-1,0,z*cell-1);
                    var b=a+Vector3.right*cell;
                    var c=a+Vector3.forward*cell;
                    var d=b+Vector3.forward*cell;
                    if (!Inside(x-1,z)) Edge(a,c);
                    if (!Inside(x+1,z)) Edge(b,d);
                    if (!Inside(x,z-1)) Edge(a,b);
                    if (!Inside(x,z+1)) Edge(c,d);
                }
                extrusionLines=lines.ToArray();

                bool Inside(int x,int z) => x>=0 && z>=0 && x<PreviewPixels && z<PreviewPixels &&
                    SampleMask(new Vector3((x+.5f)*cell-1,0,(z+.5f)*cell-1))>brushThreshold;
                void Edge(Vector3 a,Vector3 b)
                {
                    const int ribSpacing=8;
                    if (edgeCount++%ribSpacing==0)
                    {
                        lines.Add(a-Vector3.up);
                        lines.Add(a+Vector3.up);
                    }
                    lines.Add(a-Vector3.up);
                    lines.Add(b-Vector3.up);
                    lines.Add(a+Vector3.up);
                    lines.Add(b+Vector3.up);
                }
            }
            if (extrusionLines.Length!=0) Handles.DrawLines(extrusionLines);
            static void Side(Vector3 v) => Handles.DrawLine(v-Vector3.up,v+Vector3.up);
        }

        // The contour is only a preview. Never stall the scene view waiting for its pixels.
        static void RequestExtrusionPreview(Texture2D image,bool alpha)
        {
            int generation=previewGeneration;
            uint version=image.updateCount;
            bool red=image.format==TextureFormat.R16;
            var rt=RenderTexture.GetTemporary(ImageResolution,ImageResolution,0,RenderTextureFormat.ARGBFloat,RenderTextureReadWrite.Linear);
            var active=RenderTexture.active;
            try
            {
                Graphics.Blit(image,rt);
                previewPending=true;
                AsyncGPUReadback.Request(rt,0,request=>
                {
                    try
                    {
                        if (generation!=previewGeneration) return;
                        previewPending=false;
                        if (request.hasError || image==null) return;
                        var pixels=request.GetData<Color>();
                        var values=new float[pixels.Length];
                        for (int i=0;i<values.Length;i++)
                        {
                            var c=pixels[i];
                            values[i]=Mathf.Clamp01(red ? c.r : alpha ? c.a : c.grayscale);
                        }
                        maskSamples=values;
                        maskSide=ImageResolution;
                        maskVolume=false;
                        maskGraph=null;
                        maskImage=image;
                        maskVersion=version;
                        maskAlpha=alpha;
                        extrusionLines=null;
                        SceneView.RepaintAll();
                    }
                    finally { RenderTexture.ReleaseTemporary(rt); }
                });
            }
            catch
            {
                previewPending=false;
                RenderTexture.ReleaseTemporary(rt);
                throw;
            }
            finally { RenderTexture.active=active; }
        }

        static float SampleMask(Vector3 q)
        {
            bool volume=maskVolume;
            float x=Pixel(q.x),y=Pixel(volume ? q.y : q.z),z=volume ? Pixel(q.z) : 0;
            int ix=(int)x,iy=(int)y,iz=(int)z;
            int dx=ix+1<maskSide ? 1 : 0,dy=iy+1<maskSide ? maskSide : 0;
            int index=ix+maskSide*(iy+maskSide*iz);
            float Slice(int p) => Mathf.Lerp(
                Mathf.Lerp(maskSamples[p],maskSamples[p+dx],x-ix),
                Mathf.Lerp(maskSamples[p+dy],maskSamples[p+dy+dx],x-ix),y-iy);
            return volume && iz+1<maskSide ? Mathf.Lerp(Slice(index),Slice(index+maskSide*maskSide),z-iz) : Slice(index);
        }

        static float Pixel(float x) => Mathf.Clamp((x+1)*.5f*maskSide-.5f,0,maskSide-1);
    }
}
