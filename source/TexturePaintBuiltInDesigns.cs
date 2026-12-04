using System;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.22): the built-in border patterns (16 more starters) and basic shape brushes (16),
    // designed with the user (work/clothing_fit_prototype/"design - built-in patterns and shapes - By
    // Claude"/design_assets.py) and drawn here from the same signed-distance pieces: negative inside,
    // anti-aliased over one pixel. Patterns: 256 x 64 gold repeats, seamless (the neighbouring repeats
    // draw too), y = 0 is the bottom (on the line). Shapes: 256 x 256 black masks (black paints).
    internal static class Sdf
    {
        internal static float Seg(float px, float py, float ax, float ay, float bx, float by, float thick)
        {
            float dx = bx - ax, dy = by - ay, l = dx * dx + dy * dy;
            float t = l > 1e-9f ? Mathf.Clamp01(((px - ax) * dx + (py - ay) * dy) / l) : 0;
            float ex = px - (ax + dx * t), ey = py - (ay + dy * t);
            return Mathf.Sqrt(ex * ex + ey * ey) - thick * .5f;
        }
        // Segments far from the point (by x) are skipped; the result is only exact near the line.
        internal static float Polyline(float px, float py, Vector2[] pts, float thick)
        {
            float best = 1e9f, reach = thick + 6f;
            for (int i = 0; i + 1 < pts.Length; i++)
            {
                Vector2 a = pts[i], b = pts[i + 1];
                if (px < Mathf.Min(a.x, b.x) - reach || px > Mathf.Max(a.x, b.x) + reach) continue;
                best = Mathf.Min(best, Seg(px, py, a.x, a.y, b.x, b.y, thick));
            }
            return best;
        }
        internal static float Disc(float px, float py, float cx, float cy, float r) { float dx = px - cx, dy = py - cy; return Mathf.Sqrt(dx * dx + dy * dy) - r; }
        internal static float Ring(float px, float py, float cx, float cy, float r, float thick) { return Mathf.Abs(Disc(px, py, cx, cy, r)) - thick * .5f; }
        internal static float Ellipse(float px, float py, float cx, float cy, float rx, float ry)
        {
            float x = (px - cx) / rx, y = (py - cy) / ry;
            return (Mathf.Sqrt(x * x + y * y) - 1) * Mathf.Min(rx, ry);
        }
        internal static float EllipseRing(float px, float py, float cx, float cy, float rx, float ry, float thick) { return Mathf.Abs(Ellipse(px, py, cx, cy, rx, ry)) - thick * .5f; }
        internal static float Polygon(float px, float py, Vector2[] pts)
        {
            float d = 1e9f; bool inside = false; int n = pts.Length;
            for (int i = 0; i < n; i++)
            {
                Vector2 a = pts[i], b = pts[(i + 1) % n];
                d = Mathf.Min(d, Seg(px, py, a.x, a.y, b.x, b.y, 0));
                if ((a.y > py) != (b.y > py) && px < (b.x - a.x) * (py - a.y) / (b.y - a.y + 1e-12f) + a.x) inside = !inside;
            }
            return inside ? -d : d;
        }
        internal static Vector2[] Star(float cx, float cy, float rOut, float rIn, int points, float turnDegrees)
        {
            var pts = new Vector2[points * 2];
            for (int i = 0; i < pts.Length; i++)
            {
                float ang = (turnDegrees + i * 180f / points) * Mathf.Deg2Rad, r = i % 2 == 0 ? rOut : rIn;
                pts[i] = new Vector2(cx + r * Mathf.Cos(ang), cy + r * Mathf.Sin(ang));
            }
            return pts;
        }
        internal static Vector2[] Offset(Vector2[] pts, float dx, float dy)
        {
            var moved = new Vector2[pts.Length];
            for (int i = 0; i < pts.Length; i++) moved[i] = new Vector2(pts[i].x + dx, pts[i].y + dy);
            return moved;
        }
        internal static float Smin(float a, float b, float r)
        {
            float h = Mathf.Clamp01(.5f + .5f * (b - a) / r);
            return b * (1 - h) + a * h - r * h * (1 - h);
        }

        // The user's heart: two round lobes set low and apart (soft shoulders), blended into each other
        // (a soft round dip), straight sides running tangent into the lobes, a sharp bottom tip.
        private static Vector2[] heartBody;
        internal static float Heart(float px, float py, float cx, float cy, float s)
        {
            const float lx = .29f, ly = .70f, lr = .33f;
            if (heartBody == null)
            {
                float dist = Mathf.Sqrt(lx * lx + ly * ly), ang = Mathf.Atan2(ly, lx) - Mathf.Asin(lr / dist), l = Mathf.Sqrt(dist * dist - lr * lr);
                float tx = l * Mathf.Cos(ang), ty = l * Mathf.Sin(ang);
                heartBody = new[] { new Vector2(0, 0), new Vector2(tx, ty), new Vector2(lx, ly), new Vector2(-lx, ly), new Vector2(-tx, ty) };
            }
            float S = 1.69f * s, k = S * .98f, tip = cy - .52f * S;
            float x = (px - cx) / k, y = (py - tip) / k;
            float lobes = Smin(Disc(x, y, lx, ly, lr), Disc(x, y, -lx, ly, lr), .05f);
            return Mathf.Min(lobes, Polygon(x, y, heartBody)) * k;
        }
    }

    internal static class BuiltInPatterns
    {
        internal static readonly string[] Names = { "Scallops", "Lace", "Seigaiha waves", "Running wave", "Chain", "Hearts", "Stars", "Diamonds",
            "Laurel", "Sakura", "Lacing", "Checker", "Ric-rac", "Pearls", "Braid", "Picot" };
        private const int W = 256, H = 64;
        private static Vector2[][] waveCurls, waveBacks;
        private static Vector2[] ricrac, braidA, braidB;
        private static Vector2[][] bigStars, smallStars, diamonds, checkers;

        private static void Prepare()
        {
            if (waveCurls != null) return;
            var curls = new Vector2[4][]; var backs = new Vector2[4][];
            for (int k = -1; k < 3; k++)
            {
                float o = 128 * k, cx = o + 64, cy = 34, R = 18;
                var pts = new Vector2[25 + 60];
                for (int i = 0; i < 25; i++)
                {
                    float t = i / 24f, ang = Mathf.PI + t * Mathf.PI / 2;
                    pts[i] = new Vector2(o + 64 + 64 * Mathf.Cos(ang), 12 + 40 * Mathf.Sin(t * Mathf.PI / 2));
                }
                for (int i = 1; i <= 60; i++)
                {
                    float s = i / 60f, th = Mathf.PI / 2 - s * 430f * Mathf.Deg2Rad, r = R * (1 - .72f * s);
                    pts[24 + i] = new Vector2(cx + r * Mathf.Cos(th), cy + r * Mathf.Sin(th));
                }
                curls[k + 1] = pts;
                var back = new Vector2[16];
                for (int i = 0; i < 16; i++) { float t = i / 15f; back[i] = new Vector2(cx + R + 46 * t, cy - 22 * Mathf.Sin(t * Mathf.PI / 2)); }
                backs[k + 1] = back;
            }
            ricrac = new Vector2[140]; braidA = new Vector2[140]; braidB = new Vector2[140];
            for (int i = 0; i < 140; i++)
            {
                float x = -10 + 276f * i / 139f, s = Mathf.Sin(x / 64 * 2 * Mathf.PI);
                ricrac[i] = new Vector2(x, 32 + 16 * s); braidA[i] = new Vector2(x, 32 + 14 * s); braidB[i] = new Vector2(x, 32 - 14 * s);
            }
            bigStars = new Vector2[4][]; smallStars = new Vector2[5][]; diamonds = new Vector2[4][];
            for (int k = 0; k < 4; k++)
            {
                bigStars[k] = Sdf.Star(32 + 64 * k, 31, 22, 9, 5, 90);
                float cx = 32 + 64 * k;
                diamonds[k] = new[] { new Vector2(cx, 52), new Vector2(cx + 20, 32), new Vector2(cx, 12), new Vector2(cx - 20, 32) };
            }
            for (int k = 0; k < 5; k++) smallStars[k] = Sdf.Star(64 * k, 33, 9, 4, 5, 90);
            var squares = new System.Collections.Generic.List<Vector2[]>();
            for (int k = 0; k < 9; k++) for (int row = 0; row < 2; row++)
                if ((k + row) % 2 == 0)
                {
                    float x0 = 32 * k, y0 = 4 + 28 * row;
                    squares.Add(new[] { new Vector2(x0 + 1, y0), new Vector2(x0 + 31, y0), new Vector2(x0 + 31, y0 + 28), new Vector2(x0 + 1, y0 + 28) });
                }
            checkers = squares.ToArray();
            waveBacks = backs; waveCurls = curls;
        }

        // Distance to pattern 'which' at (x, y) for one repeat (the caller adds the neighbours).
        internal static float Distance(int which, float x, float y)
        {
            float d = 1e9f;
            switch (which)
            {
                case 0: // Scallops
                    d = Mathf.Max(-y, y - 8);
                    for (int k = 0; k < 4; k++) d = Mathf.Min(d, Mathf.Max(Sdf.Disc(x, y, 32 + 64 * k, 8, 26), 8 - y));
                    return d;
                case 1: // Lace
                    d = Mathf.Max(-y, y - 7);
                    for (int k = 0; k < 4; k++)
                    {
                        float cx = 32 + 64 * k, cy = 7;
                        d = Mathf.Min(d, Mathf.Max(Sdf.Ring(x, y, cx, cy, 23, 4), cy - y));
                        d = Mathf.Min(d, Mathf.Max(Sdf.Ring(x, y, cx, cy, 13, 3), cy - y));
                        d = Mathf.Min(d, Sdf.Disc(x, y, cx, cy + 30, 3.2f));
                        for (int j = 0; j < 3; j++)
                        {
                            float ang = (35 + 55 * j) * Mathf.Deg2Rad;
                            d = Mathf.Min(d, Sdf.Ring(x, y, cx + 18 * Mathf.Cos(ang), cy + 18 * Mathf.Sin(ang), 2.4f, 1.6f));
                        }
                    }
                    return d;
                case 2: // Seigaiha waves
                    for (int k = 0; k < 5; k++)
                    {
                        float cx = 64 * k;
                        d = Mathf.Min(d, Mathf.Max(Mathf.Min(Mathf.Min(Sdf.Ring(x, y, cx, 0, 31, 3.5f), Sdf.Ring(x, y, cx, 0, 23, 3.5f)),
                            Mathf.Min(Sdf.Ring(x, y, cx, 0, 15, 3.5f), Sdf.Disc(x, y, cx, 0, 6))), -y));
                    }
                    for (int k = 0; k < 4; k++)
                    {
                        float cx = 32 + 64 * k;
                        d = Mathf.Min(d, Mathf.Max(Mathf.Min(Mathf.Min(Sdf.Ring(x, y, cx, 30, 31, 3.5f), Sdf.Ring(x, y, cx, 30, 23, 3.5f)),
                            Mathf.Min(Sdf.Ring(x, y, cx, 30, 15, 3.5f), Sdf.Disc(x, y, cx, 30, 6))), -(y - 30)));
                    }
                    return Mathf.Max(d, y - 63);
                case 3: // Running wave
                    Prepare();
                    for (int k = 0; k < 4; k++) d = Mathf.Min(d, Mathf.Min(Sdf.Polyline(x, y, waveCurls[k], 5), Sdf.Polyline(x, y, waveBacks[k], 5)));
                    return d;
                case 4: // Chain
                    for (int k = 0; k < 5; k++) d = Mathf.Min(d, Sdf.EllipseRing(x, y, 64 * k, 32, 26, 13, 5));
                    for (int k = 0; k < 4; k++) d = Mathf.Min(d, Sdf.EllipseRing(x, y, 32 + 64 * k, 32, 13, 8, 5));
                    return d;
                case 5: // Hearts
                    for (int k = 0; k < 4; k++) d = Mathf.Min(d, Sdf.Heart(x, y, 32 + 64 * k, 30, 16));
                    for (int k = 0; k < 5; k++) d = Mathf.Min(d, Sdf.Disc(x, y, 64 * k, 32, 3.5f));
                    return d;
                case 6: // Stars
                    Prepare();
                    for (int k = 0; k < 4; k++) d = Mathf.Min(d, Sdf.Polygon(x, y, bigStars[k]));
                    for (int k = 0; k < 5; k++) d = Mathf.Min(d, Sdf.Polygon(x, y, smallStars[k]));
                    return d;
                case 7: // Diamonds
                    Prepare();
                    d = Mathf.Min(Sdf.Seg(x, y, -10, 5, 266, 5, 4), Sdf.Seg(x, y, -10, 59, 266, 59, 4));
                    for (int k = 0; k < 4; k++) d = Mathf.Min(d, Sdf.Polygon(x, y, diamonds[k]));
                    for (int k = 0; k < 5; k++) d = Mathf.Min(d, Sdf.Disc(x, y, 64 * k, 32, 4.5f));
                    return d;
                case 8: // Laurel
                    d = Sdf.Seg(x, y, -10, 32, 266, 32, 3);
                    for (int k = 0; k < 8; k++)
                    {
                        float lx = 16 + 32 * k;
                        for (int side = -1; side <= 1; side += 2)
                        {
                            float ang = 42f * Mathf.Deg2Rad * side, ux = Mathf.Cos(ang), uy = Mathf.Sin(ang), nx = -uy, ny = ux;
                            float mx = lx + 13 * ux, my = 32 + 13 * uy;
                            d = Mathf.Min(d, Mathf.Max(Sdf.Disc(x, y, mx + 13 * nx, my + 13 * ny, 17), Sdf.Disc(x, y, mx - 13 * nx, my - 13 * ny, 17)));
                        }
                    }
                    return d;
                case 9: // Sakura
                    for (int k = 0; k < 4; k++)
                    {
                        float cx = 32 + 64 * k, cy = 32;
                        for (int i = 0; i < 5; i++)
                        {
                            float ang = (90 + 72 * i) * Mathf.Deg2Rad;
                            float petal = Sdf.Disc(x, y, cx + 12 * Mathf.Cos(ang), cy + 12 * Mathf.Sin(ang), 9);
                            float notch = Sdf.Disc(x, y, cx + 22 * Mathf.Cos(ang), cy + 22 * Mathf.Sin(ang), 3.5f);
                            d = Mathf.Min(d, Mathf.Max(petal, -notch));
                        }
                        d = Mathf.Max(d, -Sdf.Disc(x, y, cx, cy, 3.5f));
                    }
                    for (int k = 0; k < 5; k++) d = Mathf.Min(d, Sdf.Disc(x, y, 64 * k, 32, 3));
                    return d;
                case 10: // Lacing
                    d = Mathf.Min(Sdf.Seg(x, y, -10, 8, 266, 8, 4), Sdf.Seg(x, y, -10, 56, 266, 56, 4));
                    for (int k = 0; k < 9; k++)
                    {
                        float lx = 32 * k;
                        d = Mathf.Min(d, Mathf.Min(Sdf.Seg(x, y, lx, 12, lx + 32, 52, 4), Sdf.Seg(x, y, lx, 52, lx + 32, 12, 4)));
                        d = Mathf.Min(d, Mathf.Min(Sdf.Ring(x, y, lx, 8, 4.5f, 2.5f), Sdf.Ring(x, y, lx, 56, 4.5f, 2.5f)));
                    }
                    return d;
                case 11: // Checker
                    Prepare();
                    foreach (var square in checkers) d = Mathf.Min(d, Sdf.Polygon(x, y, square));
                    return d;
                case 12: // Ric-rac
                    Prepare();
                    return Sdf.Polyline(x, y, ricrac, 13);
                case 13: // Pearls
                    d = Sdf.Seg(x, y, -10, 32, 266, 32, 2);
                    for (int k = 0; k < 9; k++) d = Mathf.Min(d, Sdf.Disc(x, y, 32 * k, 32, 12.5f));
                    return d;
                case 14: // Braid: at each crossing one strand is cut so the other passes over it
                {
                    Prepare();
                    float da = Sdf.Polyline(x, y, braidA, 9), db = Sdf.Polyline(x, y, braidB, 9);
                    for (int k = 0; k < 9; k++)
                    {
                        float gap = Sdf.Disc(x, y, 32 * k, 32, 7.5f);
                        if (k % 2 == 0) da = Mathf.Max(da, -gap); else db = Mathf.Max(db, -gap);
                    }
                    return Mathf.Min(da, db);
                }
                default: // Picot
                    d = Mathf.Max(-(y - 6), y - 13);
                    for (int k = 0; k < 9; k++) d = Mathf.Min(d, Sdf.Ring(x, y, 32 * k + 16, 23, 8, 3.5f));
                    return d;
            }
        }

        internal static PatternTile Tile(int which)
        {
            var rgba = new byte[W * H * 4];
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    float best = 1e9f;
                    for (int copy = -1; copy <= 1; copy++) best = Mathf.Min(best, Distance(which, x + .5f - copy * W, y + .5f)); // seamless
                    int o = (y * W + x) * 4;
                    rgba[o] = 231; rgba[o + 1] = 195; rgba[o + 2] = 90;
                    rgba[o + 3] = (byte)Mathf.RoundToInt(Mathf.Clamp01(.5f - best) * 255);
                }
            return new PatternTile(W, H, rgba);
        }
    }

    internal static class BuiltInShapes
    {
        internal static readonly string[] Names = { "Square", "Rounded square", "Triangle", "Diamond", "Hexagon", "Star", "Sparkle", "Heart",
            "Crescent", "Ring", "Cross", "Drop", "Flower", "Paw", "Lightning", "Cloud",
            "Sakura branch", "Oriental wave", "Rip opening", "Rip slash", "Lattice medallion" };
        internal static readonly string[] Artwork = { "black_oriental_sakura", "black_oriental_wave",
            "black_rip_opening", "black_rip_slash", "06_lattice_medallion" };
        internal static int ProceduralCount { get { return Names.Length - Artwork.Length; } }
        internal const int Size = 256;
        private static Vector2[] square, triangle, diamond, hexagon, star, sparkle, crossA, crossB, dropTip, bolt, cloudBase;

        private static void Prepare()
        {
            if (square != null) return;
            square = new[] { new Vector2(24, 24), new Vector2(104, 24), new Vector2(104, 104), new Vector2(24, 104) };
            triangle = new[] { new Vector2(64, 108), new Vector2(112, 26), new Vector2(16, 26) };
            diamond = new[] { new Vector2(64, 112), new Vector2(100, 64), new Vector2(64, 16), new Vector2(28, 64) };
            hexagon = new Vector2[6];
            for (int i = 0; i < 6; i++) { float a = (30 + 60 * i) * Mathf.Deg2Rad; hexagon[i] = new Vector2(64 + 46 * Mathf.Cos(a), 64 + 46 * Mathf.Sin(a)); }
            star = Sdf.Star(64, 60, 50, 20, 5, 90);
            sparkle = Sdf.Star(64, 64, 52, 11, 4, 90);
            crossA = new[] { new Vector2(50, 16), new Vector2(78, 16), new Vector2(78, 112), new Vector2(50, 112) };
            crossB = new[] { new Vector2(16, 50), new Vector2(112, 50), new Vector2(112, 78), new Vector2(16, 78) };
            dropTip = new[] { new Vector2(37, 62), new Vector2(91, 62), new Vector2(64, 114) };
            bolt = new[] { new Vector2(74, 116), new Vector2(34, 60), new Vector2(60, 60), new Vector2(48, 12), new Vector2(94, 72), new Vector2(68, 72) };
            cloudBase = new[] { new Vector2(26, 36), new Vector2(102, 36), new Vector2(102, 56), new Vector2(26, 56) };
        }

        // Distance in the 128 x 128 design space (y up).
        internal static float Distance(int which, float x, float y)
        {
            Prepare();
            switch (which)
            {
                case 0: return Sdf.Polygon(x, y, square);
                case 1:
                {
                    float qx = Mathf.Abs(x - 64) - 30, qy = Mathf.Abs(y - 64) - 30;
                    float ox = Mathf.Max(qx, 0), oy = Mathf.Max(qy, 0);
                    return Mathf.Sqrt(ox * ox + oy * oy) + Mathf.Min(Mathf.Max(qx, qy), 0) - 12;
                }
                case 2: return Sdf.Polygon(x, y, triangle);
                case 3: return Sdf.Polygon(x, y, diamond);
                case 4: return Sdf.Polygon(x, y, hexagon);
                case 5: return Sdf.Polygon(x, y, star);
                case 6: return Sdf.Polygon(x, y, sparkle);
                case 7: return Sdf.Heart(x, y, 64, 62, 38);
                case 8: return Mathf.Max(Sdf.Disc(x, y, 64, 64, 46), -Sdf.Disc(x, y, 84, 74, 40));
                case 9: return Sdf.Ring(x, y, 64, 64, 38, 16);
                case 10: return Mathf.Min(Sdf.Polygon(x, y, crossA), Sdf.Polygon(x, y, crossB));
                case 11: return Mathf.Min(Sdf.Disc(x, y, 64, 50, 30), Sdf.Polygon(x, y, dropTip));
                case 12:
                {
                    float d = Sdf.Disc(x, y, 64, 64, 16);
                    for (int i = 0; i < 5; i++) { float a = (90 + 72 * i) * Mathf.Deg2Rad; d = Mathf.Min(d, Sdf.Disc(x, y, 64 + 28 * Mathf.Cos(a), 64 + 28 * Mathf.Sin(a), 21)); }
                    return d;
                }
                case 13:
                {
                    float d = Sdf.Ellipse(x, y, 64, 46, 30, 24);
                    d = Mathf.Min(d, Sdf.Ellipse(x, y, 34, 82, 11 * .85f, 11 * 1.1f)); d = Mathf.Min(d, Sdf.Ellipse(x, y, 52, 98, 11 * .85f, 11 * 1.1f));
                    d = Mathf.Min(d, Sdf.Ellipse(x, y, 76, 98, 11 * .85f, 11 * 1.1f)); d = Mathf.Min(d, Sdf.Ellipse(x, y, 94, 82, 11 * .85f, 11 * 1.1f));
                    return d;
                }
                case 14: return Sdf.Polygon(x, y, bolt);
                default:
                {
                    float d = Sdf.Polygon(x, y, cloudBase);
                    d = Mathf.Min(d, Sdf.Disc(x, y, 38, 52, 17)); d = Mathf.Min(d, Sdf.Disc(x, y, 60, 68, 24));
                    d = Mathf.Min(d, Sdf.Disc(x, y, 86, 58, 19)); d = Mathf.Min(d, Sdf.Disc(x, y, 100, 48, 13));
                    return Mathf.Max(d, -(y - 36));
                }
            }
        }

        // A brush image: black where the shape is (black paints), transparent elsewhere; rows bottom-up.
        internal static byte[] Rgba(int which)
        {
            var rgba = new byte[Size * Size * 4];
            float scale = 128f / Size;
            for (int y = 0; y < Size; y++)
                for (int x = 0; x < Size; x++)
                {
                    float d = Distance(which, (x + .5f) * scale, (y + .5f) * scale) / scale;
                    rgba[(y * Size + x) * 4 + 3] = (byte)Mathf.RoundToInt(Mathf.Clamp01(.5f - d) * 255);
                }
            return rgba;
        }
    }
}
