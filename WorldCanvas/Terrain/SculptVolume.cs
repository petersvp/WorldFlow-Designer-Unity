using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    // One dense, GPU-layout page per occupied brick. Heightfields use a single XZ slice.
    [Serializable]
    public partial class SculptVolume : ISerializationCallbackReceiver
    {
        internal const int Side=8;
        internal const int CellBytes=32;
        [StructLayout(LayoutKind.Sequential)]
        internal struct Cell
        {
            public float bias, coverage;
            public uint attenuation, tint, ids, weights;
            public float influence;
            public uint ceilingLoss;
        }

        [Serializable]
        internal class Page
        {
            public Vector3Int key;
            public byte[] bytes;
            [NonSerialized] public int revision;
            [NonSerialized] internal GpuStroke stroke;
            [NonSerialized] internal int downloaded;
            [NonSerialized] internal int slot;
            public Span<Cell> Cells => MemoryMarshal.Cast<byte,Cell>(bytes.AsSpan());
        }

        [SerializeField] List<Page> pages=new();
        [SerializeField] float spacing;
        [SerializeField] Vector3 origin;
        [SerializeField] bool flat, shape, color, materials;
        [SerializeField] Bounds footprint;
        [NonSerialized] Dictionary<Vector3Int,Page> lookup;
        public int Revision { get; private set; }
        public Bounds Footprint => footprint;
        internal bool HasShape => shape;
        internal bool HasColor => color;
        internal bool HasMaterials => materials;
        internal bool IsEmpty => pages.Count==0;
        internal int PageSize => Side*Side*(flat ? 1 : Side);
        internal Matrix4x4 ToGrid => Matrix4x4.TRS(origin,Quaternion.identity,Vector3.one*spacing).inverse;

        public void OnBeforeSerialize() {}
        public void OnAfterDeserialize() => Invalidate();
        public void Invalidate()
        {
            lookup=null;
            ++Revision;
            foreach (var page in pages) page.revision=Revision;
        }

        void Prepare()
        {
            if (lookup!=null) return;
            lookup=new(pages.Count);
            foreach (var page in pages) lookup.Add(page.key,page);
        }

        internal void SelectPages(List<Page> result,bool bounded,Vector3Int min,Vector3Int max)
        {
            result.Clear();
            if (!bounded) { result.AddRange(pages); return; }
            if (flat) min.y=max.y=0;
            var size=max-min+Vector3Int.one;
            if ((double)size.x*size.y*size.z<pages.Count)
            {
                Prepare();
                for (int z=min.z;z<=max.z;z++)
                for (int y=min.y;y<=max.y;y++)
                for (int x=min.x;x<=max.x;x++)
                    if (lookup.TryGetValue(new Vector3Int(x,y,z),out var page)) result.Add(page);
                return;
            }
            foreach (var page in pages)
            {
                var p=page.key;
                if (p.x>=min.x && p.y>=min.y && p.z>=min.z && p.x<=max.x && p.y<=max.y && p.z<=max.z)
                    result.Add(page);
            }
        }

        static uint Pack(Vector3 rgb)
        {
            Color32 c=new Color(rgb.x,rgb.y,rgb.z);
            return (uint)(c.r | c.g<<8 | c.b<<16);
        }

        static Vector3 Unpack(uint rgb) => new Vector3(rgb&255,(rgb>>8)&255,(rgb>>16)&255)/255;

        internal Vector3 Tint(Vector3 pos,Vector3 rgb,float alpha)
        {
            Prepare();
            if (flat) pos.y=0;
            var low=Vector3Int.FloorToInt(pos);
            var t=pos-(Vector3)low;
            Vector3 loss=default,add=default,limit=default;
            for (int i=0;i<(flat?4:8);i++)
            {
                var d=new Vector3Int(i&1,i>>2,(i>>1)&1);
                float w=(d.x==0?1-t.x:t.x)*(d.y==0?1-t.y:t.y)*(d.z==0?1-t.z:t.z);
                if (w<=0) continue;
                var p=low+d;
                var key=Vector3Int.FloorToInt((Vector3)p/Side);
                if (!lookup.TryGetValue(key,out var page)) continue;
                var q=p-key*Side;
                var c=page.Cells[q.x+Side*(q.z+Side*q.y)];
                loss+=w*Unpack(c.attenuation);
                add+=w*Unpack(c.tint);
                limit+=w*Unpack(c.ceilingLoss);
            }
            return Vector3.Lerp(rgb,Vector3.Min(Vector3.one-limit,Vector3.Scale(rgb,Vector3.one-loss)+add),alpha);
        }
        static Vector4 Bytes(uint value) => new Vector4(value&255,(value>>8)&255,(value>>16)&255,value>>24);
        static uint PackBytes(Vector4 v) => (uint)Mathf.RoundToInt(v.x) | (uint)Mathf.RoundToInt(v.y)<<8 |
            (uint)Mathf.RoundToInt(v.z)<<16 | (uint)Mathf.RoundToInt(v.w)<<24;

        static void PaintMaterial(ref Cell c,in TerrainDab dab,float w)
        {
            float sum=Vector4.Dot(dab.weights,Vector4.one);
            if (sum<=0) return;
            Vector4 ids=Bytes(c.ids), mix=Bytes(c.weights);
            mix*=c.influence*(1-w)/Mathf.Max(1,Vector4.Dot(mix,Vector4.one));
            for (int i=0;i<4;i++)
            {
                float amount=dab.weights[i]*w/sum;
                if (amount<=0) continue;
                int slot=0;
                for (int j=0;j<4;j++)
                {
                    if (mix[j]>0 && ids[j]==dab.ids[i]) { slot=j; break; }
                    if (mix[j]<mix[slot]) slot=j;
                }
                if (ids[slot]==dab.ids[i]) mix[slot]+=amount;
                else if (amount>mix[slot]) { ids[slot]=dab.ids[i]; mix[slot]=amount; }
            }
            c.influence+=w*(1-c.influence);
            c.ids=PackBytes(ids);
            c.weights=PackBytes(mix*(255/Vector4.Dot(mix,Vector4.one)));
        }

        static void PaintColor(ref Cell c,in TerrainDab dab,float w)
        {
            // Store a clamped affine tint so later changes to the underlying layer still show through.
            var rgb=new Vector3(dab.color.r,dab.color.g,dab.color.b);
            var mul=Vector3.one-Unpack(c.attenuation);
            var add=Unpack(c.tint);
            var limit=Vector3.one-Unpack(c.ceilingLoss);
            w*=dab.color.a;
            if (dab.blend==BrushBlend.Multiply)
            {
                var factor=Vector3.Lerp(Vector3.one,rgb,w);
                mul.Scale(factor); add.Scale(factor); limit.Scale(factor);
            }
            else if (dab.blend==BrushBlend.Add)
            {
                add+=rgb*w;
                limit+=rgb*w;
            }
            else
            {
                mul*=1-w;
                add=Vector3.Lerp(add,rgb,w);
                limit=Vector3.Lerp(limit,rgb,w);
            }
            c.attenuation=Pack(Vector3.one-mul);
            c.tint=Pack(add);
            c.ceilingLoss=Pack(Vector3.one-limit);
        }

        // A dab exists only for this call. Lock the lattice at first use so remeshing
        // at a different resolution cannot move or resize previously painted features.
        public bool Resolve(in TerrainDab dab,bool heightfield,float step,Vector3 offset,Func<Vector3,float> mask)
        {
            if (!(step>0) || !float.IsFinite(step)) return false;
            if (pages.Count==0) { spacing=step; origin=offset; flat=heightfield; }
            Prepare();
            var low=Vector3Int.CeilToInt((dab.bounds.min-origin)/spacing);
            var high=Vector3Int.FloorToInt((dab.bounds.max-origin)/spacing);
            // A sub-voxel volume tip can lie entirely between lattice points.
            // Give its nearest sample the brush center, still respecting the mask.
            var extent=dab.bounds.extents;
            bool small=!flat && (extent.x<=spacing || extent.y<=spacing || extent.z<=spacing);
            var nearest=Vector3Int.RoundToInt((dab.bounds.center-origin)/spacing);
            if (small)
            {
                low=Vector3Int.Min(low,nearest);
                high=Vector3Int.Max(high,nearest);
            }
            if (flat) low.y=high.y=0;
            var first=Vector3Int.FloorToInt((Vector3)low/Side);
            var last=Vector3Int.FloorToInt((Vector3)high/Side);
            bool changed=false;
            for (int bz=first.z;bz<=last.z;bz++)
            for (int by=first.y;by<=last.y;by++)
            for (int bx=first.x;bx<=last.x;bx++)
            {
                var key=new Vector3Int(bx,by,bz);
                var start=key*Side;
                var min=Vector3Int.Max(low,start);
                var max=Vector3Int.Min(high,start+Vector3Int.one*(Side-1));
                lookup.TryGetValue(key,out var block);
                if (dab.erase && block==null) continue;
                Span<Cell> cells=block==null ? default : block.Cells;
                for (int z=min.z;z<=max.z;z++)
                for (int y=min.y;y<=max.y;y++)
                for (int x=min.x;x<=max.x;x++)
                {
                    var q=dab.layerToTip.MultiplyPoint3x4(origin+new Vector3(x,y,z)*spacing);
                    if (small && x==nearest.x && y==nearest.y && z==nearest.z) q=Vector3.zero;
                    float w=dab.opacity;
                    if (dab.tip==VolumeTip.Spheroid)
                    {
                        if (q.sqrMagnitude>=1) continue;
                        float t=Mathf.Clamp01((1-q.magnitude)/Mathf.Max(.0001f,1-dab.hardness));
                        w*=t*t*(3-2*t);
                        if (mask!=null) w*=mask(q);
                    }
                    else
                    {
                        // A constant cross-section preserves corners and flat end caps.
                        if (Mathf.Abs(q.y)>1 || Mathf.Abs(q.x)>1 || Mathf.Abs(q.z)>1) continue;
                        if (dab.tip==VolumeTip.Cylinder && q.x*q.x+q.z*q.z>1) continue;
                        if (dab.tip==VolumeTip.ExtrudeImage && (mask==null || mask(q)<=dab.threshold)) continue;
                    }
                    if (dab.turbulence>0)
                        w*=1-dab.turbulence*(.5f+.5f*Mathf.Sin(q.x*13+Mathf.Sin(7*q.z))*Mathf.Sin(q.y*11+q.z*17));
                    if (!(w>0)) continue;
                    if (block==null)
                    {
                        block=new Page { key=key,bytes=new byte[PageSize*CellBytes] };
                        pages.Add(block);
                        lookup.Add(key,block);
                        cells=block.Cells;
                    }
                    ref var c=ref cells[x-start.x+Side*(z-start.z+Side*(y-start.y))];
                    if (dab.erase)
                    {
                        float keep=1-w;
                        if (dab.action==BrushAction.Color)
                        {
                            c.attenuation=Pack(Unpack(c.attenuation)*keep);
                            c.tint=Pack(Unpack(c.tint)*keep);
                            c.ceilingLoss=Pack(Unpack(c.ceilingLoss)*keep);
                        }
                        else if (dab.action==BrushAction.Material)
                        {
                            c.influence*=keep;
                            if (c.influence==0) c.ids=c.weights=0;
                        }
                        else
                        {
                            c.bias*=keep;
                            c.coverage*=keep;
                        }
                    }
                    else if (dab.action==BrushAction.Color) { PaintColor(ref c,dab,w); color=true; }
                    else if (dab.action==BrushAction.Material) { PaintMaterial(ref c,dab,w); materials=true; }
                    else
                    {
                        shape=true;
                        if (flat && dab.action==BrushAction.Raise) c.bias+=dab.value*w;
                        else
                        {
                            c.bias=Mathf.Lerp(c.bias,flat ? dab.value : Mathf.Clamp(dab.value,-1,1),w);
                            c.coverage+=w*(1-c.coverage);
                        }
                    }
                    block.revision=Revision+1;
                    changed=true;
                }
            }
            if (!changed) return false;
            if (dab.erase) { ++Revision; return true; }
            var area=dab.bounds;
            area.Expand(2*spacing);
            if (footprint.size==Vector3.zero) footprint=area;
            else footprint.Encapsulate(area);
            ++Revision;
            return true;
        }
    }
}
