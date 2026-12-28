using System;
using System.Collections.Generic;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    internal partial class TerrainMesher
    {
        // Keep concentric rings crack-free. A detail request widens the entire
        // corresponding ring instead of inserting isolated finer cells.
        int ClipmapDetailRadius(int radius,Vector2Int snap,float step,Vector2 anchor,int lod)
        {
            var center=anchor+(Vector2)snap*step;
            int width=heightLodMap.width,height=heightLodMap.height;
            float dx=lodRect.z/width,dz=lodRect.w/height;
            var values=heightLodMap.GetRawTextureData<float>();
            int finer=0,coarser=radius;
            for (int y=0;y<height;y++)
            for (int x=0;x<width;x++)
            {
                float detail=values[x+y*width];
                if (detail==0) continue;
                float u=Mathf.Abs(lodRect.x+(x+.5f)*dx-center.x);
                float v=Mathf.Abs(lodRect.y+(y+.5f)*dz-center.y);
                const int snapPadding=2;
                float distance=Mathf.Max(u,v)/step;
                int level=0;
                while (level<lod && distance>radius*(1<<level)) ++level;
                int desired=TerrainLodRange.Bias(level,detail,lod);
                if (detail>0)
                {
                    float far=Mathf.Max(u+dx*.5f,v+dz*.5f);
                    finer=Math.Max(finer,Mathf.CeilToInt(far/(step*(1<<desired)))+snapPadding);
                }
                else if (desired>level)
                    coarser=Math.Min(coarser,Mathf.FloorToInt(distance/(1<<(desired-1)))-snapPadding);
            }
            return Math.Max(finer,coarser);
        }

        // Keep both axes and squared CBT node offsets addressable in signed 32-bit buffers.
        const int MaxLevels = 14;

        HeightfieldObject.HeightfieldDomainType previousDomain;
        ComputeBuffer previousField;
        bool restoreSamples;
        readonly Dictionary<Vector3Int, int> previousBlocks = new();
        readonly List<(Chunk chunk, int next)> strips = new();
        int sourcePitch, sourceArea;

        bool StaticClipmap(HeightfieldObject owner)
        {
            if (!owner.heightfieldSettings.reuseClipmapSamples || owner.commonSettings.terrainIsRuntimeDynamic)
                return false;
            owner.GetComponentsInChildren(false, layers);
            foreach (var layer in layers)
                if (layer is ImageHeightfieldLayer imageLayer && imageLayer.dynamicHeightmap) return false;
            return true;
        }

        // A world chunk may contain several trim rectangles. Chain them by chunk key,
        // then reuse the largest overlap. Missing strips are evaluated by the layer kernels.
        static Vector3Int Block(Chunk c, float ratio)
        {
            double cells = ratio / c.scale;
            return new Vector3Int((int)Math.Floor(c.start.x / cells), (int)Math.Floor(c.start.y / cells), c.scale);
        }

        void CaptureStrips(float ratio)
        {
            if (work.Count == 0) return;
            previousBlocks.Clear();
            strips.Clear();
            foreach (var c in work)
            {
                var key = Block(c, ratio);
                int next = previousBlocks.TryGetValue(key, out int head) ? head : -1;
                previousBlocks[key] = strips.Count;
                strips.Add((c, next));
            }
            sourcePitch = fieldPitch;
            sourceArea = fieldArea;
            (previousField, heights) = (heights, previousField);
            restoreSamples = true;
        }

        void MapStrips(float ratio)
        {
            Reserve(ref heights, sampleCount, sizeof(float));
            for (int i = 0; i < work.Count; i++)
            {
                var c = work[i];
                if (!previousBlocks.TryGetValue(Block(c, ratio), out int head)) continue;
                int best = 0;
                for (int j = head; j >= 0; j = strips[j].next)
                {
                    var old = strips[j].chunk;
                    Vector2Int offset = old.start - c.start;
                    Vector2Int lo = Vector2Int.Max(Vector2Int.zero, offset) - Vector2Int.one * halo;
                    Vector2Int hi = Vector2Int.Min(c.cells, offset + old.cells) + Vector2Int.one * halo;
                    if (hi.x < lo.x || hi.y < lo.y) continue;
                    int area = (hi.x-lo.x+1)*(hi.y-lo.y+1);
                    if (area <= best) continue;
                    best = area;
                    c.oldLeft = lo.x;
                    c.oldBottom = lo.y;
                    c.oldRight = hi.x;
                    c.oldTop = hi.y;
                    c.oldBase = j * sourceArea + (halo-offset.y)*sourcePitch + halo-offset.x;
                    c.oldPitch = sourcePitch;
                }
                work[i] = c;
            }
            descriptors.SetData(work);
        }

        // All rectangles are half-open in the current level's lattice. Subtract the actual
        // previous footprint, not a centered hole: snapping can move the trim by one cell.
        void AddRings(RectInt grid, float ratio)
        {
            const int minimumRadius = 4;
            int radius = Math.Max(minimumRadius, ringRadius + (ringRadius & 1));
            RectInt previous = default;
            for (int level = 0; level <= levels; level++)
            {
                int scale = 1 << level;
                int left = Down(grid.xMin, scale), right = Up(grid.xMax, scale);
                int bottom = Down(grid.yMin, scale), top = Up(grid.yMax, scale);
                int x = Down(snapped.x, scale * 2) * 2;
                int z = Down(snapped.y, scale * 2) * 2;
                RectInt ring = new(x - radius, z - radius, radius * 2, radius * 2);
                if (level != levels)
                {
                    left = Math.Max(left, ring.xMin);
                    right = Math.Min(right, ring.xMax);
                    bottom = Math.Max(bottom, ring.yMin);
                    top = Math.Min(top, ring.yMax);
                }
                if (right <= left || top <= bottom) continue;

                if (previous.width == 0) Strip(left, bottom, right, top);
                else
                {
                    int l = Down(previous.xMin, 2), r = Up(previous.xMax, 2);
                    int b = Down(previous.yMin, 2), t = Up(previous.yMax, 2);
                    Strip(left, bottom, right, b);
                    Strip(left, t, right, top);
                    Strip(left, b, l, t);
                    Strip(r, b, right, t);
                }
                previous = new RectInt(left, bottom, right - left, top - bottom);

                void Strip(int x0, int z0, int x1, int z1) =>
                    AddRegion(new RectInt(x0, z0, x1 - x0, z1 - z0), ratio / scale, scale, ring);
            }

            static int Down(int x, int s) => (int)Math.Floor(x / (double)s);
            static int Up(int x, int s) => (int)Math.Ceiling(x / (double)s);
        }
    }
}
