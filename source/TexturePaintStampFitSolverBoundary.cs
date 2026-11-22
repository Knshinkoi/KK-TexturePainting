using System;
using System.Collections.Generic;

namespace ClothingFitPreview
{
    internal static partial class TexturePaintStampFitSolver
    {
        // This is the iterative boundary-crossing guard, not the final full
        // triangle-overlap validator. It uses the same strict crossing test as
        // the investigated solver; final float32 checks remain mandatory.
        private sealed class StampFitBoundary
        {
            private sealed class Edge
            {
                internal int A, B, Count;
            }
            private readonly int[] edges;
            private readonly int[] pairs;
            internal int PairCount { get { return pairs.Length / 2; } }

            internal StampFitBoundary(int[] triangles, WorkGuard work)
            {
                var lookup = new Dictionary<long, Edge>(); var ordered = new List<Edge>();
                for (int f = 0; f < triangles.Length / 3; f++)
                {
                    if ((f & 255) == 0) work.Charge(256 * 9);
                    for (int c = 0; c < 3; c++)
                    {
                        int a = triangles[f * 3 + c], b = triangles[f * 3 + (c + 1) % 3];
                        if (a == b) throw new StopException("Collapsed chart edge.");
                        if (a > b) { int swap = a; a = b; b = swap; }
                        long key = ((long)a << 32) | (uint)b;
                        Edge edge;
                        if (!lookup.TryGetValue(key, out edge))
                        {
                            edge = new Edge { A = a, B = b }; lookup.Add(key, edge); ordered.Add(edge);
                        }
                        edge.Count++;
                        if (edge.Count > 2) throw new StopException("Non-manifold stamp chart edge.");
                    }
                }
                var boundary = new List<int>();
                for (int i = 0; i < ordered.Count; i++)
                    if (ordered[i].Count == 1) { boundary.Add(ordered[i].A); boundary.Add(ordered[i].B); }
                edges = boundary.ToArray();
                int edgeCount = edges.Length / 2;
                long rawPairs = (long)edgeCount * (edgeCount - 1) / 2;
                if (rawPairs > MaximumBoundaryPairs)
                    throw new StopException("Stamp boundary pair limit reached before allocation.");
                work.Charge(rawPairs);
                var nonincident = new List<int>((int)rawPairs * 2);
                for (int a = 0; a < edgeCount; a++)
                {
                    if ((a & 63) == 0) work.Check();
                    for (int b = a + 1; b < edgeCount; b++)
                    {
                        if (edges[a * 2] == edges[b * 2] || edges[a * 2] == edges[b * 2 + 1] ||
                            edges[a * 2 + 1] == edges[b * 2] || edges[a * 2 + 1] == edges[b * 2 + 1]) continue;
                        nonincident.Add(a); nonincident.Add(b);
                    }
                }
                pairs = nonincident.ToArray();
            }

            internal int[] SweptPairs(double[] start, double[] finish, WorkGuard work)
            {
                int edgeCount = edges.Length / 2;
                var bounds = new double[edgeCount * 4];
                double scale = 1;
                for (int e = 0; e < edgeCount; e++)
                {
                    if ((e & 127) == 0) work.Charge(128 * 16);
                    int a = edges[e * 2] * 2, b = edges[e * 2 + 1] * 2, k = e * 4;
                    double x0 = Math.Min(start[a], start[b]), x1 = Math.Max(start[a], start[b]);
                    double y0 = Math.Min(start[a + 1], start[b + 1]), y1 = Math.Max(start[a + 1], start[b + 1]);
                    x0 = Math.Min(x0, Math.Min(finish[a], finish[b])); x1 = Math.Max(x1, Math.Max(finish[a], finish[b]));
                    y0 = Math.Min(y0, Math.Min(finish[a + 1], finish[b + 1])); y1 = Math.Max(y1, Math.Max(finish[a + 1], finish[b + 1]));
                    bounds[k] = x0; bounds[k + 1] = y0; bounds[k + 2] = x1; bounds[k + 3] = y1;
                    scale = Math.Max(scale, Math.Max(Math.Max(Math.Abs(x0), Math.Abs(x1)), Math.Max(Math.Abs(y0), Math.Abs(y1))));
                }
                // Double machine epsilon, not System.Double.Epsilon (which is
                // the smallest subnormal value in the game's framework).
                double padding = 32 * 2.2204460492503131e-16 * scale;
                var possible = new List<int>(pairs.Length);
                for (int i = 0; i < pairs.Length; i += 2)
                {
                    if ((i & 255) == 0) work.Charge(128 * 8);
                    int a = pairs[i] * 4, b = pairs[i + 1] * 4;
                    if (Math.Min(bounds[a + 2], bounds[b + 2]) + padding < Math.Max(bounds[a], bounds[b]) - padding ||
                        Math.Min(bounds[a + 3], bounds[b + 3]) + padding < Math.Max(bounds[a + 1], bounds[b + 1]) - padding) continue;
                    possible.Add(pairs[i]); possible.Add(pairs[i + 1]);
                }
                return possible.ToArray();
            }

            internal bool Valid(double[] start, double[] finish, double step, int[] selectedPairs, WorkGuard work)
            {
                int[] candidates = selectedPairs ?? pairs;
                for (int i = 0; i < candidates.Length; i += 2)
                {
                    if ((i & 255) == 0) work.Charge(128 * 32);
                    int ea = candidates[i] * 2, eb = candidates[i + 1] * 2;
                    int p = edges[ea] * 2, q = edges[ea + 1] * 2, r = edges[eb] * 2, s = edges[eb + 1] * 2;
                    double px = At(start, finish, p, step), py = At(start, finish, p + 1, step);
                    double qx = At(start, finish, q, step), qy = At(start, finish, q + 1, step);
                    double rx = At(start, finish, r, step), ry = At(start, finish, r + 1, step);
                    double sx = At(start, finish, s, step), sy = At(start, finish, s + 1, step);
                    double x = Cross(qx - px, qy - py, rx - px, ry - py);
                    double y = Cross(qx - px, qy - py, sx - px, sy - py);
                    double u = Cross(sx - rx, sy - ry, px - rx, py - ry);
                    double v = Cross(sx - rx, sy - ry, qx - rx, qy - ry);
                    if (!Finite(x) || !Finite(y) || !Finite(u) || !Finite(v)) return false;
                    if (Opposite(x, y) && Opposite(u, v)) return false;
                }
                return true;
            }

            private static double At(double[] start, double[] finish, int i, double step)
            {
                return step == 1 ? finish[i] : start[i] + step * (finish[i] - start[i]);
            }
            private static double Cross(double ax, double ay, double bx, double by) { return ax * by - ay * bx; }
            private static bool Opposite(double a, double b)
            {
                return (a > 1e-14 && b < -1e-14) || (b > 1e-14 && a < -1e-14);
            }
        }
    }
}
