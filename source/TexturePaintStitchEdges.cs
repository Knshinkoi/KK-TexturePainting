using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.83): stitches that follow an edge drawn in the texture instead of the
    // UV pieces' edges: the visible edge (where the texture turns transparent) or the edge
    // of the pixel selection. Pure math (worker thread).
    //   1. Region: inside pixels (visible cloth, or the selection).
    //   2. Exact distance (in pixels) from every pixel to the region's edge.
    //   3. The line at "Distance from seam" from the edge (marching squares), smoothed.
    //   4. Dashes along it, measured on the garment with the local texture pixels per meter.
    internal static class StitchEdges
    {
        // Marks the texture pixels the chosen faces cover (island) and the texture pixels per
        // meter of the face each pixel belongs to (density). Returns the area-weighted average density.
        internal static float Islands(Vector3[] positions, Vector2[] uv, int[] triangles, HashSet<int> faces, int w, int h,
            Vector2 scale, Vector2 offset, bool repeat, out byte[] island, out ushort[] density)
        {
            island = new byte[w * h]; density = new ushort[w * h];
            double areaPx = 0, area3 = 0;
            int faceCount = triangles.Length / 3;
            for (int f = 0; f < faceCount; f++)
            {
                if (faces != null && !faces.Contains(f)) continue;
                int ia = triangles[f * 3], ib = triangles[f * 3 + 1], ic = triangles[f * 3 + 2];
                Vector2 a = AmbientOcclusionBake.Pixel(uv[ia], scale, offset, w, h), b = AmbientOcclusionBake.Pixel(uv[ib], scale, offset, w, h), c = AmbientOcclusionBake.Pixel(uv[ic], scale, offset, w, h);
                float area = (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
                float world = Vector3.Cross(positions[ib] - positions[ia], positions[ic] - positions[ia]).magnitude;
                if (Mathf.Abs(area) < 1e-9f || world < 1e-12f || float.IsNaN(area) || float.IsInfinity(area)) continue;
                areaPx += Mathf.Abs(area); area3 += world;
                ushort d = (ushort)Mathf.Clamp(Mathf.RoundToInt(Mathf.Sqrt(Mathf.Abs(area) / world)), 1, 65535);
                int x0 = Mathf.FloorToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x))), x1 = Mathf.CeilToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x)));
                int y0 = Mathf.FloorToInt(Mathf.Min(a.y, Mathf.Min(b.y, c.y))), y1 = Mathf.CeilToInt(Mathf.Max(a.y, Mathf.Max(b.y, c.y)));
                if ((long)(x1 - x0) * (y1 - y0) > 4L * w * h) continue;
                if (!repeat) { x0 = Math.Max(x0, 0); y0 = Math.Max(y0, 0); x1 = Math.Min(x1, w); y1 = Math.Min(y1, h); }
                float e = -1e-4f * Mathf.Abs(area);
                for (int y = y0; y < y1; y++)
                    for (int x = x0; x < x1; x++)
                    {
                        float px = x + .5f, py = y + .5f;
                        float wa = (b.x - px) * (c.y - py) - (b.y - py) * (c.x - px);
                        float wb = (c.x - px) * (a.y - py) - (c.y - py) * (a.x - px);
                        float wc = area - wa - wb;
                        if (area < 0) { wa = -wa; wb = -wb; wc = -wc; }
                        if (wa < e || wb < e || wc < e) continue;
                        int at = AmbientOcclusionBake.Mod(y, h) * w + AmbientOcclusionBake.Mod(x, w);
                        island[at] = 1; density[at] = d;
                    }
            }
            return area3 > 0 ? (float)Math.Sqrt(areaPx / area3) : 0;
        }

        // Exact Euclidean distance (pixels) from every pixel to the nearest pixel where target
        // is true (Felzenszwalb and Huttenlocher's two-pass method); 0 on target pixels.
        internal static float[] Distance(bool[] target, int w, int h)
        {
            const float Far = 1e20f;
            var d = new float[w * h];
            for (int i = 0; i < d.Length; i++) d[i] = target[i] ? 0 : Far;
            int n = Math.Max(w, h);
            var f = new float[n]; var result = new float[n]; var v = new int[n]; var z = new float[n + 1];
            for (int x = 0; x < w; x++)
            {
                for (int y = 0; y < h; y++) f[y] = d[y * w + x];
                Line(f, h, result, v, z);
                for (int y = 0; y < h; y++) d[y * w + x] = result[y];
            }
            for (int y = 0; y < h; y++)
            {
                Array.Copy(d, y * w, f, 0, w);
                Line(f, w, result, v, z);
                for (int x = 0; x < w; x++) d[y * w + x] = (float)Math.Sqrt(result[x]);
            }
            return d;
        }

        private static void Line(float[] f, int n, float[] d, int[] v, float[] z)
        {
            int k = 0; v[0] = 0; z[0] = float.NegativeInfinity; z[1] = float.PositiveInfinity;
            for (int q = 1; q < n; q++)
            {
                float s = ((f[q] + q * q) - (f[v[k]] + v[k] * v[k])) / (2f * q - 2f * v[k]);
                while (s <= z[k])
                {
                    k--;
                    s = ((f[q] + q * q) - (f[v[k]] + v[k] * v[k])) / (2f * q - 2f * v[k]);
                }
                k++; v[k] = q; z[k] = s; z[k + 1] = float.PositiveInfinity;
            }
            k = 0;
            for (int q = 0; q < n; q++)
            {
                while (z[k + 1] < q) k++;
                float dq = q - v[k];
                d[q] = dq * dq + f[v[k]];
            }
        }

        // The lines where field == level (marching squares over pixel centers), as polylines in
        // texture pixel coordinates (pixel centers at x + 0.5), joined end to end.
        internal static List<List<Vector2>> Contours(float[] field, int w, int h, float level)
        {
            var segA = new List<long>(); var segB = new List<long>();
            var points = new Dictionary<long, Vector2>();
            Func<int, int, int, long> crossing = delegate(int x, int y, int vertical)
            {
                long id = ((long)y * w + x) * 2 + vertical;
                if (!points.ContainsKey(id))
                {
                    float a = field[y * w + x], b = vertical == 0 ? field[y * w + x + 1] : field[(y + 1) * w + x];
                    float t = Mathf.Clamp01((level - a) / (b - a));
                    points[id] = vertical == 0 ? new Vector2(x + t + .5f, y + .5f) : new Vector2(x + .5f, y + t + .5f);
                }
                return id;
            };
            for (int y = 0; y + 1 < h; y++)
                for (int x = 0; x + 1 < w; x++)
                {
                    float v00 = field[y * w + x], v10 = field[y * w + x + 1], v01 = field[(y + 1) * w + x], v11 = field[(y + 1) * w + x + 1];
                    int c = (v00 > level ? 1 : 0) | (v10 > level ? 2 : 0) | (v11 > level ? 4 : 0) | (v01 > level ? 8 : 0);
                    if (c == 0 || c == 15) continue;
                    // Crossings on the cell's edges: bottom (x,y)-(x+1,y), right (x+1,y)-(x+1,y+1),
                    // top (x,y+1)-(x+1,y+1), left (x,y)-(x,y+1).
                    bool bottom = ((c & 1) != 0) != ((c & 2) != 0), right = ((c & 2) != 0) != ((c & 4) != 0);
                    bool top = ((c & 8) != 0) != ((c & 4) != 0), left = ((c & 1) != 0) != ((c & 8) != 0);
                    long eb = bottom ? crossing(x, y, 0) : -1, er = right ? crossing(x + 1, y, 1) : -1;
                    long et = top ? crossing(x, y + 1, 0) : -1, el = left ? crossing(x, y, 1) : -1;
                    if (c == 5 || c == 10)
                    {
                        // Saddle: decide by the cell's middle.
                        bool middle = (v00 + v10 + v01 + v11) * .25f > level;
                        if ((c == 5) == middle) { segA.Add(eb); segB.Add(er); segA.Add(et); segB.Add(el); }
                        else { segA.Add(eb); segB.Add(el); segA.Add(et); segB.Add(er); }
                        continue;
                    }
                    var ends = new List<long>(2);
                    if (eb >= 0) ends.Add(eb); if (er >= 0) ends.Add(er); if (et >= 0) ends.Add(et); if (el >= 0) ends.Add(el);
                    if (ends.Count == 2) { segA.Add(ends[0]); segB.Add(ends[1]); }
                }
            // Join segments that share a crossing into polylines.
            var at = new Dictionary<long, List<int>>();
            for (int s = 0; s < segA.Count; s++)
            {
                List<int> list;
                if (!at.TryGetValue(segA[s], out list)) at[segA[s]] = list = new List<int>(2); list.Add(s);
                if (!at.TryGetValue(segB[s], out list)) at[segB[s]] = list = new List<int>(2); list.Add(s);
            }
            var used = new bool[segA.Count];
            var lines = new List<List<Vector2>>();
            for (int s = 0; s < segA.Count; s++)
            {
                if (used[s]) continue;
                // Walk back to an open end (if any) so an open line is not split in two.
                int start = s; long from = segA[s];
                var seen = new HashSet<int>();
                while (true)
                {
                    seen.Add(start);
                    int previous = -1;
                    foreach (int o in at[from]) if (o != start && !used[o] && !seen.Contains(o)) { previous = o; break; }
                    if (previous < 0) break;
                    from = segA[previous] == from ? segB[previous] : segA[previous];
                    start = previous;
                }
                var line = new List<Vector2> { points[from] };
                int current = start; long point = from;
                while (current >= 0 && !used[current])
                {
                    used[current] = true;
                    point = segA[current] == point ? segB[current] : segA[current];
                    line.Add(points[point]);
                    int next = -1;
                    foreach (int o in at[point]) if (!used[o]) { next = o; break; }
                    current = next;
                }
                lines.Add(line);
            }
            return lines;
        }

        // Light smoothing (removes the pixel staircase); closed lines wrap around.
        internal static void Smooth(List<Vector2> line, int passes)
        {
            int n = line.Count; if (n < 3) return;
            bool closed = (line[0] - line[n - 1]).sqrMagnitude < 1e-6f;
            var copy = new Vector2[n];
            for (int pass = 0; pass < passes; pass++)
            {
                line.CopyTo(copy);
                for (int i = 0; i < n; i++)
                {
                    int a = i - 1, b = i + 1;
                    if (closed) { if (a < 0) a = n - 2; if (b >= n) b = 1; }
                    else if (a < 0 || b >= n) continue;
                    line[i] = (copy[a] + copy[i] * 2 + copy[b]) * .25f;
                }
                if (closed) line[n - 1] = line[0];
            }
        }

        // The whole bake: region (true = inside), the stitch line at inset meters from its edge
        // (inside the region, or outside it when outside is true), dashes of length / gap meters.
        internal static float[] Stitch(bool[] region, ushort[] density, float averageDensity, int w, int h, bool outside,
            float inset, float length, float gap, float thickness, Func<bool> cancel)
        {
            if (averageDensity <= 0) throw new InvalidOperationException("the chosen faces cover no part of this texture");
            // A one-pixel frame around the texture counts as "not cloth", so pieces that touch the
            // texture's border get stitches along it too. Points come back shifted by one pixel.
            int pw = w + 2, ph = h + 2;
            var target = new bool[pw * ph];
            for (int y = 0; y < ph; y++)
                for (int x = 0; x < pw; x++)
                {
                    bool frame = x == 0 || y == 0 || x == pw - 1 || y == ph - 1;
                    target[y * pw + x] = frame ? !outside : outside ? region[(y - 1) * w + x - 1] : !region[(y - 1) * w + x - 1];
                }
            float[] distance = Distance(target, pw, ph);
            target = null;
            if (cancel != null && cancel()) throw new OperationCanceledException();
            // Pixel centers next to the edge are 1 apart from the other side; the edge lies halfway.
            float level = Mathf.Max(1f, inset * averageDensity + .5f);
            var lines = Contours(distance, pw, ph, level);
            distance = null;
            foreach (var line in lines) for (int i = 0; i < line.Count; i++) line[i] -= Vector2.one;
            if (cancel != null && cancel()) throw new OperationCanceledException();
            var image = new float[w * h];
            float radius = Mathf.Max(.5f, thickness * .5f), period = length + gap;
            float shortest = Mathf.Max(6f, 2 * period * averageDensity);
            foreach (var line in lines)
            {
                Smooth(line, 2);
                float pixels = 0;
                for (int i = 1; i < line.Count; i++) pixels += (line[i] - line[i - 1]).magnitude;
                if (pixels < shortest) continue; // specks of noise in the transparency
                float along = 0;
                for (int i = 1; i < line.Count; i++)
                {
                    Vector2 p0 = line[i - 1], p1 = line[i];
                    float px = (p1 - p0).magnitude; if (px <= 0) continue;
                    Vector2 mid = (p0 + p1) * .5f;
                    int mx = Mathf.Clamp((int)mid.x, 0, w - 1), my = Mathf.Clamp((int)mid.y, 0, h - 1);
                    float local = density[my * w + mx] > 0 ? density[my * w + mx] : averageDensity;
                    float meters = px / local, s0 = along, s1 = along + meters;
                    for (float dash = Mathf.Floor(s0 / period) * period; dash < s1; dash += period)
                    {
                        float t0 = Mathf.Max(dash, s0), t1 = Mathf.Min(dash + length, s1);
                        if (t1 <= t0) continue;
                        BakeEffects.Capsule(image, w, h, false, Vector2.Lerp(p0, p1, (t0 - s0) / meters), Vector2.Lerp(p0, p1, (t1 - s0) / meters), radius);
                    }
                    along = s1;
                }
            }
            return image;
        }
    }
}
