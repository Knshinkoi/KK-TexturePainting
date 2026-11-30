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
        {
            int[] nearest = null;
            return MapWithSeamPriority(primary, blocked, width, height, repeat, radius, ref nearest, null);
        }

        // A winning displacement fits in two six-bit fields at the maximum radius (16).
        // Keep its squared distance with it to avoid dividing pixel indices inside the search.
        private static uint[] MapWithSeamPriority(bool[] primary, bool[] blocked, int width, int height, bool repeat, int radius,
            ref int[] nearest, bool[] targetFootprint)
        {
            radius = Math.Max(1, Math.Min(16, radius));
            int count = primary.Length, filled = 0;
            if (nearest == null || nearest.Length != count) nearest = new int[count];
            else Array.Clear(nearest, 0, count);
            for (int s = 0; s < primary.Length; s++)
            {
                if (!primary[s]) continue;
                int sx = s % width, sy = s / width;
                bool interior = sx > 0 && sx + 1 < width && sy > 0 && sy + 1 < height;
                if (interior)
                {
                    if (primary[s - width - 1] && primary[s - width] && primary[s - width + 1] &&
                        primary[s - 1] && primary[s + 1] &&
                        primary[s + width - 1] && primary[s + width] && primary[s + width + 1]) continue;
                }
                else
                {
                    bool edge = false;
                    for (int y = -1; y <= 1 && !edge; y++) for (int x = -1; x <= 1; x++)
                    {
                        int n = Neighbor(sx + x, sy + y, width, height, repeat);
                        if (n >= 0 && !primary[n]) { edge = true; break; }
                    }
                    if (!edge) continue;
                }
                bool direct = sx >= radius && sy >= radius && sx + radius < width && sy + radius < height;
                for (int y = -radius; y <= radius; y++) for (int x = -radius; x <= radius; x++)
                {
                    int d = direct ? s + y * width + x : Neighbor(sx + x, sy + y, width, height, repeat);
                    if (d < 0 || primary[d] || blocked[d]) continue;
                    if (targetFootprint != null && targetFootprint[d] && !targetFootprint[s]) continue;
                    int distance = x * x + y * y;
                    int previous = nearest[d];
                    if (previous != 0 && (previous >> 12) <= distance) continue;
                    if (previous == 0 && ++filled > MostGutterPixels) return null;
                    nearest[d] = (distance << 12) | ((y + 16) << 6) | (x + 16);
                }
            }
            var pairs = new uint[filled * 2];
            int p = 0;
            for (int d = 0; d < count; d++)
            {
                int entry = nearest[d];
                if (entry == 0) continue;
                int sx = d % width - ((entry & 63) - 16);
                int sy = d / width - (((entry >> 6) & 63) - 16);
                pairs[p++] = (uint)d;
                pairs[p++] = (uint)Neighbor(sx, sy, width, height, repeat);
            }
            return pairs;
        }
    }
}
