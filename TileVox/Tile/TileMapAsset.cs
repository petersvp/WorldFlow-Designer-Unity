using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace TileVox
{
    /// <summary>Bounds and tile definitions used by a TileVox tile map.</summary>
    [CreateAssetMenu(menuName = "WorldFlow/3D TileMap", order = 0)]
    public class TileMapAsset : ScriptableObject
    {
        public Bounds bounds = new Bounds(Vector3.zero, Vector3.one);
        public List<Tile> tiles = new List<Tile>();
        [Tooltip("Renderer data from the active Universal RP asset's Renderer List.")]
        public ScriptableRendererData previewRendererData;
    }
}
