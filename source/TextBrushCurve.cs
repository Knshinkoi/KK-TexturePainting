using System;

namespace ClothingFitPreview
{
    // Bend an already shaped text mask. Windows retains responsibility for font,
    // spacing and multiline shaping; inverse sampling avoids holes in the arc.
    internal static class TextBrushCurve
    {
        internal static bool Bounds(byte[] pixels, int size, out int left, out int bottom, out int right, out int top)
        {
            left = bottom = size;
            right = top = -1;
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                    if (pixels[(y * size + x) * 4 + 3] != 0)
                    {
                        left = Math.Min(left, x);
                        right = Math.Max(right, x);
                        bottom = Math.Min(bottom, y);
                        top = Math.Max(top, y);
                    }
            return right >= left;
        }

        internal static byte[] Apply(byte[] source, int size, float degrees)
        {
            if (Math.Abs(degrees) < .01f)
                return source;
            int left, bottom, right, top;
            if (!Bounds(source, size, out left, out bottom, out right, out top))
                return source;
            double sign = Math.Sign(degrees), arc = Math.Min(360, Math.Abs(degrees)) * Math.PI / 180;
            double width = right - left + 3, height = top - bottom + 3;
            double cx = (left + right) * .5, cy = (bottom + top) * .5;
            // The inner line stays outside the circle's center. Extra lines form
            // concentric arcs instead of folding through or landing on each other.
            double radius = width / arc + height * .5;
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            for (int i = 0; i <= 256; i++)
                for (int edge = -1; edge <= 1; edge += 2)
                {
                    double angle = arc * (i / 256d - .5), r = radius + edge * height * .5;
                    double x = Math.Sin(angle) * r, y = sign * (Math.Cos(angle) * r - radius);
                    minX = Math.Min(minX, x);
                    maxX = Math.Max(maxX, x);
                    minY = Math.Min(minY, y);
                    maxY = Math.Max(maxY, y);
                }
            double margin = Math.Max(2, Math.Min(16, size / 16));
            double scale = Math.Min((size - 2 * margin) / (maxX - minX), (size - 2 * margin) / (maxY - minY));
            double midX = (minX + maxX) * .5, midY = (minY + maxY) * .5;
            var result = new byte[source.Length];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    double px = (x - (size - 1) * .5) / scale + midX;
                    double py = sign * ((y - (size - 1) * .5) / scale + midY) + radius;
                    double angle = Math.Atan2(sign * px, py);
                    if (Math.Abs(angle) > arc * .5)
                        continue;
                    double sx = cx + angle * width / (sign * arc);
                    double sy = cy + sign * (Math.Sqrt(px * px + py * py) - radius);
                    int ix = (int)Math.Floor(sx), iy = (int)Math.Floor(sy);
                    double fx = sx - ix, fy = sy - iy, alpha = 0;
                    for (int dy = 0; dy < 2; dy++)
                        for (int dx = 0; dx < 2; dx++)
                            if (ix + dx >= 0 && ix + dx < size && iy + dy >= 0 && iy + dy < size)
                                alpha += source[((iy + dy) * size + ix + dx) * 4 + 3] * (dx == 0 ? 1 - fx : fx) * (dy == 0 ? 1 - fy : fy);
                    result[(y * size + x) * 4 + 3] = (byte)Math.Max(0, Math.Min(255, Math.Round(alpha)));
                }
            return result;
        }
    }
}
