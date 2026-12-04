using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.5): Pattern border. A picture (one repeat of the border, lying flat: left to
    // right runs along the line, bottom to top runs across the band away from the line) is laid
    // along lines on the garment, like embroidered trim. Everything is measured on the mesh in
    // meters: how far along the line a texture pixel is (s) and how far from it (d). So the band
    // keeps its width on stretched UVs and the repeat continues across UV seams and meshes.
    // Pure math here (runs on a worker thread; tested outside the game).

    // One repeat of the pattern: straight RGBA, rows bottom-up (Unity order).
    internal sealed class PatternTile
    {
        internal static PatternTile Decode(byte[] image)
        {
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false, true);
            try
            {
                texture.hideFlags = HideFlags.HideAndDontSave;
                if (!texture.LoadImage(image, false)) throw new InvalidOperationException("This file could not be read as a PNG or JPG image.");
                if (texture.width > 2048 || texture.height > 1024) throw new InvalidOperationException("This pattern is too large (at most 2048 x 1024 pixels). Make one repeat of the border and save it smaller.");
                Color32[] pixels = texture.GetPixels32();
                var rgba = new byte[pixels.Length * 4];
                for (int i = 0; i < pixels.Length; i++)
                {
                    rgba[i * 4] = pixels[i].r;
                    rgba[i * 4 + 1] = pixels[i].g;
                    rgba[i * 4 + 2] = pixels[i].b;
                    rgba[i * 4 + 3] = pixels[i].a;
                }
                return new PatternTile(texture.width, texture.height, rgba);
            }
            finally { UnityEngine.Object.Destroy(texture); }
        }

        internal readonly int Width, Height;
        internal readonly byte[] Rgba;
        internal readonly bool HasAlpha;
        internal PatternTile(int width, int height, byte[] rgba)
        {
            if (width < 1 || height < 1 || rgba == null || rgba.Length != width * height * 4) throw new ArgumentException("Invalid pattern picture.");
            Width = width; Height = height; Rgba = rgba;
            for (int i = 3; i < rgba.Length; i += 4) if (rgba[i] < 250) { HasAlpha = true; break; }
            // By Claude (0.50.8): the picture's average color (weighted by opacity), for contrast choices.
            double r = 0, g = 0, b = 0, a = 0;
            for (int i = 0; i < rgba.Length; i += 4) { double o = rgba[i + 3]; r += rgba[i] * o; g += rgba[i + 1] * o; b += rgba[i + 2] * o; a += o; }
            Average = a > 0 ? new Color((float)(r / a / 255), (float)(g / a / 255), (float)(b / a / 255), 1f) : new Color(.5f, .5f, .5f, 1f);
            BuildLevels();
        }

        // By Claude (0.50.7): smaller, averaged copies of the picture (premultiplied, each half the
        // size). Where one texture pixel covers several picture pixels, the bake reads the copy
        // that matches, so thin lines turn soft instead of breaking into dots and stairs.
        private readonly List<byte[]> levels = new List<byte[]>();
        private readonly List<int> levelWidths = new List<int>(), levelHeights = new List<int>();
        private void BuildLevels()
        {
            int w = Width, h = Height;
            var current = new byte[w * h * 4];
            for (int i = 0; i < w * h; i++)
            {
                int a = Rgba[i * 4 + 3];
                current[i * 4] = (byte)((Rgba[i * 4] * a + 127) / 255); current[i * 4 + 1] = (byte)((Rgba[i * 4 + 1] * a + 127) / 255);
                current[i * 4 + 2] = (byte)((Rgba[i * 4 + 2] * a + 127) / 255); current[i * 4 + 3] = (byte)a;
            }
            while (w > 1 || h > 1)
            {
                int nw = Math.Max(1, (w + 1) / 2), nh = Math.Max(1, (h + 1) / 2);
                var next = new byte[nw * nh * 4];
                for (int y = 0; y < nh; y++)
                    for (int x = 0; x < nw; x++)
                        for (int k = 0; k < 4; k++)
                        {
                            int x0 = (x * 2) % w, x1 = (x * 2 + 1) % w, y0 = Math.Min(y * 2, h - 1), y1 = Math.Min(y * 2 + 1, h - 1);
                            int sum = current[(y0 * w + x0) * 4 + k] + current[(y0 * w + x1) * 4 + k] + current[(y1 * w + x0) * 4 + k] + current[(y1 * w + x1) * 4 + k];
                            next[(y * nw + x) * 4 + k] = (byte)((sum + 2) / 4);
                        }
                levels.Add(next); levelWidths.Add(nw); levelHeights.Add(nh);
                current = next; w = nw; h = nh;
            }
        }

        // lod: log2 of how many picture pixels one texture pixel covers (0 = full detail).
        internal Color Sample(float u, float v, float lod)
        {
            if (lod <= 0 || levels.Count == 0) return Sample(u, v);
            int level = Mathf.FloorToInt(lod); float blend = lod - level;
            if (level >= levels.Count) return SampleLevel(levels.Count, u, v);
            Color near = level == 0 ? Sample(u, v) : SampleLevel(level, u, v);
            return blend <= 0 ? near : Color.Lerp(near, SampleLevel(level + 1 > levels.Count ? levels.Count : level + 1, u, v), blend);
        }

        private Color SampleLevel(int level, float u, float v)
        {
            byte[] data = levels[level - 1]; int w = levelWidths[level - 1], h = levelHeights[level - 1];
            float x = u * w - .5f, y = Mathf.Clamp(v * h - .5f, 0, h - 1);
            int x0 = Mathf.FloorToInt(x), y0 = Mathf.FloorToInt(y);
            float fx = x - x0, fy = y - y0;
            int y1 = Math.Min(y0 + 1, h - 1);
            Color a = LevelTexel(data, w, x0, y0), b = LevelTexel(data, w, x0 + 1, y0), c = LevelTexel(data, w, x0, y1), d = LevelTexel(data, w, x0 + 1, y1);
            return Color.Lerp(Color.Lerp(a, b, fx), Color.Lerp(c, d, fx), fy);
        }
        private static Color LevelTexel(byte[] data, int w, int x, int y)
        {
            x %= w; if (x < 0) x += w;
            int i = (y * w + x) * 4;
            return new Color(data[i] / 255f, data[i + 1] / 255f, data[i + 2] / 255f, data[i + 3] / 255f);
        }
        internal float Aspect { get { return (float)Width / Height; } }
        internal readonly Color Average;

        // Bilinear, wrapping left/right, clamped top/bottom. u, v in 0..1. Premultiplied result.
        internal Color Sample(float u, float v)
        {
            float x = u * Width - .5f, y = Mathf.Clamp(v * Height - .5f, 0, Height - 1);
            int x0 = Mathf.FloorToInt(x), y0 = Mathf.FloorToInt(y);
            float fx = x - x0, fy = y - y0;
            int y1 = Math.Min(y0 + 1, Height - 1);
            Color a = Texel(x0, y0), b = Texel(x0 + 1, y0), c = Texel(x0, y1), d = Texel(x0 + 1, y1);
            return Color.Lerp(Color.Lerp(a, b, fx), Color.Lerp(c, d, fx), fy);
        }
        private Color Texel(int x, int y)
        {
            x %= Width; if (x < 0) x += Width;
            int i = (y * Width + x) * 4; float alpha = Rgba[i + 3] / 255f;
            return new Color(Rgba[i] / 255f * alpha, Rgba[i + 1] / 255f * alpha, Rgba[i + 2] / 255f * alpha, alpha);
        }
    }

    // A line on the garment: points in world space and, at each point, the direction into the band
    // when the border lies "inside" (unit, across the line along the surface).
    internal sealed class BorderLine
    {
        internal readonly List<Vector3> Points = new List<Vector3>();
        internal readonly List<Vector3> Inward = new List<Vector3>();
        internal List<int> Receivers; // Restrict a line to its matched surfaces.
        internal float[] RepeatLengths; // Keep paired faces of a rim at the same point in the pattern.
        internal List<PatternBorder.OpenRimUvEdge> OpenRimEdges;
        internal bool Closed, Cutout;
        internal bool Rounded; // By Claude (0.50.6): a smoothed texture outline: no mitred corners (only open ends)
    }

    internal sealed class BorderSettings
    {
        internal float Width = .006f;          // band width (meters)
        internal float RepeatScale = 1f;       // repeat length = Width x picture proportions x this
        internal int Placement;                // 0 inside, 1 centred, 2 outside
        internal bool Flip, Mirror, BlendEnds, FitLoops = true, Mitre = true, Painted = true;
        internal bool NoPattern; // By Claude (0.50.8): only the piping lines (an outline along the edges)
        internal int Piping;                   // 0 none, 1 on the line, 2 both sides
        internal float PipingWidth = .0008f;   // meters
        internal Color PipingColor = new Color(.94f, .82f, .44f, 1f);
    }

    internal static partial class PatternBorder
    {
        private const float BlendPart = .15f, SharpCorner = 35f;

        internal sealed class Segment
        {
            internal Vector3 A, B, Dir, Inward; internal float Length, S0, Period, RepeatRate; internal int Line;
            internal int ReceiverA, ReceiverB;
            internal bool Cutout;
            internal bool SharpStart, SharpEnd; // a sharp corner or an open end at that point
        }

        internal sealed class Prepared
        {
            internal readonly List<Segment> Segments = new List<Segment>();
            internal readonly Dictionary<long, List<int>> Grid = new Dictionary<long, List<int>>();
            internal float Cell, Reach;
            internal BorderSettings Settings; internal PatternTile Tile;
            internal FaceStitchStyle Stitches;
            internal float[] Piping = NoPositions; // By Claude (0.50.6): made once, not per pixel
            internal Dictionary<MeshPart, List<OpenRimUvEdge>> OpenRimEdges;
        }

        // How far from the line the band (and its piping) reaches, on each side.
        private static void Span(BorderSettings s, out float lo, out float hi)
        {
            float pipe = s.Piping > 0 ? s.PipingWidth * .5f : 0;
            if (s.NoPattern && s.Piping == 1) { lo = -pipe; hi = pipe; return; } // By Claude (0.50.8): just the line
            if (s.Placement == 0) { lo = -pipe; hi = s.Width + pipe; }
            else if (s.Placement == 2) { lo = -s.Width - pipe; hi = pipe; }
            else { lo = -s.Width * .5f - pipe; hi = s.Width * .5f + pipe; }
        }

        internal static Prepared Prepare(List<BorderLine> lines, BorderSettings s, PatternTile tile)
        {
            float lo, hi; Span(s, out lo, out hi);
            float basePeriod = Mathf.Max(.0005f, s.Width * tile.Aspect * Mathf.Max(.05f, s.RepeatScale));
            var p = new Prepared { Settings = s, Tile = tile, Piping = PipingPositions(s), Reach = Mathf.Max(-lo, hi) + .0005f };
            IndexLines(p, lines, basePeriod, null);
            return p;
        }

        private static void IndexLines(Prepared p, List<BorderLine> lines, float basePeriod, Func<bool> cancel)
        {
            var s = p.Settings;
            p.Cell = Mathf.Max(p.Reach, .002f);
            for (int l = 0; l < lines.Count; l++)
            {
                if (cancel != null && cancel()) throw new OperationCanceledException();
                var line = lines[l];
                if (line.Cutout) line = SmoothCutoutLine(line, s.Width);
                int n = line.Points.Count;
                if (n < 2) continue;
                if (s.NoPattern && s.Piping == 1 && line.OpenRimEdges != null)
                    CollectOpenRimEdges(p, line.OpenRimEdges);
                int count = line.Closed ? n : n - 1;
                float total = 0;
                for (int i = 0; i < count; i++)
                    total += line.RepeatLengths == null ? (line.Points[(i + 1) % n] - line.Points[i]).magnitude : line.RepeatLengths[i];
                if (total < 1e-6f) continue;
                float period = basePeriod;
                if (line.Closed && s.FitLoops) period = total / Mathf.Max(1, Mathf.Round(total / basePeriod));
                float along = 0; int first = p.Segments.Count;
                for (int i = 0; i < count; i++)
                {
                    if ((i & 1023) == 0 && cancel != null && cancel()) throw new OperationCanceledException();
                    Vector3 a = line.Points[i], b = line.Points[(i + 1) % n];
                    float length = (b - a).magnitude;
                    if (length < 1e-7f) continue;
                    Vector3 dir = (b - a) / length;
                    Vector3 inward = line.Inward[i] + line.Inward[(i + 1) % n];
                    inward -= dir * Vector3.Dot(inward, dir);
                    if (inward.sqrMagnitude < 1e-12f) inward = line.Inward[i] - dir * Vector3.Dot(line.Inward[i], dir);
                    inward = inward.sqrMagnitude > 1e-12f ? inward.normalized : Vector3.zero;
                    float repeatLength = line.RepeatLengths == null ? length : line.RepeatLengths[i];
                    var segment = new Segment { A = a, B = b, Dir = dir, Inward = inward, Length = length, S0 = along, Period = period, RepeatRate = repeatLength / length, Line = l, Cutout = line.Cutout };
                    if (line.Receivers != null)
                    {
                        segment.ReceiverA = line.Receivers[i];
                        segment.ReceiverB = line.Receivers[(i + 1) % n];
                    }
                    p.Segments.Add(segment);
                    along += repeatLength;
                }
                // Sharp corners and open ends (fans of the nearest-point mapping are cut there).
                // By Claude (0.50.6): the turn is measured over a short stretch on each side (about a
                // third of the band width), so tiny kinks left from pixel stairs are not corners.
                if (!s.Mitre || p.Segments.Count == first) continue;
                int last = p.Segments.Count - 1, m = last - first + 1;
                float window = Mathf.Clamp(s.Width * .35f, .0008f, .003f);
                for (int k = first; k <= last; k++)
                {
                    var seg = p.Segments[k];
                    bool hasPrev = k > first || line.Closed;
                    if (!hasPrev) { seg.SharpStart = true; continue; }
                    Vector3 back = seg.A, ahead = seg.A; float walked = 0;
                    for (int j = 1; j <= m && walked < window; j++)
                    {
                        int idx = k - j; if (idx < first) { if (!line.Closed) break; idx += m; }
                        walked += p.Segments[idx].Length; back = p.Segments[idx].A;
                    }
                    walked = 0;
                    for (int j = 0; j < m && walked < window; j++)
                    {
                        int idx = k + j; if (idx > last) { if (!line.Closed) break; idx -= m; }
                        walked += p.Segments[idx].Length; ahead = p.Segments[idx].B;
                    }
                    Vector3 into = seg.A - back, outOf = ahead - seg.A;
                    bool sharp = !line.Rounded && into.sqrMagnitude > 1e-14f && outOf.sqrMagnitude > 1e-14f && Vector3.Angle(into, outOf) > SharpCorner;
                    seg.SharpStart = sharp;
                    Segment prev = k > first ? p.Segments[k - 1] : p.Segments[last];
                    prev.SharpEnd = sharp;
                }
                if (!line.Closed) p.Segments[last].SharpEnd = true;
            }
            for (int k = 0; k < p.Segments.Count; k++)
            {
                if ((k & 255) == 0 && cancel != null && cancel()) throw new OperationCanceledException();
                var seg = p.Segments[k];
                if (IndexBorderSection(p, k, seg.A, seg.B)) continue;
                // Long diagonal edges can span a large box despite being a
                // narrow strip. Index short sections without splitting the
                // actual segment, so its corners and pattern repeat stay put.
                float sections = seg.Length / (p.Cell * 6f);
                if (!(sections <= 4096)) continue;
                int count = Mathf.CeilToInt(sections);
                Vector3 from = seg.A;
                for (int i = 1; i <= count; i++)
                {
                    Vector3 to = i == count ? seg.B : Vector3.Lerp(seg.A, seg.B, (float)i / count);
                    IndexBorderSection(p, k, from, to);
                    from = to;
                }
            }
        }

        private static bool IndexBorderSection(Prepared p, int index, Vector3 a, Vector3 b)
        {
            Vector3 padding = Vector3.one * p.Reach;
            Vector3 min = Vector3.Min(a, b) - padding, max = Vector3.Max(a, b) + padding;
            int x0 = Cell(min.x, p.Cell), x1 = Cell(max.x, p.Cell);
            int y0 = Cell(min.y, p.Cell), y1 = Cell(max.y, p.Cell);
            int z0 = Cell(min.z, p.Cell), z1 = Cell(max.z, p.Cell);
            if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) * (z1 - z0 + 1) > 4096) return false;
            for (int x = x0; x <= x1; x++)
                for (int y = y0; y <= y1; y++)
                    for (int z = z0; z <= z1; z++)
                    {
                        long key = Key(x, y, z);
                        List<int> list;
                        if (!p.Grid.TryGetValue(key, out list)) p.Grid.Add(key, list = new List<int>(4));
                        if (list.Count == 0 || list[list.Count - 1] != index) list.Add(index);
                    }
            return true;
        }

        private static int Cell(float v, float cell) { return Mathf.FloorToInt(v / cell); }
        private static long Key(int x, int y, int z) { return (long)(((ulong)(uint)(x & 0x1fffff) << 42) | ((ulong)(uint)(y & 0x1fffff) << 21) | (ulong)(uint)(z & 0x1fffff)); }

        // True when anything of the border can reach the box.
        internal static bool Near(Prepared p, Vector3 min, Vector3 max)
        {
            int x0 = Cell(min.x, p.Cell), x1 = Cell(max.x, p.Cell), y0 = Cell(min.y, p.Cell), y1 = Cell(max.y, p.Cell), z0 = Cell(min.z, p.Cell), z1 = Cell(max.z, p.Cell);
            if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) * (z1 - z0 + 1) > 20000) return true;
            for (int x = x0; x <= x1; x++) for (int y = y0; y <= y1; y++) for (int z = z0; z <= z1; z++)
                if (p.Grid.ContainsKey(Key(x, y, z))) return true;
            return false;
        }

        // The border at a point on the garment (texel: its pixel size in meters, for soft edges).
        // Returns premultiplied color (Painted) or the shape's strength in alpha.
        internal static Color Evaluate(Prepared p, Vector3 point, float texel)
        {
            return Evaluate(p, point, texel, 0);
        }

        internal static Color Evaluate(Prepared p, Vector3 point, float texel, int receiver)
        {
            return EvaluateSurface(p, point, texel, receiver, default(FaceStitchTexel));
        }

        private static Color EvaluateSurface(Prepared p, Vector3 point, float texel, int receiver, FaceStitchTexel stitchTexel)
        {
            List<int> list;
            if (!p.Grid.TryGetValue(Key(Cell(point.x, p.Cell), Cell(point.y, p.Cell), Cell(point.z, p.Cell)), out list)) return Color.clear;
            // By Claude (0.50.6): plain float math (Mono does not inline Vector3 operators).
            Segment best = null, cutout = null;
            float bestD = float.MaxValue, bestT = 0, bestRaw = 0, px = point.x, py = point.y, pz = point.z;
            float cutoutD = float.MaxValue, cutoutT = 0, cutoutRaw = 0;
            var segments = p.Segments;
            for (int i = 0; i < list.Count; i++)
            {
                var seg = segments[list[i]];
                if (seg.ReceiverA != 0 && seg.ReceiverA != receiver && seg.ReceiverB != receiver) continue;
                float ax = px - seg.A.x, ay = py - seg.A.y, az = pz - seg.A.z;
                float raw = ax * seg.Dir.x + ay * seg.Dir.y + az * seg.Dir.z, t = raw < 0 ? 0 : raw > seg.Length ? seg.Length : raw;
                float dx = ax - seg.Dir.x * t, dy = ay - seg.Dir.y * t, dz = az - seg.Dir.z * t, d = dx * dx + dy * dy + dz * dz;
                if (d < bestD) { bestD = d; best = seg; bestT = t; bestRaw = raw; }
                if (seg.Cutout && d < cutoutD) { cutoutD = d; cutout = seg; cutoutT = t; cutoutRaw = raw; }
            }
            if (best == null) return Color.clear;
            if (p.Stitches != null)
                return p.Stitches.Sample(best, point, bestD, bestT, stitchTexel);

            // A folded hem can lie closer in space than the cutout edge that
            // faces this texel. Use the cutout if the hem's band cannot reach it.
            float sd;
            bool tryCutout = cutout != null && !best.Cutout;
            if (TryBandDistance(p, best, point, texel, bestD, bestT, bestRaw, out sd) &&
                (!tryCutout || InInkSpan(p, sd, texel)))
                return Shade(p, best.S0 + bestT * best.RepeatRate, sd, texel, best.Period);
            if (tryCutout && TryBandDistance(p, cutout, point, texel, cutoutD, cutoutT, cutoutRaw, out sd))
                return Shade(p, cutout.S0 + cutoutT * cutout.RepeatRate, sd, texel, cutout.Period);
            return Color.clear;
        }

        private static bool TryBandDistance(Prepared p, Segment segment, Vector3 point, float texel,
            float distanceSquared, float t, float raw, out float signedDistance)
        {
            signedDistance = Mathf.Sqrt(distanceSquared);
            if (signedDistance > p.Reach) return false;
            // Beyond a sharp corner or an open end, keep the mitred cut.
            if (p.Settings.Mitre && ((raw < -texel * .25f && segment.SharpStart) ||
                (raw > segment.Length + texel * .25f && segment.SharpEnd))) return false;
            Vector3 q = segment.A + segment.Dir * t;
            if (Vector3.Dot(point - q, segment.Inward) < 0f) signedDistance = -signedDistance;
            return true;
        }

        // Pick the source before sampling the tile so holes in the design stay clear.
        private static bool InInkSpan(Prepared p, float sd, float texel)
        {
            var s = p.Settings;
            float softHalf = Mathf.Max(texel, 1e-6f) * .5f;
            float width = s.Width;
            float low = -width * s.Placement * .5f;
            if (!s.NoPattern && sd > low - softHalf && sd < low + width + softHalf) return true;
            float pipeHalf = s.PipingWidth * .5f + softHalf;
            foreach (float position in p.Piping)
                if (Mathf.Abs(sd - position) < pipeHalf) return true;
            return false;
        }

        // The pattern and piping at 'along' meters along the line and 'sd' meters across it
        // (positive = toward the inside). Also used by the panel's live preview.
        internal static Color Shade(Prepared p, float along, float sd, float texel, float period)
        {
            var s = p.Settings; float w = Mathf.Max(1e-6f, s.Width), soft = Mathf.Max(texel, 1e-6f);
            float v = s.Placement == 0 ? sd / w : s.Placement == 2 ? -sd / w : sd / w + .5f;
            if (s.Flip) v = 1 - v;
            Color result = Color.clear;
            float edge = s.NoPattern ? 0 : Mathf.Min(Mathf.Clamp01(v * w / soft + .5f), Mathf.Clamp01((1 - v) * w / soft + .5f));
            if (edge > 0)
            {
                // By Claude (0.50.7): how many picture pixels one texture pixel covers (the larger of
                // along and across) chooses the averaged copy of the picture to read.
                float acrossPx = p.Tile.Height * soft / w, alongPx = p.Tile.Width * soft / Mathf.Max(1e-6f, period);
                float lod = Mathf.Log(Mathf.Max(1f, Mathf.Max(acrossPx, alongPx)), 2);
                float r = along / Mathf.Max(1e-6f, period);
                float index = Mathf.Floor(r), f = r - index;
                if (s.Mirror && ((int)index & 1) == 1) f = 1 - f;
                Color c;
                if (s.BlendEnds)
                {
                    float x = f * (1 - BlendPart);
                    c = x < BlendPart ? Color.Lerp(p.Tile.Sample(x + 1 - BlendPart, Mathf.Clamp01(v), lod), p.Tile.Sample(x, Mathf.Clamp01(v), lod), x / BlendPart) : p.Tile.Sample(x, Mathf.Clamp01(v), lod);
                }
                else c = p.Tile.Sample(f, Mathf.Clamp01(v), lod);
                if (!s.Painted)
                {
                    float shape = p.Tile.HasAlpha ? c.a : (c.r + c.g + c.b) / 3f;
                    c = new Color(shape, shape, shape, shape);
                }
                result = c * edge;
            }
            if (s.Piping > 0)
            {
                float hw = s.PipingWidth * .5f, pipe = 0;
                float[] at = p.Piping;
                for (int i = 0; i < at.Length; i++) pipe = Mathf.Max(pipe, Mathf.Clamp01((hw - Mathf.Abs(sd - at[i])) / soft + .5f));
                if (pipe > 0)
                {
                    Color pc = s.Painted ? new Color(s.PipingColor.r * pipe, s.PipingColor.g * pipe, s.PipingColor.b * pipe, pipe) : new Color(pipe, pipe, pipe, pipe);
                    result = pc + result * (1 - pipe); // piping over the pattern
                }
            }
            return result;
        }

        private static readonly float[] NoPositions = new float[0];
        private static float[] PipingPositions(BorderSettings s)
        {
            if (s.Piping == 0) return NoPositions;
            if (s.Piping == 1) return new[] { 0f };
            if (s.Placement == 0) return new[] { 0f, s.Width };
            if (s.Placement == 2) return new[] { 0f, -s.Width };
            return new[] { -s.Width * .5f, s.Width * .5f };
        }

        // ---- Lines from the mesh: open edges (and seams) ----

        // One mesh piece: world positions, triangles (optionally only some faces), raw UVs.
        internal delegate bool PatternPixelVisible(int a, int b, int c, float weightB, float weightC);
        internal sealed class MeshPart
        {
            internal Vector3[] Positions;
            internal int[] Triangles;
            internal HashSet<int> Faces;
            internal Vector2[] UV;
            internal int Receiver;
            internal int[] FaceReceivers;
            internal PatternPixelVisible MirroredPixelVisible;
        }

        // The garment's open edges (hems, cutouts, the outline of selected faces), and with seams
        // also the edges where the texture is cut (UV seams). Pieces are joined where they meet.
        internal static List<BorderLine> MeshLines(List<MeshPart> parts, bool seams, float weld)
        {
            var weldMap = new BorderWeld(weld);
            var welded = weldMap.Points;
            float weld2 = weld * weld;
            var rims = new List<BorderLine>();
            var rimShells = new Dictionary<MeshPart, HashSet<int>>();
            var openRimStrips = new Dictionary<MeshPart, HashSet<int>>();
            // Edge (welded a < b) -> uses: the third point and the raw UV-vertex pair.
            var uses = new Dictionary<long, List<EdgeUse>>();
            foreach (var part in parts)
            {
                if (!seams)
                {
                    HashSet<int> openRim;
                    var shell = FindMeshRims(part, rims, out openRim);
                    if (shell != null) rimShells.Add(part, shell);
                    if (openRim != null) openRimStrips.Add(part, openRim);
                }
                int faces = part.Triangles.Length / 3;
                var wid = new int[part.Positions.Length];
                for (int i = 0; i < wid.Length; i++) wid[i] = weldMap.GetId(part.Positions[i]);
                for (int f = 0; f < faces; f++)
                {
                    if (part.Faces != null && !part.Faces.Contains(f)) continue;
                    for (int e = 0; e < 3; e++)
                    {
                        int ra = part.Triangles[f * 3 + e], rb = part.Triangles[f * 3 + (e + 1) % 3], rc = part.Triangles[f * 3 + (e + 2) % 3];
                        int a = wid[ra], b = wid[rb];
                        if (a == b) continue;
                        long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
                        List<EdgeUse> list;
                        if (!uses.TryGetValue(key, out list)) uses.Add(key, list = new List<EdgeUse>(2));
                        Vector2 ua = part.UV != null ? part.UV[ra] : Vector2.zero, ub = part.UV != null ? part.UV[rb] : Vector2.zero;
                        list.Add(new EdgeUse { A = a, B = b, Third = part.Positions[rc], UvA = a < b ? ua : ub, UvB = a < b ? ub : ua, Part = part, Face = f });
                    }
                }
            }
            // The edges to follow, with an inward direction (toward the face beside them).
            var chosen = new Dictionary<long, Vector3>();
            foreach (var pair in uses)
            {
                var list = pair.Value; bool take = list.Count == 1;
                HashSet<int> replaced;
                if (take && openRimStrips.TryGetValue(list[0].Part, out replaced) && replaced.Contains(list[0].Face)) continue;
                // By Claude (0.50.8): two faces on the same side of the edge (a folded hem, or the
                // outside and its lining copy) make a visible edge; faces on opposite sides continue
                // the cloth (a seam or the inside of a piece).
                if (!take && list.Count == 2 && !IsRimShellFold(list[0], list[1], rimShells))
                {
                    Vector3 ea = welded[list[0].A], eb = welded[list[0].B], ed = (eb - ea).normalized;
                    Vector3 t0 = list[0].Third - ea, t1 = list[1].Third - ea;
                    t0 -= ed * Vector3.Dot(t0, ed); t1 -= ed * Vector3.Dot(t1, ed);
                    if (t0.sqrMagnitude > 1e-14f && t1.sqrMagnitude > 1e-14f && Vector3.Dot(t0.normalized, t1.normalized) > .5f) take = true;
                }
                if (!take && seams)
                {
                    if (list.Count == 2) take = HasUvSeam(list[0], list[1]);
                    else if (list.Count == 4) take = HasTwoSidedUvSeam(list, weld2);
                }
                if (!take) continue;
                var use = list[0];
                chosen.Add(pair.Key, EdgeInward(welded[use.A], welded[use.B], use.Third));
            }
            var lines = Chain(chosen, welded);
            lines.AddRange(rims);
            return lines;
        }

        private struct EdgeUse { internal int A, B, Face; internal Vector3 Third; internal Vector2 UvA, UvB; internal MeshPart Part; }

        private static long MeshEdgeKey(int a, int b) { return a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a; }

        private static Vector3 EdgeInward(Vector3 a, Vector3 b, Vector3 third)
        {
            Vector3 dir = (b - a).normalized, toward = third - a;
            Vector3 inward = toward - dir * Vector3.Dot(toward, dir);
            return inward.sqrMagnitude > 1e-14f ? inward.normalized : Vector3.zero;
        }

        // Weld neighboring cells too so a UV seam can sit across a cell boundary.
        private sealed class BorderWeld
        {
            internal readonly List<Vector3> Points = new List<Vector3>();
            private readonly Dictionary<long, List<int>> cells = new Dictionary<long, List<int>>();
            private readonly float distance, distanceSquared;

            internal BorderWeld(float distance)
            {
                this.distance = distance;
                distanceSquared = distance * distance;
            }

            internal int GetId(Vector3 point)
            {
                int x = Cell(point.x, distance), y = Cell(point.y, distance), z = Cell(point.z, distance);
                for (int dz = -1; dz <= 1; dz++) for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
                {
                    List<int> near;
                    if (!cells.TryGetValue(Key(x + dx, y + dy, z + dz), out near)) continue;
                    foreach (int candidate in near)
                        if ((Points[candidate] - point).sqrMagnitude <= distanceSquared) return candidate;
                }
                int id = Points.Count;
                Points.Add(point);
                long key = Key(x, y, z);
                List<int> list;
                if (!cells.TryGetValue(key, out list)) cells.Add(key, list = new List<int>(2));
                list.Add(id);
                return id;
            }
        }

        private static bool HasUvSeam(EdgeUse a, EdgeUse b)
        {
            return a.Part != b.Part || (a.UvA - b.UvA).sqrMagnitude > 1e-10f ||
                (a.UvB - b.UvB).sqrMagnitude > 1e-10f;
        }

        // A lining can share the cloth's positions while using a different texture
        // area. Match the two geometric triangles on each side before testing UV
        // continuity, so the lining's UVs are never compared with the exterior's.
        private static bool HasTwoSidedUvSeam(List<EdgeUse> uses, float toleranceSquared)
        {
            EdgeUse first = uses[0];
            for (int twin = 1; twin < uses.Count; twin++)
            {
                EdgeUse reverse = uses[twin];
                if (!ReversedEdgeUse(first, reverse, toleranceSquared)) continue;
                EdgeUse next = uses[twin == 1 ? 2 : 1];
                EdgeUse nextReverse = uses[twin == 3 ? 2 : 3];
                if (!ReversedEdgeUse(next, nextReverse, toleranceSquared) ||
                    (first.Third - next.Third).sqrMagnitude <= toleranceSquared) continue;
                if (next.A == first.A)
                {
                    EdgeUse swap = next; next = nextReverse; nextReverse = swap;
                }
                return HasUvSeam(first, next) || HasUvSeam(reverse, nextReverse);
            }
            return false;
        }

        private static bool ReversedEdgeUse(EdgeUse a, EdgeUse b, float toleranceSquared)
        {
            return a.A == b.B && a.B == b.A && (a.Third - b.Third).sqrMagnitude <= toleranceSquared;
        }

        // Joins the chosen edges into lines (they break where three or more meet).
        private static List<BorderLine> Chain(Dictionary<long, Vector3> edges, List<Vector3> points, List<List<int>> vertexOrder = null)
        {
            var next = new Dictionary<int, List<int>>();
            foreach (var key in edges.Keys)
            {
                int a = (int)(key >> 32), b = (int)(key & 0xffffffffL);
                Add(next, a, b); Add(next, b, a);
            }
            var used = new HashSet<long>(); var lines = new List<BorderLine>();
            // Open chains start at points that do not have exactly two neighbours; loops anywhere.
            var starts = new List<int>();
            foreach (var pair in next) if (pair.Value.Count != 2) starts.Add(pair.Key);
            foreach (var pair in next) starts.Add(pair.Key);
            foreach (int start in starts)
                foreach (int second in next[start])
                {
                    if (used.Contains(MeshEdgeKey(start, second))) continue;
                    var line = new BorderLine();
                    var vertices = vertexOrder == null ? null : new List<int> { start };
                    int prev = start, at = second;
                    line.Points.Add(points[start]);
                    used.Add(MeshEdgeKey(start, second));
                    var inwards = new List<Vector3> { edges[MeshEdgeKey(start, second)] };
                    while (true)
                    {
                        line.Points.Add(points[at]);
                        if (at == start) { line.Closed = true; line.Points.RemoveAt(line.Points.Count - 1); break; }
                        if (vertices != null) vertices.Add(at);
                        List<int> around = next[at];
                        if (around.Count != 2) break;
                        int go = around[0] == prev ? around[1] : around[0];
                        if (used.Contains(MeshEdgeKey(at, go))) break;
                        used.Add(MeshEdgeKey(at, go)); inwards.Add(edges[MeshEdgeKey(at, go)]);
                        prev = at; at = go;
                    }
                    // Per-point inward: the average of the edges beside each point.
                    int n = line.Points.Count;
                    for (int i = 0; i < n; i++)
                    {
                        Vector3 before = i > 0 ? inwards[i - 1] : (line.Closed ? inwards[inwards.Count - 1] : inwards[0]);
                        Vector3 after = i < inwards.Count ? inwards[i] : inwards[inwards.Count - 1];
                        Vector3 sum = before + after;
                        line.Inward.Add(sum.sqrMagnitude > 1e-12f ? sum.normalized : after);
                    }
                    if (line.Points.Count >= 2)
                    {
                        lines.Add(line);
                        if (vertexOrder != null) vertexOrder.Add(vertices);
                    }
                }
            return lines;
        }

        private static void Add(Dictionary<int, List<int>> map, int a, int b)
        {
            List<int> list;
            if (!map.TryGetValue(a, out list)) map.Add(a, list = new List<int>(2));
            list.Add(b);
        }

        // ---- Lines from a texture outline (transparency or a pixel selection) ----

        // Outlines of 'region' in pixel coordinates (texel centers at +.5), only where the region meets
        // other pixels of the cloth ('cloth'): an outline that runs into a UV seam or the texture's
        // edge stops there. Each point has a 2D inward direction (toward the region). Smoothed.
        internal sealed class Outline { internal List<Vector2> Points, Inward; internal bool Closed; }

        internal static List<Outline> Outlines(bool[] region, bool[] cloth, int w, int h, bool closedOnly)
        {
            // Marching squares between texel centers; segment ends on cell edge midpoints (doubled coordinates).
            var segments = new List<KeyValuePair<long, long>>();
            Func<int, int, bool> In = delegate(int x, int y) { return x >= 0 && y >= 0 && x < w && y < h && region[y * w + x]; };
            Func<int, int, bool> Cloth = delegate(int x, int y) { return x >= 0 && y >= 0 && x < w && y < h && cloth[y * w + x]; };
            for (int y = 0; y + 1 < h; y++)
                for (int x = 0; x + 1 < w; x++)
                {
                    bool a = In(x, y), b = In(x + 1, y), c = In(x + 1, y + 1), d = In(x, y + 1);
                    int code = (a ? 1 : 0) | (b ? 2 : 0) | (c ? 4 : 0) | (d ? 8 : 0);
                    if (code == 0 || code == 15) continue;
                    if (!Cloth(x, y) || !Cloth(x + 1, y) || !Cloth(x + 1, y + 1) || !Cloth(x, y + 1)) continue; // only inside the cloth
                    // Edge midpoints in doubled coordinates: bottom (2x+1,2y), right (2x+2,2y+1), top (2x+1,2y+2), left (2x,2y+1).
                    long B = P2(2 * x + 1, 2 * y), R = P2(2 * x + 2, 2 * y + 1), T = P2(2 * x + 1, 2 * y + 2), L = P2(2 * x, 2 * y + 1);
                    switch (code)
                    {
                        case 1: case 14: Seg(segments, L, B); break;
                        case 2: case 13: Seg(segments, B, R); break;
                        case 3: case 12: Seg(segments, L, R); break;
                        case 4: case 11: Seg(segments, R, T); break;
                        case 6: case 9: Seg(segments, B, T); break;
                        case 7: case 8: Seg(segments, L, T); break;
                        case 5: Seg(segments, L, T); Seg(segments, B, R); break;
                        case 10: Seg(segments, L, B); Seg(segments, R, T); break;
                    }
                }
            var next = new Dictionary<long, List<long>>();
            foreach (var s in segments) { AddL(next, s.Key, s.Value); AddL(next, s.Value, s.Key); }
            var used = new HashSet<long>(); var result = new List<Outline>();
            var starts = new List<long>();
            foreach (var pair in next) if (pair.Value.Count != 2) starts.Add(pair.Key);
            foreach (var pair in next) starts.Add(pair.Key);
            foreach (long start in starts)
                foreach (long second in next[start])
                {
                    long first = EdgeKey(start, second);
                    if (used.Contains(first)) continue;
                    used.Add(first);
                    var pts = new List<Vector2> { Unpack(start) };
                    long prev = start, at = second; bool closed = false;
                    while (true)
                    {
                        if (at == start) { closed = true; break; }
                        pts.Add(Unpack(at));
                        List<long> around = next[at];
                        if (around.Count != 2) break;
                        long go = around[0] == prev ? around[1] : around[0];
                        long k = EdgeKey(at, go);
                        if (used.Contains(k)) break;
                        used.Add(k); prev = at; at = go;
                    }
                    if (closedOnly && !closed) continue;
                    if (pts.Count < 3) continue;
                    var smooth = Simplify(Smooth(pts, closed), closed, .12f); // By Claude (0.50.6): far fewer segments, same curve
                    // Normals all turn the same way along the line; which way is inside is decided once,
                    // by most points (pixel stairs can fool a single probe).
                    var inward = new List<Vector2>(smooth.Count); int vote = 0;
                    for (int i = 0; i < smooth.Count; i++)
                    {
                        Vector2 a = smooth[i > 0 ? i - 1 : (closed ? smooth.Count - 1 : 0)], b = smooth[i < smooth.Count - 1 ? i + 1 : (closed ? 0 : smooth.Count - 1)];
                        Vector2 t = (b - a); if (t.sqrMagnitude < 1e-12f) t = Vector2.right;
                        t.Normalize();
                        Vector2 n = new Vector2(-t.y, t.x);
                        inward.Add(n);
                        foreach (float step in new[] { .75f, 1.5f })
                        {
                            Vector2 plus = smooth[i] + n * step, minus = smooth[i] - n * step;
                            if (In(Mathf.FloorToInt(plus.x), Mathf.FloorToInt(plus.y))) vote++;
                            if (In(Mathf.FloorToInt(minus.x), Mathf.FloorToInt(minus.y))) vote--;
                        }
                    }
                    if (vote < 0) for (int i = 0; i < inward.Count; i++) inward[i] = -inward[i];
                    result.Add(new Outline { Points = smooth, Inward = inward, Closed = closed });
                }
            return result;
        }

        private static long P2(int x, int y) { return ((long)x << 32) | (uint)y; }
        // Doubled texel-index coordinates back to pixel coordinates (texel centers at +.5).
        private static Vector2 Unpack(long key) { return new Vector2((key >> 32) * .5f + .5f, (int)(key & 0xffffffffL) * .5f + .5f); }
        // Doubled coordinates stay below 2^13 for textures up to 4096: 26 bits per point.
        private static long EdgeKey(long a, long b)
        {
            long pa = ((a >> 32) << 13) | (a & 0x1fff), pb = ((b >> 32) << 13) | (b & 0x1fff);
            return pa < pb ? (pa << 26) | pb : (pb << 26) | pa;
        }
        private static void Seg(List<KeyValuePair<long, long>> list, long a, long b) { list.Add(new KeyValuePair<long, long>(a, b)); }
        private static void AddL(Dictionary<long, List<long>> map, long a, long b)
        {
            List<long> list;
            if (!map.TryGetValue(a, out list)) map.Add(a, list = new List<long>(2));
            list.Add(b);
        }

        // Two rounds of corner cutting (pixel stairs become smooth curves).
        private static List<Vector2> Smooth(List<Vector2> pts, bool closed)
        {
            var current = pts;
            for (int round = 0; round < 2; round++)
            {
                var next = new List<Vector2>(current.Count * 2);
                int n = current.Count, count = closed ? n : n - 1;
                if (!closed) next.Add(current[0]);
                for (int i = 0; i < count; i++)
                {
                    Vector2 a = current[i], b = current[(i + 1) % n];
                    next.Add(Vector2.Lerp(a, b, .25f)); next.Add(Vector2.Lerp(a, b, .75f));
                }
                if (!closed) next.Add(current[n - 1]);
                current = next;
            }
            return current;
        }

        // By Claude (0.50.6): drop points that lie within 'tolerance' pixels of the line through their
        // neighbours (Douglas-Peucker, iterative). The smoothed outline had a point every quarter
        // pixel; the bake searched hundreds of tiny segments per texel.
        private static List<Vector2> Simplify(List<Vector2> pts, bool closed, float tolerance)
        {
            int n = pts.Count;
            if (n < 4) return pts;
            var keep = new bool[n];
            keep[0] = keep[n - 1] = true;
            int split = n - 1;
            if (closed)
            {
                // Split the loop at the point farthest from the first one.
                float far = -1;
                for (int i = 1; i < n; i++) { float d = (pts[i] - pts[0]).sqrMagnitude; if (d > far) { far = d; split = i; } }
                keep[split] = true;
            }
            var stack = new Stack<KeyValuePair<int, int>>();
            stack.Push(new KeyValuePair<int, int>(0, split));
            stack.Push(new KeyValuePair<int, int>(split, n - 1));
            float limit = tolerance * tolerance;
            while (stack.Count > 0)
            {
                var span = stack.Pop(); int a = span.Key, b = span.Value;
                if (b - a < 2) continue;
                Vector2 pa = pts[a], ab = pts[b] - pa; float length = ab.sqrMagnitude;
                int worst = -1; float worstD = limit;
                for (int i = a + 1; i < b; i++)
                {
                    Vector2 ap = pts[i] - pa;
                    float d;
                    if (length < 1e-12f) d = ap.sqrMagnitude;
                    else { float cross = ap.x * ab.y - ap.y * ab.x; d = cross * cross / length; float t = Vector2.Dot(ap, ab) / length; if (t < 0) d = ap.sqrMagnitude; else if (t > 1) d = (pts[i] - pts[b]).sqrMagnitude; }
                    if (d > worstD) { worstD = d; worst = i; }
                }
                // Also keep points every 24 pixels at most, so mesh placement follows the surface.
                if (worst < 0 && b - a > 1 && (pts[b] - pa).sqrMagnitude > 24f * 24f) worst = (a + b) / 2;
                if (worst < 0) continue;
                keep[worst] = true;
                stack.Push(new KeyValuePair<int, int>(a, worst)); stack.Push(new KeyValuePair<int, int>(worst, b));
            }
            var result = new List<Vector2>();
            for (int i = 0; i < n; i++) if (keep[i]) result.Add(pts[i]);
            if (closed && result.Count > 2 && (result[result.Count - 1] - result[0]).sqrMagnitude < 1e-8f) result.RemoveAt(result.Count - 1);
            return result;
        }

        // ---- From texture pixels to the mesh ----

        // Finds where a texture pixel lies on the mesh pieces that use the texture.
        internal sealed class FaceLocator
        {
            private readonly List<MeshPart> parts; private readonly List<Vector2[]> pixels = new List<Vector2[]>();
            private readonly Dictionary<long, List<long>> grid = new Dictionary<long, List<long>>();
            private const float CellSize = 16f;
            internal FaceLocator(List<MeshPart> parts, List<Vector2> scales, List<Vector2> offsets, int w, int h)
            {
                this.parts = parts;
                for (int p = 0; p < parts.Count; p++)
                {
                    var part = parts[p]; var px = new Vector2[part.UV.Length];
                    for (int i = 0; i < px.Length; i++) { Vector2 t = Vector2.Scale(part.UV[i], scales[p]) + offsets[p]; px[i] = new Vector2(t.x * w, t.y * h); }
                    pixels.Add(px);
                    int faces = part.Triangles.Length / 3;
                    for (int f = 0; f < faces; f++)
                    {
                        if (part.Faces != null && !part.Faces.Contains(f)) continue;
                        Vector2 a = px[part.Triangles[f * 3]], b = px[part.Triangles[f * 3 + 1]], c = px[part.Triangles[f * 3 + 2]];
                        int x0 = Mathf.FloorToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x)) / CellSize), x1 = Mathf.FloorToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x)) / CellSize);
                        int y0 = Mathf.FloorToInt(Mathf.Min(a.y, Mathf.Min(b.y, c.y)) / CellSize), y1 = Mathf.FloorToInt(Mathf.Max(a.y, Mathf.Max(b.y, c.y)) / CellSize);
                        if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) > 4096) continue;
                        for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++)
                        {
                            long key = Key(x, y, 0); List<long> list;
                            if (!grid.TryGetValue(key, out list)) grid.Add(key, list = new List<long>(4));
                            list.Add(((long)p << 32) | (uint)f);
                        }
                    }
                }
            }

            internal bool Locate(Vector2 pixel, out Vector3 world)
            {
                world = Vector3.zero; List<long> list;
                if (!grid.TryGetValue(Key(Mathf.FloorToInt(pixel.x / CellSize), Mathf.FloorToInt(pixel.y / CellSize), 0), out list)) return false;
                foreach (long entry in list)
                {
                    int p = (int)(entry >> 32), f = (int)(entry & 0xffffffffL);
                    var part = parts[p]; var px = pixels[p];
                    int ia = part.Triangles[f * 3], ib = part.Triangles[f * 3 + 1], ic = part.Triangles[f * 3 + 2];
                    Vector2 a = px[ia], b = px[ib], c = px[ic];
                    float area = (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
                    if (Mathf.Abs(area) < 1e-12f) continue;
                    float wa = ((b.x - pixel.x) * (c.y - pixel.y) - (b.y - pixel.y) * (c.x - pixel.x)) / area;
                    float wb = ((c.x - pixel.x) * (a.y - pixel.y) - (c.y - pixel.y) * (a.x - pixel.x)) / area;
                    float wc = 1 - wa - wb;
                    if (wa < -1e-4f || wb < -1e-4f || wc < -1e-4f) continue;
                    world = part.Positions[ia] * wa + part.Positions[ib] * wb + part.Positions[ic] * wc;
                    return true;
                }
                return false;
            }
        }

        // Texture outlines placed on the mesh. A point off the mesh breaks the line there.
        internal static List<BorderLine> OutlinesOnMesh(List<Outline> outlines, FaceLocator locator)
        {
            var lines = new List<BorderLine>();
            foreach (var outline in outlines)
            {
                BorderLine line = null; bool broken = false;
                for (int i = 0; i < outline.Points.Count; i++)
                {
                    Vector3 point, probe = Vector3.zero;
                    bool ok =locator.Locate(outline.Points[i], out point) && locator.Locate(outline.Points[i] + outline.Inward[i] * 1.5f, out probe);
                    if (!ok) { if (line != null && line.Points.Count >= 2) lines.Add(line); line = null; broken = true; continue; }
                    if (line == null) line = new BorderLine { Rounded = true };
                    Vector3 inward = probe - point;
                    line.Points.Add(point); line.Inward.Add(inward.sqrMagnitude > 1e-14f ? inward.normalized : Vector3.zero);
                }
                if (line != null && line.Points.Count >= 2) { line.Closed = outline.Closed && !broken; lines.Add(line); }
            }
            return lines;
        }

        // ---- Baking one texture ----

        // Every texture pixel the pieces cover gets the border at its spot on the mesh. Returns the
        // strength (0..1) per pixel; with Painted also straight RGBA colors. The strongest value wins
        // where pieces overlap in the texture.
        internal static float[] Bake(Prepared p, List<MeshPart> parts, List<Vector2> scales, List<Vector2> offsets, List<bool> repeats, int w, int h,
            float strength, out byte[] rgba, Func<bool> cancel)
        {
            var image = new float[w * h];
            byte[] colors = p.Settings.Painted ? new byte[w * h * 4] : null;
            rgba = colors;
            // By Claude (0.50.7): only the faces the border can reach, then strips of texture rows on
            // several threads (each pixel belongs to one strip; faces keep their order: same result).
            var near = new List<long>();
            for (int pi = 0; pi < parts.Count; pi++)
            {
                var part = parts[pi]; int faces = part.Triangles.Length / 3;
                for (int f = 0; f < faces; f++)
                {
                    if ((f & 1023) == 0 && cancel != null && cancel()) throw new OperationCanceledException();
                    if (part.Faces != null && !part.Faces.Contains(f)) continue;
                    if (part.FaceReceivers != null && part.FaceReceivers[f] == 0) continue;
                    Vector3 pa = part.Positions[part.Triangles[f * 3]], pb = part.Positions[part.Triangles[f * 3 + 1]], pc = part.Positions[part.Triangles[f * 3 + 2]];
                    if (Near(p, Vector3.Min(pa, Vector3.Min(pb, pc)) - Vector3.one * p.Reach, Vector3.Max(pa, Vector3.Max(pb, pc)) + Vector3.one * p.Reach))
                        near.Add(((long)pi << 32) | (uint)f);
                }
            }
            int strip = BakeParallel.Strip(h), strips = (h + strip - 1) / strip;
            BakeParallel.For(strips, 1, delegate(int s)
            {
                BakeRows(p, parts, scales, offsets, repeats, w, h, strength, image, colors, near, s * strip, Math.Min(h, (s + 1) * strip), cancel);
            }, cancel);
            if (p.OpenRimEdges != null)
                AddOpenRimCoverage(p, parts, scales, offsets, repeats, w, h, strength, image, colors, cancel);
            return image;
        }

        private static void BakeRows(Prepared p, List<MeshPart> parts, List<Vector2> scales, List<Vector2> offsets, List<bool> repeats, int w, int h,
            float strength, float[] image, byte[] rgba, List<long> near, int rowStart, int rowEnd, Func<bool> cancel)
        {
            for (int n = 0; n < near.Count; n++)
            {
                if ((n & 255) == 0 && cancel != null && cancel()) throw new OperationCanceledException();
                int pi = (int)(near[n] >> 32), f = (int)(near[n] & 0xffffffffL);
                var part = parts[pi];
                int faceReceiver = part.FaceReceivers == null ? part.Receiver : part.FaceReceivers[f];
                int ia = part.Triangles[f * 3], ib = part.Triangles[f * 3 + 1], ic = part.Triangles[f * 3 + 2];
                Vector3 pa = part.Positions[ia], pb = part.Positions[ib], pc = part.Positions[ic];
                Vector2 a = Pix(part.UV[ia], scales[pi], offsets[pi], w, h), b = Pix(part.UV[ib], scales[pi], offsets[pi], w, h), c = Pix(part.UV[ic], scales[pi], offsets[pi], w, h);
                float area = (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
                if (Mathf.Abs(area) < 1e-9f || float.IsNaN(area) || float.IsInfinity(area)) continue;
                float texel = Mathf.Sqrt(Vector3.Cross(pb - pa, pc - pa).magnitude / Mathf.Abs(area));
                var stitchTexel = p.Stitches == null ? default(FaceStitchTexel) : new FaceStitchTexel(pb - pa, pc - pa, b - a, c - a, area);
                int x0 = Mathf.FloorToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x))), x1 = Mathf.CeilToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x)));
                int y0 = Mathf.FloorToInt(Mathf.Min(a.y, Mathf.Min(b.y, c.y))), y1 = Mathf.CeilToInt(Mathf.Max(a.y, Mathf.Max(b.y, c.y)));
                if ((long)(x1 - x0) * (y1 - y0) > 4L * w * h) continue;
                bool repeat = repeats[pi];
                if (!repeat) { x0 = Math.Max(x0, 0); y0 = Math.Max(y0, rowStart); x1 = Math.Min(x1, w); y1 = Math.Min(y1, rowEnd); }
                if (y0 >= y1 || x0 >= x1) continue;
                float e = -1e-4f * Mathf.Abs(area);
                for (int y = y0; y < y1; y++)
                {
                    int row = Mod(y, h);
                    if (row < rowStart || row >= rowEnd) continue;
                    for (int x = x0; x < x1; x++)
                    {
                        float px = x + .5f, py = y + .5f;
                        float wa = (b.x - px) * (c.y - py) - (b.y - py) * (c.x - px);
                        float wb = (c.x - px) * (a.y - py) - (c.y - py) * (a.x - px);
                        float wc = area - wa - wb;
                        if (area < 0) { wa = -wa; wb = -wb; wc = -wc; }
                        if (wa < e || wb < e || wc < e) continue;
                        float sum = wa + wb + wc;
                        Vector3 point = (pa * wa + pb * wb + pc * wc) / sum;
                        int receiver = faceReceiver;
                        if (part.MirroredPixelVisible != null && !part.MirroredPixelVisible(ia, ib, ic, wb / sum, wc / sum)) receiver = 0;
                        Color col = EvaluateSurface(p, point, texel, receiver, stitchTexel);
                        float cover = Mathf.Clamp01(col.a * strength);
                        if (cover <= 0) continue;
                        int at = row * w + Mod(x, w);
                        if (cover <= image[at]) continue;
                        image[at] = cover;
                        if (rgba != null)
                        {
                            float inv = col.a > 1e-6f ? 1f / col.a : 0;
                            rgba[at * 4] = (byte)Mathf.Clamp(Mathf.RoundToInt(col.r * inv * 255), 0, 255);
                            rgba[at * 4 + 1] = (byte)Mathf.Clamp(Mathf.RoundToInt(col.g * inv * 255), 0, 255);
                            rgba[at * 4 + 2] = (byte)Mathf.Clamp(Mathf.RoundToInt(col.b * inv * 255), 0, 255);
                            rgba[at * 4 + 3] = (byte)Mathf.Clamp(Mathf.RoundToInt(cover * 255), 0, 255);
                        }
                    }
                }
            }
        }

        private static Vector2 Pix(Vector2 uv, Vector2 scale, Vector2 offset, int w, int h)
        { Vector2 t = Vector2.Scale(uv, scale) + offset; return new Vector2(t.x * w, t.y * h); }
        private static int Mod(int v, int n) { int r = v % n; return r < 0 ? r + n : r; }

        // ---- Starter patterns (gold on transparent, seamless left to right) ----

        // By Claude (0.50.22): + the 16 built-in patterns designed with the user (TexturePaintBuiltInDesigns.cs).
        internal static readonly string[] StarterNames = { "Scroll", "Greek key", "Dots", "Zigzag", "Rope",
            "Scallops", "Lace", "Seigaiha waves", "Running wave", "Chain", "Hearts", "Stars", "Diamonds",
            "Laurel", "Sakura", "Lacing", "Checker", "Ric-rac", "Pearls", "Braid", "Picot", "Lace hearts border" };

        internal static PatternTile Starter(int which)
        {
            if (which == 21) return PatternTile.Decode(BundledArtwork.ReadPng("lace_hearts_border"));
            if (which >= 5) return BuiltInPatterns.Tile(which - 5);
            const int W = 256, H = 64;
            var lines = new List<Vector2[]>(); var dots = new List<Vector3>(); float thick = 5f;
            if (which == 0)
            {
                var wave = new Vector2[65];
                for (int i = 0; i <= 64; i++) { float x = i * 4f; wave[i] = new Vector2(x, 32 + 15 * Mathf.Sin(x / W * Mathf.PI * 4)); }
                lines.Add(wave);
                dots.Add(new Vector3(32, 32 + 15, 5)); dots.Add(new Vector3(96, 32 - 15, 5)); dots.Add(new Vector3(160, 32 + 15, 5)); dots.Add(new Vector3(224, 32 - 15, 5));
                dots.Add(new Vector3(0, 32, 3)); dots.Add(new Vector3(64, 32, 3)); dots.Add(new Vector3(128, 32, 3)); dots.Add(new Vector3(192, 32, 3)); dots.Add(new Vector3(256, 32, 3));
            }
            else if (which == 1)
            {
                for (int k = 0; k < 2; k++)
                {
                    float o = k * 128;
                    lines.Add(new[] { new Vector2(o, 10), new Vector2(o + 20, 10), new Vector2(o + 20, 54), new Vector2(o + 100, 54), new Vector2(o + 100, 22), new Vector2(o + 48, 22), new Vector2(o + 48, 40), new Vector2(o + 74, 40) });
                    lines.Add(new[] { new Vector2(o + 100, 10), new Vector2(o + 128, 10) });
                }
            }
            else if (which == 2)
            {
                for (int k = 0; k <= 4; k++) dots.Add(new Vector3(k * 64, 32, 11));
                for (int k = 0; k < 4; k++) dots.Add(new Vector3(32 + k * 64, 32, 6));
            }
            else if (which == 3)
            {
                var zig = new Vector2[9];
                for (int i = 0; i <= 8; i++) zig[i] = new Vector2(i * 32, (i & 1) == 0 ? 50 : 14);
                lines.Add(zig);
            }
            else
            {
                thick = 7f;
                for (int k = -2; k < 14; k++) lines.Add(new[] { new Vector2(k * 21.333f, 54), new Vector2(k * 21.333f + 30, 10) });
            }
            var rgba = new byte[W * H * 4];
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    float best = float.MaxValue;
                    for (int copy = -1; copy <= 1; copy++) // seamless: the neighbouring repeats draw here too
                    {
                        var at = new Vector2(x + .5f - copy * W, y + .5f);
                        foreach (var line in lines)
                            for (int i = 0; i + 1 < line.Length; i++) best = Mathf.Min(best, SegmentDistance(at, line[i], line[i + 1]) - thick * .5f);
                        foreach (var dot in dots) best = Mathf.Min(best, (at - new Vector2(dot.x, dot.y)).magnitude - dot.z);
                    }
                    float alpha = Mathf.Clamp01(.5f - best);
                    int o = (y * W + x) * 4;
                    rgba[o] = 231; rgba[o + 1] = 195; rgba[o + 2] = 90; rgba[o + 3] = (byte)Mathf.RoundToInt(alpha * 255);
                }
            return new PatternTile(W, H, rgba);
        }

        private static float SegmentDistance(Vector2 p, Vector2 a, Vector2 b)
        {
            Vector2 ab = b - a; float l = ab.sqrMagnitude;
            float t = l > 1e-9f ? Mathf.Clamp01(Vector2.Dot(p - a, ab) / l) : 0;
            return (a + ab * t - p).magnitude;
        }
    }
}
