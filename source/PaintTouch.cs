using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.279): does the brush reach anything it may paint? When unsure these say yes, so the
    // pointer does not show "no" over a spot that would take paint. Plain math, checked outside the game.
    internal static class PaintTouch
    {
        internal const int Grid = 9;

        // Any allowed pixel inside a circle on the texture. Reads at most about 130 x 130 pixels.
        internal static bool Circle(byte[] mask, int width, int height, Vector2 center, float radius)
        {
            if (mask == null) return true;
            int x0 = Mathf.Max(0, Mathf.FloorToInt(center.x - radius)), x1 = Mathf.Min(width - 1, Mathf.CeilToInt(center.x + radius));
            int y0 = Mathf.Max(0, Mathf.FloorToInt(center.y - radius)), y1 = Mathf.Min(height - 1, Mathf.CeilToInt(center.y + radius));
            int step = Mathf.Max(1, Mathf.CeilToInt(2 * radius / 128f));
            float reach = (radius + 1f) * (radius + 1f);
            for (int y = y0; y <= y1; y += step) for (int x = x0; x <= x1; x += step)
            {
                float dx = x + .5f - center.x, dy = y + .5f - center.y;
                if (dx * dx + dy * dy <= reach && mask[y * width + x] != 0) return true;
            }
            return false;
        }

        // One point of the brush on the model, and half the distance to the next one, in texture pixels.
        internal struct Sample { internal int Part, Face; internal Vector2 Texel; internal float Gap; }

        // Fills in Gap from the neighbours in the grid. A jump of a quarter texture is a UV seam, not a distance.
        internal static void Gaps(Sample[] grid, int width, int height)
        {
            for (int y = 0; y < Grid; y++) for (int x = 0; x < Grid; x++)
            {
                int at = y * Grid + x; float gap = 0;
                if (grid[at].Part < 0) continue;
                for (int side = 0; side < 4; side++)
                {
                    int nx = x + (side == 0 ? 1 : side == 1 ? -1 : 0), ny = y + (side == 2 ? 1 : side == 3 ? -1 : 0);
                    if (nx < 0 || ny < 0 || nx >= Grid || ny >= Grid || grid[ny * Grid + nx].Part != grid[at].Part) continue;
                    Vector2 d = grid[ny * Grid + nx].Texel - grid[at].Texel;
                    float length = Mathf.Max(Mathf.Abs(d.x), Mathf.Abs(d.y));
                    if (length < Mathf.Max(width, height) * .25f) gap = Mathf.Max(gap, length);
                }
                grid[at].Gap = gap * .5f + 1f;
            }
        }

        // Any allowed pixel in the square around a sample. Continues across the edges like a tiled texture.
        internal static bool Around(byte[] mask, int width, int height, Sample sample)
        {
            if (mask == null) return true;
            int half = Mathf.CeilToInt(sample.Gap), step = Mathf.Max(1, half / 8);
            int cx = Mathf.FloorToInt(sample.Texel.x), cy = Mathf.FloorToInt(sample.Texel.y);
            for (int y = -half; y <= half; y += step) for (int x = -half; x <= half; x += step)
                if (mask[Mod(cy + y, height) * width + Mod(cx + x, width)] != 0) return true;
            return mask[Mod(cy, height) * width + Mod(cx, width)] != 0;
        }
        private static int Mod(int value, int size) { int m = value % size; return m < 0 ? m + size : m; }

        // Any of these faces within reach of a point on the model.
        internal static bool Faces(ICollection<int> faces, int[] triangles, Vector3[] positions, Vector3 center, float radius)
        {
            float reach = radius * radius;
            foreach (int face in faces)
            {
                int at = face * 3;
                if (at < 0 || at + 2 >= triangles.Length) continue;
                Vector3 a = positions[triangles[at]], b = positions[triangles[at + 1]], c = positions[triangles[at + 2]];
                if ((a - center).sqrMagnitude <= reach || (b - center).sqrMagnitude <= reach || (c - center).sqrMagnitude <= reach ||
                    ((a + b + c) / 3f - center).sqrMagnitude <= reach) return true;
            }
            return false;
        }

        // A circle and a triangle on the flat texture.
        internal static bool Triangle(Vector2 p, float radius, Vector2 a, Vector2 b, Vector2 c)
        {
            if (Side(c, a, b) != 0)
            {
                float ab = Side(p, a, b), bc = Side(p, b, c), ca = Side(p, c, a);
                if ((ab >= 0 && bc >= 0 && ca >= 0) || (ab <= 0 && bc <= 0 && ca <= 0)) return true;
            }
            return Near(p, a, b, radius) || Near(p, b, c, radius) || Near(p, c, a, radius);
        }
        private static float Side(Vector2 p, Vector2 a, Vector2 b) { return (b.x - a.x) * (p.y - a.y) - (b.y - a.y) * (p.x - a.x); }
        private static bool Near(Vector2 p, Vector2 a, Vector2 b, float radius)
        {
            Vector2 d = b - a; float length = d.sqrMagnitude;
            float t = length <= 0 ? 0 : Mathf.Clamp01(Vector2.Dot(p - a, d) / length);
            return (p - a - d * t).sqrMagnitude <= radius * radius;
        }
    }
}
