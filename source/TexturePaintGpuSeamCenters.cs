using System;

namespace ClothingFitPreview
{
    internal static partial class TexturePaintGpuSeams
    {
        internal static void CoverCenters(bool[] coverage, int width, int height,
            float au, float av, float bu, float bv, float cu, float cv, bool repeat, ref long work)
        {
            CoverCentersOutside(coverage, width, height, au, av, bu, bv, cu, cv, repeat, null, ref work);
        }

        private static void CoverCentersOutside(bool[] coverage, int width, int height,
            float au, float av, float bu, float bv, float cu, float cv, bool repeat, bool[] exclude, ref long work)
        {
            if (coverage == null || coverage.Length != ValidateImage(width, height))
                throw new ArgumentException("Invalid UV coverage.");
            CheckCoordinates(au, av, bu, bv, cu, cv);
            // Donors are real texel centers the brush can paint. For a clamp
            // sampler the row raster clips these centers to the image bounds.
            // Coverage for protected UVs separately includes clamped edge taps.

            double ax = au * width, ay = av * height, bx = bu * width, by = bv * height, cx = cu * width, cy = cv * height;
            double determinant = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
            if (Math.Abs(determinant) < 1e-12) return;

            // Permit the same small shared-edge rounding error as the painter.
            const double tolerance = .00002;
            CoverRows(coverage, width, height,
                ax + tolerance * (2 * ax - bx - cx), ay + tolerance * (2 * ay - by - cy),
                bx + tolerance * (2 * bx - cx - ax), by + tolerance * (2 * by - cy - ay),
                cx + tolerance * (2 * cx - ax - bx), cy + tolerance * (2 * cy - ay - by), repeat, false, ref work, exclude);
        }
    }
}
