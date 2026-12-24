using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using PiDev.TileVox;

namespace PiDev.WorldFlow.Editor.TileVox
{
    internal struct EditElementSelection
    {
        public Tile tile;
        public int part;
        public int triangle;
        public int edge;
        public int vertex;
    }

    internal static class TileSelectionUtility
    {
        internal static bool TryGetTriangle(Tile tile, EditElementSelection selection,
            out TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle triangle)
        {
            triangle = default;
            if (tile == null) return false;
            TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge> mesh = GetTilePart(tile, selection.part);
            if (mesh == null || mesh.triangles == null || selection.triangle < 0 ||
                selection.triangle >= mesh.triangles.Count) return false;
            triangle = mesh.triangles[selection.triangle];
            return true;
        }

        internal static void SelectCoplanarFaces(Tile tile, EditElementSelection hit, Transform tileTransform,
            Vector3 cameraPosition, CullMode cullMode, bool[] visibleSides,
            List<EditElementSelection> selected, bool toggleSelection)
        {
            if (tile == null || tileTransform == null || selected == null ||
                !TryGetTriangle(tile, hit,
                    out TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle sourceTriangle)) return;
            Vector3 planeOrigin = tileTransform.TransformPoint(sourceTriangle.a.position);
            Vector3 planeNormal = Vector3.Cross(
                tileTransform.TransformPoint(sourceTriangle.b.position) - planeOrigin,
                tileTransform.TransformPoint(sourceTriangle.c.position) - planeOrigin).normalized;
            if (planeNormal.sqrMagnitude < 0.5f) return;

            const float planeTolerance = 0.0001f;
            var planeFaces = new List<EditElementSelection>();
            for (int part = 0; part < 7; part++)
            {
                if (part > 0 && visibleSides != null && part - 1 < visibleSides.Length &&
                    !visibleSides[part - 1]) continue;
                TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge> mesh = GetTilePart(tile, part);
                if (mesh == null || mesh.triangles == null) continue;
                for (int triangleIndex = 0; triangleIndex < mesh.triangles.Count; triangleIndex++)
                {
                    TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle triangle = mesh.triangles[triangleIndex];
                    Vector3 a = tileTransform.TransformPoint(triangle.a.position);
                    Vector3 b = tileTransform.TransformPoint(triangle.b.position);
                    Vector3 c = tileTransform.TransformPoint(triangle.c.position);
                    Vector3 rawCandidateNormal = Vector3.Cross(b - a, c - a);
                    Vector3 candidateNormal = rawCandidateNormal.normalized;
                    if (Mathf.Abs(Vector3.Dot(candidateNormal, planeNormal)) < 0.9999f ||
                        Mathf.Abs(Vector3.Dot(a - planeOrigin, planeNormal)) > planeTolerance ||
                        Mathf.Abs(Vector3.Dot(b - planeOrigin, planeNormal)) > planeTolerance ||
                        Mathf.Abs(Vector3.Dot(c - planeOrigin, planeNormal)) > planeTolerance) continue;
                    Vector3 center = (a + b + c) / 3f;
                    float facing = Vector3.Dot(rawCandidateNormal, cameraPosition - center);
                    if (cullMode == CullMode.Back && facing <= 0f || cullMode == CullMode.Front && facing >= 0f)
                        continue;
                    if (!IsVisibleFromCamera(tile, tileTransform, cameraPosition, center, cullMode,
                            visibleSides, part, triangleIndex)) continue;
                    planeFaces.Add(new EditElementSelection
                    {
                        tile = tile,
                        part = part,
                        triangle = triangleIndex,
                        edge = -1,
                        vertex = -1
                    });
                }
            }

            if (!toggleSelection)
            {
                selected.AddRange(planeFaces);
                return;
            }

            bool allSelected = true;
            foreach (EditElementSelection planeFace in planeFaces)
            {
                if (selected.Exists(selection => selection.tile == planeFace.tile &&
                    selection.part == planeFace.part && selection.triangle == planeFace.triangle &&
                    selection.edge < 0)) continue;
                allSelected = false;
                break;
            }
            foreach (EditElementSelection planeFace in planeFaces)
            {
                int index = selected.FindIndex(selection => selection.tile == planeFace.tile &&
                    selection.part == planeFace.part && selection.triangle == planeFace.triangle &&
                    selection.edge < 0);
                if (allSelected && index >= 0) selected.RemoveAt(index);
                else if (index < 0) selected.Add(planeFace);
            }
        }

        private static bool IsVisibleFromCamera(Tile tile, Transform tileTransform, Vector3 cameraPosition,
            Vector3 candidateCenter, CullMode cullMode, bool[] visibleSides, int candidatePart,
            int candidateTriangle)
        {
            Vector3 towardCandidate = candidateCenter - cameraPosition;
            float candidateDistance = towardCandidate.magnitude;
            if (candidateDistance <= 0f) return false;
            Ray ray = new Ray(cameraPosition, towardCandidate / candidateDistance);
            float nearestDistance = float.PositiveInfinity;
            int nearestPart = -1;
            int nearestTriangle = -1;
            for (int part = 0; part < 7; part++)
            {
                if (part > 0 && visibleSides != null && part - 1 < visibleSides.Length &&
                    !visibleSides[part - 1]) continue;
                TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge> mesh = GetTilePart(tile, part);
                if (mesh == null || mesh.triangles == null) continue;
                for (int triangleIndex = 0; triangleIndex < mesh.triangles.Count; triangleIndex++)
                {
                    TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge>.Triangle triangle = mesh.triangles[triangleIndex];
                    Vector3 a = tileTransform.TransformPoint(triangle.a.position);
                    Vector3 b = tileTransform.TransformPoint(triangle.b.position);
                    Vector3 c = tileTransform.TransformPoint(triangle.c.position);
                    if (!MeshCoreGeometry.RayIntersectsTriangle(ray, a, b, c, cullMode, out float distance) ||
                        distance >= nearestDistance) continue;
                    nearestDistance = distance;
                    nearestPart = part;
                    nearestTriangle = triangleIndex;
                }
            }
            float tolerance = Mathf.Max(0.0001f, candidateDistance * 0.00001f);
            return nearestPart == candidatePart && nearestTriangle == candidateTriangle &&
                   Mathf.Abs(nearestDistance - candidateDistance) <= tolerance;
        }

        private static TriangleMeshV<Tile.Vertex, Tile.Face, Tile.Edge> GetTilePart(Tile tile, int part)
        {
            if (tile == null || tile.mainMesh == null) return null;
            switch (part)
            {
                case 1: return tile.mainMesh.positiveX;
                case 2: return tile.mainMesh.negativeX;
                case 3: return tile.mainMesh.positiveY;
                case 4: return tile.mainMesh.negativeY;
                case 5: return tile.mainMesh.positiveZ;
                case 6: return tile.mainMesh.negativeZ;
                default: return tile.mainMesh.center;
            }
        }
    }
}
