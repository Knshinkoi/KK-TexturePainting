using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // Bottom-up straight RGBA. Points are in artwork space (texel centers at
    // x+.5, y+.5). Keep X unwrapped along a drag and fold only at the raster.
    internal static class BorderArtwork
    {
        private static float Unit(float value)
        {
            return value < 0 ? 0 : value > 1 ? 1 : value;
        }

        private static int Column(int x, int w)
        {
            int r = x % w;
            return r < 0 ? r + w : r;
        }

        private static byte Channel(float value)
        {
            return (byte)(Unit(value) * 255f + .5f);
        }

        // Keep maximum coverage across curve segments, repeats and symmetry
        // axes. Only scan the affected spans when compositing and clearing.
        [ThreadStatic] private static Mask mask;

        private sealed class Mask
        {
            private byte[] coverage;
            private int[] left, right;
            private int width, height, bottom, top;
            private bool wrap, mirrorX, mirrorY, erase;
            private byte red, green, blue;
            private float opacity;

            internal void Begin(int w, int h, Color ink, float strength, bool rub,
                bool repeat, bool flipX, bool flipY)
            {
                if (coverage == null || coverage.Length < w * h) coverage = new byte[w * h];
                if (left == null || left.Length < h)
                {
                    left = new int[h];
                    right = new int[h];
                }
                width = w;
                height = bottom = h;
                top = -1;
                wrap = repeat;
                mirrorX = flipX;
                mirrorY = flipY;
                erase = rub;
                red = Channel(ink.r);
                green = Channel(ink.g);
                blue = Channel(ink.b);
                opacity = 255f * Unit(strength) * (rub ? 1 : Unit(ink.a));
            }

            private void Mark(int x, int y, int amount)
            {
                if (amount == 0) return;
                if (x < 0 || x >= width) x = Column(x, width);
                if (mirrorX && x >= width / 2) x = width - 1 - x;
                if (mirrorY && y >= height / 2) y = height - 1 - y;
                int p = y * width + x;
                if (coverage[p] >= amount) return;
                coverage[p] = (byte)amount;
                if (right[y] == 0) left[y] = x;
                if (x < left[y]) left[y] = x;
                if (x >= right[y]) right[y] = x + 1;
                if (y < bottom) bottom = y;
                if (y > top) top = y;
            }

            private void Blend(byte[] dst, byte[] source, int i, int amount)
            {
                int keep = source[i + 3] * (255 - amount);
                if (erase)
                {
                    dst[i + 3] = (byte)((keep + 127) / 255);
                    return;
                }
                int add = amount * 255;
                int total = add + keep;
                if (keep == 0)
                {
                    dst[i] = red;
                    dst[i + 1] = green;
                    dst[i + 2] = blue;
                }
                else
                {
                    dst[i] = (byte)((red * add + source[i] * keep + total / 2) / total);
                    dst[i + 1] = (byte)((green * add + source[i + 1] * keep + total / 2) / total);
                    dst[i + 2] = (byte)((blue * add + source[i + 2] * keep + total / 2) / total);
                }
                dst[i + 3] = (byte)((total + 127) / 255);
            }

            internal void Apply(byte[] dst, byte[] original = null, byte[] peak = null)
            {
                byte[] source = original ?? dst;
                for (int y = bottom; y <= top; y++)
                {
                    int my = mirrorY ? height - 1 - y : y;
                    for (int x = left[y]; x < right[y]; x++)
                    {
                        int p = y * width + x;
                        int amount = coverage[p];
                        if (amount == 0) continue;
                        coverage[p] = 0;
                        // Mouse events overlap at their caps. Only update pixels
                        // whose coverage increased, against the pre-drag artwork.
                        // Reflections share the peak but have their own base colors.
                        if (peak != null)
                        {
                            if (amount <= peak[p]) continue;
                            peak[p] = (byte)amount;
                        }
                        int mx = mirrorX ? width - 1 - x : x;
                        Blend(dst, source, p * 4, amount);
                        if (mx != x) Blend(dst, source, (y * width + mx) * 4, amount);
                        if (my == y) continue;
                        Blend(dst, source, (my * width + x) * 4, amount);
                        if (mx != x) Blend(dst, source, (my * width + mx) * 4, amount);
                    }
                    right[y] = 0;
                }
            }

            // At a shallow turn, almost the entire end cap is already covered by
            // the next segment. The difference of the two unit tangents bounds
            // the overhang still needed to cover the outside of the bend.
            private static float Overhang(Vector2 a, Vector2 b, Vector2 c)
            {
                float x = b.x - a.x, y = b.y - a.y, u = c.x - b.x, v = c.y - b.y;
                float lengths = (float)Math.Sqrt((x*x + y*y) * (u*u + v*v));
                if (lengths == 0) return 1;
                float dot = (x*u + y*v) / lengths;
                return Math.Min(1, (float)Math.Sqrt(Math.Max(0, 2 - 2*dot)) + .001f);
            }

            private Vector2[] path;
            internal Vector2[] Path(int count)
            {
                if (path == null || path.Length < count) path = new Vector2[count + 32];
                return path;
            }

            internal void Trace(int count, bool closed, float size, float softness)
            {
                float start = closed ? Overhang(path[count-1], path[0], path[1]) : 1;
                for (int i = 0; i < (closed ? count : count - 1); i++)
                {
                    Vector2 a = path[i], b = path[(i+1) % count];
                    float end = !closed && i+2 == count ? 1 : Overhang(a, b, path[(i+2) % count]);
                    Segment(a, b, size, softness, start, end);
                    start = end;
                }
            }

            internal void Segment(Vector2 a, Vector2 b, float size, float softness,
                float start = 1, float end = 1)
            {
                float radius = Math.Max(.5f, size * .5f);
                float outer = radius + .5f, inner = Math.Max(0, radius * (1 - Unit(softness)) - .5f);
                float dx = b.x - a.x, dy = b.y - a.y, length2 = dx * dx + dy * dy;
                float inv = length2 > 0 ? 1 / length2 : 0;
                int y0 = Math.Max(0, (int)Math.Floor(Math.Min(a.y, b.y) - outer));
                int y1 = Math.Min(height, (int)Math.Ceiling(Math.Max(a.y, b.y) + outer));
                bool trim = length2 > 0 && (start < 1 || end < 1);
                float length = (float)Math.Sqrt(length2);
                float nx = trim ? dx / length : 0, ny = trim ? dy / length : 0;
                if (trim)
                {
                    float ya = a.y - ny * outer * start, yb = b.y + ny * outer * end;
                    y0 = Math.Max(y0, (int)Math.Floor(Math.Min(ya, yb) - Math.Abs(nx) * outer));
                    y1 = Math.Min(y1, (int)Math.Ceiling(Math.Max(ya, yb) + Math.Abs(nx) * outer));
                }
                for (int y = y0; y < y1; y++)
                {
                    // Restrict each scanline to the band within reach of the pen.
                    float py = y + .5f - a.y;
                    float xA = dy == 0 ? a.x : a.x + dx * Unit((py - outer) / dy);
                    float xB = dy == 0 ? b.x : a.x + dx * Unit((py + outer) / dy);
                    int x0 = (int)Math.Floor(Math.Min(xA, xB) - outer);
                    int x1 = (int)Math.Ceiling(Math.Max(xA, xB) + outer);
                    if (Math.Abs(nx) > .0001f)
                    {
                        float xa = a.x - (outer * start + py * ny) / nx;
                        float xb = a.x + (length + outer * end - py * ny) / nx;
                        x0 = Math.Max(x0, (int)Math.Floor(Math.Min(xa, xb)));
                        x1 = Math.Min(x1, (int)Math.Ceiling(Math.Max(xa, xb)));
                    }
                    if (!wrap) { x0 = Math.Max(0, x0); x1 = Math.Min(width, x1); }
                    for (int x = x0; x < x1; x++)
                    {
                        float px = x + .5f - a.x;
                        float t = Unit((px * dx + py * dy) * inv);
                        float u = px - t * dx, v = py - t * dy;
                        float d2 = u * u + v * v;
                        if (d2 >= outer * outer) continue;
                        float fade = d2 <= inner * inner ? 1 : (outer - (float)Math.Sqrt(d2)) / (outer - inner);
                        if (softness > 0) fade = fade * fade * (3 - 2 * fade);
                        Mark(x, y, (int)(opacity * fade + .5f));
                    }
                }
            }

            internal void Solid(Vector2 a, Vector2 b, bool oval, float size, float softness)
            {
                float cx = (a.x + b.x) * .5f, cy = (a.y + b.y) * .5f;
                float rx = Math.Max(.5f, Math.Abs(a.x - b.x) * .5f);
                float ry = Math.Max(.5f, Math.Abs(a.y - b.y) * .5f);
                float feather = Math.Min(size * .5f * Unit(softness), Math.Min(rx, ry) - .5f);
                float ix = 1 / (rx * rx), iy = 1 / (ry * ry);
                float inner = Math.Max(0, 1 - (feather + .5f) / Math.Min(rx, ry));
                int y0 = Math.Max(0, (int)Math.Floor(cy - ry));
                int y1 = Math.Min(height, (int)Math.Ceiling(cy + ry));
                for (int y = y0; y < y1; y++)
                {
                    float py = Math.Abs(y + .5f - cy);
                    float span = rx;
                    if (oval)
                    {
                        float v = Math.Max(0, py - .5f) / ry;
                        span *= (float)Math.Sqrt(Math.Max(0, 1 - v * v));
                    }
                    int x0 = (int)Math.Floor(cx - span), x1 = (int)Math.Ceiling(cx + span);
                    if (!wrap) { x0 = Math.Max(0, x0); x1 = Math.Min(width, x1); }
                    float yy = py * py * iy;
                    for (int x = x0; x < x1; x++)
                    {
                        float px = Math.Abs(x + .5f - cx);
                        float fade;
                        if (!oval)
                        {
                            fade = Unit((rx + .5f - px) / (feather + 1)) * Unit((ry + .5f - py) / (feather + 1));
                        }
                        else
                        {
                            float xx = px * px * ix, q = xx + yy;
                            // Near the edge, divide the implicit ellipse equation
                            // by its gradient to measure the fade in pixels.
                            if (q <= inner * inner) fade = 1;
                            else
                            {
                                float distance = (1 - q) * .5f / (float)Math.Sqrt(xx * ix + yy * iy);
                                fade = Unit((distance + .5f) / (feather + 1));
                            }
                        }
                        if (feather > 0) fade = fade * fade * (3 - 2 * fade);
                        Mark(x, y, (int)(opacity * fade + .5f));
                    }
                }
            }

            private bool Match(byte[] dst, int p, int source)
            {
                if (coverage[p] != 0) return false;
                int i = p * 4;
                return dst[i + 3] == dst[source + 3] && (dst[source + 3] == 0 ||
                    (dst[i] == dst[source] && dst[i + 1] == dst[source + 1] && dst[i + 2] == dst[source + 2]));
            }

            // Four-connected scanline flood. Hidden RGB does not split a transparent area.
            internal void Flood(byte[] dst, int x, int y, Stack<int> seeds)
            {
                int amount = (int)(opacity + .5f);
                if (amount == 0) return;
                int source = (y * width + x) * 4;
                seeds.Push(source / 4);
                while (seeds.Count != 0)
                {
                    int p = seeds.Pop();
                    if (!Match(dst, p, source)) continue;
                    int row = p / width, start = row * width, end = start + width;
                    while (p > start && Match(dst, p - 1, source)) p--;
                    if (wrap && p == start && Match(dst, end - 1, source)) seeds.Push(end - 1);
                    bool below = false, above = false;
                    for (; p < end && Match(dst, p, source); p++)
                    {
                        Mark(p - start, row, amount);
                        bool down = row > 0 && Match(dst, p - width, source);
                        bool up = row + 1 < height && Match(dst, p + width, source);
                        if (!below && down) seeds.Push(p - width);
                        if (!above && up) seeds.Push(p + width);
                        below = down;
                        above = up;
                    }
                    if (wrap && p == end && Match(dst, start, source)) seeds.Push(start);
                }
            }
        }

        // One reusable byte per texel, reset only at mouse-down.
        internal static byte[] BeginStroke(byte[] peak, int w, int h)
        {
            if (peak == null || peak.Length < w * h) return new byte[w * h];
            Array.Clear(peak, 0, w * h);
            return peak;
        }

        internal static void Stroke(byte[] dst, int w, int h, Vector2 a, Vector2 b, Color ink,
            float size, float strength, float softness, bool erase, bool wrap, bool mirrorX, bool mirrorY)
        {
            Stroke(dst, w, h, a, b, ink, size, strength, softness, erase, wrap, mirrorX, mirrorY, null, null);
        }

        internal static void Stroke(byte[] dst, int w, int h, Vector2 a, Vector2 b, Color ink,
            float size, float strength, float softness, bool erase, bool wrap, bool mirrorX, bool mirrorY,
            byte[] original, byte[] peak)
        {
            if (mask == null) mask = new Mask();
            mask.Begin(w, h, ink, strength, erase, wrap, mirrorX, mirrorY);
            mask.Segment(a, b, size, softness);
            mask.Apply(dst, original, peak);
        }

        internal static void Shape(byte[] dst, int w, int h, Vector2 a, Vector2 b, Vector2 control,
            int kind, Color ink, float size, float strength, float softness, bool filled, bool wrap,
            bool mirrorX, bool mirrorY)
        {
            if (mask == null) mask = new Mask();
            mask.Begin(w, h, ink, strength, false, wrap, mirrorX, mirrorY);
            if (kind == 2) mask.Segment(a, b, size, softness);
            else if (kind == 3)
            {
                // A quadratic's deviation from each chord scales as 1 / steps^2.
                double dx = a.x - 2 * control.x + b.x, dy = a.y - 2 * control.y + b.y;
                int steps = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(2 * Math.Sqrt(dx * dx + dy * dy))));
                Vector2[] path = mask.Path(steps + 1);
                path[0] = a;
                for (int i = 1; i <= steps; i++)
                {
                    float t = (float)i / steps, u = 1 - t;
                    path[i] = new Vector2(u*u*a.x + 2*u*t*control.x + t*t*b.x,
                        u*u*a.y + 2*u*t*control.y + t*t*b.y);
                }
                mask.Trace(steps + 1, false, size, softness);
            }
            else if (filled && (kind == 4 || kind == 5)) mask.Solid(a, b, kind == 5, size, softness);
            else if (kind == 4)
            {
                Vector2 c = new Vector2(a.x, b.y), d = new Vector2(b.x, a.y);
                mask.Segment(a, c, size, softness);
                mask.Segment(c, b, size, softness);
                mask.Segment(b, d, size, softness);
                mask.Segment(d, a, size, softness);
            }
            else if (kind == 5)
            {
                float cx = (a.x + b.x) * .5f, cy = (a.y + b.y) * .5f;
                float rx = Math.Abs(a.x - b.x) * .5f, ry = Math.Abs(a.y - b.y) * .5f;
                int steps = 4 * Math.Max(2, (int)Math.Ceiling(.5 * Math.PI * Math.Sqrt(Math.Max(rx, ry))));
                Vector2[] path = mask.Path(steps);
                for (int i = 0; i < steps; i++)
                {
                    double angle = 2 * Math.PI * i / steps;
                    path[i] = new Vector2(cx + rx * (float)Math.Cos(angle), cy + ry * (float)Math.Sin(angle));
                }
                mask.Trace(steps, true, size, softness);
            }
            mask.Apply(dst);
        }

        internal static void Fill(byte[] dst, int w, int h, Vector2 at, Color ink, float strength,
            bool wrap, bool mirrorX, bool mirrorY)
        {
            int x = (int)Math.Floor(at.x), y = (int)Math.Floor(at.y);
            if (wrap) x = Column(x, w);
            if (x < 0 || y < 0 || x >= w || y >= h) return;
            if (mask == null) mask = new Mask();
            // Mirror the seeds, so each connected area respects its own boundaries.
            mask.Begin(w, h, ink, strength, false, wrap, false, false);
            var seeds = new Stack<int>();
            mask.Flood(dst, x, y, seeds);
            if (mirrorX) mask.Flood(dst, w - 1 - x, y, seeds);
            if (mirrorY) mask.Flood(dst, x, h - 1 - y, seeds);
            if (mirrorX && mirrorY) mask.Flood(dst, w - 1 - x, h - 1 - y, seeds);
            mask.Apply(dst);
        }

        private struct Pixel
        {
            internal int Index;
            internal byte R, G, B, A;

            internal void Write(byte[] dst)
            {
                dst[Index] = R;
                dst[Index + 1] = G;
                dst[Index + 2] = B;
                dst[Index + 3] = A;
            }
        }

        // Interpolate premultiplied components, then return to straight alpha.
        private struct Sample
        {
            private double r, g, b, alpha;

            internal void Add(byte[] src, int i, double weight)
            {
                double wa = weight * src[i + 3];
                alpha += wa;
                r += wa * src[i];
                g += wa * src[i + 1];
                b += wa * src[i + 2];
            }

            internal Pixel Finish(int index, double weight)
            {
                Pixel result = new Pixel { Index = index, A = (byte)(alpha / weight + .5) };
                if (result.A == 0) return result;
                double scale = 1 / alpha;
                result.R = (byte)(r * scale + .5);
                result.G = (byte)(g * scale + .5);
                result.B = (byte)(b * scale + .5);
                return result;
            }
        }

        internal static byte[] Resize(byte[] src, int w, int h, int newW, int newH)
        {
            if (w == newW && h == newH) return (byte[])src.Clone();
            byte[] dst = new byte[checked(newW * newH * 4)];
            // A one-texel footprint gives bilinear enlargement. For reduction,
            // integrate the entire footprint so fine details keep their coverage.
            double sx = (double)w / newW, sy = (double)h / newH;
            double rx = Math.Max(1, sx) * .5, ry = Math.Max(1, sy) * .5;
            for (int y = 0; y < newH; y++)
            {
                double cy = (y + .5) * sy;
                double lo = Math.Max(0, cy - ry), hi = Math.Min(h, cy + ry);
                for (int x = 0; x < newW; x++)
                {
                    double cx = (x + .5) * sx;
                    double left = Math.Max(0, cx - rx), right = Math.Min(w, cx + rx);
                    Sample sample = new Sample();
                    for (int v = (int)lo; v < hi; v++)
                    {
                        double dy = Math.Min(v + 1, hi) - Math.Max(v, lo);
                        for (int u = (int)left; u < right; u++)
                        {
                            double dx = Math.Min(u + 1, right) - Math.Max(u, left);
                            sample.Add(src, (v * w + u) * 4, dx * dy);
                        }
                    }
                    sample.Finish((y * newW + x) * 4, (right - left) * (hi - lo)).Write(dst);
                }
            }
            return dst;
        }

        [ThreadStatic] private static Pixel[] changes;

        private static Pixel WarpPixel(byte[] src, int w, int h, int x, int y, float du,
            float dv, float smooth, bool wrap)
        {
            int p = (y * w + x) * 4;
            Sample sample = new Sample();
            if (smooth > 0)
            {
                int left = x > 0 ? x - 1 : wrap ? w - 1 : 0;
                int right = x + 1 < w ? x + 1 : wrap ? 0 : x;
                sample.Add(src, p, 1 - .5f * smooth);
                sample.Add(src, (y * w + left) * 4, .125f * smooth);
                sample.Add(src, (y * w + right) * 4, .125f * smooth);
                sample.Add(src, y == 0 ? p : p - w * 4, .125f * smooth);
                sample.Add(src, y + 1 == h ? p : p + w * 4, .125f * smooth);
            }
            else
            {
                float u = wrap ? x + du : Math.Max(0, Math.Min(w - 1, x + du));
                float v = Math.Max(0, Math.Min(h - 1, y + dv));
                int ix = (int)Math.Floor(u), iy = (int)v;
                float fx = u - ix, fy = v - iy;
                if (ix < 0 || ix >= w) ix = Column(ix, w);
                int jx = ix + 1 < w ? ix + 1 : wrap ? 0 : ix;
                int i = (iy * w + ix) * 4, j = (iy * w + jx) * 4;
                int stride = iy + 1 < h ? w * 4 : 0;
                sample.Add(src, i, (1 - fx) * (1 - fy));
                sample.Add(src, j, fx * (1 - fy));
                sample.Add(src, i + stride, (1 - fx) * fy);
                sample.Add(src, j + stride, fx * fy);
            }
            return sample.Finish(p, 1);
        }

        private struct Field
        {
            internal float X, Y, Weight, Peak;

            internal void Add(float dx, float dy, float invRadius2, float pushX, float pushY,
                int kind, int spin)
            {
                float weight = 1 - (dx * dx + dy * dy) * invRadius2;
                if (weight <= 0) return;
                weight *= weight;
                Weight += weight;
                if (weight > Peak) Peak = weight;
                if (kind == 0)
                {
                    X -= pushX * weight;
                    Y -= pushY * weight;
                }
                else if (kind == 1 || kind == 2)
                {
                    float scale = (kind == 1 ? -.22f : .22f) * weight;
                    X += dx * scale;
                    Y += dy * scale;
                }
                else if (kind == 3)
                {
                    double angle = spin * .22 * weight;
                    float c = (float)Math.Cos(angle) - 1, s = (float)Math.Sin(angle);
                    X += dx * c + dy * s;
                    Y += dy * c - dx * s;
                }
            }
        }

        private static float DistanceX(float dx, int w, bool wrap)
        {
            if (!wrap) return dx;
            if (dx > w * .5f) return dx - w;
            if (dx < -w * .5f) return dx + w;
            return dx;
        }

        private static void WarpStep(byte[] dst, int w, int h, float cx, float cy, float dx,
            float dy, int kind, float radius, float strength, bool wrap, bool mirrorX, bool mirrorY)
        {
            if (wrap) { cx %= w; if (cx < 0) cx += w; }
            int spin = 1;
            if (mirrorX && cx > w * .5f) { cx = w - cx; dx = -dx; spin = -spin; }
            if (mirrorY && cy > h * .5f) { cy = h - cy; dy = -dy; spin = -spin; }
            int y0 = Math.Max(0, (int)Math.Floor(cy - radius));
            int y1 = Math.Min(mirrorY ? (h + 1) / 2 : h, (int)Math.Ceiling(cy + radius));
            int x0 = (int)Math.Floor(cx - radius), x1 = (int)Math.Ceiling(cx + radius);
            if (wrap && !mirrorX) x1 = Math.Min(x1, x0 + w);
            else
            {
                x0 = Math.Max(0, x0);
                x1 = Math.Min(mirrorX ? (w + 1) / 2 : w, x1);
            }
            if (x1 <= x0 || y1 <= y0) return;
            int capacity = (x1 - x0) * (y1 - y0) * (mirrorX ? 2 : 1) * (mirrorY ? 2 : 1);
            if (changes == null || changes.Length < capacity) changes = new Pixel[capacity];
            int count = 0;
            float inv = 1 / (radius * radius);
            for (int y = y0; y < y1; y++)
            {
                float py = y + .5f - cy, ry = y + .5f + cy - h;
                for (int col = x0; col < x1; col++)
                {
                    int x = col < 0 || col >= w ? Column(col, w) : col;
                    float px = DistanceX(x + .5f - cx, w, wrap);
                    if ((px * px + py * py) * inv >= 1) continue;
                    Field field = new Field();
                    field.Add(px, py, inv, dx, dy, kind, spin);
                    if (mirrorY) field.Add(px, ry, inv, dx, -dy, kind, -spin);
                    if (mirrorX)
                    {
                        float rx = DistanceX(x + .5f + cx - w, w, wrap);
                        field.Add(rx, py, inv, -dx, dy, kind, -spin);
                        if (mirrorY) field.Add(rx, ry, inv, -dx, -dy, kind, spin);
                    }
                    // Average overlapping mirror displacements. Each reflected
                    // output samples its own source, even on asymmetric artwork.
                    float scale = strength * field.Peak / field.Weight;
                    float u = field.X * scale, v = field.Y * scale;
                    float smooth = kind == 4 ? strength * field.Peak : 0;
                    if (u == 0 && v == 0 && smooth == 0) continue;
                    int mx = mirrorX ? w - 1 - x : x, my = mirrorY ? h - 1 - y : y;
                    changes[count++] = WarpPixel(dst, w, h, x, y, u, v, smooth, wrap);
                    if (mx != x) changes[count++] = WarpPixel(dst, w, h, mx, y, -u, v, smooth, wrap);
                    if (my == y) continue;
                    changes[count++] = WarpPixel(dst, w, h, x, my, u, -v, smooth, wrap);
                    if (mx != x) changes[count++] = WarpPixel(dst, w, h, mx, my, -u, -v, smooth, wrap);
                }
            }
            // Defer writes until the entire footprint has sampled unchanged pixels.
            for (int i = 0; i < count; i++) changes[i].Write(dst);
        }

        internal static void Warp(byte[] dst, int w, int h, Vector2 a, Vector2 b, int kind,
            float size, float strength, bool wrap, bool mirrorX, bool mirrorY)
        {
            if (strength <= 0 || kind < 0 || kind > 4) return;
            float radius = Math.Max(1, size * .5f);
            float dx = b.x - a.x, dy = b.y - a.y;
            if (kind == 0 && dx == 0 && dy == 0) return;
            int steps = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(dx * dx + dy * dy) / (.45f * radius)));
            dx /= steps;
            dy /= steps;
            for (int i = 1; i <= steps; i++)
                WarpStep(dst, w, h, a.x + dx * i, a.y + dy * i, dx, dy, kind, radius,
                    Unit(strength), wrap, mirrorX, mirrorY);
        }
    }
}
