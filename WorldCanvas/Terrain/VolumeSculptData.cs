using System;
using System.Collections.Generic;
using PiDev.VoxelCore;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    [Serializable]
    public class VolumeSculptData : ISerializationCallbackReceiver
    {
        const int Shift = 4, Side = 1 << Shift;
        [Serializable]
        class Block
        {
            public Vector3Int key;
            public byte[] packed;
            [NonSerialized] public SparseChunk3DFast<byte,Vector2> data;
            public SparseChunk3DFast<byte,Vector2> Read()
            {
                if (data == null)
                    data = packed == null || packed.Length == 0 ? new(Side,default) :
                        (SparseChunk3DFast<byte,Vector2>)new ChunkDeserializer3D<byte,Vector2>(Side).Deserialize(packed,false);
                return data;
            }
        }

        [SerializeField,HideInInspector] List<Block> blocks = new();
        [NonSerialized] Dictionary<Vector3Int,Block> lookup;
        [NonSerialized] HashSet<Block> dirty;

        public bool HasData => blocks.Count != 0;
        static Vector3Int Key(Vector3Int p) => new(p.x >> Shift,p.y >> Shift,p.z >> Shift);
        void Prepare()
        {
            if (lookup != null) return;
            lookup = new();
            dirty = new();
            foreach (var b in blocks) lookup[b.key]=b;
        }

        public Bounds Footprint(VolumeFieldSettings settings)
        {
            var box=new Bounds();
            for (int i=0;i<blocks.Count;i++)
            {
                var min=settings.chunkingOffset+(Vector3)(blocks[i].key*Side)*settings.voxelSize;
                var extent=Vector3.one*(Side*settings.voxelSize);
                var b=new Bounds(min+extent*.5f,extent+Vector3.one*(2*settings.voxelSize));
                if (i==0) box=b;
                else box.Encapsulate(b);
            }
            return box;
        }

        internal void CopyTo(Vector2[] target,Vector3Int first,Vector3Int size,Matrix4x4 toPaint)
        {
            Array.Clear(target,0,size.x*size.y*size.z);
            Prepare();
            var translation=Vector3Int.RoundToInt(toPaint.GetColumn(3));
            if (toPaint!=Matrix4x4.Translate(translation))
            {
                int i=0;
                for (int z=0;z<size.z;z++)
                for (int y=0;y<size.y;y++)
                for (int x=0;x<size.x;x++,i++)
                {
                    var p=Vector3Int.RoundToInt(toPaint.MultiplyPoint3x4(first+new Vector3Int(x,y,z)));
                    var key=Key(p);
                    if (!lookup.TryGetValue(key,out var block)) continue;
                    p-=key*Side;
                    target[i]=block.Read()[p.x,p.y,p.z];
                }
                return;
            }
            first+=translation;
            var low=Key(first);
            var high=Key(first+size-Vector3Int.one);
            for (int z=low.z;z<=high.z;z++)
            for (int y=low.y;y<=high.y;y++)
            for (int x=low.x;x<=high.x;x++)
            {
                if (!lookup.TryGetValue(new Vector3Int(x,y,z),out var block)) continue;
                var offset=block.key*Side-first;
                foreach (var entry in block.Read().Enumerate())
                {
                    var q=offset+new Vector3Int(entry.x,entry.y,entry.z);
                    if ((uint)q.x<size.x && (uint)q.y<size.y && (uint)q.z<size.z)
                        target[q.x+size.x*(q.y+size.y*q.z)]=entry.value;
                }
            }
        }

        public int Revision { get; private set; }

        public void SetVoxel(Vector3Int voxel,float density,float influence=1)
        {
            Prepare();
            var key=Key(voxel);
            if (!lookup.TryGetValue(key,out var block))
            {
                if (influence<=0) return;
                block=new Block {key=key};
                blocks.Add(block);
                lookup.Add(key,block);
            }
            var p=voxel-key*Side;
            block.Read()[p.x,p.y,p.z]=influence<=0 ? default : new Vector2(Mathf.Clamp(density,-1,1),Mathf.Clamp01(influence));
            ++Revision;
            dirty.Add(block);
        }

        public void OnBeforeSerialize() => Flush();
        public void Flush()
        {
            if (dirty == null || dirty.Count==0) return;
            var codec=new ChunkBlitSerializer3D<byte,Vector2>();
            foreach (var b in dirty)
            {
                if (b.data.IsEmpty()) { blocks.Remove(b); lookup.Remove(b.key); }
                else b.packed=codec.SerializeSparse(b.data,true);
            }
            dirty.Clear();
        }

        public void Invalidate()
        {
            lookup=null;
            dirty=null;
            foreach (var block in blocks) block.data=null;
        }
        public void OnAfterDeserialize() => Invalidate();
    }
}
