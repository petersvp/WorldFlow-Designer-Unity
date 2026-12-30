using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace PiDev.WorldFlow.Terrain
{
    public static class ChunkDebug
    {
        public class DispatchLog
        {
            readonly StringBuilder calls=new();
            readonly Dictionary<string,int> counts=new();
            int total;

            internal void Record(ComputeShader shader,string kernel,int groups,int first,int count,int limit)
            {
                string name=shader.name+"."+kernel;
                counts.TryGetValue(name,out int previous);
                counts[name]=previous+1;
                calls.Append('\n').Append(++total).Append(". ").Append(name)
                    .Append(" • groups ").Append(groups).Append(" × 1 × 1");
                if (count>0)
                    calls.Append(" • samples [").Append(first).Append(", ").Append(first+count)
                        .Append(") • lane limit ").Append(limit);
            }

            public override string ToString()
            {
                var result=new StringBuilder().Append(total).Append(" compute dispatches");
                foreach (var pair in counts)
                    result.Append("\n  ").Append(pair.Value).Append(" × ").Append(pair.Key);
                return result.Append(calls).ToString();
            }
        }

#if UNITY_EDITOR
        const string SessionKey="WorldFlow.ChunkDebug";
        static bool enabled=UnityEditor.SessionState.GetBool(SessionKey,false);
        public static bool Enabled
        {
            get => enabled;
            set
            {
                if (enabled==value) return;
                enabled=value;
                UnityEditor.SessionState.SetBool(SessionKey,value);
            }
        }
#else
        public static bool Enabled => false;
#endif

        public static void Log(Component owner,string message)
        {
            if (Enabled && owner!=null)
                BakeTrace.Write($"{Initials(owner.name)}#{owner.GetInstanceID()} • {message}",owner);
        }

        static string Initials(string name)
        {
            var result=new StringBuilder();
            bool start=true;
            foreach (char c in name)
            {
                if (!char.IsLetterOrDigit(c)) { start=true; continue; }
                if (start || char.IsUpper(c)) result.Append(char.ToUpperInvariant(c));
                start=false;
            }
            return result.Length>0 ? result.ToString() : name;
        }

        internal static void Keys(Component owner,string stage,IEnumerable<Vector3Int> keys,TerrainMesher mesher=null)
        {
            const int MaxPerLine=64;
            var seen=new HashSet<Vector3Int>();
            var line=new StringBuilder();
            foreach (var key in keys)
            {
                if (!seen.Add(key)) continue;
                if (line.Length>0) line.Append(' ');
                line.Append(mesher!=null ? mesher.ChunkName(key) : $"C({key.x},{key.y},{key.z})");
                if (seen.Count%MaxPerLine!=0) continue;
                Log(owner,$"{stage} [{seen.Count-MaxPerLine+1}–{seen.Count}] {line}");
                line.Clear();
            }
            if (line.Length>0 || seen.Count==0)
                Log(owner,$"{stage} [{seen.Count} total] {line}");
        }
    }

    internal partial class TerrainMesher
    {
        IEnumerable<Vector3Int> HeightKeys()
        {
            foreach (var patch in work) yield return HeightKey(patch);
        }

        IEnumerable<Vector3Int> DensityKeys(List<DensityChunk> jobs)
        {
            foreach (var job in jobs) yield return firstVoxel/OutputSide+job.start/OutputSide;
        }
    }
}
