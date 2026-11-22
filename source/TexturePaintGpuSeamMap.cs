using System;
using System.Collections.Generic;

namespace ClothingFitPreview
{
    internal static partial class TexturePaintGpuSeams
    {
        // By Claude (0.44.2): most gutter pixels a padding map may hold (about 20 MB while it is built).
        private const int MostGutterPixels = 800000;

        internal static uint[] Map(bool[] primary, bool[] blocked, int width, int height, bool repeat)
        { return Map(primary, blocked, width, height, repeat, 2); }

        // Each empty pixel within 'radius' (a square window, as the original 2 px map) of the
        // painted UV area takes the colour of its nearest painted pixel. By Claude (0.44.2):
        // only edge pixels of the painted area are visited (an inner pixel is never the nearest:
        // its neighbour toward the gutter pixel is closer), so wide padding stays fast. Returns
        // null when the map would exceed MostGutterPixels; the caller then tries a smaller width.
        internal static uint[] Map(bool[] primary, bool[] blocked, int width, int height, bool repeat, int radius)
        { int[] source = null; ushort[] distance = null; return Map(primary, blocked, width, height, repeat, radius, ref source, ref distance); }

        // By Claude (0.48.2): the best source of each gutter pixel lives in a flat array (one int per texel,
        // reused by the caller's narrower retries) instead of a growing Dictionary,
        // which made about 80-110 MB of garbage per build on a 2048 texture. Same pixels, same sources
        // (same visiting order and tie rule); the pairs come out sorted by gutter pixel.
        internal static uint[] Map(bool[] primary, bool[] blocked, int width, int height, bool repeat, int radius, ref int[] source, ref ushort[] distanceOf)
        {
            return MapWithSeamPriority(primary, blocked, width, height, repeat, radius, ref source, ref distanceOf, null);
        }

        private static uint[] MapWithSeamPriority(bool[] primary, bool[] blocked, int width, int height, bool repeat, int radius,
            ref int[] source, ref ushort[] distanceOf, bool[] targetFootprint)
        {
            radius = Math.Max(1, Math.Min(16, radius));
            int count = primary.Length, filled = 0;
            // On a texture wider and taller than the window the offset to a source is unique, so its
            // distance is worked out from the two positions; tiny textures keep a distance array.
            bool stored = width <= 2 * radius || height <= 2 * radius;
            if (source == null || source.Length != count) source = new int[count];
            if (stored && (distanceOf == null || distanceOf.Length != count)) distanceOf = new ushort[count];
            for (int i = 0; i < count; i++) source[i] = -1;
            for (int s = 0; s < primary.Length; s++)
            {
                if (!primary[s]) continue;
                int sx = s % width, sy = s / width;
                bool edge = false;
                for (int y = -1; y <= 1 && !edge; y++) for (int x = -1; x <= 1; x++)
                {
                    if (x == 0 && y == 0) continue;
                    int n = Neighbor(sx + x, sy + y, width, height, repeat);
                    if (n >= 0 && !primary[n]) { edge = true; break; }
                }
                if (!edge) continue;
                for (int y = -radius; y <= radius; y++) for (int x = -radius; x <= radius; x++)
                {
                    if (x == 0 && y == 0) continue;
                    int d = Neighbor(sx + x, sy + y, width, height, repeat);
                    if (d < 0 || primary[d] || blocked[d]) continue;
                    if (targetFootprint != null && targetFootprint[d] && !targetFootprint[s]) continue;
                    int distance = x * x + y * y;
                    if (source[d] >= 0) { if ((stored ? distanceOf[d] : Offset(d, source[d], width, height)) <= distance) continue; }
                    else if (++filled > MostGutterPixels) return null;
                    source[d] = s; if (stored) distanceOf[d] = (ushort)distance;
                }
            }
            var pairs = new uint[filled * 2]; int p = 0;
            for (int d = 0; d < count; d++) if (source[d] >= 0) { pairs[p++] = (uint)d; pairs[p++] = (uint)source[d]; }
            return pairs;
        }

        // Squared distance between two pixels, the short way round a repeating texture.
        private static int Offset(int a, int b, int width, int height)
        {
            int dx = a % width - b % width, dy = a / width - b / width;
            if (dx > width / 2) dx -= width; else if (dx < -width / 2) dx += width;
            if (dy > height / 2) dy -= height; else if (dy < -height / 2) dy += height;
            return dx * dx + dy * dy;
        }
    }
}
