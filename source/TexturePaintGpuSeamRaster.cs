using System;

namespace ClothingFitPreview
{
    internal static partial class TexturePaintGpuSeams
    {
        private const long MaximumRasterWork = 64000000;
        private const double EdgeRounding = 1e-7;
        private static readonly bool[] CoveredRow = new bool[4096];

        private static int ValidateImage(int width, int height)
        {
            if (width < 1 || height < 1 || width > 4096 || height > 4096)
                throw new ArgumentException("Padding supports images up to 4096 pixels per side.");
            return checked(width * height);
        }

        private static int Neighbor(int x, int y, int width, int height, bool repeat)
        {
            if (repeat) return Modulo(y, height) * width + Modulo(x, width);
            return (uint)x < width && (uint)y < height ? y * width + x : -1;
        }

        private static int Modulo(int value, int size)
        { int result = value % size; return result < 0 ? result + size : result; }

        private static bool SupportedCoordinate(double value) { return Math.Abs(value) <= 4096; }

        // Protect the texels a UV triangle can sample with bilinear filtering.
        // This also traces the true support of collapsed lines or points.
        internal static void CoverTriangle(bool[] coverage, int width, int height,
            double ax, double ay, double bx, double by, double cx, double cy, bool repeat, ref long work)
        {
            if (coverage == null || coverage.Length != ValidateImage(width, height))
                throw new ArgumentException("Invalid UV coverage.");
            CheckCoordinates(ax, ay, bx, by, cx, cy);
            CoverRows(coverage, width, height, ax * width, ay * height, bx * width, by * height, cx * width, cy * height, repeat, true, ref work);
        }

        private static void CheckCoordinates(double ax, double ay, double bx, double by, double cx, double cy)
        {
            if (!SupportedCoordinate(ax) || !SupportedCoordinate(ay) || !SupportedCoordinate(bx) ||
                !SupportedCoordinate(by) || !SupportedCoordinate(cx) || !SupportedCoordinate(cy))
                throw new InvalidOperationException("UV coordinates are outside the supported padding range.");
        }

        private static int ClampTexel(int i, int size) { return Math.Max(0, Math.Min(size - 1, i)); }

        private static void CoverRows(bool[] coverage, int width, int height,
            double ax, double ay, double bx, double by, double cx, double cy, bool repeat, bool filtering, ref long work, bool[] exclude = null)
        {
            double lowY = Math.Min(ay, Math.Min(by, cy)) - .5;
            double highY = Math.Max(ay, Math.Max(by, cy)) - .5;
            int first = filtering ? (int)Math.Floor(lowY - EdgeRounding) : (int)Math.Ceiling(lowY - EdgeRounding);
            int last = filtering ? (int)Math.Ceiling(highY + EdgeRounding) : (int)Math.Floor(highY + EdgeRounding);
            if (!repeat)
            {
                if (filtering) { first = ClampTexel(first, height); last = ClampTexel(last, height); }
                else { first = Math.Max(0, first); last = Math.Min(height - 1, last); }
            }
            if (first > last) return;

            // Only actual rows and bulk copies count toward the limit. A long
            // diagonal line can have a huge box and still touch very few texels.
            ChargeRasterWork((long)(last - first + 1) * 16, ref work);
            for (int row = first; row <= last; row++)
            {
                double center = row + .5;
                double lower = center - (filtering ? 1 + EdgeRounding : 0);
                double upper = center + (filtering ? 1 + EdgeRounding : 0);
                if (filtering && !repeat)
                {
                    if (row == 0) lower = double.NegativeInfinity;
                    if (row == height - 1) upper = double.PositiveInfinity;
                }
                double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
                SendUvCoverage.IncludeEdgeInBand(ax, ay, bx, by, lower, upper, ref lo, ref hi);
                SendUvCoverage.IncludeEdgeInBand(bx, by, cx, cy, lower, upper, ref lo, ref hi);
                SendUvCoverage.IncludeEdgeInBand(cx, cy, ax, ay, lower, upper, ref lo, ref hi);
                if (lo > hi) continue;
                int left = filtering ? (int)Math.Floor(lo - .5 - EdgeRounding) : (int)Math.Ceiling(lo - .5 - EdgeRounding);
                int right = filtering ? (int)Math.Ceiling(hi - .5 + EdgeRounding) : (int)Math.Floor(hi - .5 + EdgeRounding);
                if (!repeat)
                {
                    if (filtering) { left = ClampTexel(left, width); right = ClampTexel(right, width); }
                    else { left = Math.Max(0, left); right = Math.Min(width - 1, right); }
                }
                if (left > right) continue;
                int length = Math.Min(width, right - left + 1);
                ChargeRasterWork((length + 7) / 8, ref work);
                int start = repeat ? Modulo(left, width) : left;
                int line = (repeat ? Modulo(row, height) : row) * width;
                int firstCopy = Math.Min(length, width - start);
                CoverSpan(coverage, line + start, firstCopy, exclude);
                if (firstCopy < length) CoverSpan(coverage, line, length - firstCopy, exclude);
            }
        }

        private static void CoverSpan(bool[] coverage, int start, int length, bool[] exclude)
        {
            if (exclude != null)
            {
                for (int i = start; i < start + length; i++) if (!exclude[i]) coverage[i] = true;
            }
            else if (length <= 8)
            {
                for (int i = start; i < start + length; i++) coverage[i] = true;
            }
            else Array.Copy(CoveredRow, 0, coverage, start, length);
        }

        private static void ChargeRasterWork(long additional, ref long work)
        {
            if (additional > MaximumRasterWork - work)
                throw new InvalidOperationException("UV coverage is too large for bounded export padding.");
            work += additional;
        }

        static TexturePaintGpuSeams()
        {
            for (int i = 0; i < CoveredRow.Length; i++) CoveredRow[i] = true;
        }
    }
}
