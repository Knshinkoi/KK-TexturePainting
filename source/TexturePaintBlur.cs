using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.55): the Blur brush. It softens paint already on the active layer
    // where you brush, instead of adding new paint (Softness and Smooth brush edges only
    // shape new paint). Works in 3D (single-mesh and multi-mesh) and in 2D view, on the CPU.
    internal sealed partial class TexturePaintDocument
    {
        private float[] blurBuffer, blurScratch;

        // Each listed pixel moves toward the average of its neighbours within radius on
        // the stroke's layer, read from the snapshot taken at the start of this brush mark,
        // weighted by coverage per channel like Smear. Only pixels inside the mesh's texture
        // islands (mask; null = all) count as neighbours, so empty texture space does not
        // bleed in. Two passes of a box average per direction give a smooth, tent-like blur.
        internal void ApplyBlur(List<int> pixels, List<float> strengths, int radius, int channels, SmearSnapshot snapshot, uint[] mask)
        {
            if (stroke == null || snapshot == null || pixels == null || pixels.Count == 0 || (channels & 15) == 0 || radius < 1) return;
            TexturePaintLayer layer = Layers[stroke.Layer]; if (layer.Locked || !layer.Visible) return;
            int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
            foreach (int p in pixels)
            {
                int x = p % Width, y = p / Width;
                minX = Math.Min(minX, x); maxX = Math.Max(maxX, x); minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
            }
            // Two box passes of half the radius reach 2 * half pixels; the working area keeps
            // that whole margin, so every result is exact (also where bands meet).
            int reach = 2 * Math.Max(1, (radius + 1) / 2);
            int x0 = Math.Max(0, minX - reach), x1 = Math.Min(Width - 1, maxX + reach), bw = x1 - x0 + 1;
            // Large brush marks are worked in horizontal bands, so the working buffers stay
            // around 4 MB each (reused, not allocated per brush mark).
            int bandRows = Math.Max(1, BlurBufferFloats / (bw * BlurPlanes) - 2 * reach);
            for (int bandStart = minY; bandStart <= maxY; bandStart += bandRows)
                BlurBand(pixels, strengths, radius, reach, channels, snapshot, mask, layer, x0, bw, bandStart, Math.Min(maxY, bandStart + bandRows - 1));
        }

        private const int BlurPlanes = 9;            // weight, 4 coverages, 4 coverage-weighted values
        private const int BlurBufferFloats = 1 << 20; // per buffer, before a band needs more

        private void BlurBand(List<int> pixels, List<float> strengths, int radius, int reach, int channels, SmearSnapshot snapshot, uint[] mask,
            TexturePaintLayer layer, int x0, int bw, int bandStart, int bandEnd)
        {
            int y0 = Math.Max(0, bandStart - reach), y1 = Math.Min(Height - 1, bandEnd + reach), bh = y1 - y0 + 1, n = bw * bh;
            if (blurBuffer == null || blurBuffer.Length < n * BlurPlanes) { blurBuffer = new float[n * BlurPlanes]; blurScratch = new float[n * BlurPlanes]; }
            float[] data = blurBuffer;
            for (int y = 0; y < bh; y++)
            {
                int gy = y0 + y, lastKey = -1; byte[] tile = null;
                for (int x = 0; x < bw; x++)
                {
                    int gx = x0 + x, i = y * bw + x, pixel = gy * Width + gx;
                    bool inside = mask == null || (mask[pixel >> 5] & (1u << (pixel & 31))) != 0;
                    int key = gy / TileSize * columns + gx / TileSize;
                    if (key != lastKey) { lastKey = key; snapshot.Tiles.TryGetValue(key, out tile); }
                    data[i] = inside ? 1f : 0f;
                    int local = (gy % TileSize * TileSize + gx % TileSize) * 8;
                    for (int c = 0; c < 4; c++)
                    {
                        float coverage = 0, weighted = 0;
                        if (inside && tile != null) { coverage = tile[local + c + 4] / 255f; weighted = tile[local + c] / 255f * coverage; }
                        data[(1 + c) * n + i] = coverage; data[(5 + c) * n + i] = weighted;
                    }
                }
            }
            int half = Math.Max(1, (radius + 1) / 2);
            for (int pass = 0; pass < 2; pass++)
            {
                BlurBoxPass(data, blurScratch, bw, bh, n, BlurPlanes, half, true);
                BlurBoxPass(blurScratch, data, bw, bh, n, BlurPlanes, half, false);
            }
            byte[] values = smearValues;
            for (int k = 0; k < pixels.Count; k++)
            {
                int p = pixels[k], gx = p % Width, gy = p / Width;
                if (gy < bandStart || gy > bandEnd || !ColorAllowsPixel(gx, gy)) continue;
                int i = (gy - y0) * bw + (gx - x0);
                float weight = data[i]; if (weight <= 1e-6f) continue;
                float mix = Clamp(strengths[k]); if (mix <= 0) continue;
                int key = gy / TileSize * columns + gx / TileSize, local = (gy % TileSize * TileSize + gx % TileSize) * 8;
                byte[] old; snapshot.Tiles.TryGetValue(key, out old);
                bool changed = false;
                for (int c = 0; c < 4; c++)
                {
                    byte oldValue = old == null ? (byte)0 : old[local + c], oldCoverage = old == null ? (byte)0 : old[local + c + 4];
                    if ((channels & (1 << c)) == 0) { values[c] = oldValue; values[c + 4] = oldCoverage; continue; }
                    float coverage = data[(1 + c) * n + i] / weight, weighted = data[(5 + c) * n + i] / weight;
                    float value = coverage > .000001f ? weighted / coverage : 0;
                    float before = oldCoverage / 255f, beforeValue = oldValue / 255f;
                    float nextCoverage = before + (coverage - before) * mix;
                    float nextValue = nextCoverage > .000001f ? (beforeValue * before * (1 - mix) + value * coverage * mix) / nextCoverage : 0;
                    values[c] = Byte(nextValue); values[c + 4] = Byte(nextCoverage);
                    if (layer.LockTransparency) KeepShape(values, c, old, local); // By Claude (0.50.77)
                    if (values[c] != oldValue || values[c + 4] != oldCoverage) changed = true;
                }
                if (changed) CommitLayerValues(layer, key, local, old, values, gx, gy, "blurring");
            }
        }

        // One direction of a running-sum box over all planes. At the area's edges only the
        // part of the window inside is summed; dividing by the weight plane keeps averages right.
        private static void BlurBoxPass(float[] source, float[] target, int width, int height, int n, int planes, int half, bool horizontal)
        {
            int length = horizontal ? width : height, lines = horizontal ? height : width, step = horizontal ? 1 : width;
            for (int plane = 0; plane < planes; plane++)
                for (int line = 0; line < lines; line++)
                {
                    int start = plane * n + (horizontal ? line * width : line);
                    float sum = 0;
                    for (int j = 0; j <= Math.Min(half, length - 1); j++) sum += source[start + j * step];
                    for (int j = 0; j < length; j++)
                    {
                        target[start + j * step] = sum;
                        int add = j + half + 1, remove = j - half;
                        if (add < length) sum += source[start + add * step];
                        if (remove >= 0) sum -= source[start + remove * step];
                    }
                }
        }
    }

    internal sealed partial class TexturePaintSurface
    {
        // Pixels of one brush mark collected for Blur (filled by Stamp).
        private readonly List<int> blurPixels = new List<int>();
        private readonly List<float> blurStrengths = new List<float>();
        // Which texture pixels belong to this surface's faces (bit per pixel).
        private uint[] texelMask;
        private int texelMaskWidth, texelMaskHeight;
        private int[] texelMaskTriangles; private Vector2[] texelMaskUv;
        private Vector2 texelMaskScale, texelMaskOffset; private bool texelMaskRepeat;

        internal uint[] PaintedTexelMask(int width, int height)
        {
            if (texelMask != null && texelMaskWidth == width && texelMaskHeight == height && ReferenceEquals(texelMaskTriangles, Triangles) &&
                ReferenceEquals(texelMaskUv, UV) && texelMaskScale == Scale && texelMaskOffset == Offset && texelMaskRepeat == Repeat) return texelMask;
            var mask = new uint[((long)width * height + 31) / 32];
            for (int face = 0; face < Triangles.Length / 3; face++)
            {
                int t = face * 3; Vector2 a = Transform(UV[Triangles[t]]), b = Transform(UV[Triangles[t + 1]]), c = Transform(UV[Triangles[t + 2]]);
                float det = Cross(b - a, c - a); if (Mathf.Abs(det) < 1e-12f) continue;
                int x0 = Mathf.FloorToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x)) * width), x1 = Mathf.CeilToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x)) * width);
                int y0 = Mathf.FloorToInt(Mathf.Min(a.y, Mathf.Min(b.y, c.y)) * height), y1 = Mathf.CeilToInt(Mathf.Max(a.y, Mathf.Max(b.y, c.y)) * height);
                if (((long)x1 - x0 + 1) * ((long)y1 - y0 + 1) > 32000000) throw new InvalidOperationException("Reduce repeated texture tiling before blurring this area.");
                for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++)
                {
                    if (!Repeat && (x < 0 || y < 0 || x >= width || y >= height)) continue;
                    Vector2 p = new Vector2((x + .5f) / width, (y + .5f) / height);
                    float v = Cross(p - a, c - a) / det, w = Cross(b - a, p - a) / det;
                    if (v < -.00001f || w < -.00001f || v + w > 1.00001f) continue;
                    int pixel = Mod(y, height) * width + Mod(x, width);
                    mask[pixel >> 5] |= 1u << (pixel & 31);
                }
            }
            texelMask = mask; texelMaskWidth = width; texelMaskHeight = height; texelMaskTriangles = Triangles; texelMaskUv = UV;
            texelMaskScale = Scale; texelMaskOffset = Offset; texelMaskRepeat = Repeat;
            return mask;
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private float blurAmount = 3f;
        private int BlurRadius { get { return Mathf.Clamp(Mathf.RoundToInt(blurAmount), 1, 16); } }

        private void DrawBlurAmountSlider(UiTheme theme)
        {
            blurAmount = Mathf.Round(PaintSlider("Blur amount", blurAmount, 1, 16, " px",
                "How far each pixel blends with its neighbours, in texture pixels. Small values soften jagged edges and noise; large values make soft, wide transitions. Over the model, hold the middle mouse button and move up or down to change it while you paint (in 2D view, hold Left Shift too).", theme, false));
        }
    }
}
