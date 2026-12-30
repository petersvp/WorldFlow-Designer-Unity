using System;
using System.Collections.Generic;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    public enum TerrainLodMode { Automatic, Manual, Mixed }

    // Terrain-local, signed paint. Store only touched pages in the scene. The
    // planar and 3D modes retain separate data when the artist switches modes.
    [Serializable]
    public class TerrainLodPaint : ISerializationCallbackReceiver
    {
        public const int SampleStride=4;
        const int Side=8;
        [Serializable]
        class Page
        {
            public Vector3Int key;
            public bool volume;
            public float[] values;
        }

        [SerializeField,HideInInspector] List<Page> pages=new();
        [SerializeField,HideInInspector] int revision;
        [NonSerialized] Dictionary<(Vector3Int,bool),Page> index;
        [NonSerialized] readonly List<(TerrainClipMask.Hull hull,float value)> shapes=new();
        [NonSerialized] int shapeHash, pendingHash;
        public int Revision=>revision^shapeHash;
        public bool Empty=>pages.Count==0 && shapes.Count==0;
        internal void BeginShapes() { shapes.Clear(); pendingHash=0; }
        internal void AddShape(TerrainClipMask.Hull hull,float value)
        {
            if (value==0) return;
            shapes.Add((hull,value));
            pendingHash=HashCode.Combine(pendingHash,hull.bounds,value);
            foreach (var plane in hull.planes) pendingHash=HashCode.Combine(pendingHash,plane);
        }
        internal void EndShapes() => shapeHash=pendingHash;

        static bool Overlaps(TerrainClipMask.Hull hull,Bounds box,bool volume)
        {
            if (!volume)
            {
                var c=box.center; c.y=hull.bounds.center.y; box.center=c;
                var e=box.extents; e.y=hull.bounds.extents.y; box.extents=e;
            }
            if (!hull.bounds.Intersects(box)) return false;
            foreach (var p in hull.planes)
            {
                var reach=new Vector3(Mathf.Abs(p.x),Mathf.Abs(p.y),Mathf.Abs(p.z));
                if (Vector3.Dot(p,box.center-hull.bounds.center)>p.w+Vector3.Dot(reach,box.extents)) return false;
            }
            return true;
        }
        public void OnBeforeSerialize() {}
        public void OnAfterDeserialize() => index=null;
        void Prepare()
        {
            if (index!=null) return;
            index=new();
            foreach (var page in pages) index[(page.key,page.volume)]=page;
        }

        static Vector3Int Key(Vector3Int p)=>Vector3Int.FloorToInt((Vector3)p/Side);
        static int At(Vector3Int p,bool volume)=>p.x+Side*(p.z+(volume ? Side*p.y : 0));
        public bool Dab(Vector3 center,float radius,float pitch,bool volume,float amount,float hardness,
            Func<Vector3,float> mask,float opacity)
        {
            if (!(pitch>0 && radius>0)) return false;
            amount=Mathf.Clamp(amount,-1,1);
            Prepare();
            var origin=center/pitch;
            if (!volume) origin.y=0;
            var span=Vector3.one*(radius/pitch);
            var nearest=Vector3Int.FloorToInt(origin);
            var low=Vector3Int.FloorToInt(origin-span);
            var high=Vector3Int.FloorToInt(origin+span);
            if (!volume) low.y=high.y=0;
            bool changed=false;
            const float edgeMin=.0001f;
            for (int z=low.z;z<=high.z;z++)
            for (int y=low.y;y<=high.y;y++)
            for (int x=low.x;x<=high.x;x++)
            {
                var p=new Vector3Int(x,y,z);
                var q=((Vector3)p+Vector3.one*.5f-origin)*(pitch/radius);
                if (!volume) q.y=0;
                if (radius<pitch && p==nearest) q=Vector3.zero;
                if (q.sqrMagnitude>=1) continue;
                float t=Mathf.Clamp01((1-q.magnitude)/Mathf.Max(edgeMin,1-hardness));
                float w=opacity*t*t*(3-2*t)*(mask==null ? 1 : mask(q));
                if (w<=0) continue;
                var key=Key(p);
                if (!index.TryGetValue((key,volume),out var page))
                {
                    if (amount==0) continue;
                    page=new Page { key=key,volume=volume,values=new float[Side*Side*(volume ? Side : 1)] };
                    pages.Add(page);
                    index.Add((key,volume),page);
                }
                int i=At(p-key*Side,volume);
                float old=page.values[i];
                float value=Mathf.Lerp(old,amount,w);
                if (old==value) continue;
                page.values[i]=value;
                changed=true;
            }
            if (changed) ++revision;
            return changed;
        }

        // Any positive request takes priority over reduction within the same leaf.
        public float Sample(Bounds box,float pitch,bool volume,Vector3 mapOrigin)
        {
            if (Empty) return 0;
            Prepare();
            var lo=Vector3Int.FloorToInt((box.min-mapOrigin)/pitch);
            var hi=Vector3Int.CeilToInt((box.max-mapOrigin)/pitch)-Vector3Int.one;
            if (!volume) lo.y=hi.y=0;
            var begin=Key(lo);
            var end=Key(hi);
            float best=0;
            for (int z=begin.z;z<=end.z;z++)
            for (int y=begin.y;y<=end.y;y++)
            for (int x=begin.x;x<=end.x;x++)
            {
                var k=new Vector3Int(x,y,z);
                if (!index.TryGetValue((k,volume),out var page)) continue;
                var a=Vector3Int.Max(Vector3Int.zero,lo-k*Side);
                var b=Vector3Int.Min(Vector3Int.one*(Side-1),hi-k*Side);
                for (int j=a.y;j<=b.y;j++)
                for (int v=a.z;v<=b.z;v++)
                for (int u=a.x;u<=b.x;u++)
                {
                    float value=page.values[At(new Vector3Int(u,j,v),volume)];
                    if (value>0) best=Mathf.Max(best,value);
                    else if (best<=0) best=Mathf.Min(best,value);
                }
            }
            foreach (var (hull,value) in shapes)
                if (Overlaps(hull,box,volume))
                    best=value>0?Mathf.Max(best,value):best<=0?Mathf.Min(best,value):best;
            return best;
        }

        internal Texture2D PlanarTexture(float pitch,Vector3 mapOrigin,out Vector4 rect)
        {
            rect=new Vector4(0,0,1,1);
            Vector3Int lo=default,hi=default;
            bool first=true;
            foreach (var page in pages)
            {
                if (page.volume) continue;
                lo=first ? page.key : Vector3Int.Min(lo,page.key);
                hi=first ? page.key : Vector3Int.Max(hi,page.key);
                first=false;
            }
            foreach (var (hull,_) in shapes)
            {
                var a=Key(Vector3Int.FloorToInt((hull.bounds.min-mapOrigin)/pitch));
                var b=Key(Vector3Int.FloorToInt((hull.bounds.max-mapOrigin)/pitch));
                a.y=b.y=0;
                lo=first?a:Vector3Int.Min(lo,a);
                hi=first?b:Vector3Int.Max(hi,b);
                first=false;
            }
            if (first) return null;
            var size=(hi-lo+Vector3Int.one)*Side;
            const int PreviewLimit=4096;
            int limit=Math.Min(PreviewLimit,SystemInfo.maxTextureSize);
            int scale=Mathf.Max(1,Mathf.CeilToInt(Mathf.Max(size.x,size.z)/(float)limit));
            int width=(size.x+scale-1)/scale, height=(size.z+scale-1)/scale;
            var texture=new Texture2D(width,height,TextureFormat.RFloat,false,true)
                { hideFlags=HideFlags.HideAndDontSave,wrapMode=TextureWrapMode.Clamp };
            var pixels=texture.GetRawTextureData<float>();
            for (int i=0;i<pixels.Length;i++) pixels[i]=0;
            foreach (var page in pages)
            {
                if (page.volume) continue;
                var offset=(page.key-lo)*Side;
                for (int z=0;z<Side;z++)
                for (int x=0;x<Side;x++)
                {
                    int i=(offset.x+x)/scale+width*((offset.z+z)/scale);
                    float v=page.values[x+z*Side];
                    if (v>0 || pixels[i]<=0) pixels[i]=v>0 ? Mathf.Max(v,pixels[i]) : Mathf.Min(v,pixels[i]);
                }
            }
            foreach (var (hull,value) in shapes)
            {
                float step=scale*pitch;
                Vector3 origin=mapOrigin+(Vector3)(lo*Side)*pitch;
                var min=Vector3Int.FloorToInt((hull.bounds.min-origin)/step);
                var max=Vector3Int.FloorToInt((hull.bounds.max-origin)/step);
                for (int z=Math.Max(0,min.z);z<=Math.Min(height-1,max.z);z++)
                for (int x=Math.Max(0,min.x);x<=Math.Min(width-1,max.x);x++)
                {
                    if (!Overlaps(hull,new Bounds(origin+new Vector3(x+.5f,0,z+.5f)*step,Vector3.one*step),false)) continue;
                    int i=z*width+x;
                    if (value>0 || pixels[i]<=0) pixels[i]=value>0?Mathf.Max(value,pixels[i]):Mathf.Min(value,pixels[i]);
                }
            }
            texture.Apply(false);
            rect=new Vector4(mapOrigin.x+lo.x*Side*pitch,mapOrigin.z+lo.z*Side*pitch,width*scale*pitch,height*scale*pitch);
            return texture;
        }
    }

    [Serializable]
    public class TerrainLodRange
    {
        [Min(0),Tooltip("Finest sample spacing in local units. Zero uses the base spacing.")]
        public float minSpacing;
        [Min(0),Tooltip("Coarsest spacing in local units. Zero uses Max LOD.")]
        public float maxSpacing;

        // Octree and ring spacing must stay on the same power-of-two lattice.
        public float Finest(float step,out int baseLevel)
        {
            const int MaxRefinement=10;
            baseLevel=minSpacing>0 ? Mathf.Clamp(Mathf.FloorToInt(Mathf.Log(step/minSpacing,2)),0,MaxRefinement) : 0;
            return step/(1<<baseLevel);
        }
        public int Levels(float step,int baseLevel,int levels) => maxSpacing>0 ?
            Mathf.Max(baseLevel,Mathf.FloorToInt(Mathf.Log(maxSpacing/step,2))) : levels+baseLevel;

        internal static int Bias(int level,float paint,int limit) =>
            Mathf.RoundToInt(Mathf.Lerp(level,paint>0 ? 0 : limit,Mathf.Abs(paint)));
    }
}
