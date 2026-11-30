using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // Pixel centres covered by the source faces of one moved island. Coordinates
    // stay in the original UV tile until a source texel is actually read.
    internal sealed class UvCopyFootprint
    {
        internal struct Triangle
        {
            internal readonly Vector2 A, B, C;
            internal Triangle(Vector2 a, Vector2 b, Vector2 c)
            {
                A = a;
                B = b;
                C = c;
            }

            internal bool HasArea
            {
                get
                {
                    return ((double)B.x - A.x) * (C.y - A.y) != ((double)C.x - A.x) * (B.y - A.y);
                }
            }

            internal bool TrySpan(int row, out int first, out int last)
            {
                first = 0;
                last = -1;
                double centre = row + .5;
                if (centre < Math.Min(A.y, Math.Min(B.y, C.y)) || centre > Math.Max(A.y, Math.Max(B.y, C.y)))
                    return false;
                double left = double.PositiveInfinity, right = double.NegativeInfinity;
                Intersect(A, B, centre, ref left, ref right);
                Intersect(B, C, centre, ref left, ref right);
                Intersect(C, A, centre, ref left, ref right);
                if (left > right)
                    return false;
                first = (int)Math.Ceiling(left - .5);
                last = (int)Math.Floor(right - .5);
                return first <= last;
            }

            internal bool Contains(int x, int y)
            {
                double px = x + .5, py = y + .5;
                double ab = (B.x - A.x) * (py - A.y) - (B.y - A.y) * (px - A.x);
                double bc = (C.x - B.x) * (py - B.y) - (C.y - B.y) * (px - B.x);
                double ca = (A.x - C.x) * (py - C.y) - (A.y - C.y) * (px - C.x);
                return (ab >= 0 && bc >= 0 && ca >= 0 || ab <= 0 && bc <= 0 && ca <= 0) && (ab != 0 || bc != 0 || ca != 0);
            }
        }

        private struct Span
        {
            internal int First, Last;
            internal Span(int first, int last)
            {
                First = first;
                Last = last;
            }
        }

        private sealed class Row
        {
            internal int Y;
            internal readonly List<Span> Runs = new List<Span>();
        }

        private readonly List<Triangle> faces = new List<Triangle>();
        private bool noCoveredTexels;
        // Neighbouring samples repeatedly ask about the same scanlines. Keep
        // this bounded even when a material uses very large repeating UVs.
        private readonly Row[] rows = new Row[16];
        internal static UvCopyFootprint[] Build(Vector2[] uv, int[] triangles, List<int> moved, Vector2 scale, Vector2 offset, int width, int height)
        {
            // A manual vertex move can deform only part of a source island.
            // Its stationary faces still supply valid filter taps along a shared edge.
            var topology = triangles;
            if (triangles.Length % 3 != 0 || Array.Exists(triangles, index => (uint)index >= (uint)uv.Length))
            {
                var valid = new List<int>();
                for (int t = 0; t + 2 < triangles.Length; t += 3)
                    if ((uint)triangles[t] < (uint)uv.Length && (uint)triangles[t + 1] < (uint)uv.Length && (uint)triangles[t + 2] < (uint)uv.Length)
                    {
                        valid.Add(triangles[t]);
                        valid.Add(triangles[t + 1]);
                        valid.Add(triangles[t + 2]);
                    }

                topology = valid.ToArray();
            }

            var islands = new TextureUvIslands(uv.Length, topology);
            var footprints = new UvCopyFootprint[islands.Vertices.Length];
            var byFace = new UvCopyFootprint[triangles.Length / 3];
            foreach (int t in moved)
            {
                int id = islands.IslandOf[triangles[t]];
                if (footprints[id] == null)
                    footprints[id] = new UvCopyFootprint();
                byFace[t / 3] = footprints[id];
            }

            for (int id = 0; id < footprints.Length; id++)
            {
                var footprint = footprints[id];
                if (footprint == null)
                    continue;
                int[] corners = islands.Faces[id];
                for (int i = 0; i < corners.Length; i += 3)
                {
                    var face = new Triangle(UvTextureCopy.Pixel(uv[corners[i]], scale, offset, width, height), UvTextureCopy.Pixel(uv[corners[i + 1]], scale, offset, width, height), UvTextureCopy.Pixel(uv[corners[i + 2]], scale, offset, width, height));
                    if (face.HasArea)
                        footprint.faces.Add(face);
                }

                footprint.noCoveredTexels = footprint.faces.Count == 0;
            }

            return byFace;
        }

        private static void Intersect(Vector2 a, Vector2 b, double y, ref double left, ref double right)
        {
            if (a.y == b.y || y < Math.Min(a.y, b.y) || y > Math.Max(a.y, b.y))
                return;
            double x = a.x + (y - a.y) * ((double)b.x - a.x) / ((double)b.y - a.y);
            left = Math.Min(left, x);
            right = Math.Max(right, x);
        }

        private List<Span> CoveredRow(int y)
        {
            int slot = y & (rows.Length - 1);
            Row row = rows[slot];
            if (row != null && row.Y == y)
                return row.Runs;
            if (row == null)
                rows[slot] = row = new Row();
            row.Y = y;
            var runs = row.Runs;
            runs.Clear();
            foreach (var f in faces)
            {
                int first, last;
                if (f.TrySpan(y, out first, out last))
                    runs.Add(new Span(first, last));
            }

            runs.Sort((a, b) => a.First.CompareTo(b.First));
            int count = 0;
            for (int i = 0; i < runs.Count; i++)
            {
                var next = runs[i];
                if (count != 0 && next.First <= runs[count - 1].Last + 1)
                    runs[count - 1] = new Span(runs[count - 1].First, Math.Max(runs[count - 1].Last, next.Last));
                else
                    runs[count++] = next;
            }

            runs.RemoveRange(count, runs.Count - count);
            return runs;
        }

        // The nearest covered column is in the first span ending at or after
        // x, or in its immediate predecessor.
        private static int NextSpan(List<Span> spans, int x)
        {
            int lo = 0, hi = spans.Count;
            while (lo < hi)
            {
                int mid = lo + (hi - lo) / 2;
                if (spans[mid].Last < x)
                    lo = mid + 1;
                else
                    hi = mid;
            }

            return lo;
        }

        internal bool Covers(Triangle face, int x, int y)
        {
            if (face.Contains(x, y))
                return true;
            var runs = CoveredRow(y);
            int next = NextSpan(runs, x);
            return next < runs.Count && runs[next].First <= x;
        }

        internal bool Nearest(Vector2 p, out int x, out int y)
        {
            int col = Mathf.FloorToInt(p.x), row = Mathf.FloorToInt(p.y);
            x = col;
            y = row;
            if (noCoveredTexels)
                return false;
            const int reach = UvTextureCopy.Padding + 1;
            double best = double.PositiveInfinity;
            for (int r = row - reach; r <= row + reach; r++)
            {
                double dy = r + .5 - p.y;
                if (dy * dy > best)
                    continue;
                var runs = CoveredRow(r);
                int next = NextSpan(runs, col);
                for (int i = Math.Max(0, next - 1); i <= next && i < runs.Count; i++)
                {
                    int c = Math.Max(runs[i].First, Math.Min(col, runs[i].Last));
                    if (Math.Abs(c - col) > reach)
                        continue;
                    double dx = c + .5 - p.x, d = dx * dx + dy * dy;
                    if (d < best)
                    {
                        best = d;
                        x = c;
                        y = r;
                    }
                }
            }

            if (best <= reach * reach)
                return true;
            // On a narrow diagonal, consecutive centres inside the piece can
            // be many pixels apart. Scan each face along its shorter axis;
            // never substitute a texel belonging to an adjacent island.
            foreach (var face in faces)
            {
                Vector2 min = Vector2.Min(face.A, Vector2.Min(face.B, face.C));
                Vector2 max = Vector2.Max(face.A, Vector2.Max(face.B, face.C));
                double dx = Math.Max(0, Math.Max(min.x - p.x, p.x - max.x));
                double dy = Math.Max(0, Math.Max(min.y - p.y, p.y - max.y));
                if (dx * dx + dy * dy >= best)
                    continue;
                bool swap = max.x - min.x < max.y - min.y;
                Triangle f = swap ? new Triangle(Swap(face.A), Swap(face.B), Swap(face.C)) : face;
                Vector2 query = swap ? Swap(p) : p;
                int low = (int)Math.Ceiling((swap ? min.x : min.y) - .5);
                int high = (int)Math.Floor((swap ? max.x : max.y) - .5);
                int centre = Mathf.FloorToInt(query.y), right = Math.Max(low, centre + 1), left = Math.Min(high, centre);
                while (left >= low || right <= high)
                {
                    int r;
                    if (left >= low && (right > high || query.y - left - .5 <= right + .5 - query.y))
                        r = left--;
                    else
                        r = right++;
                    double rowDistance = r + .5 - query.y;
                    if (rowDistance * rowDistance >= best)
                        break;
                    int first, last;
                    if (!f.TrySpan(r, out first, out last))
                        continue;
                    int c = Math.Max(first, Math.Min(Mathf.FloorToInt(query.x), last));
                    double columnDistance = c + .5 - query.x;
                    double distance = rowDistance * rowDistance + columnDistance * columnDistance;
                    if (distance < best)
                    {
                        best = distance;
                        x = swap ? r : c;
                        y = swap ? c : r;
                    }
                }
            }

            noCoveredTexels = double.IsPositiveInfinity(best);
            return !noCoveredTexels;
        }

        private static Vector2 Swap(Vector2 p)
        {
            return new Vector2(p.y, p.x);
        }
    }
}
