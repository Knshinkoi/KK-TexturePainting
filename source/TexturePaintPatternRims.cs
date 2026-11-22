using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal static partial class PatternBorder
    {
        private const float RimWeld = .000002f, MaxThinRimWidth = .0025f, MaxClosedRimWidth = .0075f, MaxOpenTrimWidth = .015f;
        private enum RimFace : byte { Other, Paintable, ThinWall, ClosedWall, OpenWall }

        private struct RimEdge
        {
            internal int A, B;
            internal Vector2 UvA, UvB, UvThird, WallUvA, WallUvB;
            internal Vector3 Inward;
            internal float Altitude;
        }

        // A strip collapsed in UV space can join two paintable lips or end at
        // an open edge. Confirm complete matching borders before replacing it.
        private static HashSet<int> FindMeshRims(MeshPart part, List<BorderLine> rims, out HashSet<int> openRimFaces)
        {
            openRimFaces = null;
            if (part.UV == null || part.UV.Length != part.Positions.Length) return null;
            int count = part.Triangles.Length / 3;
            var kind = new RimFace[count];
            int walls = 0;
            for (int f = 0; f < count; f++)
            {
                if (part.Faces != null && !part.Faces.Contains(f)) continue;
                kind[f] = ClassifyRimFace(part, f);
                if (IsRimWall(kind[f])) walls++;
            }
            // The regular weld joins small pose discrepancies. A separate
            // tighter weld keeps the two lips and nearby garments distinct.
            var weld = new BorderWeld(RimWeld);
            var vertex = new int[part.Positions.Length];
            for (int i = 0; i < vertex.Length; i++) vertex[i] = weld.GetId(part.Positions[i]);
            if (walls < 6 && weld.Points.Count == vertex.Length) return null;
            var edges = new Dictionary<long, List<int>>();
            for (int f = 0; f < count; f++)
            {
                if (part.Faces != null && !part.Faces.Contains(f)) continue;
                for (int corner = 0; corner < 3; corner++)
                {
                    int a = vertex[part.Triangles[f * 3 + corner]];
                    int b = vertex[part.Triangles[f * 3 + (corner + 1) % 3]];
                    if (a == b) continue;
                    Add(edges, MeshEdgeKey(a, b), f);
                }
            }
            var shell = new int[count];
            var strip = new int[count];
            for (int f = 0; f < count; f++) shell[f] = strip[f] = f;
            foreach (var uses in edges.Values)
            {
                for (int i = 1; i < uses.Count; i++) JoinRimGroups(shell, uses[0], uses[i]);
                if (uses.Count == 2 && IsRimWall(kind[uses[0]]) && IsRimWall(kind[uses[1]]))
                    JoinRimGroups(strip, uses[0], uses[1]);
            }

            var openShells = new HashSet<int>();
            var incompleteStrips = new HashSet<int>();
            var boundaries = new Dictionary<int, List<RimEdge>>();
            var exposed = new Dictionary<int, List<RimEdge>>();
            foreach (var pair in edges)
            {
                var uses = pair.Value;
                if (uses.Count != 2 || uses[0] == uses[1])
                {
                    openShells.Add(RimGroup(shell, uses[0]));
                    if (walls < 6) continue;
                    if (uses.Count == 1 && IsRimWall(kind[uses[0]]))
                        AddRimBoundary(exposed, RimGroup(strip, uses[0]), ReadRimEdge(part, uses[0], pair.Key, vertex, weld.Points));
                    else
                        foreach (int f in uses)
                            if (IsRimWall(kind[f])) incompleteStrips.Add(RimGroup(strip, f));
                    continue;
                }
                if (walls < 6) continue;
                int a = uses[0], b = uses[1];
                if (IsRimWall(kind[b])) { a = uses[1]; b = uses[0]; }
                if (!IsRimWall(kind[a]) || IsRimWall(kind[b])) continue;
                int group = RimGroup(strip, a);
                if (kind[b] != RimFace.Paintable)
                {
                    incompleteStrips.Add(group);
                    continue;
                }
                var painted = ReadRimEdge(part, b, pair.Key, vertex, weld.Points);
                var wall = ReadRimEdge(part, a, pair.Key, vertex, weld.Points);
                painted.WallUvA = wall.UvA;
                painted.WallUvB = wall.UvB;
                AddRimBoundary(boundaries, group, painted);
            }

            var wideStrips = new HashSet<int>();
            var openOnlyStrips = new HashSet<int>();
            for (int f = 0; f < count; f++)
            {
                if (kind[f] == RimFace.ClosedWall) wideStrips.Add(RimGroup(strip, f));
                else if (kind[f] == RimFace.OpenWall) openOnlyStrips.Add(RimGroup(strip, f));
            }
            var linedShells = new HashSet<int>();
            var openStrips = new HashSet<int>();
            foreach (var boundary in boundaries)
            {
                if (incompleteStrips.Contains(boundary.Key)) continue;
                List<RimEdge> open;
                if (exposed.TryGetValue(boundary.Key, out open))
                {
                    if (AppendOpenRim(boundary.Value, open, weld.Points, part, rims))
                        openStrips.Add(boundary.Key);
                    continue;
                }
                int group = RimGroup(shell, boundary.Key);
                bool closedShell = !openShells.Contains(group);
                bool wider = wideStrips.Contains(boundary.Key);
                // A wider fold needs a sealed shell and continuous UVs between
                // the strip and the fabric on both sides.
                if (openOnlyStrips.Contains(boundary.Key) || (wider && !closedShell)) continue;
                Func<long, bool> connectsRim = delegate(long key)
                {
                    List<int> uses;
                    return edges.TryGetValue(key, out uses) && uses.Count == 2 &&
                        IsRimWall(kind[uses[0]]) && IsRimWall(kind[uses[1]]) &&
                        RimGroup(strip, uses[0]) == boundary.Key;
                };
                if (!AppendPairedRim(boundary.Value, weld.Points, part.Receiver, wider, rims, connectsRim)) continue;
                if (closedShell) linedShells.Add(group);
            }
            if (openStrips.Count > 0)
            {
                openRimFaces = new HashSet<int>();
                for (int f = 0; f < count; f++)
                    if (IsRimWall(kind[f]) && openStrips.Contains(RimGroup(strip, f))) openRimFaces.Add(f);
            }
            var foldFaces = FindMappedRims(part, rims, kind, vertex, weld.Points, edges, shell, openShells, ref openRimFaces);
            if (linedShells.Count == 0) return foldFaces;
            if (foldFaces == null) foldFaces = new HashSet<int>();
            for (int f = 0; f < count; f++)
                if (linedShells.Contains(RimGroup(shell, f))) foldFaces.Add(f);
            return foldFaces;
        }

        private static void AddRimBoundary(Dictionary<int, List<RimEdge>> boundaries, int strip, RimEdge edge)
        {
            List<RimEdge> rim;
            if (!boundaries.TryGetValue(strip, out rim)) boundaries.Add(strip, rim = new List<RimEdge>());
            rim.Add(edge);
        }

        private static void Add(Dictionary<long, List<int>> edges, long key, int face)
        {
            List<int> uses;
            if (!edges.TryGetValue(key, out uses)) edges.Add(key, uses = new List<int>(2));
            uses.Add(face);
        }

        private static RimFace ClassifyRimFace(MeshPart part, int face)
        {
            int ia = part.Triangles[face * 3], ib = part.Triangles[face * 3 + 1], ic = part.Triangles[face * 3 + 2];
            Vector2 a = part.UV[ia], b = part.UV[ib], c = part.UV[ic];
            double area = ((double)b.x - a.x) * ((double)c.y - a.y) - ((double)b.y - a.y) * ((double)c.x - a.x);
            if (double.IsNaN(area) || double.IsInfinity(area)) return RimFace.Other;
            if (Math.Abs(area) > 2e-12) return RimFace.Paintable;
            if (a.Equals(b) && !a.Equals(c)) return ClassifyRimWall(part.Positions[ia], part.Positions[ib]);
            if (b.Equals(c) && !b.Equals(a)) return ClassifyRimWall(part.Positions[ib], part.Positions[ic]);
            if (c.Equals(a) && !c.Equals(b)) return ClassifyRimWall(part.Positions[ic], part.Positions[ia]);
            return RimFace.Other;
        }

        private static RimFace ClassifyRimWall(Vector3 a, Vector3 b)
        {
            float squared = (a - b).sqrMagnitude;
            if (!(squared > RimWeld * RimWeld && squared <= MaxOpenTrimWidth * MaxOpenTrimWidth)) return RimFace.Other;
            if (squared <= MaxThinRimWidth * MaxThinRimWidth) return RimFace.ThinWall;
            return squared <= MaxClosedRimWidth * MaxClosedRimWidth ? RimFace.ClosedWall : RimFace.OpenWall;
        }

        private static bool IsRimWall(RimFace kind) { return kind >= RimFace.ThinWall; }

        private static bool RimSpacing(Vector3 a, Vector3 b, float maxWidth)
        {
            float squared = (a - b).sqrMagnitude;
            return squared > RimWeld * RimWeld && squared <= maxWidth * maxWidth;
        }

        private static RimEdge ReadRimEdge(MeshPart part, int face, long key, int[] indices, List<Vector3> points)
        {
            int a = (int)(key >> 32), b = (int)key;
            int rawA, rawB, third;
            RimCorners(part, face, a, b, indices, out rawA, out rawB, out third);
            Vector2 uvA = part.UV[rawA], uvB = part.UV[rawB];
            bool reverse = uvA.x > uvB.x || (uvA.x == uvB.x && uvA.y > uvB.y);
            var inward = EdgeInward(points[a], points[b], part.Positions[third]);
            return new RimEdge
            {
                A = reverse ? b : a, B = reverse ? a : b,
                UvA = reverse ? uvB : uvA, UvB = reverse ? uvA : uvB, UvThird = part.UV[third],
                Inward = inward, Altitude = Vector3.Dot(part.Positions[third] - points[a], inward)
            };
        }

        private static void RimCorners(MeshPart part, int face, int a, int b, int[] indices,
            out int rawA, out int rawB, out int third)
        {
            rawA = rawB = third = 0;
            for (int i = face * 3; i < face * 3 + 3; i++)
            {
                int raw = part.Triangles[i];
                if (indices[raw] == a) rawA = raw;
                else if (indices[raw] == b) rawB = raw;
                else third = raw;
            }
        }

        private static bool AppendOpenRim(List<RimEdge> rim, List<RimEdge> open, List<Vector3> points, MeshPart part, List<BorderLine> rims)
        {
            var openUv = new HashSet<KeyValuePair<Vector2, Vector2>>();
            var openEdges = new Dictionary<long, Vector3>();
            foreach (var edge in open)
            {
                if (edge.UvA.Equals(edge.UvB) || !openUv.Add(new KeyValuePair<Vector2, Vector2>(edge.UvA, edge.UvB))) return false;
                openEdges.Add(MeshEdgeKey(edge.A, edge.B), edge.Inward);
            }
            var painted = new Dictionary<long, Vector3>();
            foreach (var edge in rim)
            {
                if (edge.UvA.Equals(edge.UvB)) return false;
                // A chart cut can give a short pinched connector its own UV
                // edge on the fabric while still collapsing on the strip.
                bool pinch = edge.WallUvA.Equals(edge.WallUvB);
                if (pinch)
                {
                    if (!edge.WallUvA.Equals(edge.UvA) && !edge.WallUvA.Equals(edge.UvB)) return false;
                }
                else if (!edge.UvA.Equals(edge.WallUvA) || !edge.UvB.Equals(edge.WallUvB) ||
                    !openUv.Remove(new KeyValuePair<Vector2, Vector2>(edge.WallUvA, edge.WallUvB))) return false;
                painted.Add(MeshEdgeKey(edge.A, edge.B), edge.Inward);
            }
            if (openUv.Count != 0 || SingleRimLoop(openEdges, points) == null) return false;
            var line = SingleRimLoop(painted, points);
            if (line == null) return false;
            line.Receivers = RimReceivers(part.Receiver, line.Points.Count);
            line.OpenRimEdges = new List<OpenRimUvEdge>(rim.Count);
            foreach (var edge in rim)
                line.OpenRimEdges.Add(new OpenRimUvEdge
                {
                    Part = part, A = edge.UvA, B = edge.UvB, Third = edge.UvThird, Altitude = edge.Altitude
                });
            rims.Add(line);
            return true;
        }

        private static BorderLine SingleRimLoop(Dictionary<long, Vector3> edges, List<Vector3> points)
        {
            var lines = Chain(edges, points);
            return lines.Count == 1 && lines[0].Closed && lines[0].Points.Count >= 3 &&
                lines[0].Points.Count == edges.Count ? lines[0] : null;
        }

        private static List<int> RimReceivers(int receiver, int count)
        {
            if (receiver == 0) return null;
            var receivers = new List<int>(count);
            for (int i = 0; i < count; i++) receivers.Add(receiver);
            return receivers;
        }

        private static bool AppendPairedRim(List<RimEdge> rim, List<Vector3> points, int receiver, bool wider,
            List<BorderLine> rims, Func<long, bool> connectsRim)
        {
            var uvPairs = new Dictionary<KeyValuePair<Vector2, Vector2>, List<RimEdge>>();
            var inward = new Dictionary<long, Vector3>();
            foreach (var edge in rim)
            {
                long key = MeshEdgeKey(edge.A, edge.B);
                if (edge.UvA.Equals(edge.UvB) || inward.ContainsKey(key) ||
                    (wider && (!edge.UvA.Equals(edge.WallUvA) || !edge.UvB.Equals(edge.WallUvB)))) return false;
                inward.Add(key, edge.Inward);
                var uv = new KeyValuePair<Vector2, Vector2>(edge.UvA, edge.UvB);
                List<RimEdge> pair;
                if (!uvPairs.TryGetValue(uv, out pair)) uvPairs.Add(uv, pair = new List<RimEdge>(2));
                pair.Add(edge);
            }
            var twin = new Dictionary<int, int>();
            float maxWidth = wider ? MaxClosedRimWidth : MaxThinRimWidth;
            foreach (var pair in uvPairs.Values)
            {
                if (pair.Count != 2)
                {
                    if (!BindSharedUvRimEdges(pair, points, maxWidth, twin, connectsRim)) return false;
                    continue;
                }
                var a = pair[0];
                var b = pair[1];
                if (!RimSpacing(points[a.A], points[b.A], maxWidth) || !RimSpacing(points[a.B], points[b.B], maxWidth) ||
                    !BindRimVertices(twin, a.A, b.A) || !BindRimVertices(twin, a.B, b.B)) return false;
            }
            return AppendMatchedRim(inward, twin, points, receiver, rims);
        }

        // Distinct sections can share UVs. Confirm that each lip has
        // exactly one partner joined by the same wall at both ends.
        private static bool BindSharedUvRimEdges(List<RimEdge> group, List<Vector3> points, float maxWidth,
            Dictionary<int, int> twin, Func<long, bool> connectsRim)
        {
            if (group.Count < 4 || (group.Count & 1) != 0) return false;
            for (int i = 0; i < group.Count; i++)
            {
                RimEdge edge = group[i];
                int match = -1;
                for (int j = 0; j < group.Count; j++)
                {
                    RimEdge other = group[j];
                    if (i == j || !connectsRim(MeshEdgeKey(edge.A, other.A)) || !connectsRim(MeshEdgeKey(edge.B, other.B)) ||
                        !RimSpacing(points[edge.A], points[other.A], maxWidth) || !RimSpacing(points[edge.B], points[other.B], maxWidth)) continue;
                    if (match >= 0) return false;
                    match = j;
                }
                if (match < 0 || !BindRimVertices(twin, edge.A, group[match].A) ||
                    !BindRimVertices(twin, edge.B, group[match].B)) return false;
            }
            return true;
        }

        private static bool AppendMatchedRim(Dictionary<long, Vector3> inward, Dictionary<int, int> twin,
            List<Vector3> points, int receiver, List<BorderLine> rims)
        {
            var order = new List<List<int>>();
            var lines = Chain(inward, points, order);
            if (lines.Count != 2 || !lines[0].Closed || !lines[1].Closed || order[0].Count != order[1].Count ||
                order[0].Count < 3 || order[0].Count + order[1].Count != inward.Count) return false;

            var first = lines[0];
            var second = new BorderLine { Closed = true };
            var indices = new Dictionary<int, int>();
            for (int i = 0; i < order[1].Count; i++) indices.Add(order[1][i], i);
            foreach (int vertex in order[0])
            {
                int index;
                if (!indices.TryGetValue(twin[vertex], out index)) return false;
                second.Points.Add(lines[1].Points[index]);
                second.Inward.Add(lines[1].Inward[index]);
            }
            // Both lips use the same UVs. Give each matching segment one
            // shared distance so the pattern repeat cannot drift across them.
            int n = first.Points.Count;
            first.RepeatLengths = second.RepeatLengths = new float[n];
            for (int i = 0; i < n; i++)
            {
                int next = (i + 1) % n;
                if (!inward.ContainsKey(MeshEdgeKey(twin[order[0][i]], twin[order[0][next]]))) return false;
                first.RepeatLengths[i] = ((first.Points[next] - first.Points[i]).magnitude +
                    (second.Points[next] - second.Points[i]).magnitude) * .5f;
            }
            first.Receivers = second.Receivers = RimReceivers(receiver, n);
            rims.Add(first);
            rims.Add(second);
            return true;
        }

        private static bool BindRimVertices(Dictionary<int, int> twins, int a, int b)
        {
            int linked;
            if (twins.TryGetValue(a, out linked) && linked != b ||
                twins.TryGetValue(b, out linked) && linked != a) return false;
            twins[a] = b;
            twins[b] = a;
            return true;
        }

        private static int RimGroup(int[] parent, int at)
        {
            while (parent[at] != at)
            {
                parent[at] = parent[parent[at]];
                at = parent[at];
            }
            return at;
        }

        private static void JoinRimGroups(int[] parent, int a, int b)
        {
            parent[RimGroup(parent, a)] = RimGroup(parent, b);
        }

        private static bool IsRimShellFold(EdgeUse a, EdgeUse b, Dictionary<MeshPart, HashSet<int>> shells)
        {
            // A verified closed shell already has its real outline. Retain
            // true exposed edges and the fold rule for other parts.
            HashSet<int> faces;
            return a.Part == b.Part && shells.TryGetValue(a.Part, out faces) && faces.Contains(a.Face) && faces.Contains(b.Face);
        }
    }
}
