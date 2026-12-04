using System;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintDocument
    {
        private static bool HasUvBaseBit(byte[] coverage, int pixel)
        {
            return (coverage[pixel >> 3] & (1 << (pixel & 7))) != 0;
        }

        private static long UvCoverageHistoryBytes(Change change)
        {
            byte[] before = change.OldResolution.UvBaseCoverage;
            byte[] after = change.NewResolution.UvBaseCoverage;
            return (before == null ? 0L : before.LongLength) +
                (after == null || after == before ? 0L : after.LongLength);
        }

        internal bool ReplacementBaseDiffers(byte[] incoming)
        {
            for (int i = 0; i < Original.Length; ++i)
                if (incoming[i] != Original[i] && (UvBaseCoverage == null || !HasUvBaseBit(UvBaseCoverage, i / 4)))
                    return true;
            return false;
        }

        private byte[] PreserveUvBase(byte[] incoming)
        {
            if (UvBaseCoverage == null) return incoming;
            var result = (byte[])incoming.Clone();
            int count = Width * Height;
            for (int i = 0; i < count;)
            {
                if (!HasUvBaseBit(UvBaseCoverage, i)) { ++i; continue; }
                int start = i++;
                while (i < count && HasUvBaseBit(UvBaseCoverage, i)) ++i;
                Buffer.BlockCopy(Original, start * 4, result, start * 4, (i - start) * 4);
            }
            return result;
        }

        private byte[] ResizeUvBaseCoverage(int width, int height)
        {
            if (UvBaseCoverage == null || (Width == width && Height == height)) return UvBaseCoverage;
            var result = new byte[(width * height + 7) / 8];
            bool any = false;
            for (int y = 0; y < height; ++y)
            {
                int y0, y1;
                float fy;
                ResizeTaps(y, height, Height, out y0, out y1, out fy);
                for (int x = 0; x < width; ++x)
                {
                    int x0, x1;
                    float fx;
                    ResizeTaps(x, width, Width, out x0, out x1, out fx);
                    // Retain every texel whose bilinear result includes a moved base pixel.
                    if (!(HasUvBaseBit(UvBaseCoverage, y0 * Width + x0) ||
                          (fx > 0 && HasUvBaseBit(UvBaseCoverage, y0 * Width + x1)) ||
                          (fy > 0 && HasUvBaseBit(UvBaseCoverage, y1 * Width + x0)) ||
                          (fx > 0 && fy > 0 && HasUvBaseBit(UvBaseCoverage, y1 * Width + x1)))) continue;
                    int p = y * width + x;
                    result[p >> 3] |= (byte)(1 << (p & 7));
                    any = true;
                }
            }
            return any ? result : null;
        }
    }
}
