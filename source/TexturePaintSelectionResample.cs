using System;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.235): fair conversion of a pixel selection between textures of different
    // sizes or UV mappings, and the reverse step that writes one texture's own edits back into
    // the master selection of its mesh (TexturePaintSelectionMaster.cs).
    //
    // Selections are on/off per pixel (0 or 255). A pixel of the destination is selected when
    // more than half of the area it covers is selected in the source. The write-back is built so
    // that converting the master back to the texture that was edited gives that texture's
    // pixels again, which keeps a selection from drifting when textures are switched.
    internal static class SelectionResample
    {
        internal const int MaxSide = 4096;
        private const int MaxSamplesPerSide = 8;
        private const long MaxSamples = 192L * 1024 * 1024;

        // The pixel of a "to" grid that holds the centre of pixel i of a "from" grid.
        internal static int Land(int i, int from, int to)
        {
            return (int)(((2L * i + 1) * to) / (2L * from));
        }

        internal static int Address(int pixel, int size, bool repeat)
        {
            if (!repeat) return Math.Max(0, Math.Min(size - 1, pixel));
            int wrapped = pixel % size;
            return wrapped < 0 ? wrapped + size : wrapped;
        }

        // 0 or 255 for every pixel; null when nothing is selected.
        internal static byte[] Normalized(byte[] mask)
        {
            if (mask == null) return null;
            byte[] result = null;
            for (int i = 0; i < mask.Length; i++)
                if (mask[i] != 0)
                {
                    if (result == null) result = new byte[mask.Length];
                    result[i] = 255;
                }
            return result;
        }

        internal static bool SameSelection(byte[] a, byte[] b)
        {
            if (a == b) return true;
            int length = a != null ? a.Length : b.Length;
            if (a != null && b != null && a.Length != b.Length) return false;
            for (int i = 0; i < length; i++)
                if ((a == null || a[i] == 0) != (b == null || b[i] == 0)) return false;
            return true;
        }

        internal static bool Any(byte[] mask)
        {
            if (mask == null) return false;
            for (int i = 0; i < mask.Length; i++) if (mask[i] != 0) return true;
            return false;
        }

        // Nearest-pixel resize. Going to a finer grid this loses nothing: converting the result
        // back to the old grid with DeriveSameGrid gives the old pixels again.
        internal static byte[] Regrid(byte[] mask, int width, int height, int newWidth, int newHeight)
        {
            if (mask == null) return null;
            var result = new byte[newWidth * newHeight];
            var column = new int[newWidth];
            for (int x = 0; x < newWidth; x++) column[x] = Land(x, newWidth, width);
            for (int y = 0; y < newHeight; y++)
            {
                int from = Land(y, newHeight, height) * width, to = y * newWidth;
                for (int x = 0; x < newWidth; x++) result[to + x] = mask[from + column[x]] != 0 ? (byte)255 : (byte)0;
            }
            return result;
        }

        // For each pixel of a "to" grid, the run of "from" pixels whose centres land in it. A pixel
        // that no centre lands in (the "to" grid is finer there) uses the "from" pixel it sits in.
        private static void Ranges(int from, int to, int[] start, int[] end)
        {
            for (int j = 0; j < to; j++) start[j] = -1;
            for (int i = 0; i < from; i++)
            {
                int j = Land(i, from, to);
                if (start[j] < 0) start[j] = i;
                end[j] = i + 1;
            }
            for (int j = 0; j < to; j++)
                if (start[j] < 0) { start[j] = Land(j, to, from); end[j] = start[j] + 1; }
        }

        // Both textures use the same UVs: pixels correspond by position only.
        internal static byte[] DeriveSameGrid(byte[] master, int masterWidth, int masterHeight, int width, int height)
        {
            var result = new byte[width * height];
            if (master == null) return result;
            int[] xs = new int[width], xe = new int[width], ys = new int[height], ye = new int[height];
            Ranges(masterWidth, width, xs, xe);
            Ranges(masterHeight, height, ys, ye);
            var columns = new int[masterWidth];
            for (int y = 0; y < height; y++)
            {
                Array.Clear(columns, 0, masterWidth);
                for (int my = ys[y]; my < ye[y]; my++)
                {
                    int row = my * masterWidth;
                    for (int mx = 0; mx < masterWidth; mx++) if (master[row + mx] != 0) columns[mx]++;
                }
                int rows = ye[y] - ys[y], to = y * width;
                for (int x = 0; x < width; x++)
                {
                    int selected = 0;
                    for (int mx = xs[x]; mx < xe[x]; mx++) selected += columns[mx];
                    if (2L * selected > (long)rows * (xe[x] - xs[x])) result[to + x] = 255;
                }
            }
            return result;
        }

        // Writes the view's value into the master pixels of each view pixel where the view differs
        // from "shown" (what the master showed there before the edits). Needs a master at least as
        // fine as the view on both axes, so every view pixel owns at least one master pixel.
        internal static int PushSameGrid(byte[] master, int masterWidth, int masterHeight,
            byte[] view, byte[] shown, int width, int height)
        {
            if (masterWidth < width || masterHeight < height) throw new ArgumentException("The master selection is coarser than the texture.");
            var column = new int[masterWidth];
            for (int x = 0; x < masterWidth; x++) column[x] = Land(x, masterWidth, width);
            int written = 0;
            for (int y = 0; y < masterHeight; y++)
            {
                int from = Land(y, masterHeight, height) * width, row = y * masterWidth;
                for (int x = 0; x < masterWidth; x++)
                {
                    int p = from + column[x];
                    byte want = view == null || view[p] == 0 ? (byte)0 : (byte)255;
                    byte before = shown == null || shown[p] == 0 ? (byte)0 : (byte)255;
                    if (want == before || master[row + x] == want) continue;
                    master[row + x] = want;
                    written++;
                }
            }
            return written;
        }

        // The textures use different UVs (tiling, offset, or islands moved since the master was
        // made). Each view pixel is sampled through the triangles that cover it. Within one
        // triangle a pixel is selected when more than half of its samples inside that triangle are.
        // A pixel shared by repeats or overlapping islands keeps the strictest answer, so painting
        // it never spills outside the selection; a triangle that only touches the pixel's corner
        // does not outvote the one that holds most of it. "covered" marks the pixels any triangle
        // reaches. Returns null when the work would be too large.
        internal static byte[] DeriveMapped(byte[] master, int masterWidth, int masterHeight, Vector2[] masterUv, bool masterRepeat,
            Vector2[] viewUv, bool viewRepeat, int[] triangles, int width, int height, uint[] covered)
        {
            var result = new byte[width * height];
            var strong = new uint[covered.Length];
            long work = 0;
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                int ia = triangles[t], ib = triangles[t + 1], ic = triangles[t + 2];
                double ax = (double)viewUv[ia].x * width, ay = (double)viewUv[ia].y * height;
                double bx = (double)viewUv[ib].x * width - ax, by = (double)viewUv[ib].y * height - ay;
                double cx = (double)viewUv[ic].x * width - ax, cy = (double)viewUv[ic].y * height - ay;
                double det = bx * cy - by * cx;
                if (!(Math.Abs(det) >= 1e-12)) continue;
                double inverse = 1.0 / det;
                double sx = (double)masterUv[ia].x * masterWidth, sy = (double)masterUv[ia].y * masterHeight;
                double sbx = (double)masterUv[ib].x * masterWidth - sx, sby = (double)masterUv[ib].y * masterHeight - sy;
                double scx = (double)masterUv[ic].x * masterWidth - sx, scy = (double)masterUv[ic].y * masterHeight - sy;

                // How many master pixels one view pixel spans: enough samples to see each of them.
                double vx = cy * inverse, vy = -cx * inverse, wx = -by * inverse, wy = bx * inverse;
                double alongX = Math.Sqrt(Square(vx * sbx + wx * scx) + Square(vx * sby + wx * scy));
                double alongY = Math.Sqrt(Square(vy * sbx + wy * scx) + Square(vy * sby + wy * scy));
                double reach = Math.Max(alongX, alongY);
                int n = double.IsNaN(reach) || reach <= 2 ? 2 : reach >= MaxSamplesPerSide ? MaxSamplesPerSide : (int)Math.Ceiling(reach);
                int samples = n * n;

                int minX = (int)Math.Floor(ax + Math.Min(0, Math.Min(bx, cx)));
                int maxX = (int)Math.Floor(ax + Math.Max(0, Math.Max(bx, cx)));
                int minY = (int)Math.Floor(ay + Math.Min(0, Math.Min(by, cy)));
                int maxY = (int)Math.Floor(ay + Math.Max(0, Math.Max(by, cy)));
                if (minX > maxX || minY > maxY) continue;
                work += (long)(maxX - minX + 1) * (maxY - minY + 1) * samples;
                if (work > MaxSamples) return null;

                for (int y = minY; y <= maxY; y++)
                {
                    int row = Address(y, height, viewRepeat) * width;
                    for (int x = minX; x <= maxX; x++)
                    {
                        int inside = 0, selected = 0;
                        for (int j = 0; j < n; j++)
                        {
                            double dy = y + (j + 0.5) / n - ay;
                            for (int i = 0; i < n; i++)
                            {
                                double dx = x + (i + 0.5) / n - ax;
                                double v = (dx * cy - dy * cx) * inverse;
                                double w = (bx * dy - by * dx) * inverse;
                                if (v < -1e-9 || w < -1e-9 || v + w > 1 + 1e-9) continue;
                                inside++;
                                int mx = Address((int)Math.Floor(sx + v * sbx + w * scx), masterWidth, masterRepeat);
                                int my = Address((int)Math.Floor(sy + v * sby + w * scy), masterHeight, masterRepeat);
                                if (master != null && master[my * masterWidth + mx] != 0) selected++;
                            }
                        }
                        if (inside == 0) continue;
                        byte value = 2 * selected > inside ? (byte)255 : (byte)0;
                        bool firm = 2 * inside >= samples;
                        int at = row + Address(x, width, viewRepeat);
                        uint bit = 1u << (at & 31);
                        int word = at >> 5;
                        if ((covered[word] & bit) == 0)
                        {
                            covered[word] |= bit;
                            if (firm) strong[word] |= bit;
                            result[at] = value;
                        }
                        else if ((strong[word] & bit) == 0)
                        {
                            if (firm) { strong[word] |= bit; result[at] = value; }
                            else if (value < result[at]) result[at] = value;
                        }
                        else if (firm && value < result[at]) result[at] = value;
                    }
                }
            }
            return result;
        }

        private static double Square(double value) { return value * value; }

        // The write-back for different UVs: each master pixel whose centre lies on the mesh takes
        // the value of the view pixel it lands in, when that view pixel was edited ("view" differs
        // from "shown"). Returns -1 when the work would be too large.
        internal static int PushMapped(byte[] master, int masterWidth, int masterHeight, Vector2[] masterUv, bool masterRepeat,
            byte[] view, byte[] shown, Vector2[] viewUv, bool viewRepeat, int[] triangles, int width, int height)
        {
            int written = 0;
            long work = 0;
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                int ia = triangles[t], ib = triangles[t + 1], ic = triangles[t + 2];
                double ax = (double)masterUv[ia].x * masterWidth, ay = (double)masterUv[ia].y * masterHeight;
                double bx = (double)masterUv[ib].x * masterWidth - ax, by = (double)masterUv[ib].y * masterHeight - ay;
                double cx = (double)masterUv[ic].x * masterWidth - ax, cy = (double)masterUv[ic].y * masterHeight - ay;
                double det = bx * cy - by * cx;
                if (!(Math.Abs(det) >= 1e-12)) continue;
                double inverse = 1.0 / det;
                double lx = (double)viewUv[ia].x * width, ly = (double)viewUv[ia].y * height;
                double lbx = (double)viewUv[ib].x * width - lx, lby = (double)viewUv[ib].y * height - ly;
                double lcx = (double)viewUv[ic].x * width - lx, lcy = (double)viewUv[ic].y * height - ly;

                int minX = (int)Math.Ceiling(ax + Math.Min(0, Math.Min(bx, cx)) - 0.5);
                int maxX = (int)Math.Floor(ax + Math.Max(0, Math.Max(bx, cx)) - 0.5);
                int minY = (int)Math.Ceiling(ay + Math.Min(0, Math.Min(by, cy)) - 0.5);
                int maxY = (int)Math.Floor(ay + Math.Max(0, Math.Max(by, cy)) - 0.5);
                if (minX > maxX || minY > maxY) continue;
                work += (long)(maxX - minX + 1) * (maxY - minY + 1);
                if (work > MaxSamples) return -1;

                for (int y = minY; y <= maxY; y++)
                {
                    // A clamped master has one pixel for everything beyond its edge; leave those alone.
                    if (!masterRepeat && (y < 0 || y >= masterHeight)) continue;
                    int row = Address(y, masterHeight, masterRepeat) * masterWidth;
                    double dy = y + 0.5 - ay;
                    for (int x = minX; x <= maxX; x++)
                    {
                        if (!masterRepeat && (x < 0 || x >= masterWidth)) continue;
                        double dx = x + 0.5 - ax;
                        double v = (dx * cy - dy * cx) * inverse;
                        double w = (bx * dy - by * dx) * inverse;
                        if (v < -1e-9 || w < -1e-9 || v + w > 1 + 1e-9) continue;
                        int px = Address((int)Math.Floor(lx + v * lbx + w * lcx), width, viewRepeat);
                        int py = Address((int)Math.Floor(ly + v * lby + w * lcy), height, viewRepeat);
                        int p = py * width + px;
                        byte want = view == null || view[p] == 0 ? (byte)0 : (byte)255;
                        byte before = shown == null || shown[p] == 0 ? (byte)0 : (byte)255;
                        if (want == before) continue;
                        int at = row + Address(x, masterWidth, masterRepeat);
                        if (master[at] == want) continue;
                        master[at] = want;
                        written++;
                    }
                }
            }
            return written;
        }

        // True when the selected pixels of "derived" equal those of "view" wherever "covered" is set
        // (everywhere when covered is null).
        internal static bool MatchesView(byte[] derived, byte[] view, uint[] covered)
        {
            int length = derived.Length;
            for (int i = 0; i < length; i++)
            {
                if (covered != null && (covered[i >> 5] & (1u << (i & 31))) == 0) continue;
                if ((derived[i] != 0) != (view != null && view[i] != 0)) return false;
            }
            return true;
        }
    }
}
