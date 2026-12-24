using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace PiDev.TileVox
{
    /// <summary>Bounds and tile definitions used by a TileVox tile map.</summary>
    [CreateAssetMenu(menuName = "WorldFlow/3D TileMap", order = 0)]
    public class TileMapAsset : ScriptableObject
    {
        [System.Serializable]
        public struct Lighting
        {
            public Color light0Color;
            public float light0Intensity;
            public Color light1Color;
            public float light1Intensity;
        }

        [System.Serializable]
        public class AppearanceSettings
        {
            public Material material;
            public float cameraDistance = 14f;
            public bool postProcessingEnabled = true;
            public bool dropShadows = true;
            public Lighting lighting = new Lighting
            {
                light0Color = Color.white,
                light0Intensity = 1.2f,
                light1Color = Color.white,
                light1Intensity = 1f
            };
            public float renderScale = 2f;
            public Color backgroundColor;
            public Color selectionColor;
            public Color tileDropAreaColor;
            [HideInInspector] public bool themeColorsInitialized;
        }

        public AppearanceSettings appearanceSettings = new AppearanceSettings();
        public Bounds bounds = new Bounds(Vector3.zero, Vector3.one);
        public List<Tile> tiles = new List<Tile>();
        [Tooltip("Renderer data from the active Universal RP asset's Renderer List.")]
        public ScriptableRendererData previewRendererData;
    }
}
