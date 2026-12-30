using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace PiDev.WorldFlow.Terrain
{
    public partial class SculptVolume
    {
        public const string StrokeUndoName="WorldFlow GPU stroke";
        // Each gesture replaces a touched page once. Swapping the old reference
        // back also supplies the redo image, without comparing or copying cells.
        public class StrokeDelta
        {
            readonly List<(int index,Page page)> changes=new();
            readonly HashSet<int> touched=new();
            int count;
            Bounds area;
            bool shape,color,materials;
            public int PageCount => changes.Count;
            public long Bytes => (long)changes.Count*Side*Side*Side*CellBytes;

            internal StrokeDelta(SculptVolume data)
            {
                count=data.pages.Count;
                area=data.footprint;
                shape=data.shape;
                color=data.color;
                materials=data.materials;
            }

            internal bool Capture(int index,Page previous)
            {
                if (!touched.Add(index)) return false;
                changes.Add((index,previous));
                return true;
            }

            public void Swap(SculptVolume data)
            {
                data.Prepare();
                int current=data.pages.Count;
                ++data.Revision;
                for (int i=0;i<changes.Count;i++)
                {
                    var (index,restore)=changes[i];
                    var previous=index<current ? data.pages[index] : null;
                    changes[i]=(index,previous);
                    if (restore==null)
                    {
                        if (previous!=null) data.lookup.Remove(previous.key);
                        continue;
                    }
                    restore.revision=data.Revision;
                    if (index==data.pages.Count) data.pages.Add(restore);
                    else data.pages[index]=restore;
                    data.lookup[restore.key]=restore;
                }
                if (count<current) data.pages.RemoveRange(count,current-count);
                count=current;
                (area,data.footprint)=(data.footprint,area);
                (shape,data.shape)=(data.shape,shape);
                (color,data.color)=(data.color,color);
                (materials,data.materials)=(data.materials,materials);
            }
        }
        public class GpuStroke : IDisposable
        {
            const int Cells=Side*Side*Side, InitialPages=16, MapStride=4*sizeof(int);
            const int MaxPending=3, MaxPages=4096, TransferPageBudget=4096;
            // Keep at most one MiB per readback slot. Large, infrequent transfers
            // use their exact size and never inflate the session's working set.
            const int CachedPages=(1<<20)/(Cells*CellBytes);
            const int NoMask=0, NoiseMask=1, RedMask=2, AlphaMask=3, GrayMask=4;
            struct Entry
            {
                public Vector3Int key;
                public int slot;
            }
            class Transfer
            {
                public ComputeBuffer buffer;
                public AsyncGPUReadbackRequest request;
                public Page[] pages;
                public int revision;
                public Bounds region;
                public double submitted;
            }

            readonly SculptVolume live;
            StrokeDelta delta;
            readonly ComputeShader shader;
            readonly int dabKernel, gather, grow;
            readonly List<Page> resident=new();
            readonly Dictionary<Vector3Int,int> indices=new();
            readonly HashSet<Page> dirty=new();
            Bounds dirtyRegion;
            readonly List<Transfer> pending=new();
            readonly Stack<ComputeBuffer> spareReadbacks=new(MaxPending);
            int inFlightPages;
            readonly List<Entry> map=new();
            readonly List<Vector3Int> keys=new();
            ComputeBuffer cells, table;
            Cell[] staging;
            Texture3D dummy;
            public bool Failed { get; private set; }
            public bool Ready => pending.Count==0;
            public bool HasDirtyPages => dirty.Count!=0;
            public Action<Bounds> synchronized;

            public GpuStroke(SculptVolume data,ComputeShader program,float step,Vector3 offset)
            {
                shader=program;
                dabKernel=shader.FindKernel("Dab");
                gather=shader.FindKernel("Gather");
                grow=shader.FindKernel("Grow");
                live=data;
                live.Prepare();
                if (live.pages.Count==0) { live.spacing=step; live.origin=offset; live.flat=false; }
                for (int i=0;i<live.pages.Count;i++) indices.Add(live.pages[i].key,i);
            }

            public StrokeDelta EndGesture()
            {
                var result=delta;
                delta=null;
                return result;
            }

            void BindMap(int kernel)
            {
                if (table==null || table.count<map.Count)
                {
                    table?.Release();
                    table=new ComputeBuffer(Mathf.NextPowerOfTwo(map.Count),MapStride);
                }
                table.SetData(map);
                shader.SetBuffer(kernel,"_Pages",table);
            }

            void Reserve(int count)
            {
                if (cells!=null && cells.count>=count*Cells) return;
                int capacity=Mathf.Max(InitialPages,Mathf.NextPowerOfTwo(count));
                var next=new ComputeBuffer(capacity*Cells,CellBytes);
                if (cells!=null)
                {
                    shader.SetBuffer(grow,"_Source",cells);
                    shader.SetBuffer(grow,"_Cells",next);
                    shader.Dispatch(grow,resident.Count,1,1);
                    if (ChunkDebug.Enabled) BakeTrace.Log($"VolumeStroke.Grow groups={resident.Count}");
                    cells.Release();
                }
                cells=next;
            }

            public bool Dab(in TerrainDab dab,Texture image,Texture noise,bool alpha,bool red)
            {
                // A saturated transfer queue must snapshot the previous gesture before
                // a later gesture overwrites those same GPU slots.
                if (delta==null && dirty.Count!=0) Drain();
                live.Prepare();
                float step=live.spacing;
                var origin=live.origin;
                var low=Vector3Int.CeilToInt((dab.bounds.min-origin)/step);
                var high=Vector3Int.FloorToInt((dab.bounds.max-origin)/step);
                var extent=dab.bounds.extents;
                bool small=extent.x<=step || extent.y<=step || extent.z<=step;
                var nearest=Vector3Int.RoundToInt((dab.bounds.center-origin)/step);
                if (small)
                {
                    low=Vector3Int.Min(low,nearest);
                    high=Vector3Int.Max(high,nearest);
                }
                var first=Vector3Int.FloorToInt((Vector3)low/Side);
                var last=Vector3Int.FloorToInt((Vector3)high/Side);
                map.Clear();
                keys.Clear();
                for (int z=first.z;z<=last.z;z++)
                for (int y=first.y;y<=last.y;y++)
                for (int x=first.x;x<=last.x;x++)
                {
                    var key=new Vector3Int(x,y,z);
                    live.lookup.TryGetValue(key,out var page);
                    if (page==null && dab.erase) continue;
                    if (page==null || page.stroke!=this) keys.Add(key);
                    if (resident.Count+keys.Count>MaxPages) return false;
                }
                if (resident.Count+keys.Count==0) return true;
                delta ??= new StrokeDelta(live);
                int start=resident.Count;
                Reserve(start+keys.Count);
                int length=keys.Count*Cells;
                if (staging==null || staging.Length<length) staging=new Cell[length];
                foreach (var key in keys)
                {
                    var page=new Page { key=key,slot=resident.Count,stroke=this,bytes=new byte[Cells*CellBytes] };
                    if (indices.TryGetValue(key,out int index))
                    {
                        delta.Capture(index,live.pages[index]);
                        live.pages[index].Cells.CopyTo(page.Cells);
                        live.pages[index]=page;
                    }
                    else
                    {
                        delta.Capture(live.pages.Count,null);
                        indices.Add(key,live.pages.Count);
                        live.pages.Add(page);
                    }
                    page.Cells.CopyTo(staging.AsSpan((page.slot-start)*Cells,Cells));
                    live.lookup[key]=page;
                    resident.Add(page);
                }
                if (length>0) cells.SetData(staging,0,start*Cells,length);
                ++live.Revision;
                for (int z=first.z;z<=last.z;z++)
                for (int y=first.y;y<=last.y;y++)
                for (int x=first.x;x<=last.x;x++)
                {
                    var key=new Vector3Int(x,y,z);
                    if (!live.lookup.TryGetValue(key,out var page)) continue;
                    int index=indices[key];
                    if (delta.Capture(index,page))
                    {
                        // Pending readbacks still own the old page. Keep the lattice
                        // resident and give this gesture its own CPU destination.
                        page.stroke=null;
                        page=new Page { key=key,slot=page.slot,stroke=this,bytes=new byte[Cells*CellBytes] };
                        live.lookup[key]=live.pages[index]=resident[page.slot]=page;
                    }
                    map.Add(new Entry { key=key,slot=page.slot });
                    page.revision=live.Revision;
                    dirty.Add(page);
                }
                if (map.Count==0) return true;
                BindMap(dabKernel);
                shader.SetBuffer(dabKernel,"_Cells",cells);
                if (noise==null && dummy==null) dummy=new Texture3D(1,1,1,TextureFormat.RGBA32,false);
                shader.SetTexture(dabKernel,"_Noise",noise!=null ? noise : dummy);
                shader.SetTexture(dabKernel,"_Image",image!=null ? image : Texture2D.whiteTexture);
                shader.SetInt("_Mask",noise!=null ? NoiseMask : image==null ? NoMask : red ? RedMask : alpha ? AlphaMask : GrayMask);
                shader.SetVector("_OriginStep",new Vector4(origin.x,origin.y,origin.z,step));
                shader.SetMatrix("_ToTip",dab.layerToTip);
                shader.SetInts("_Low",low.x,low.y,low.z);
                shader.SetInts("_High",high.x,high.y,high.z);
                shader.SetInts("_Nearest",nearest.x,nearest.y,nearest.z);
                shader.SetInt("_Small",small ? 1 : 0);
                shader.SetInt("_Action",(int)dab.action);
                shader.SetInt("_Tip",(int)dab.tip);
                shader.SetInt("_Blend",(int)dab.blend);
                shader.SetInt("_Erase",dab.erase ? 1 : 0);
                shader.SetFloat("_Threshold",dab.threshold);
                shader.SetVector("_Brush",new Vector4(dab.opacity,dab.hardness,dab.turbulence,dab.value));
                shader.SetVector("_Color",dab.color);
                shader.SetVector("_Ids",dab.ids);
                shader.SetVector("_Weights",dab.weights);
                shader.Dispatch(dabKernel,map.Count,1,1);
                if (ChunkDebug.Enabled) BakeTrace.Log($"VolumeStroke.Dab groups={map.Count} resident={resident.Count} action={dab.action}");
                if (!dab.erase)
                {
                    if (dab.action==BrushAction.Color) live.color=true;
                    else if (dab.action==BrushAction.Material) live.materials=true;
                    else live.shape=true;
                    var area=dab.bounds;
                    area.Expand(2*step);
                    if (live.footprint.size==Vector3.zero) live.footprint=area;
                    else live.footprint.Encapsulate(area);
                }
                return true;
            }

            void Copy(ComputeBuffer target)
            {
                BindMap(gather);
                shader.SetBuffer(gather,"_Source",cells);
                shader.SetBuffer(gather,"_Cells",target);
                shader.Dispatch(gather,map.Count,1,1);
                if (ChunkDebug.Enabled) BakeTrace.Log($"VolumeStroke.Gather groups={map.Count}");
            }

            internal void CopyToMesher(List<Page> pages,ComputeBuffer target)
            {
                map.Clear();
                for (int i=0;i<pages.Count;i++)
                    if (pages[i].stroke==this)
                        map.Add(new Entry { key=new Vector3Int(pages[i].slot,i,0) });
                if (map.Count>0) Copy(target);
            }

            // Coalesce overlapping edits while prior transfers are in flight.
            public void Sync(Bounds region)
            {
                if (dirtyRegion.size==Vector3.zero) dirtyRegion=region;
                else dirtyRegion.Encapsulate(region);
                Sync();
            }

            ComputeBuffer AcquireReadback(int pages)
            {
                if (pages>CachedPages) return new ComputeBuffer(pages*Cells,CellBytes);
                if (spareReadbacks.Count>0)
                {
                    var buffer=spareReadbacks.Pop();
                    if (buffer.count>=pages*Cells) return buffer;
                    buffer.Release();
                }
                return new ComputeBuffer(Mathf.NextPowerOfTwo(pages)*Cells,CellBytes);
            }

            void Sync()
            {
                if (dirty.Count==0 || pending.Count>=MaxPending || inFlightPages+dirty.Count>TransferPageBudget) return;
                var transfer=new Transfer { pages=new Page[dirty.Count],revision=live.Revision,
                    region=dirtyRegion,submitted=Time.realtimeSinceStartupAsDouble,
                    buffer=AcquireReadback(dirty.Count) };
                dirtyRegion=default;
                dirty.CopyTo(transfer.pages);
                dirty.Clear();
                map.Clear();
                foreach (var page in transfer.pages)
                    map.Add(new Entry { key=new Vector3Int(page.slot,map.Count,0) });
                Copy(transfer.buffer);
                pending.Add(transfer);
                inFlightPages+=transfer.pages.Length;
                int bytes=transfer.pages.Length*Cells*CellBytes;
                transfer.request=AsyncGPUReadback.Request(transfer.buffer,bytes,0,r=>Complete(transfer,r));
            }

            void Complete(Transfer transfer,AsyncGPUReadbackRequest request)
            {
                if (!pending.Remove(transfer)) return;
                inFlightPages-=transfer.pages.Length;
                try
                {
                    if (request.hasError) { Failed=true; return; }
                    var bytes=request.GetData<byte>();
                    int size=Cells*CellBytes;
                    for (int i=0;i<transfer.pages.Length;i++)
                    {
                        var page=transfer.pages[i];
                        if (page.downloaded>transfer.revision) continue;
                        page.downloaded=transfer.revision;
                        Unity.Collections.NativeArray<byte>.Copy(bytes,i*size,page.bytes,0,size);
                    }
                }
                finally
                {
                    if (!request.hasError && transfer.buffer.count<=CachedPages*Cells)
                        spareReadbacks.Push(transfer.buffer);
                    else transfer.buffer.Release();
                    Sync();
                    BakeTrace.Log($"Stroke readback pages={transfer.pages.Length} pending={pending.Count} elapsed={(Time.realtimeSinceStartupAsDouble-transfer.submitted)*1000:F2}ms");
                    synchronized?.Invoke(transfer.region);
                }
            }

            public void Drain()
            {
                Sync();
                while (pending.Count>0)
                {
                    var transfer=pending[0];
                    transfer.request.WaitForCompletion();
                    Complete(transfer,transfer.request);
                }
            }


            public void Dispose()
            {
                synchronized=null;
                Drain();
                while (spareReadbacks.Count>0) spareReadbacks.Pop().Release();
                foreach (var page in resident) page.stroke=null;
                cells?.Release();
                table?.Release();
                if (dummy!=null) UnityEngine.Object.DestroyImmediate(dummy);
            }
        }
    }
}
