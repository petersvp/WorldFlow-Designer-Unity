using g4;
using PiDev.VoxelCore;
using System;
using System.Collections.Generic;
using TileVox;
using TileVox.Meshing;

namespace WorldFlow
{
    /// <summary>Builds bevels on block surfaces using voxel occupancy and edge selection tables.</summary>
    public class WFCBeveler
    {
        private const int SectorCount = 12;
        private const byte Cap = 1, FromU = 2, FromV = 4;
        private const double Epsilon = 1e-9;

        private struct Sector
        {
            public int solidOctant, edgeU, edgeV, sheet;
        }

        private struct Connection
        {
            public int first, second, ray;
            public bool planar, convex;
        }

        private struct FaceRule
        {
            public int cap, fromU, fromV;
        }

        private class CornerCase
        {
            public Sector[] sectors;
            public Connection[] edges;
            public FaceRule[] rules;
            public byte[] cuts;
        }

        private class Corner
        {
            public int occupancy, visible, selected;
            public FaceCorner[] faces = new FaceCorner[SectorCount];
            public List<Border> borders;
        }

        private class FaceCorner
        {
            public int outgoingRay, sheet;
            public Vector3d incoming, outgoing;
            public Vector3d? before, after;
            public List<Vector3d> profile;
            public uint color, material;
        }

        private struct Border
        {
            public Vector3d a, b;
            public FaceCorner owner;
        }

        private static readonly CornerCase[] cases = BuildCases();
        private readonly StructureMesherResult3D source;

        public IList<EdgeSelection> edgeSets;
        public double bevelDistance = 0.2;
        public int bevelSegments = 1;
        public double profileRoundness = 0.5;

        /// <summary>Uses the block mesher faces and keeps their material and boundary metadata.</summary>
        public WFCBeveler(StructureMesherResult3D source)
        {
            this.source = source ?? throw new ArgumentNullException(nameof(source));
        }

        /// <summary>Number of valid selection masks for the incident edges of this occupancy mask.</summary>
        /// <remarks>Each occupancy bit represents one octant. In the octant index, bits 0, 1 and 2
        /// indicate the positive X, Y and Z sides of the corner.</remarks>
        public static int GetSelectionCount(byte occupancy) => 1 << cases[occupancy].edges.Length;

        /// <summary>Returns a WFC socket label for a face of the dual cell.</summary>
        /// <remarks>Opposite faces compare labels in world axis order. Width and profile samples
        /// are shared separately by the grid edge crossing that face.</remarks>
        public static byte GetFaceSocket(byte occupancy, int selectedEdges, int axis, bool positive)
        {
            if ((uint)axis >= 3) throw new ArgumentOutOfRangeException(nameof(axis));
            if ((uint)selectedEdges >= (uint)GetSelectionCount(occupancy))
                throw new ArgumentOutOfRangeException(nameof(selectedEdges));
            int sign = positive ? 1 : 0;
            int uAxis = (axis + 1) % 3, vAxis = (axis + 2) % 3;
            int socket = 0;
            for (int corner = 0; corner < 4; corner++)
            {
                int octant = (sign << axis) | ((corner & 1) << uAxis) | ((corner >> 1) << vAxis);
                if (HasBit(occupancy, octant)) socket |= 1 << corner;
            }
            bool diagonal = socket == 0b0110 || socket == 0b1001;
            var topology = cases[occupancy];
            for (int i = 0; i < topology.edges.Length; i++)
            {
                Connection edge = topology.edges[i];
                if (edge.ray != axis * 2 + sign || !HasBit(selectedEdges, i)) continue;
                int octant = topology.sectors[edge.first].solidOctant;
                int component = diagonal ? ((octant >> uAxis) & 1) | (((octant >> vAxis) & 1) << 1) : 0;
                socket |= 1 << (4 + component);
            }
            return (byte)socket;
        }

        /// <summary>Bevels the visible faces using solid voxels in the mesh range and its one-cell halo.</summary>
        public StructureMesherResult3D Apply<T>(IVoxelDataAccess3D<T> data, Range3D range)
        {
            if (source.Quads == null || source.Quads.Count == 0 || profileRoundness >= 1)
                return source;

            var corners = new Dictionary<Vector3i, Corner>();
            var tiles = new List<Face>(source.Quads.Count);
            var quads = new List<Face>(source.Quads.Count);
            foreach (var face in source.Quads)
                ImportFace(face, tiles, quads, corners);
            if (tiles.Count == 0) return source;

            ReadOccupancy(data, range, corners);
            bool automatic = edgeSets == null || edgeSets.Count == 0;
            var widths = automatic ? null : GetSelectedWidths();
            bool hasBevel = false;
            // Both ends of a grid edge use the same world-space key and profile parameters.
            foreach (var entry in corners)
            {
                Corner corner = entry.Value;
                var topology = cases[corner.occupancy];
                for (int i = 0; i < topology.edges.Length; i++)
                {
                    Connection edge = topology.edges[i];
                    int sides = (1 << edge.first) | (1 << edge.second);
                    if ((corner.visible & sides) != sides) continue;
                    if (automatic ? !edge.planar && bevelDistance != 0 :
                        widths.TryGetValue(EdgeKey(entry.Key, edge.ray), out double width) && width != 0)
                        corner.selected |= 1 << i;
                }
                hasBevel |= corner.selected != 0;
            }
            if (!hasBevel) return source;

            List<NgonFace> ngons = null;
            List<TriangleFace> triangles = null;
            var faceCorners = new FaceCorner[4];
            foreach (var face in tiles)
                CutFace(face, corners, widths);
            foreach (var entry in corners)
                JoinEdges(entry.Key, entry.Value, corners, quads, ref triangles);
            foreach (var face in tiles)
            {
                List<Vector3d> outline = GetFaceOutline(face, corners, faceCorners);
                if (outline == null)
                    quads.Add(new Face(faceCorners[0].incoming, faceCorners[1].incoming,
                        faceCorners[2].incoming, faceCorners[3].incoming, face.color, face.material));
                else
                {
                    ngons ??= source.Ngons == null ? new List<NgonFace>() : new List<NgonFace>(source.Ngons);
                    ngons.Add(new NgonFace(outline, face.color, face.material));
                }
            }
            foreach (var corner in corners.Values)
                FillJunction(corner, quads, ref triangles);

            if (triangles != null && source.Triangles != null)
                triangles.AddRange(source.Triangles);

            return new StructureMesherResult3D
            {
                Quads = quads,
                Ngons = ngons ?? source.Ngons,
                Triangles = triangles ?? source.Triangles,
                LedgeBoundaries = source.LedgeBoundaries,
                BaseBoundaries = source.BaseBoundaries,
                WallToCeilingBoundaries = source.WallToCeilingBoundaries,
                CeilingToWallBoundaries = source.CeilingToWallBoundaries,
                WallCornerBoundaries = source.WallCornerBoundaries,
                MaterialBoundaries = source.MaterialBoundaries,
                ColorBoundaries = source.ColorBoundaries
            };
        }

        private static CornerCase[] BuildCases()
        {
            var table = new CornerCase[256];
            for (int mask = 0; mask < table.Length; mask++)
            {
                var sectors = new Sector[SectorCount];
                for (int i = 0; i < sectors.Length; i++)
                {
                    int axis = i / 4;
                    int low = ((i & 1) << ((axis + 1) % 3)) | (((i >> 1) & 1) << ((axis + 2) % 3));
                    int high = low | (1 << axis);
                    bool lowSolid = HasBit(mask, low), highSolid = HasBit(mask, high);
                    sectors[i] = new Sector
                    {
                        solidOctant = lowSolid == highSolid ? -1 : lowSolid ? low : high,
                        edgeU = -1,
                        edgeV = -1,
                        sheet = i
                    };
                }

                var edges = BuildConnections(sectors);
                var rules = new FaceRule[SectorCount];
                var cuts = new byte[(1 << edges.Length) * SectorCount];
                for (int i = 0; i < sectors.Length; i++)
                {
                    Sector face = sectors[i];
                    if (face.solidOctant < 0) continue;
                    FaceRule rule = FindFaceRule(i, sectors, edges);
                    rules[i] = rule;
                    for (int selected = 0; selected < (1 << edges.Length); selected++)
                    {
                        bool fromU = HasBit(selected, rule.fromU) && !HasBit(selected, face.edgeV);
                        bool fromV = HasBit(selected, rule.fromV) && !HasBit(selected, face.edgeU);
                        byte cut = HasBit(selected, rule.cap) ? Cap : (byte)0;
                        if (fromU && (fromV || !IsPlanar(edges, face.edgeV))) cut |= FromU;
                        if (fromV && (fromU || !IsPlanar(edges, face.edgeU))) cut |= FromV;
                        cuts[selected * SectorCount + i] = cut;
                    }
                }
                table[mask] = new CornerCase { sectors = sectors, edges = edges, rules = rules, cuts = cuts };
            }
            return table;
        }

        private static Connection[] BuildConnections(Sector[] sectors)
        {
            var edges = new List<Connection>();
            Span<int> incident = stackalloc int[4];
            for (int ray = 0; ray < 6; ray++)
            {
                int axis = ray >> 1, sign = ray & 1, count = 0;
                for (int face = 0; face < sectors.Length; face++)
                    if (sectors[face].solidOctant >= 0 && face / 4 != axis &&
                        ((sectors[face].solidOctant >> axis) & 1) == sign)
                        incident[count++] = face;

                if (count == 2)
                    AddConnection(sectors, edges, ray, incident[0], incident[1]);
                else if (count == 4)
                {
                    // A diagonal pair stays two surfaces, each wrapping its own solid octant.
                    for (int i = 0; i < count; i++)
                        for (int j = i + 1; j < count; j++)
                            if (sectors[incident[i]].solidOctant == sectors[incident[j]].solidOctant)
                                AddConnection(sectors, edges, ray, incident[i], incident[j]);
                }
            }
            return edges.ToArray();
        }

        private static void AddConnection(Sector[] sectors, List<Connection> edges, int ray, int first, int second)
        {
            int axis = ray >> 1, index = edges.Count;
            if ((first / 4 + 1) % 3 == axis) sectors[first].edgeU = index;
            else sectors[first].edgeV = index;
            if ((second / 4 + 1) % 3 == axis) sectors[second].edgeU = index;
            else sectors[second].edgeV = index;
            int firstSheet = sectors[first].sheet, secondSheet = sectors[second].sheet;
            if (firstSheet != secondSheet)
                for (int i = 0; i < sectors.Length; i++)
                    if (sectors[i].sheet == secondSheet) sectors[i].sheet = firstSheet;
            edges.Add(new Connection
            {
                first = first, second = second, ray = ray,
                planar = first / 4 == second / 4,
                convex = sectors[first].solidOctant == sectors[second].solidOctant
            });
        }

        private static FaceRule FindFaceRule(int index, Sector[] sectors, Connection[] edges)
        {
            Sector face = sectors[index];
            int nextU = Across(index, face.edgeU, sectors, edges);
            int nextV = Across(index, face.edgeV, sectors, edges);
            return new FaceRule
            {
                cap = nextU == nextV ? nextU : -1,
                fromU = IsPlanar(edges, face.edgeU) && nextU >= 0 && edges[nextU].convex ? nextU : -1,
                fromV = IsPlanar(edges, face.edgeV) && nextV >= 0 && edges[nextV].convex ? nextV : -1
            };
        }

        private static int Across(int index, int edge, Sector[] sectors, Connection[] edges)
        {
            if (edge < 0) return -1;
            Connection connection = edges[edge];
            Sector next = sectors[connection.first == index ? connection.second : connection.first];
            return next.edgeU == edge ? next.edgeV : next.edgeU;
        }

        private static bool IsPlanar(Connection[] edges, int edge) => edge >= 0 && edges[edge].planar;
        private static bool HasBit(int mask, int bit) => bit >= 0 && (mask & (1 << bit)) != 0;

        private static void ImportFace(Face face, List<Face> tiles, List<Face> quads,
            Dictionary<Vector3i, Corner> corners)
        {
            Vector3d u = face.b - face.a, v = face.d - face.a;
            int uAxis = AxisOf(u), vAxis = AxisOf(v);
            if (uAxis < 0 || vAxis < 0 || uAxis == vAxis ||
                (face.c - face.a - u - v).LengthSquared > Epsilon * Epsilon ||
                !OnGrid(face.a) || !OnGrid(face.c))
            {
                quads.Add(face);
                return;
            }

            int axis = 3 - uAxis - vAxis;
            int columns = (int)Math.Round(Math.Abs(u[uAxis]));
            int rows = (int)Math.Round(Math.Abs(v[vAxis]));
            if (columns == 0 || rows == 0)
            {
                quads.Add(face);
                return;
            }
            u /= columns;
            v /= rows;
            for (int y = 0; y < rows; y++)
                for (int x = 0; x < columns; x++)
                {
                    Vector3d a = face.a + u * x + v * y;
                    var tile = new Face(a, a + u, a + u + v, a + v, face.color, face.material);
                    tiles.Add(tile);
                    AddSector(corners, tile.a, axis, u + v);
                    AddSector(corners, tile.b, axis, v - u);
                    AddSector(corners, tile.c, axis, -u - v);
                    AddSector(corners, tile.d, axis, u - v);
                }
        }

        private static void AddSector(Dictionary<Vector3i, Corner> corners, Vector3d vertex, int axis, Vector3d inside)
        {
            Vector3i point = GridPoint(vertex);
            if (!corners.TryGetValue(point, out Corner corner))
            {
                corner = new Corner();
                corners.Add(point, corner);
            }
            corner.visible |= 1 << SectorIndex(axis, inside);
        }

        private static void ReadOccupancy<T>(IVoxelDataAccess3D<T> data, Range3D range,
            Dictionary<Vector3i, Corner> corners)
        {
            var halo = new Range3D(
                range.minX == int.MinValue ? int.MinValue : range.minX - 1,
                range.maxX == int.MaxValue ? int.MaxValue : range.maxX + 1,
                range.minY == int.MinValue ? int.MinValue : range.minY - 1,
                range.maxY == int.MaxValue ? int.MaxValue : range.maxY + 1,
                range.minZ == int.MinValue ? int.MinValue : range.minZ - 1,
                range.maxZ == int.MaxValue ? int.MaxValue : range.maxZ + 1);
            foreach (var sequence in data.EnumerateRange(halo, false))
                foreach (var cell in sequence)
                {
                    if (!halo.Contains(cell.x, cell.y, cell.z) || !IsSolid(cell.value)) continue;
                    for (int octant = 0; octant < 8; octant++)
                    {
                        var point = new Vector3i(cell.x + 1 - (octant & 1),
                            cell.y + 1 - ((octant >> 1) & 1), cell.z + 1 - (octant >> 2));
                        if (!corners.TryGetValue(point, out Corner corner)) continue;
                        corner.occupancy |= 1 << octant;
                    }
                }
        }

        private static bool IsSolid<T>(T voxel)
        {
            if (voxel is IVoxelSolidProvider solid) return solid.IsSolid();
            if (voxel is IVoxelDensityProvider density) return density.Density > 0;
            if (voxel is IVoxelTileMapIdProvider tile) return tile.TileId != 0;
            if (voxel is bool value) return value;
            return !EqualityComparer<T>.Default.Equals(voxel, default);
        }

        private Dictionary<(Vector3i point, int axis), double> GetSelectedWidths()
        {
            var widths = new Dictionary<(Vector3i point, int axis), double>();
            foreach (var set in edgeSets)
            {
                if (set.edges == null) continue;
                foreach (var edge in set.edges)
                {
                    int axis = AxisOf(edge.b - edge.a);
                    if (axis < 0 || !OnGrid(edge.a) || !OnGrid(edge.b)) continue;
                    Vector3i start = GridPoint(edge.a), end = GridPoint(edge.b);
                    if (start[axis] > end[axis]) (start, end) = (end, start);
                    for (var point = start; point[axis] < end[axis]; point[axis]++)
                    {
                        var key = (point, axis);
                        if (!widths.TryGetValue(key, out double width) || set.parameter > width)
                            widths[key] = set.parameter;
                    }
                }
            }
            return widths;
        }

        private void CutFace(Face face, Dictionary<Vector3i, Corner> corners,
            Dictionary<(Vector3i point, int axis), double> widths)
        {
            Span<Vector3d> original = stackalloc Vector3d[4] { face.a, face.b, face.c, face.d };
            int axis = 3 - AxisOf(face.b - face.a) - AxisOf(face.d - face.a);
            int uAxis = (axis + 1) % 3;
            for (int i = 0; i < 4; i++)
            {
                Vector3d origin = original[i];
                Vector3d incoming = original[(i + 3) & 3] - origin;
                Vector3d outgoing = original[(i + 1) & 3] - origin;
                bool incomingU = AxisOf(incoming) == uAxis;
                Vector3i point = GridPoint(origin);
                Corner corner = corners[point];
                CornerCase topology = cases[corner.occupancy];
                int index = SectorIndex(axis, incoming + outgoing);
                Sector sector = topology.sectors[index];
                double baseU = SelectedWidth(corner, topology, sector.edgeV, point, widths);
                double baseV = SelectedWidth(corner, topology, sector.edgeU, point, widths);
                double start = incomingU ? baseU : baseV;
                double end = incomingU ? baseV : baseU;

                byte cut = topology.cuts[corner.selected * SectorCount + index];
                FaceRule rule = topology.rules[index];
                double cap = (cut & Cap) != 0 ? SelectedWidth(corner, topology, rule.cap, point, widths) : 0;
                double fromU = (cut & FromU) != 0 ? SelectedWidth(corner, topology, rule.fromU, point, widths) : 0;
                double fromV = (cut & FromV) != 0 ? SelectedWidth(corner, topology, rule.fromV, point, widths) : 0;
                bool paired = fromU > 0 && fromV > 0;
                bool outer = paired || cap > 0 && baseU > 0 && baseV > 0;
                double maxU = paired && profileRoundness > 0 ? fromU : Math.Max(cap, Math.Max(fromU, fromV));
                double maxV = paired && profileRoundness > 0 ? fromV : maxU;
                double first = incomingU ? maxU : maxV;
                double second = incomingU ? maxV : maxU;
                List<Vector3d> profile = MakeCut(origin, incoming, outgoing, start, end, first, second, outer);
                Vector3d moved = origin + incoming * start + outgoing * end;
                var patch = new FaceCorner
                {
                    incoming = profile == null ? moved : profile[0],
                    outgoing = profile == null ? moved : profile[profile.Count - 1],
                    outgoingRay = RayOf(outgoing),
                    sheet = sector.sheet,
                    profile = profile,
                    color = face.color,
                    material = face.material
                };
                corner.faces[index] = patch;
                if (profile != null)
                    for (int j = 1; j < profile.Count; j++)
                        AddBorder(corner, profile[j], profile[j - 1], patch);
            }
        }

        private List<Vector3d> MakeCut(Vector3d origin, Vector3d incoming, Vector3d outgoing,
            double start, double end, double first, double second, bool outer)
        {
            if (first - start <= Epsilon || second - end <= Epsilon) return null;
            double angleStart = 0, angleEnd = Math.PI * 0.5;
            double exponent = 0;
            if (outer && profileRoundness > 0)
            {
                exponent = profileRoundness / (1 - profileRoundness);
                angleStart = Math.Asin(Math.Pow(Math.Max(0, end / second), 1 / exponent));
                angleEnd = Math.Acos(Math.Pow(Math.Max(0, start / first), 1 / exponent));
                if (angleEnd - angleStart <= Epsilon) return null;
            }

            if (profileRoundness <= 0)
                return new List<Vector3d>(3)
                {
                    origin + incoming * first + outgoing * end,
                    origin + incoming * first + outgoing * second,
                    origin + incoming * start + outgoing * second
                };

            int steps = Math.Max(1, bevelSegments) * 2;
            var outline = new List<Vector3d>(steps + 1);
            double innerExponent = (1 - profileRoundness) / profileRoundness;
            for (int i = 0; i <= steps; i++)
            {
                double angle = angleStart + (angleEnd - angleStart) * i / steps;
                double u = outer ? first * Math.Pow(Math.Cos(angle), exponent)
                    : start + (first - start) * (1 - Math.Pow(Math.Sin(angle), innerExponent));
                double v = outer ? second * Math.Pow(Math.Sin(angle), exponent)
                    : end + (second - end) * (1 - Math.Pow(Math.Cos(angle), innerExponent));
                if (i == 0) v = end;
                if (i == steps) u = start;
                outline.Add(origin + incoming * u + outgoing * v);
            }
            return outline;
        }

        private static List<Vector3d> GetFaceOutline(Face face, Dictionary<Vector3i, Corner> corners,
            FaceCorner[] patches)
        {
            Span<Vector3d> points = stackalloc Vector3d[4] { face.a, face.b, face.c, face.d };
            int axis = 3 - AxisOf(face.b - face.a) - AxisOf(face.d - face.a);
            bool hasOutline = false;
            for (int i = 0; i < 4; i++)
            {
                Vector3d point = points[i];
                int sector = SectorIndex(axis, (points[(i + 1) & 3] - point) + (points[(i + 3) & 3] - point));
                FaceCorner patch = corners[GridPoint(point)].faces[sector];
                patches[i] = patch;
                hasOutline |= patch.profile != null || patch.before.HasValue || patch.after.HasValue;
            }
            if (!hasOutline) return null;

            var outline = new List<Vector3d>();
            foreach (var patch in patches)
            {
                if (patch.before is Vector3d before) outline.Add(before);
                if (patch.profile == null) outline.Add(patch.incoming);
                else outline.AddRange(patch.profile);
                if (patch.after is Vector3d after) outline.Add(after);
            }
            return outline;
        }

        private void JoinEdges(Vector3i point, Corner corner, Dictionary<Vector3i, Corner> corners,
            List<Face> quads, ref List<TriangleFace> triangles)
        {
            var topology = cases[corner.occupancy];
            for (int i = 0; i < topology.edges.Length; i++)
            {
                Connection edge = topology.edges[i];
                // The positive ray owns the segment so both corners use one strip.
                if ((edge.ray & 1) == 0) continue;
                FaceCorner first = corner.faces[edge.first], second = corner.faces[edge.second];
                if (first == null || second == null) continue;

                int axis = edge.ray >> 1;
                Vector3i farPoint = point;
                farPoint[axis]++;
                if (!corners.TryGetValue(farPoint, out Corner far)) continue;
                FaceCorner farFirst = far.faces[OppositeSector(edge.first, axis)];
                FaceCorner farSecond = far.faces[OppositeSector(edge.second, axis)];
                if (farFirst == null || farSecond == null) continue;

                bool firstForward = first.outgoingRay == edge.ray;
                if (HasBit(corner.selected, i))
                    BridgeEdge(corner, far, point, farPoint, axis, first, second, farFirst, farSecond,
                        firstForward, quads, ref triangles);
                else
                {
                    JoinSeam(corner, axis, first, second, firstForward, true);
                    JoinSeam(far, axis, farFirst, farSecond, !firstForward, false);
                }
            }
        }

        private static void JoinSeam(Corner corner, int axis, FaceCorner first, FaceCorner second,
            bool firstOutgoing, bool low)
        {
            Vector3d a = firstOutgoing ? first.outgoing : first.incoming;
            Vector3d b = firstOutgoing ? second.incoming : second.outgoing;
            if (SamePoint(a, b)) return;

            // The longer rail receives the shorter rail's endpoint as a support vertex.
            bool firstLonger = low ? a[axis] < b[axis] : a[axis] > b[axis];
            if (firstLonger)
            {
                if (firstOutgoing) first.after = b;
                else first.before = b;
            }
            else
            {
                if (firstOutgoing) second.before = a;
                else second.after = a;
            }
            AddBorder(corner, firstOutgoing ? b : a, firstOutgoing ? a : b, firstLonger ? first : second);
        }

        private void BridgeEdge(Corner near, Corner far, Vector3i point, Vector3i farPoint, int axis,
            FaceCorner first, FaceCorner second, FaceCorner farFirst, FaceCorner farSecond, bool firstForward,
            List<Face> quads, ref List<TriangleFace> triangles)
        {
            Vector3d nearA = firstForward ? first.outgoing : first.incoming;
            Vector3d nearB = firstForward ? second.incoming : second.outgoing;
            Vector3d farA = firstForward ? farFirst.incoming : farFirst.outgoing;
            Vector3d farB = firstForward ? farSecond.outgoing : farSecond.incoming;
            int steps = profileRoundness <= 0 ? 2 : Math.Max(1, bevelSegments) * 2;
            bool reverseNear = firstForward, reverseFar = !firstForward;
            var nearProfile = MatchingProfile(near, nearA, nearB, steps, reverseNear, first.sheet);
            var farProfile = MatchingProfile(far, farA, farB, steps, reverseFar, farFirst.sheet);
            Vector3d nearOrigin = new(point.x, point.y, point.z);
            Vector3d farOrigin = new(farPoint.x, farPoint.y, farPoint.z);
            Vector3d a = nearA, d = farA;
            for (int step = 1; step <= steps; step++)
            {
                Vector3d b = nearProfile == null ? EdgeSample(nearOrigin, axis, nearA, nearB, step, steps)
                    : nearProfile[reverseNear ? steps - step : step];
                Vector3d c = farProfile == null ? EdgeSample(farOrigin, axis, farA, farB, step, steps)
                    : farProfile[reverseFar ? steps - step : step];
                FaceCorner owner = step <= steps / 2 ? first : second;
                FaceCorner farOwner = step <= steps / 2 ? farFirst : farSecond;
                if (firstForward)
                {
                    EmitStrip(a, b, c, d, owner, quads, ref triangles);
                    AddBorder(near, b, a, owner);
                    AddBorder(far, d, c, farOwner);
                }
                else
                {
                    EmitStrip(d, c, b, a, owner, quads, ref triangles);
                    AddBorder(near, a, b, owner);
                    AddBorder(far, c, d, farOwner);
                }
                a = b;
                d = c;
            }
        }

        private static List<Vector3d> MatchingProfile(Corner corner, Vector3d a, Vector3d b,
            int steps, bool reverse, int sheet)
        {
            Vector3d start = reverse ? b : a, end = reverse ? a : b;
            foreach (var face in corner.faces)
            {
                if (face?.profile == null || face.sheet != sheet || face.profile.Count != steps + 1) continue;
                if (SamePoint(face.incoming, start) && SamePoint(face.outgoing, end))
                    return face.profile;
            }
            return null;
        }

        private Vector3d EdgeSample(Vector3d origin, int axis, Vector3d a, Vector3d b, int step, int steps)
        {
            if (step == steps) return b;
            double t = (double)step / steps;
            double angle = t * (Math.PI * 0.5);
            double exponent = profileRoundness > 0 ? (1 - profileRoundness) / profileRoundness : 0;
            double first = profileRoundness > 0 ? 1 - Math.Pow(Math.Sin(angle), exponent) : 1;
            double second = profileRoundness > 0 ? 1 - Math.Pow(Math.Cos(angle), exponent) : 1;
            Vector3d point = origin + (a - origin) * first + (b - origin) * second;
            point[axis] = a[axis] + (b[axis] - a[axis]) * t;
            return point;
        }

        private static void EmitStrip(Vector3d a, Vector3d b, Vector3d c, Vector3d d, FaceCorner owner,
            List<Face> quads, ref List<TriangleFace> triangles)
        {
            if (SamePoint(a, b))
                AddTriangle(a, c, d, owner, ref triangles);
            else if (SamePoint(c, d))
                AddTriangle(a, b, c, owner, ref triangles);
            else
                quads.Add(new Face(a, b, c, d, owner.color, owner.material));
        }

        private static void AddBorder(Corner corner, Vector3d a, Vector3d b, FaceCorner owner)
        {
            if (SamePoint(a, b)) return;
            var borders = corner.borders ??= new List<Border>();
            for (int i = 0; i < borders.Count; i++)
                if (owner.sheet == borders[i].owner.sheet &&
                    SamePoint(a, borders[i].b) && SamePoint(b, borders[i].a))
                {
                    borders.RemoveAt(i);
                    return;
                }
            borders.Add(new Border { a = a, b = b, owner = owner });
        }

        private static void FillJunction(Corner corner, List<Face> quads, ref List<TriangleFace> triangles)
        {
            List<Border> borders = corner.borders;
            if (borders == null || borders.Count < 3) return;
            var loop = new List<Border>();
            var points = new List<Vector3d>();
            while (borders.Count >= 3)
            {
                loop.Clear();
                points.Clear();
                Border first = borders[borders.Count - 1];
                borders.RemoveAt(borders.Count - 1);
                loop.Add(first);
                points.Add(first.a);
                Vector3d end = first.b;
                while (true)
                {
                    int closedAt = 0;
                    while (closedAt < points.Count && !SamePoint(points[closedAt], end)) closedAt++;
                    if (closedAt < points.Count)
                    {
                        // A closed ring can be reached from an open prefix at a shared vertex.
                        points.RemoveRange(0, closedAt);
                        loop.RemoveRange(0, closedAt);
                        break;
                    }
                    int next = 0;
                    while (next < borders.Count &&
                        (borders[next].owner.sheet != first.owner.sheet || !SamePoint(borders[next].a, end))) next++;
                    if (next == borders.Count) break;
                    Border edge = borders[next];
                    borders.RemoveAt(next);
                    loop.Add(edge);
                    points.Add(end);
                    end = edge.b;
                }
                // A chain at an open mesh range has no closing surface.
                if (points.Count < 3 || !SamePoint(end, points[0])) continue;

                FaceCorner firstOwner = loop[0].owner, owner = firstOwner;
                bool sameMaterial = true;
                foreach (var edge in loop)
                {
                    sameMaterial &= edge.owner.color == firstOwner.color && edge.owner.material == firstOwner.material;
                    if (edge.owner.material < owner.material ||
                        (edge.owner.material == owner.material && edge.owner.color < owner.color))
                        owner = edge.owner;
                }
                if (points.Count == 4 && sameMaterial && IsConvexQuad(points))
                {
                    quads.Add(new Face(points[0], points[1], points[2], points[3], owner.color, owner.material));
                    continue;
                }
                var patch = new NgonFace(points, owner.color, owner.material);
                foreach (var triangle in patch.Triangulate())
                    AddTriangle(triangle.a, triangle.b, triangle.c,
                        sameMaterial ? owner : FindTriangleOwner(triangle, loop, owner), ref triangles);
            }
        }

        private static bool IsConvexQuad(List<Vector3d> points)
        {
            Vector3d normal = Vector3d.Cross(points[1] - points[0], points[2] - points[0]);
            for (int i = 0; i < 4; i++)
                if (Vector3d.Dot(normal, Vector3d.Cross(points[(i + 1) & 3] - points[i],
                    points[(i + 2) & 3] - points[(i + 1) & 3])) <= 0)
                    return false;
            return true;
        }

        private static FaceCorner FindTriangleOwner(TriangleFace triangle, List<Border> loop, FaceCorner fallback)
        {
            double longest = 0;
            foreach (var edge in loop)
            {
                double length = (edge.b - edge.a).LengthSquared;
                if (length <= longest || !HasVertex(triangle, edge.a) || !HasVertex(triangle, edge.b)) continue;
                longest = length;
                fallback = edge.owner;
            }
            return fallback;
        }

        private static bool HasVertex(TriangleFace triangle, Vector3d point) =>
            SamePoint(triangle.a, point) || SamePoint(triangle.b, point) || SamePoint(triangle.c, point);

        private static void AddTriangle(Vector3d a, Vector3d b, Vector3d c, FaceCorner owner,
            ref List<TriangleFace> triangles)
        {
            if (Vector3d.Cross(b - a, c - a).LengthSquared <= Epsilon * Epsilon * Epsilon * Epsilon) return;
            triangles ??= new List<TriangleFace>();
            triangles.Add(new TriangleFace(a, b, c, owner.color, owner.material));
        }

        private static int OppositeSector(int sector, int rayAxis) =>
            sector ^ ((sector / 4 + 1) % 3 == rayAxis ? 1 : 2);

        private static int RayOf(Vector3d direction)
        {
            int axis = AxisOf(direction);
            return axis * 2 + (direction[axis] > 0 ? 1 : 0);
        }

        private static bool SamePoint(Vector3d a, Vector3d b) => (a - b).LengthSquared <= Epsilon * Epsilon;

        private double SelectedWidth(Corner corner, CornerCase topology, int edge, Vector3i point,
            Dictionary<(Vector3i point, int axis), double> widths)
        {
            if (!HasBit(corner.selected, edge)) return 0;
            return widths == null ? bevelDistance : widths[EdgeKey(point, topology.edges[edge].ray)];
        }

        private static (Vector3i point, int axis) EdgeKey(Vector3i point, int ray)
        {
            int axis = ray >> 1;
            if ((ray & 1) == 0) point[axis]--;
            return (point, axis);
        }

        private static int SectorIndex(int axis, Vector3d inside) =>
            axis * 4 + (inside[(axis + 1) % 3] > 0 ? 1 : 0) + (inside[(axis + 2) % 3] > 0 ? 2 : 0);

        private static int AxisOf(Vector3d direction)
        {
            int axis = -1;
            for (int i = 0; i < 3; i++)
            {
                if (Math.Abs(direction[i]) <= Epsilon) continue;
                if (axis >= 0) return -1;
                axis = i;
            }
            return axis;
        }

        private static Vector3i GridPoint(Vector3d point) =>
            new((int)Math.Round(point.x), (int)Math.Round(point.y), (int)Math.Round(point.z));

        private static bool OnGrid(Vector3d point) =>
            Math.Abs(point.x - Math.Round(point.x)) <= Epsilon &&
            Math.Abs(point.y - Math.Round(point.y)) <= Epsilon &&
            Math.Abs(point.z - Math.Round(point.z)) <= Epsilon;
    }
}
