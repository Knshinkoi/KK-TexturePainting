using System;
using System.Collections.Generic;

namespace ClothingFitPreview
{
    internal static partial class TexturePaintStampFitValidation
    {
        private sealed class Chart
        {
            internal double[] Coordinates, MinX, MaxX, MinY, MaxY;
            internal double[] AxisX, AxisY, AxisMin, AxisMax;
        }

        // Stable tie-breaking preserves deterministic overlap/removal order.
        private sealed class MinimumXComparer : IComparer<int>
        {
            private readonly double[] minimum;
            internal MinimumXComparer(double[] minimum) { this.minimum = minimum; }
            public int Compare(int first, int second)
            {
                int comparison = minimum[first].CompareTo(minimum[second]);
                return comparison == 0 ? first.CompareTo(second) : comparison;
            }
        }

        private static bool TryAnalyze(Data data, double[] coordinates, bool allowTrim,
            Budget budget, out bool[] keep, out int overlapCount, out string reason)
        {
            keep = null;
            overlapCount = 0;
            Chart chart;
            if (!TryMakeChart(data, coordinates, budget, out chart, out reason)) return false;
            bool[] retained = new bool[data.Count];
            for (int f = 0; f < retained.Length; ++f) retained[f] = true;
            int[] queue = new int[data.Count], visited = new int[data.Count];
            int generation = 1, reached;
            if (!TryReach(data, retained, queue, visited, generation, budget, out reached))
            { reason = budget.Reason; return false; }
            if (reached != data.Count) { reason = DisconnectedReason; return false; }

            long[] pairs;
            if (!TryOverlaps(data, chart, budget, out pairs, out reason)) return false;
            overlapCount = pairs.Length;
            if (!allowTrim && overlapCount != 0)
            { reason = "The repair reference contains overlapping faces."; return false; }
            for (int p = 0; p < pairs.Length; ++p)
            {
                if (!budget.Spend(1)) { reason = budget.Reason; return false; }
                int a = (int)(pairs[p] >> 32), b = (int)(pairs[p] & 0xffffffffL);
                if (!retained[a] || !retained[b]) continue;
                int remove;
                if (a == data.Seed) remove = b;
                else if (b == data.Seed) remove = a;
                else if (data.Arrival[a] > data.Arrival[b]) remove = a;
                else if (data.Arrival[b] > data.Arrival[a]) remove = b;
                else remove = data.Faces[a] > data.Faces[b] ? a : b;
                retained[remove] = false;

                // Use the accepted original surface edges, including the
                // corner policy. Coordinate proximity never joins new faces.
                ++generation;
                if (!TryReach(data, retained, queue, visited, generation, budget, out reached))
                { reason = budget.Reason; return false; }
                if (!budget.Spend(data.Count)) { reason = budget.Reason; return false; }
                for (int f = 0; f < data.Count; ++f)
                    if (retained[f] && visited[f] != generation) retained[f] = false;
            }
            // The exhaustive list was made before deleting anything. Deleting
            // faces cannot create an overlap, so this checks the full retained
            // map without repeating the expensive spatial search.
            for (int p = 0; p < pairs.Length; ++p)
            {
                if (!budget.Spend(1)) { reason = budget.Reason; return false; }
                int a = (int)(pairs[p] >> 32), b = (int)(pairs[p] & 0xffffffffL);
                if (retained[a] && retained[b])
                { reason = "An overlapping face pair survived trimming."; return false; }
            }
            if (!retained[data.Seed]) { reason = "The seed face was lost."; return false; }
            keep = retained;
            reason = null;
            return true;
        }

        private static bool TryMakeChart(Data data, double[] coordinates, Budget budget,
            out Chart chart, out string reason)
        {
            chart = null;
            reason = "The chart contains a folded, degenerate, or nonfinite triangle.";
            if (!budget.Spend(data.Count * 20)) { reason = budget.Reason; return false; }
            int n = data.Count;
            Chart result = new Chart { Coordinates = new double[n * 6],
                MinX = new double[n], MaxX = new double[n], MinY = new double[n], MaxY = new double[n],
                AxisX = new double[n * 3], AxisY = new double[n * 3],
                AxisMin = new double[n * 3], AxisMax = new double[n * 3] };
            double[] q = result.Coordinates;
            for (int f = 0; f < n; ++f)
            {
                int p = f * 6;
                double ax = coordinates[p + 2] - coordinates[p], ay = coordinates[p + 3] - coordinates[p + 1];
                double bx = coordinates[p + 4] - coordinates[p], by = coordinates[p + 5] - coordinates[p + 1];
                double area = (ax * by - ay * bx) * data.Orientation;
                if (!Finite(area) || area <= data.WorldArea[f] * MinimumAreaRatio) return false;
                for (int k = 0; k < 6; ++k)
                {
                    q[p + k] = coordinates[p + k] / data.Radius;
                    if (!Finite(q[p + k])) return false;
                }
                result.MinX[f] = Math.Min(q[p], Math.Min(q[p + 2], q[p + 4]));
                result.MaxX[f] = Math.Max(q[p], Math.Max(q[p + 2], q[p + 4]));
                result.MinY[f] = Math.Min(q[p + 1], Math.Min(q[p + 3], q[p + 5]));
                result.MaxY[f] = Math.Max(q[p + 1], Math.Max(q[p + 3], q[p + 5]));
                for (int e = 0; e < 3; ++e)
                {
                    int first = p + e * 2, next = p + ((e + 1) % 3) * 2, axis = f * 3 + e;
                    double x = -(q[next + 1] - q[first + 1]), y = q[next] - q[first];
                    double length = Math.Max(Length(x, y), 1e-20);
                    x /= length; y /= length;
                    if (!Finite(x) || !Finite(y)) return false;
                    result.AxisX[axis] = x; result.AxisY[axis] = y;
                    double one = x * q[p] + y * q[p + 1];
                    double two = x * q[p + 2] + y * q[p + 3];
                    double three = x * q[p + 4] + y * q[p + 5];
                    if (!Finite(one) || !Finite(two) || !Finite(three)) return false;
                    result.AxisMin[axis] = Math.Min(one, Math.Min(two, three));
                    result.AxisMax[axis] = Math.Max(one, Math.Max(two, three));
                }
            }
            chart = result;
            reason = null;
            return true;
        }

        private static bool TryOverlaps(Data data, Chart chart, Budget budget,
            out long[] result, out string reason)
        {
            result = null;
            reason = null;
            int n = data.Count;
            int[] order = new int[n];
            for (int f = 0; f < n; ++f) order[f] = f;
            Array.Sort(order, new MinimumXComparer(chart.MinX));
            List<long> pairs = new List<long>(Math.Min(n * 2, MaximumOverlapPairs));
            for (int i = 0; i < n; ++i)
            {
                if (!budget.Spend(1)) { reason = budget.Reason; return false; }
                int a = order[i];
                for (int j = i + 1; j < n; ++j)
                {
                    int b = order[j];
                    if (chart.MinX[b] > chart.MaxX[a]) break;
                    if (!budget.Spend(1)) { reason = budget.Reason; return false; }
                    if (Math.Min(chart.MaxX[a], chart.MaxX[b]) - Math.Max(chart.MinX[a], chart.MinX[b]) <= OverlapTolerance ||
                        Math.Min(chart.MaxY[a], chart.MaxY[b]) - Math.Max(chart.MinY[a], chart.MinY[b]) <= OverlapTolerance) continue;
                    bool overlap;
                    if (!TryPairOverlap(chart, a, b, budget, out overlap))
                    { reason = budget.Reason; return false; }
                    if (!overlap) continue;
                    if (pairs.Count >= MaximumOverlapPairs) { reason = PairCapacityReason; return false; }
                    int lo = Math.Min(a, b), hi = Math.Max(a, b);
                    pairs.Add(((long)lo << 32) | (uint)hi);
                }
            }
            result = pairs.ToArray();
            Array.Sort(result);
            return true;
        }

        private static bool TryPairOverlap(Chart chart, int a, int b, Budget budget, out bool overlap)
        {
            overlap = false;
            // Never skip mesh neighbors: after fitting even a shared edge can
            // fold or overlap. Boundary-only contact rejects on its own axis.
            for (int edge = 0; edge < 3; ++edge)
            {
                for (int side = 0; side < 2; ++side)
                {
                    if (!budget.Spend(1)) return false;
                    int owner = side == 0 ? a : b, other = side == 0 ? b : a;
                    int axis = owner * 3 + edge, p = other * 6;
                    double x = chart.AxisX[axis], y = chart.AxisY[axis];
                    double one = x * chart.Coordinates[p] + y * chart.Coordinates[p + 1];
                    double two = x * chart.Coordinates[p + 2] + y * chart.Coordinates[p + 3];
                    double three = x * chart.Coordinates[p + 4] + y * chart.Coordinates[p + 5];
                    if (!Finite(one) || !Finite(two) || !Finite(three))
                        return budget.Reject("Nonfinite overlap projection; no map was accepted.");
                    double min = Math.Min(one, Math.Min(two, three)), max = Math.Max(one, Math.Max(two, three));
                    if (Math.Min(chart.AxisMax[axis], max) - Math.Max(chart.AxisMin[axis], min) <= OverlapTolerance)
                        return true;
                }
            }
            overlap = true;
            return true;
        }

        private static bool TryReach(Data data, bool[] keep, int[] queue, int[] visited,
            int generation, Budget budget, out int reached)
        {
            reached = 0;
            if (!keep[data.Seed]) return true;
            int tail = 1;
            queue[0] = data.Seed; visited[data.Seed] = generation;
            for (int head = 0; head < tail; ++head)
            {
                if (!budget.Spend(4)) return false;
                int f = queue[head];
                for (int e = 0; e < 3; ++e)
                {
                    int next = data.Adjacent[f * 3 + e];
                    if (next < 0 || !keep[next] || visited[next] == generation) continue;
                    visited[next] = generation;
                    queue[tail++] = next;
                }
            }
            reached = tail;
            return true;
        }
    }
}
