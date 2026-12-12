using System;
using UnityEngine;

namespace ClothingFitPreview
{
    // Positions measure from the lower left edge of the tile. Pixel centres are at half integers.
    internal struct BorderPlacement
    {
        internal float X, Y, W, H, Angle, Opacity;
        internal bool FlipX, FlipY, Locked;

        internal static BorderPlacement Fit(int srcW, int srcH, int canvasW, int canvasH, float scale)
        {
            float factor = scale * Math.Min((float)canvasW / srcW, (float)canvasH / srcH);
            return new BorderPlacement
            {
                X = canvasW * .5f, Y = canvasH * .5f,
                W = Math.Max(1f, srcW * factor), H = Math.Max(1f, srcH * factor),
                Opacity = 1f, Locked = true
            };
        }

        internal void SetSize(float width, float height, bool byHeight)
        {
            if (Locked && W > 0f && H > 0f)
            {
                float factor = byHeight ? height / H : width / W;
                factor = Math.Max(factor, 1f / Math.Min(W, H));
                W *= factor;
                H *= factor;
            }
            else
            {
                W = Math.Max(1f, width);
                H = Math.Max(1f, height);
            }
        }

        internal void Rotation(out float c, out float s)
        {
            double radians = Angle * (Math.PI / 180.0);
            c = (float)Math.Cos(radians);
            s = (float)Math.Sin(radians);
            // Exact quarter-turns keep the half-open pixel bounds on the correct side.
            if (Math.Abs(c) < 1e-7f) c = 0f;
            if (Math.Abs(s) < 1e-7f) s = 0f;
        }

        internal Vector2 Point(int u, int v)
        {
            float c, s;
            Rotation(out c, out s);
            float dx = u * W * .5f, dy = v * H * .5f;
            return new Vector2(X + c * dx + s * dy, Y - s * dx + c * dy);
        }

        internal BorderPlacement Drag(Vector2 delta, int u, int v)
        {
            BorderPlacement next = this;
            if (u == 0 && v == 0)
            {
                next.X += delta.x;
                next.Y += delta.y;
                return next;
            }

            float c, s;
            Rotation(out c, out s);
            float dw = u * (c * delta.x - s * delta.y);
            float dh = v * (s * delta.x + c * delta.y);
            if (Locked && u != 0 && v != 0)
            {
                // Project the mouse motion onto the diagonal through the fixed corner.
                float factor = 1f + (W * dw + H * dh) / (W * W + H * H);
                next.SetSize(W * factor, H * factor, false);
            }
            else next.SetSize(W + dw, H + dh, u == 0);

            float dx = u * (next.W - W) * .5f, dy = v * (next.H - H) * .5f;
            next.X += c * dx + s * dy;
            next.Y += -s * dx + c * dy;
            return next;
        }

        private static int WrapX(int x, int w)
        {
            x %= w;
            return x < 0 ? x + w : x;
        }

        internal static byte[] Cut(byte[] dest, int w, int h, int left, int bottom, int width, int height, bool wrap, bool erase)
        {
            byte[] result = new byte[checked(width * height * 4)];
            int first = wrap ? 0 : Math.Max(0, -left);
            int last = wrap ? width : Math.Min(width, w - left);
            if (last <= first) return result;
            int start = wrap ? WrapX(left, w) : left + first;
            int top = Math.Min(height, h - bottom);
            for (int y = Math.Max(0, -bottom); y < top; y++)
            {
                int row = (bottom + y) * w;
                int x = start;
                for (int col = first; col < last; x = 0)
                {
                    int count = Math.Min(last - col, w - x);
                    Buffer.BlockCopy(dest, (row + x) * 4, result, (y * width + col) * 4, count * 4);
                    col += count;
                }
                // Read the complete row first, even for a selection spanning several repeats.
                if (!erase) continue;
                int span = last - first, tail = Math.Min(span, w - start);
                Array.Clear(dest, (row + start) * 4, tail * 4);
                if (span > tail) Array.Clear(dest, row * 4, Math.Min(start, span - tail) * 4);
            }
            return result;
        }

        internal void Blit(byte[] dest, int w, int h, byte[] source, int srcW, int srcH, bool wrap)
        {
            if (W <= 0f || H <= 0f || Opacity <= 0f) return;
            float c, s;
            Rotation(out c, out s);
            float rx = (Math.Abs(c) * W + Math.Abs(s) * H) * .5f;
            float ry = (Math.Abs(s) * W + Math.Abs(c) * H) * .5f;
            float cx = wrap ? X % w : X;
            int left = (int)Math.Floor(cx - rx), right = (int)Math.Ceiling(cx + rx);
            if (!wrap) { left = Math.Max(0, left); right = Math.Min(w, right); }
            int bottom = Math.Max(0, (int)Math.Floor(Y - ry));
            int top = Math.Min(h, (int)Math.Ceiling(Y + ry));
            if (right <= left || top <= bottom) return;

            // Each worker owns full rows. Scan in unwrapped coordinates so rotated stamps
            // cross the seam without changing interpolation or the order of overlapping copies.
            int start = wrap ? WrapX(left, w) : left;
            BorderPlacement pose = this;
            Action<int> row = delegate(int i)
            {
                pose.BlitRow(dest, w, source, srcW, srcH, bottom + i, left, right, start, cx, c, s);
            };
            int rows = top - bottom;
            if ((long)rows * (right - left) >= 262144)
                BakeParallel.For(rows, BakeParallel.Strip(rows), row, null);
            else for (int i = 0; i < rows; i++) row(i);
        }

        private void BlitRow(byte[] dest, int w, byte[] source, int srcW, int srcH, int y,
            int left, int right, int start, float cx, float c, float s)
        {
            float hw = W * .5f, hh = H * .5f;
            float sx = (FlipX ? -srcW : srcW) / W, sy = (FlipY ? -srcH : srcH) / H;
            float ox = (srcW - 1) * .5f, oy = (srcH - 1) * .5f;
            float dy = y + .5f - Y, opacity = Math.Min(1f, Opacity);
            int row = y * w * 4, end = row + w * 4;
            for (int x = left, p = row + start * 4; x < right; x++, p += 4)
            {
                if (p == end) p = row;
                float dx = x + .5f - cx;
                float u = c * dx - s * dy, v = s * dx + c * dy;
                if (u < -hw || u >= hw || v < -hh || v >= hh) continue;
                float px = ox + u * sx, py = oy + v * sy;
                if (px < 0f) px = 0f;
                if (py < 0f) py = 0f;
                int ix = (int)px, iy = (int)py;
                int a = (iy * srcW + ix) * 4;
                float fx = px - ix, fy = py - iy;
                if (fx == 0f && fy == 0f && opacity == 1f)
                {
                    if (source[a + 3] == 0) continue;
                    if (source[a + 3] == 255 || dest[p + 3] == 0)
                    {
                        dest[p] = source[a]; dest[p + 1] = source[a + 1];
                        dest[p + 2] = source[a + 2]; dest[p + 3] = source[a + 3];
                        continue;
                    }
                }
                int b = ix + 1 < srcW ? a + 4 : a;
                int step = iy + 1 < srcH ? srcW * 4 : 0;
                int d = a + step, e = b + step;
                // Interpolate premultiplied colours and apply source-over before converting
                // back to straight RGBA. RGB stored under transparent pixels never bleeds in.
                float low = (1f - fy) * opacity, high = fy * opacity;
                float wa = (1f - fx) * low * source[a + 3], wb = fx * low * source[b + 3];
                float wd = (1f - fx) * high * source[d + 3], we = fx * high * source[e + 3];
                float alpha = wa + wb + wd + we;
                if (alpha <= 0f) continue;
                float back = dest[p + 3] * (1f - alpha * (1f / 255f));
                float total = alpha + back;
                if (total < .5f) continue;
                float inv = 1f / total;
                for (int k = 0; k < 3; k++)
                {
                    float color = wa * source[a + k] + wb * source[b + k] + wd * source[d + k] + we * source[e + k];
                    dest[p + k] = (byte)((color + back * dest[p + k]) * inv + .5f);
                }
                dest[p + 3] = (byte)(total + .5f);
            }
        }
    }
}
