using System;
using System.Collections.Generic;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    internal partial class TerrainMesher
    {
        struct BrushPage
        {
            public Vector3Int key;
            public int offset;
        }
        const int PageStride=4*sizeof(int), TilePages=16;
        const int MaxBrushPages=TilePages*TilePages*TilePages;
        ComputeBuffer brushBuffer, brushTable;
        BrushPage[] pageTable;
        SculptVolume.Cell[] staging;
        readonly List<SculptVolume.Page> visiblePages=new();
        readonly List<(SculptVolume.Page page,int revision)> uploadedPages=new();
        bool paintedTint;

        // Same unsigned hash as TerrainBrush.hlsl. Zero offset denotes an empty slot.
        static int PageHash(Vector3Int p) => unchecked(p.x*73856093 ^ p.y*19349663 ^ p.z*83492791);

        void UploadPages(int pageSize)
        {
            int count=visiblePages.Count;
            int capacity=Mathf.NextPowerOfTwo(count*2);
            int length=count*pageSize;
            if (brushBuffer==null || brushBuffer.count<length)
            {
                Reserve(ref brushBuffer,length,SculptVolume.CellBytes);
                uploadedPages.Clear();
            }
            if (staging==null || staging.Length<length) staging=new SculptVolume.Cell[length];
            bool rebuild=uploadedPages.Count!=count || pageTable==null || pageTable.Length!=capacity;
            int first=-1;
            SculptVolume.GpuStroke stroke=null;
            for (int i=0;i<count;i++)
            {
                var page=visiblePages[i];
                if (i>=uploadedPages.Count) uploadedPages.Add(default);
                if (uploadedPages[i].page!=page) rebuild=true;
                else if (uploadedPages[i].revision==page.revision)
                {
                    if (first>=0) brushBuffer.SetData(staging,first*pageSize,first*pageSize,(i-first)*pageSize);
                    first=-1;
                    continue;
                }
                if (page.stroke!=null)
                {
                    if (first>=0) brushBuffer.SetData(staging,first*pageSize,first*pageSize,(i-first)*pageSize);
                    first=-1;
                    stroke=page.stroke;
                    uploadedPages[i]=(page,page.revision);
                    continue;
                }
                if (first<0) first=i;
                page.Cells.CopyTo(staging.AsSpan(i*pageSize,pageSize));
                uploadedPages[i]=(page,page.revision);
            }
            if (uploadedPages.Count>count) uploadedPages.RemoveRange(count,uploadedPages.Count-count);
            if (first>=0) brushBuffer.SetData(staging,first*pageSize,first*pageSize,length-first*pageSize);
            stroke?.CopyToMesher(visiblePages,brushBuffer);
            if (!rebuild) return;
            if (pageTable==null || pageTable.Length!=capacity) pageTable=new BrushPage[capacity];
            else System.Array.Clear(pageTable,0,capacity);
            for (int i=0;i<count;i++)
            {
                var p=visiblePages[i].key;
                int index=PageHash(p)&(capacity-1);
                while (pageTable[index].offset!=0) index=(index+1)&(capacity-1);
                pageTable[index]=new BrushPage { key=p,offset=1+i*pageSize };
            }
            Reserve(ref brushTable,capacity,PageStride);
            brushTable.SetData(pageTable);
        }

        void SelectSculptPages(SculptVolume data,Matrix4x4 grid,Bounds? region)
        {
            var min=Vector3Int.zero;
            var max=Vector3Int.zero;
            if (region.HasValue)
            {
                var box=region.Value;
                var e=box.extents;
                var center=grid.MultiplyPoint3x4(box.center);
                Vector3 extent=default;
                for (int i=0;i<3;i++)
                    extent[i]=Mathf.Abs(grid[i,0])*e.x+Mathf.Abs(grid[i,1])*e.y+Mathf.Abs(grid[i,2])*e.z;
                min=Vector3Int.FloorToInt((center-extent-Vector3.one)/SculptVolume.Side);
                max=Vector3Int.FloorToInt((center+extent+Vector3.one)/SculptVolume.Side);
            }
            data.SelectPages(visiblePages,region.HasValue,min,max);
        }

        void ApplyPaint(SculptVolume data,Transform terrain,Transform layer,bool surface,
            ComputeBuffer target=null,int total=0,Bounds? region=null)
        {
            bool volume=target!=null;
            bool palette=data.HasMaterials && materialMode!=MeshingMaterialMode.SingleMaterial;
            if (data.IsEmpty || (!volume && !(surface ? data.HasColor || palette : data.HasShape))) return;
            if (surface && data.HasColor) paintedTint=true;
            if (palette || (surface && data.HasColor)) hasBiomes=true;
            var grid=data.ToGrid*layer.worldToLocalMatrix*terrain.localToWorldMatrix;
            if (!volume) grid.SetRow(1,Vector4.zero);
            SelectSculptPages(data,grid,region);
            if (visiblePages.Count==0) return;
            int kernel=ResolveKernel(volume ? "SculptVolume" : surface ? "SculptSurface" : "SculptHeight");
            shader.SetMatrix("_SculptGrid",grid);
            shader.SetInt("_SculptPalette",palette ? 1 : 0);
            shader.SetInt("_SculptSide",SculptVolume.Side);
            if (volume) shader.SetBuffer(kernel,"_Values",target);
            else shader.SetBuffer(kernel,surface ? "_Vertices" : "_Heights",surface ? vertices : heights);
            if (visiblePages.Count<=MaxBrushPages)
            {
                SubmitPages(Vector3Int.zero,false);
                return;
            }
            // Bound very large layers by ownership of the low interpolation corner.
            // Include the positive halo and also schedule the neighboring negative tile.
            var tiles=new Dictionary<Vector3Int,List<SculptVolume.Page>>();
            foreach (var page in visiblePages)
            {
                var p=page.key;
                var lo=Vector3Int.FloorToInt((Vector3)(p-Vector3Int.one)/TilePages);
                var hi=Vector3Int.FloorToInt((Vector3)p/TilePages);
                for (int y=volume ? lo.y : 0;y<=hi.y;y++)
                for (int z=lo.z;z<=hi.z;z++)
                for (int x=lo.x;x<=hi.x;x++)
                {
                    var key=new Vector3Int(x,y,z);
                    if (!tiles.TryGetValue(key,out var list)) tiles.Add(key,list=new());
                    list.Add(page);
                }
            }
            foreach (var tile in tiles)
            {
                visiblePages.Clear();
                visiblePages.AddRange(tile.Value);
                SubmitPages(tile.Key,true);
            }

            void SubmitPages(Vector3Int tile,bool tiled)
            {
                UploadPages(data.PageSize);
                shader.SetInt("_SculptHashMask",pageTable.Length-1);
                shader.SetInt("_SculptTileSize",tiled ? TilePages*SculptVolume.Side : 0);
                SetTriple("_SculptTile",tile*(TilePages*SculptVolume.Side));
                shader.SetBuffer(kernel,"_SculptPages",brushTable);
                shader.SetBuffer(kernel,"_SculptCells",brushBuffer);
                if (volume) Run(kernel,total);
                else Dispatch(kernel);
            }
        }
    }
}
