using System.Collections.Generic;
using UnityEngine;

namespace PiDev.WorldFlow.Core
{
    public static partial class BrushBoolean
    {
        // Weld positions, never corner attributes. Insert intermediate points
        // on both sides of a T junction before constructing adjacency.
        public static void Stitch(List<BrushFace> faces)
        {
            if (faces.Count==0) return;
            const float minTolerance=1e-7f;
            var region=BoundsOf(faces);
            float epsilon=Mathf.Max(minTolerance,region.size.magnitude*RelativeTolerance);
            float squared=epsilon*epsilon;
            var points=new Dictionary<Vector3Int,Vector3>();
            Vector3Int Key(Vector3 p)=>Vector3Int.RoundToInt((p-region.center)/epsilon);
            for (int i=faces.Count-1;i>=0;i--)
            {
                var f=faces[i];
                f.neighbors.Clear();
                for (int j=f.loop.Count-1;j>=0;j--)
                {
                    var v=f.loop[j];
                    var key=Key(v.position);
                    if (points.TryGetValue(key,out var p)) v.position=p;
                    else points.Add(key,v.position);
                    f.loop[j]=v;
                    if ((v.position-f.loop[(j+1)%f.loop.Count].position).sqrMagnitude<=squared) f.loop.RemoveAt(j);
                }
                Vector3 area=default;
                for (int j=2;j<f.loop.Count;j++)
                    area+=Vector3.Cross(f.loop[j-1]-f.loop[0],f.loop[j]-f.loop[0]);
                if (f.loop.Count<3 || area.magnitude<=squared) faces.RemoveAt(i);
            }
            // Merge only paired triangles with continuous attributes. Keep
            // both source indices so cut and imported faces remain traceable.
            var pairs=new Dictionary<(Vector3Int,Vector3Int),BrushFace>();
            foreach (var face in faces)
            {
                if (face.loop.Count!=3) continue;
                for (int i=0;i<3;i++)
                {
                    var a=face.loop[i]; var b=face.loop[(i+1)%3]; var c=face.loop[(i+2)%3];
                    var edge=(Key(a.position),Key(b.position));
                    if (!pairs.TryGetValue((edge.Item2,edge.Item1),out var other) || other.loop.Count!=3 ||
                        face.source!=other.source || face.material!=other.material ||
                        (face.plane.normal-other.plane.normal).sqrMagnitude>RelativeTolerance*RelativeTolerance)
                    { pairs[edge]=face; continue; }
                    int j=other.loop.FindIndex(v=>v.position.Equals(b.position));
                    if (j<0 || !other.loop[j].Equals(b) || !other.loop[(j+1)%3].Equals(a)) continue;
                    var d=other.loop[(j+2)%3];
                    Vector3 n=face.plane.normal;
                    if (Vector3.Dot(Vector3.Cross(a-c,d-a),n)<=squared ||
                        Vector3.Dot(Vector3.Cross(b-d,c-b),n)<=squared) continue;
                    other.loop=new(){a,d,b,c};
                    other.secondaryIndex=face.index;
                    face.loop.Clear();
                    break;
                }
            }
            faces.RemoveAll(f=>f.loop.Count==0);
            var ordered=new List<Vector3>[3];
            for (int k=0;k<3;k++)
            {
                int axis=k;
                ordered[k]=new(points.Values);
                ordered[k].Sort((a,b)=>a[axis].CompareTo(b[axis]));
            }
            var edges=new Dictionary<(Vector3Int,Vector3Int),int>();
            var split=new List<(float t,Vector3 point)>();
            for (int i=0;i<faces.Count;i++)
            {
                var face=faces[i];
                var loop=new List<MeshVertex>();
                var a=face.loop[^1];
                foreach (var b in face.loop)
                {
                    Vector3 delta=b-a;
                    int axis=Mathf.Abs(delta.x)>Mathf.Abs(delta.y)?0:1;
                    if (Mathf.Abs(delta.z)>Mathf.Abs(delta[axis])) axis=2;
                    var sorted=ordered[axis];
                    float min=Mathf.Min(a.position[axis],b.position[axis]);
                    float max=Mathf.Max(a.position[axis],b.position[axis]);
                    int lo=0,hi=sorted.Count;
                    while (lo<hi)
                    {
                        int mid=(lo+hi)/2;
                        if (sorted[mid][axis]<=min) lo=mid+1; else hi=mid;
                    }
                    split.Clear();
                    for (int j=lo;j<sorted.Count && sorted[j][axis]<max;j++)
                    {
                        Vector3 point=sorted[j];
                        float t=Vector3.Dot(point-a.position,delta)/delta.sqrMagnitude;
                        if (t<=0 || t>=1 || (point-a.position).sqrMagnitude<=squared || (point-b.position).sqrMagnitude<=squared) continue;
                        if ((point-(a.position+t*delta)).sqrMagnitude<=squared) split.Add((t,point));
                    }
                    split.Sort((x,y)=>x.t.CompareTo(y.t));
                    foreach (var item in split)
                    {
                        var v=Interpolate(a,b,item.t);
                        v.position=item.point;
                        loop.Add(v);
                    }
                    loop.Add(b);
                    a=b;
                }
                face.loop=loop;
                var from=Key(loop[^1].position);
                foreach (var v in loop)
                {
                    var to=Key(v.position);
                    if (edges.TryGetValue((to,from),out int other))
                    {
                        faces[other].neighbors.Add(i);
                        face.neighbors.Add(other);
                    }
                    edges[(from,to)]=i;
                    from=to;
                }
            }
        }
    }
}
