using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal static partial class PatternBorder
    {
        private const float MappedRimUvErrorSquared = .000002f * .000002f;

        private sealed class MappedRimChart
        {
            internal readonly Dictionary<int, List<RimEdge>> Boundaries = new Dictionary<int, List<RimEdge>>();
            internal readonly List<long> Links = new List<long>();
            internal bool TouchesUnmappedFace;
        }

        // A fully mapped rim can have its own UV island between the outer fabric and lining.
        // Check the split using welded geometry and use actual strip edges to pair its lips.
        private static HashSet<int> FindMappedRims(MeshPart part, List<BorderLine> rims, RimFace[] kind,
            int[] vertices, List<Vector3> points, Dictionary<long, List<int>> edges, int[] shell,
            HashSet<int> openShells, ref HashSet<int> replacedOpenEdges)
        {
            var chart = new int[kind.Length];
            bool anyPaintable = false;
            for (int f = 0; f < chart.Length; f++)
            {
                bool eligible = kind[f] == RimFace.Paintable && !openShells.Contains(RimGroup(shell, f));
                chart[f] = eligible ? f : -1;
                anyPaintable |= eligible;
            }
            if (!anyPaintable) return null;
            var seams = new List<long>();
            foreach (var pair in edges)
            {
                var uses = pair.Value;
                if (uses.Count != 2 || uses[0] == uses[1]) continue;
                int a = uses[0], b = uses[1];
                if (chart[a] < 0 && chart[b] < 0) continue;
                if (chart[a] >= 0 && chart[b] >= 0 && MappedEdgeContinuous(part, vertices, pair.Key, a, b))
                    JoinRimGroups(chart, a, b);
                else seams.Add(pair.Key);
            }
            if (seams.Count == 0) return null;
            for (int f = 0; f < chart.Length; f++)
                if (chart[f] >= 0) chart[f] = RimGroup(chart, f);

            var borders = new Dictionary<int, MappedRimChart>();
            foreach (long edge in seams)
            {
                var uses = edges[edge];
                int a = chart[uses[0]], b = chart[uses[1]];
                if (a == b) continue;
                AddMappedBoundary(borders, part, a, b, uses[1], edge, vertices, points);
                AddMappedBoundary(borders, part, b, a, uses[0], edge, vertices, points);
            }

            var areas = new float[chart.Length];
            var counts = new int[chart.Length];
            for (int f = 0; f < chart.Length; f++)
            {
                int group = chart[f];
                if (group < 0 || !borders.ContainsKey(group)) continue;
                int i = f * 3;
                var a = part.Positions[part.Triangles[i]];
                var b = part.Positions[part.Triangles[i + 1]];
                var c = part.Positions[part.Triangles[i + 2]];
                areas[group] += Vector3.Cross(b - a, c - a).magnitude;
                counts[group]++;
            }
            var caps = new Dictionary<int, MappedRimChart>();
            foreach (var entry in borders)
            {
                var cap = entry.Value;
                if (cap.TouchesUnmappedFace || cap.Boundaries.Count != 2 || !(areas[entry.Key] > 0f)) continue;
                // Each neighbor must be a broader panel. A strip without interior
                // vertices has one triangle per boundary edge.
                int requiredEdges = counts[entry.Key] / 2;
                if (requiredEdges < 3 || requiredEdges * 2 != counts[entry.Key]) continue;
                bool narrow = true;
                foreach (var lip in cap.Boundaries)
                    if (lip.Value.Count != requiredEdges || !(areas[lip.Key] >= areas[entry.Key] * 2f)) narrow = false;
                if (narrow) caps.Add(entry.Key, cap);
            }
            if (caps.Count == 0)
                return FindSplitMappedRims(part, rims, chart, areas, borders, points, shell, ref replacedOpenEdges);
            foreach (var pair in edges)
            {
                var uses = pair.Value;
                if (uses.Count != 2 || chart[uses[0]] != chart[uses[1]]) continue;
                MappedRimChart cap;
                if (!caps.TryGetValue(chart[uses[0]], out cap)) continue;
                if (RimSpacing(points[(int)(pair.Key >> 32)], points[(int)pair.Key], MaxThinRimWidth))
                    cap.Links.Add(pair.Key);
            }

            var matched = new HashSet<int>();
            foreach (var entry in caps)
                if (AppendMappedRim(entry.Value, points, part.Receiver, rims)) matched.Add(entry.Key);
            if (matched.Count == 0)
                return FindSplitMappedRims(part, rims, chart, areas, borders, points, shell, ref replacedOpenEdges);

            // Suppress stray fold lines on these strips and at the neighboring lip faces.
            var foldFaces = new HashSet<int>();
            for (int f = 0; f < chart.Length; f++)
                if (matched.Contains(chart[f])) foldFaces.Add(f);
            foreach (long edge in seams)
            {
                var uses = edges[edge];
                if (matched.Contains(chart[uses[0]]) || matched.Contains(chart[uses[1]]))
                {
                    foldFaces.Add(uses[0]);
                    foldFaces.Add(uses[1]);
                }
            }
            return foldFaces;
        }

        private static bool MappedEdgeContinuous(MeshPart part, int[] vertices, long key, int a, int b)
        {
            int p = (int)(key >> 32), q = (int)key;
            int ap, aq, bp, bq, unused;
            RimCorners(part, a, p, q, vertices, out ap, out aq, out unused);
            RimCorners(part, b, p, q, vertices, out bp, out bq, out unused);
            return MappedUvMatches(part.UV[ap], part.UV[bp]) && MappedUvMatches(part.UV[aq], part.UV[bq]);
        }

        private static bool MappedUvMatches(Vector2 a, Vector2 b)
        {
            return (a - b).sqrMagnitude <= MappedRimUvErrorSquared;
        }

        private static void AddMappedBoundary(Dictionary<int, MappedRimChart> charts, MeshPart part, int chart, int neighbor,
            int neighborFace, long edge, int[] vertices, List<Vector3> points)
        {
            if (chart < 0) return;
            MappedRimChart cap;
            if (!charts.TryGetValue(chart, out cap)) charts.Add(chart, cap = new MappedRimChart());
            if (neighbor < 0) cap.TouchesUnmappedFace = true;
            else AddRimBoundary(cap.Boundaries, neighbor, ReadRimEdge(part, neighborFace, edge, vertices, points));
        }

        private static bool AppendMappedRim(MappedRimChart cap, List<Vector3> points, int receiver, List<BorderLine> rims)
        {
            List<RimEdge> first = null, second = null;
            foreach (var lip in cap.Boundaries.Values) { if (first == null) first = lip; else second = lip; }
            var leftVertices = new HashSet<int>();
            var rightVertices = new HashSet<int>();
            var rightEdges = new Dictionary<long, RimEdge>();
            var inward = new Dictionary<long, Vector3>();
            foreach (var edge in first)
            {
                inward.Add(MeshEdgeKey(edge.A, edge.B), edge.Inward);
                leftVertices.Add(edge.A);
                leftVertices.Add(edge.B);
            }
            foreach (var edge in second)
            {
                if (leftVertices.Contains(edge.A) || leftVertices.Contains(edge.B)) return false;
                long key = MeshEdgeKey(edge.A, edge.B);
                inward.Add(key, edge.Inward);
                rightEdges.Add(key, edge);
                rightVertices.Add(edge.A);
                rightVertices.Add(edge.B);
            }

            var links = new Dictionary<int, List<int>>();
            foreach (long link in cap.Links)
            {
                int a = (int)(link >> 32), b = (int)link;
                if (!leftVertices.Contains(a)) { int swap = a; a = b; b = swap; }
                if (!leftVertices.Contains(a) || !rightVertices.Contains(b)) continue;
                List<int> neighbors;
                if (!links.TryGetValue(a, out neighbors)) links.Add(a, neighbors = new List<int>());
                neighbors.Add(b);
            }

            var twins = new Dictionary<int, int>();
            foreach (var edge in first)
            {
                List<int> linksA, linksB;
                if (!links.TryGetValue(edge.A, out linksA) || !links.TryGetValue(edge.B, out linksB)) return false;
                int twinA = -1, twinB = -1;
                foreach (int a in linksA)
                    foreach (int b in linksB)
                    {
                        RimEdge twin;
                        if (!rightEdges.TryGetValue(MeshEdgeKey(a, b), out twin)) continue;
                        bool forward = twin.A == a;
                        if (!MappedUvMatches(edge.UvA, forward ? twin.UvA : twin.UvB) ||
                            !MappedUvMatches(edge.UvB, forward ? twin.UvB : twin.UvA)) continue;
                        if (twinA >= 0) return false;
                        twinA = a;
                        twinB = b;
                    }
                if (twinA < 0 || !BindRimVertices(twins, edge.A, twinA) || !BindRimVertices(twins, edge.B, twinB))
                    return false;
            }
            return AppendMatchedRim(inward, twins, points, receiver, rims);
        }
    }
}
