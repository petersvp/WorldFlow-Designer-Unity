using System.Collections.Generic;
using UnityEngine;
using static PiDev.WorldFlow.FloorPlan.SketchGeometry;

namespace PiDev.WorldFlow.FloorPlan
{
    public class RoomAdjacencyGraph
    {
        public readonly Dictionary<string,string> rooms=new();
        public readonly HashSet<(string a,string b)> connections=new();
        public readonly Dictionary<string,Sketch> settings=new();

        public void Build(Dictionary<Sketch,List<Segment>> paths)
        {
            rooms.Clear(); connections.Clear(); settings.Clear();
            var touching=new List<(Sketch a,Sketch b)>();
            var floors=new List<Sketch>();
            foreach (var item in paths)
            {
                var s=item.Key;
                if (!s.Slab) continue;
                rooms[s.id]=string.IsNullOrEmpty(s.manualGroup)?s.id:s.manualGroup;
                foreach (var other in floors)
                {
                    if (!Across(item.Value,paths[other])) continue;
                    touching.Add((s,other));
                    if (s.separateRoom || other.separateRoom || !string.IsNullOrEmpty(s.manualGroup) || !string.IsNullOrEmpty(other.manualGroup)) continue;
                    if (string.IsNullOrEmpty(s.roomTag)?s.roomColor!=other.roomColor || !string.IsNullOrEmpty(other.roomTag):s.roomTag!=other.roomTag) continue;
                    string old=rooms[s.id],group=rooms[other.id];
                    foreach (var floor in floors) if (rooms[floor.id]==old) rooms[floor.id]=group;
                    rooms[s.id]=group;
                }
                floors.Add(s);
            }
            foreach (var s in floors) settings[rooms[s.id]]=s;
            foreach (var (a,b) in touching)
            {
                string x=rooms[a.id],y=rooms[b.id];
                if (x==y) continue;
                connections.Add(string.CompareOrdinal(x,y)<0?(x,y):(y,x));
            }
        }

        static bool Across(List<Segment> a,List<Segment> b)
        {
            foreach (var x in a)
            foreach (var y in b)
            {
                if (Intersect(x,y,out var t,out var u) && t>Epsilon && t<1-Epsilon && u>Epsilon && u<1-Epsilon) return true;
                if (Mathf.Abs(Cross((x.b-x.a).normalized,(y.b-y.a).normalized))>Epsilon) continue;
                float lo=Project(x,y.a),hi=Project(x,y.b);
                float from=Mathf.Max(0,Mathf.Min(lo,hi)),to=Mathf.Min(1,Mathf.Max(lo,hi));
                if (to-from>Epsilon && On(y,Vector2.Lerp(x.a,x.b,(from+to)/2))) return true;
            }
            return false;
        }
    }
}
