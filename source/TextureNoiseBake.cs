using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal static class TextureNoiseBake
    {
        internal enum Ink { Channels, ClothingMask, Overlay, Normal }

        internal struct Settings
        {
            internal int Seed, Channels, MaskSwatch;
            internal float Size, Stretch, Angle, Strength;
            internal Ink Kind;
            internal bool Linear, UseGrainColor;
            internal Color32 GrainColor;
        }

        private static float Corner(int x, int y, int seed)
        {
            unchecked
            {
                uint h = (uint)x * 0x9E3779B1u ^ (uint)y * 0x85EBCA77u ^ (uint)seed;
                h ^= h >> 16; h *= 0x7FEB352Du; h ^= h >> 15; h *= 0x846CA68Bu; h ^= h >> 16;
                return (h >> 8) * (2f / 16777215f) - 1f;
            }
        }

        // Smooth value noise and its two analytic derivatives use the same four samples.
        // Offsets place pixel centers between lattice points even at grain size one.
        private static float Grain(float x, float y, int seed, out float dx, out float dy)
        {
            int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y);
            float fx = x - ix, fy = y - iy;
            float u = fx * fx * (3 - 2 * fx), v = fy * fy * (3 - 2 * fy);
            float a = Corner(ix, iy, seed), b = Corner(ix + 1, iy, seed);
            float c = Corner(ix, iy + 1, seed), d = Corner(ix + 1, iy + 1, seed);
            float cross = d - b - c + a;
            dx = 6 * fx * (1 - fx) * (b - a + cross * v);
            dy = 6 * fy * (1 - fy) * (c - a + cross * u);
            return a + (b - a) * u + (c - a) * v + cross * u * v;
        }

        private static byte Byte(float v) { return (byte)Math.Max(0, Math.Min(255, (int)(v + .5f))); }

        internal static IEnumerable<int> Build(byte[] mask, int w, int h, byte[] below, Settings ink,
            Dictionary<int, byte[]> tiles, Action reserveTile)
        {
            if (w < 1 || h < 1 || w > 4096 || h > 4096 || mask == null || mask.Length != w*h ||
                below == null || below.Length != w*h*4) throw new ArgumentException("The noise coverage must match the destination texture.");
            if (ink.Strength <= 0) yield break;
            const int size = TexturePaintDocument.TileSize;
            int columns = (w + size - 1) / size;
            float theta = ink.Angle * (float)(Math.PI / 180);
            float cos = (float)Math.Cos(theta), sin = (float)Math.Sin(theta);
            float grain = Math.Max(1, ink.Size), stretch = Math.Max(1, ink.Stretch);
            float xx = cos / (grain * stretch), xy = sin / (grain * stretch);
            float yx = -sin / grain, yy = cos / grain;
            bool tinted = ink.UseGrainColor && (ink.Kind == Ink.Overlay || (ink.Kind == Ink.Channels && ink.Channels == 7));
            for (int y = 0; y < h; ++y)
            {
                int lastKey = -1; byte[] tile = null;
                for (int x = 0; x < w; ++x)
                {
                    int p = y * w + x, k = p * 4;
                    if (mask[p] == 0) continue;
                    float dx, dy;
                    float f = Grain(.371f + (x+.5f)*xx + (y+.5f)*xy, .729f + (x+.5f)*yx + (y+.5f)*yy, ink.Seed, out dx,out dy);
                    int bits = ink.Channels;
                    byte r, g, b, a, colorWeight, alphaWeight;
                    if (ink.Kind == Ink.Normal)
                    {
                        // Koikatu packs the tangent-space X and Y in alpha and green. Add
                        // slopes to the normal already there, just like the relief brush.
                        float amount = ink.Strength * mask[p] / 255f;
                        var normal = NormalPaintMath.AddSlope(below, k, -(dx*cos/stretch-dy*sin)*amount,
                            -(dx*sin/stretch+dy*cos)*amount, ink.Linear);
                        r = b = 0; g = normal.g; a = normal.a; bits = 10; colorWeight = alphaWeight = 255;
                    }
                    else
                    {
                        colorWeight = Byte(Math.Abs(f) * ink.Strength * mask[p]);
                        if (colorWeight == 0) continue;
                        alphaWeight = colorWeight;
                        r = g = b = a = f < 0 ? (byte)0 : (byte)255;
                        if (tinted)
                        {
                            r = ink.GrainColor.r;
                            g = ink.GrainColor.g;
                            b = ink.GrainColor.b;
                        }
                        if (ink.Kind == Ink.ClothingMask)
                        {
                            r = ink.MaskSwatch == 1 ? (byte)255 : (byte)0;
                            g = ink.MaskSwatch == 2 ? (byte)255 : (byte)0;
                            b = ink.MaskSwatch == 3 ? (byte)255 : (byte)0;
                            bits = 7;
                        }
                        else if (ink.Kind == Ink.Overlay)
                        {
                            // Straight-alpha "over", including on a completely blank overlay.
                            // The RGB of a transparent destination contributes no visible color.
                            bits = 15; a = 255;
                            float resultAlpha = colorWeight + below[k+3] * (1 - colorWeight/255f);
                            colorWeight = Byte(255f * colorWeight / resultAlpha);
                        }
                    }
                    int changed = bits;
                    if (r == below[k]) changed &= ~1;
                    if (g == below[k+1]) changed &= ~2;
                    if (b == below[k+2]) changed &= ~4;
                    if (a == below[k+3]) changed &= ~8;
                    if (changed == 0) continue;
                    int key = y / size * columns + x / size;
                    if (key != lastKey)
                    {
                        if (!tiles.TryGetValue(key, out tile))
                        {
                            if (reserveTile != null) reserveTile();
                            tiles.Add(key, tile = new byte[TexturePaintDocument.TileBytes]);
                        }
                        lastKey = key;
                    }
                    int i = ((y % size) * size + x % size) * 8;
                    if ((bits & 1) != 0) { tile[i] = r; tile[i+4] = colorWeight; }
                    if ((bits & 2) != 0) { tile[i+1] = g; tile[i+5] = colorWeight; }
                    if ((bits & 4) != 0) { tile[i+2] = b; tile[i+6] = colorWeight; }
                    if ((bits & 8) != 0) { tile[i+3] = a; tile[i+7] = alphaWeight; }
                }
                yield return 1;
            }
        }
    }
}
