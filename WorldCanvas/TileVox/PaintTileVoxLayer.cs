using System.Collections.Generic;
using UnityEngine;
using PiDev.WorldFlow.Core;

namespace PiDev.WorldFlow.TileVox
{
    /// <summary>Sparse tile placements in owner-local cell coordinates.</summary>
    public class PaintTileVoxLayer : CanvasLayer
    {
        [System.Serializable]
        public struct Cell
        {
            public Vector3Int position;
            [Tooltip("Zero-based tile index. Negative erases an earlier placement.")]
            public int tile;
        }
        public List<Cell> cells = new();
    }
}
