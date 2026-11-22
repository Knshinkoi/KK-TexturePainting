using System;

namespace ClothingFitPreview
{
    internal static class ClothingMaskUvBounds
    {
        // Compare in main-image UV space. A small displacement can be amplified by
        // a highly tiled or high-resolution mask, so it must be sub-pixel in both.
        internal static double OverhangLimit(int mainPixels, int maskPixels, float maskScale)
        {
            if (mainPixels < 1 || maskPixels < 1) return 0;
            return 1.0 / Math.Max(mainPixels, maskPixels * Math.Abs((double)maskScale));
        }

        internal static bool Inside(float uv, double limit)
        {
            if (uv >= 0 && uv <= 1) return true;
            return uv < 0 ? -uv < limit : (double)uv - 1 < limit;
        }
    }
}
