using System.Collections.Generic;
using PiDev.WorldFlow.Noise.Graph;
using UnityEngine;

namespace PiDev.WorldFlow.Editor
{
    [CreateAssetMenu(menuName="WorldFlow/Terrain Brush Palette")]
    public class TerrainBrushPalette : ScriptableObject
    {
        [System.Serializable]
        public class Preset
        {
            public string name;
            [System.NonSerialized] internal Object unityBrush;
            [System.NonSerialized] internal string key;
            public Texture2D texture;
            public bool alpha;
            public NFLGraphNodeResult graph;
            [Range(0,1)] public float hardness, turbulence;
            [Min(.05f)] public float aspect=1, spacing=.15f;
            public bool snap=true;
        }

        public List<Preset> brushes=Defaults();

        internal static List<Preset> Defaults() => new()
        {
            new Preset { name="Soft" },
            new Preset { name="Round", hardness=.45f },
            new Preset { name="Firm", hardness=.78f },
            new Preset { name="Hard", hardness=1 }
        };
    }
}
