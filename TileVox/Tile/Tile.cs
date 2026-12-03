using UnityEngine;
using WorldFlow;

namespace TileVox
{
    /// <summary>WorldFlow triangle geometry for a tile's center and six sides.</summary>
    [CreateAssetMenu(menuName = "WorldFlow/3D Tile", order = 0)]
    public class Tile : ScriptableObject
    {
        public TriangleMesh center = new TriangleMesh();
        public TriangleMesh positiveX = new TriangleMesh();
        public TriangleMesh negativeX = new TriangleMesh();
        public TriangleMesh positiveY = new TriangleMesh();
        public TriangleMesh negativeY = new TriangleMesh();
        public TriangleMesh positiveZ = new TriangleMesh();
        public TriangleMesh negativeZ = new TriangleMesh();
    }
}
