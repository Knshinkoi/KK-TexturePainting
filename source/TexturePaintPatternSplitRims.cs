using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal static partial class PatternBorder
    {
        // A densely mapped cap may join two walls split across several UV
        // islands. Only use this fallback for a complete, unambiguous shell.
        private static HashSet<int> FindSplitMappedRims(MeshPart part, List<BorderLine> rims,
            int[] chart, float[] areas, Dictionary<int, MappedRimChart> borders, List<Vector3> points,
            int[] shell, ref HashSet<int> replacedOpenEdges)
        {
            if (chart.Length == 0 || borders.Count < 6) return null;

            var caps = new List<int>();
            foreach (var entry in borders)
            {
                var cap = entry.Value;
                if (cap.TouchesUnmappedFace || cap.Boundaries.Count < 4 || !(areas[entry.Key] > 0f)) continue;
                float perimeter = 0f;
                foreach (var boundary in cap.Boundaries.Values)
                    foreach (var edge in boundary) perimeter += (points[edge.A] - points[edge.B]).magnitude;
                // areas stores twice the geometric area. The perimeter is the
                // sum of the two lip lengths, so this estimates cap width.
                if (perimeter > 0f && areas[entry.Key] <= perimeter * MaxThinRimWidth)
                    caps.Add(entry.Key);
            }
            if (caps.Count < 2) return null;

            int owner = RimGroup(shell, 0);
            for (int f = 0; f < chart.Length; f++)
                if (chart[f] < 0 || RimGroup(shell, f) != owner) return null;

            List<BorderLine> found = null;
            for (int a = 0; a < caps.Count; a++)
                for (int b = a + 1; b < caps.Count; b++)
                {
                    int first = caps[a], second = caps[b];
                    if (borders[first].Boundaries.ContainsKey(second)) continue;
                    float minimumWallArea = 2f * Mathf.Max(areas[first], areas[second]);
                    var walls = SplitMappedWalls(borders, areas, first, second, minimumWallArea);
                    if (walls == null) continue;
                    var candidate = new List<BorderLine>(4);
                    if (!AppendSplitMappedCap(borders[first], walls, points, part.Receiver, candidate) ||
                        !AppendSplitMappedCap(borders[second], walls, points, part.Receiver, candidate)) continue;
                    if (found != null) return null;
                    found = candidate;
                }
            if (found == null) return null;
            rims.AddRange(found);

            // The four closed rails replace incidental fold edges on this shell.
            var foldFaces = new HashSet<int>();
            for (int f = 0; f < chart.Length; f++) foldFaces.Add(f);
            // The coarser outline weld can create apparent one-face edges on
            // this shell. Its tighter topology already confirmed it is closed.
            replacedOpenEdges = foldFaces;
            return foldFaces;
        }

        private static Dictionary<int, int> SplitMappedWalls(Dictionary<int, MappedRimChart> borders,
            float[] areas, int first, int second, float minimumArea)
        {
            var walls = new Dictionary<int, int>();
            var queue = new Queue<int>();
            int count = 0;
            foreach (int seed in borders.Keys)
            {
                if (seed == first || seed == second || walls.ContainsKey(seed)) continue;
                if (count == 2) return null;
                int size = 0;
                float area = 0f;
                walls.Add(seed, count);
                queue.Enqueue(seed);
                while (queue.Count != 0)
                {
                    int current = queue.Dequeue();
                    size++;
                    area += areas[current];
                    foreach (int next in borders[current].Boundaries.Keys)
                    {
                        if (next == first || next == second || walls.ContainsKey(next)) continue;
                        walls.Add(next, count);
                        queue.Enqueue(next);
                    }
                }
                if (size < 2 || area < minimumArea) return null;
                count++;
            }
            return count == 2 ? walls : null;
        }

        private static bool AppendSplitMappedCap(MappedRimChart cap, Dictionary<int, int> walls,
            List<Vector3> points, int receiver, List<BorderLine> rims)
        {
            var edges = new[] { new Dictionary<long, Vector3>(), new Dictionary<long, Vector3>() };
            foreach (var boundary in cap.Boundaries)
                foreach (var edge in boundary.Value)
                    edges[walls[boundary.Key]].Add(MeshEdgeKey(edge.A, edge.B), edge.Inward);

            var orders = new[] { new List<List<int>>(), new List<List<int>>() };
            var first = Chain(edges[0], points, orders[0]);
            var second = Chain(edges[1], points, orders[1]);
            if (first.Count != 1 || second.Count != 1 || !first[0].Closed || !second[0].Closed ||
                first[0].Points.Count != edges[0].Count || second[0].Points.Count != edges[1].Count ||
                first[0].Points.Count != second[0].Points.Count || first[0].Points.Count < 3) return false;

            int offset, direction;
            if (!AlignSplitMappedRails(first[0].Points, second[0].Points, out offset, out direction)) return false;
            var twin = new Dictionary<int, int>();
            var a = orders[0][0];
            var b = orders[1][0];
            for (int i = 0, j = offset; i < a.Count; i++, j = NextSplitRailIndex(j, direction, b.Count))
                if (!BindRimVertices(twin, a[i], b[j])) return false;
            foreach (var edge in edges[1]) edges[0].Add(edge.Key, edge.Value);
            return AppendMatchedRim(edges[0], twin, points, receiver, rims);
        }

        // Separate UV charts cannot supply a repeat correspondence. Pair
        // vertices in contour order and check width along the entire cap.
        private static bool AlignSplitMappedRails(List<Vector3> a, List<Vector3> b, out int offset, out int direction)
        {
            float limit = MaxThinRimWidth * MaxThinRimWidth;
            float minimum = RimWeld * RimWeld;
            float best = float.MaxValue;
            offset = -1;
            direction = 1;
            for (int start = 0; start < b.Count; start++)
            {
                float initial = (a[0] - b[start]).sqrMagnitude;
                if (initial <= minimum || initial > limit) continue;
                for (int step = -1; step <= 1; step += 2)
                {
                    float cost = 0f;
                    int i = 0;
                    for (int j = start; i < a.Count; i++, j = NextSplitRailIndex(j, step, b.Count))
                    {
                        float gap = (a[i] - b[j]).sqrMagnitude;
                        if (gap <= minimum || gap > limit) break;
                        cost += gap;
                        if (cost >= best) break;
                    }
                    if (i != a.Count) continue;
                    best = cost;
                    offset = start;
                    direction = step;
                }
            }
            return offset >= 0;
        }

        private static int NextSplitRailIndex(int index, int step, int count)
        {
            return (index + step + count) % count;
        }
    }
}

