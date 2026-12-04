using System;
using System.Collections.Generic;

namespace ClothingFitPreview
{
    // The clothing generator samples _ColorMask at output UV * mask scale +
    // mask offset. The output image is what the displayed material samples as
    // _MainTex. Applying the renderer's tiling/offset again here would move the
    // selection twice on a garment with non-default material settings.
    internal sealed class ClothingMaskReference
    {
        private readonly byte[] pixels;
        private readonly int width, height, sourceWidth;
        private readonly AxisTap[] columns, rows;
        private readonly bool identity, sampleAlpha;
        internal long SnapshotBytes { get { return pixels.LongLength; } }

        internal ClothingMaskReference(byte[] pixels, int sourceWidth, int sourceHeight, int width, int height,
            float scaleX, float scaleY, float offsetX, float offsetY, bool repeat, bool bilinear, bool sampleAlpha = false)
        {
            this.sampleAlpha = sampleAlpha;
            if (sourceWidth < 1 || sourceWidth > 4096 || sourceHeight < 1 || sourceHeight > 4096 ||
                width < 1 || width > 4096 || height < 1 || height > 4096 ||
                pixels == null || pixels.Length != sourceWidth * sourceHeight * 4)
                throw new ArgumentException("Invalid clothing Color mask or painting dimensions.");
            this.pixels = pixels; this.sourceWidth = sourceWidth; this.width = width; this.height = height;
            identity = width == sourceWidth && height == sourceHeight && scaleX == 1 && scaleY == 1 && offsetX == 0 && offsetY == 0;
            if (identity) return;
            columns = Axis(width, sourceWidth, scaleX, offsetX, repeat, bilinear);
            rows = Axis(height, sourceHeight, scaleY, offsetY, repeat, bilinear);
        }

        private struct AxisTap { internal int First, Second; internal float Mix; }
        private static AxisTap[] Axis(int count, int sourceCount, float scale, float offset, bool repeat, bool bilinear)
        {
            if (float.IsInfinity(scale) || float.IsNaN(scale) || float.IsInfinity(offset) || float.IsNaN(offset))
                throw new ArgumentException("This clothing Color mask has an invalid scale or offset.");
            var taps = new AxisTap[count];
            for (int i = 0; i < count; i++)
            {
                double uv = (i + .5) / count * scale + offset;
                uv = repeat ? uv - Math.Floor(uv) : Math.Max(0, Math.Min(1, uv));
                double point = uv * sourceCount - (bilinear ? .5 : 0);
                int lo = (int)Math.Floor(point);
                taps[i] = new AxisTap { First = Address(lo, sourceCount, repeat),
                    Second = Address(bilinear ? lo + 1 : lo, sourceCount, repeat),
                    Mix = bilinear ? (float)(point - lo) : 0 };
            }
            return taps;
        }

        private static int Address(int i, int count, bool repeat)
        { return repeat ? (i + count) % count : Math.Max(0, Math.Min(count - 1, i)); }

        // Only resample once per click. The regular selection code can reuse the
        // snapshot when changing tolerance or Connected area. No per-frame scan.
        internal IEnumerable<int> CopyInto(byte[] result)
        {
            if (result == null || result.Length != width * height * 4) throw new ArgumentException("Invalid destination image.");
            for (int y = 0; y < height; y++)
            {
                int dest = y * width * 4;
                if (identity) Buffer.BlockCopy(pixels, dest, result, dest, width * 4);
                else
                {
                    AxisTap v = rows[y];
                    int bottom = v.First * sourceWidth, top = v.Second * sourceWidth;
                    for (int x = 0; x < width; x++, dest += 4)
                    {
                        AxisTap u = columns[x];
                        int a = (bottom + u.First) * 4, b = (bottom + u.Second) * 4;
                        int c = (top + u.First) * 4, d = (top + u.Second) * 4;
                        for (int k = 0; k < (sampleAlpha ? 4 : 3); k++)
                        {
                            float low = pixels[a+k] + (pixels[b+k] - pixels[a+k]) * u.Mix;
                            float high = pixels[c+k] + (pixels[d+k] - pixels[c+k]) * u.Mix;
                            result[dest+k] = (byte)(low + (high - low) * v.Mix + .5f);
                        }
                        if (!sampleAlpha) result[dest+3] = 255;
                    }
                }
                if ((y & 3) == 3) yield return (y + 1) * width;
            }
        }
    }
}
