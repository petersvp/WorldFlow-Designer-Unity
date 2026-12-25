using System;
using System.Collections.Generic;
using UnityEngine;
using Mode = PiDev.WorldFlow.Terrain.HeightfieldObject.MeshingMode;

namespace PiDev.WorldFlow.Terrain
{
    internal partial class TerrainMesher
    {
        // Ring trim strips can share a physical chunk. Collect all of its patches,
        // including cached ones, before replacing that chunk's single mesh.
        Vector3Int HeightKey(Chunk patch)
        {
            double ratio = previousChunkRatio / (double)patch.scale;
            return new Vector3Int((int)Math.Floor(patch.start.x/ratio),0,(int)Math.Floor(patch.start.y/ratio));
        }

        void ReadHeightChunks(TerrainCommonSettings settings, Action<Vector3Int,Mesh> assign)
        {
            var selected = new Dictionary<Vector3Int,List<Chunk>>();
            foreach (var patch in work)
            {
                var key = HeightKey(patch);
                if (!selected.ContainsKey(key)) selected.Add(key,new List<Chunk>());
            }
            foreach (var patch in chunks)
                if (selected.TryGetValue(HeightKey(patch),out var list)) list.Add(patch);

            bool delaunay = mode == Mode.AdaptiveDelaunayTriangulation;
            var command = Adaptive ? new GraphicsBuffer.IndirectDrawArgs[1] : null;
            foreach (var entry in selected)
            {
                int points = 0, capacity = 0;
                foreach (var patch in entry.Value)
                {
                    points += (patch.cells.x+1)*(patch.cells.y+1);
                    capacity += patch.cells.x*patch.cells.y*IndicesPerCell;
                }
                var data = new Vertex[points];
                var triangles = delaunay ? null : new int[capacity];
                int first = 0, used = 0;
                foreach (var patch in entry.Value)
                {
                    int count = (patch.cells.x+1)*(patch.cells.y+1);
                    vertices.GetData(data,first,patch.vertexBase,count);
                    if (!delaunay)
                    {
                        int length = patch.cells.x*patch.cells.y*IndicesPerCell;
                        if (Adaptive)
                        {
                            drawArgs.GetData(command,0,patch.slot,1);
                            length = checked((int)command[0].vertexCountPerInstance);
                            if (length > patch.cells.x*patch.cells.y*IndicesPerCell)
                                throw new InvalidOperationException("Adaptive heightfield exceeded its chunk capacity.");
                        }
                        if (length > 0) indices.GetData(triangles,used,patch.indexBase,length);
                        for (int i=used; i<used+length; ++i) triangles[i] += first-patch.vertexBase;
                        used += length;
                    }
                    first += count;
                }
                if (delaunay) triangles = Triangulate(data,entry.Value);
                else Array.Resize(ref triangles,used);
                var mesh = BuildMesh(settings,data,triangles);
                var key = entry.Key;
                mesh.name = $"C({key.x},0,{key.z})";
                assign(key,mesh);
            }
        }
    }
}
