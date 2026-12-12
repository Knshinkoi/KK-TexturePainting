using System;

namespace ClothingFitPreview
{
    // By Claude (0.50.213): the Grid bake's pattern. Coordinates are in cells: one cell is the
    // spacing of the grid (a square's side, a hexagon's flat-to-flat width, a triangle's side, a
    // brick's height; bricks are two cells wide). Plain arithmetic only, so it can be tested
    // outside the game and run on any thread.
    internal static class TextureGridBake
    {
        internal const int Square = 0, Hexagon = 1, Triangle = 2, Brick = 3;
        // By Claude (0.50.243): Square with only one family of lines (stripes; Angle turns them).
        internal const int VerticalLines = 4, HorizontalLines = 5;
        internal const int Lines = 0, Cells = 1, Checker = 2;
        private const double Half3 = 0.86602540378443865; // sqrt(3) / 2

        // Distance from the point to the nearest grid line, in cells, and whether the
        // point's cell is one of the filled cells of Checker.
        internal static float EdgeDistance(int shape, double x, double y, out bool marked)
        {
            switch (shape)
            {
                case Hexagon:
                {
                    // Pointed-top hexagons around the lattice (1,0), (1/2, sqrt3/2).
                    double r = y / Half3, q = x - r * .5, s = -q - r;
                    double rq = Math.Round(q), rr = Math.Round(r), rs = Math.Round(s);
                    double dq = Math.Abs(rq - q), dr = Math.Abs(rr - r), ds = Math.Abs(rs - s);
                    if (dq > dr && dq > ds) rq = -rr - rs; else if (dr > ds) rr = -rq - rs;
                    double dx = x - (rq + rr * .5), dy = y - rr * Half3;
                    double m = Math.Max(Math.Abs(dx), Math.Max(Math.Abs(.5 * dx + Half3 * dy), Math.Abs(-.5 * dx + Half3 * dy)));
                    // One hexagon in three, so no two filled hexagons touch.
                    marked = (((long)(rq - rr)) % 3 + 3) % 3 == 0;
                    return (float)Math.Max(0, .5 - m);
                }
                case Triangle:
                {
                    // Three families of lines, 60 degrees apart, meeting at every lattice point.
                    double p0 = y / Half3, p1 = (Half3 * x - .5 * y) / Half3, p2 = (-Half3 * x - .5 * y) / Half3;
                    double f0 = Math.Floor(p0), f1 = Math.Floor(p1), f2 = Math.Floor(p2);
                    double d = Math.Min(Near(p0 - f0), Math.Min(Near(p1 - f1), Near(p2 - f2))) * Half3;
                    marked = (((long)(f0 + f1 + f2)) & 1) == 0; // pointing up or down
                    return (float)d;
                }
                case Brick:
                {
                    // Rows one cell high; every other row shifted by half a brick.
                    double row = Math.Floor(y);
                    double bx = (x - ((((long)row) & 1) != 0 ? 1 : 0)) * .5, column = Math.Floor(bx);
                    double d = Math.Min(Near(bx - column) * 2, Near(y - row));
                    marked = (((long)(column + row)) & 1) == 0;
                    return (float)d;
                }
                case VerticalLines:
                {
                    double fx = Math.Floor(x);
                    marked = (((long)fx) & 1) == 0;
                    return (float)Near(x - fx);
                }
                case HorizontalLines:
                {
                    double fy = Math.Floor(y);
                    marked = (((long)fy) & 1) == 0;
                    return (float)Near(y - fy);
                }
                default:
                {
                    double fx = Math.Floor(x), fy = Math.Floor(y);
                    marked = (((long)(fx + fy)) & 1) == 0;
                    return (float)Math.Min(Near(x - fx), Near(y - fy));
                }
            }
        }

        private static double Near(double fraction) { return Math.Min(fraction, 1 - fraction); }

        // How much of a texel is ink. The texel is `footprint` cells across (its size on the
        // fabric, widened by Softness), so thin lines fade instead of breaking up.
        // halfWidth: half the line width (Lines) or half the gap between cells, in cells.
        internal static float Ink(int shape, int draw, double x, double y, float halfWidth, float footprint)
        {
            bool marked;
            float d = EdgeDistance(shape, x, y, out marked);
            float half = Math.Max(1e-4f, footprint) * .5f, low = d - half, high = d + half;
            if (draw == Lines)
                return Clamp01((Math.Min(high, halfWidth) - Math.Max(low, -halfWidth)) / (2 * half));
            if (draw == Checker && !marked) return 0;
            return Clamp01((high - Math.Max(low, halfWidth)) / (2 * half));
        }

        private static float Clamp01(float value) { return value < 0 ? 0 : value > 1 ? 1 : value; }

        // Two steps that repeat the grid exactly (Checker's colors included).
        internal static void Periods(int shape, int draw, out double ax, out double ay, out double bx, out double by)
        {
            bool checker = draw == Checker;
            switch (shape)
            {
                case Hexagon:
                    if (checker) { ax = 1.5; ay = Half3; bx = 1.5; by = -Half3; }
                    else { ax = 1; ay = 0; bx = .5; by = Half3; }
                    return;
                case Triangle: ax = 1; ay = 0; bx = .5; by = Half3; return;
                case Brick:
                    if (checker) { ax = 4; ay = 0; bx = 0; by = 2; }
                    else { ax = 2; ay = 0; bx = 1; by = 1; }
                    return;
                default:
                    if (checker) { ax = 2; ay = 0; bx = 1; by = 1; }
                    else { ax = 1; ay = 0; bx = 0; by = 1; }
                    return;
            }
        }

        // The repeat closest to (x, y), never zero, so a grid wrapped around a garment
        // meets itself exactly at the back.
        internal static void SnapToRepeat(int shape, int draw, double x, double y, out double sx, out double sy)
        {
            double ax, ay, bx, by;
            Periods(shape, draw, out ax, out ay, out bx, out by);
            double det = ax * by - ay * bx;
            double a = (x * by - y * bx) / det, b = (ax * y - ay * x) / det;
            double ra = Math.Round(a), rb = Math.Round(b);
            if (ra == 0 && rb == 0)
            {
                if (Math.Abs(a) >= Math.Abs(b)) ra = a < 0 ? -1 : 1;
                else rb = b < 0 ? -1 : 1;
            }
            sx = ra * ax + rb * bx; sy = ra * ay + rb * by;
        }
    }
}
