using System;
using System.Collections.Generic;
using BodyNormalBaker;
using UnityEngine;

namespace ClothingFitPreview
{
    // A worker-local pyramid of averaged tangent-space directions. Decode before
    // averaging so packed RG, AG and RGB normals all use the same filter.
    internal sealed class CreaseNormalFilter
    {
        private readonly NormalMapInput input;
        private readonly List<Level> levels = new List<Level>();
        private sealed class Level
        {
            internal int Width, Height;
            internal V3[] Directions;
        }

        internal struct Footprint
        {
            internal int Lower, Taps;
            internal float Blend;
            internal V2 Stride;
        }

        internal static long WorkspaceBytes(NormalMapInput map)
        {
            if (map == null) return 0;
            long bytes = 0;
            int w = map.Image.Width, h = map.Image.Height;
            while (w > 1 || h > 1)
            {
                w = Math.Max(1, w / 2); h = Math.Max(1, h / 2);
                bytes += (long)w * h * 12;
            }
            return bytes;
        }

        internal CreaseNormalFilter(NormalMapInput map, int highest, Func<bool> cancel)
        {
            input = map;
            var previous = new Level { Width = map.Image.Width, Height = map.Image.Height };
            levels.Add(previous);
            while (levels.Count <= highest && (previous.Width > 1 || previous.Height > 1))
            {
                Level src = previous;
                var dst = new Level { Width = Math.Max(1, src.Width / 2), Height = Math.Max(1, src.Height / 2) };
                dst.Directions = new V3[dst.Width * dst.Height];
                BakeParallel.For(dst.Height, 2, delegate(int y)
                {
                    // Area weighting also keeps the last row/column of odd-sized maps.
                    double y0 = (double)y * src.Height / dst.Height, y1 = (double)(y + 1) * src.Height / dst.Height;
                    for (int x = 0; x < dst.Width; x++)
                    {
                        double x0 = (double)x * src.Width / dst.Width, x1 = (double)(x + 1) * src.Width / dst.Width;
                        V3 sum = new V3();
                        for (int sy = (int)y0; sy < (int)Math.Ceiling(y1); sy++)
                            for (int sx = (int)x0; sx < (int)Math.Ceiling(x1); sx++)
                            {
                                float weight = (float)((Math.Min(sy + 1, y1) - Math.Max(sy, y0)) *
                                    (Math.Min(sx + 1, x1) - Math.Max(sx, x0)));
                                V3 direction = src.Directions == null
                                    ? NormalMath.Decode(NormalMath.Pixel(map.Image, sx, sy, false), map.Encoding, map.Strength, map.FlipGreen)
                                    : src.Directions[sy * src.Width + sx];
                                sum += direction * weight;
                            }
                        dst.Directions[y * dst.Width + x] = sum / (float)((x1 - x0) * (y1 - y0));
                    }
                }, cancel);
                // Smooth between neighboring cells before taking more levels.
                // Box averages alone can turn repeating detail into coarse bands.
                SmoothLines(dst, true, cancel);
                SmoothLines(dst, false, cancel);
                levels.Add(dst);
                previous = dst;
            }
        }

        private void SmoothLines(Level level, bool horizontal, Func<bool> cancel)
        {
            int length = horizontal ? level.Width : level.Height;
            if (length <= 1) return;
            int stride = horizontal ? 1 : level.Width;
            BakeParallel.For(horizontal ? level.Height : level.Width, 8, delegate(int line)
            {
                int at = horizontal ? line * level.Width : line;
                V3 first = level.Directions[at], last = level.Directions[at + (length - 1) * stride];
                V3 previous = input.Repeat ? last : first, current = first;
                for (int i = 0; i < length; i++, at += stride)
                {
                    V3 next = i + 1 < length ? level.Directions[at + stride] : (input.Repeat ? first : last);
                    level.Directions[at] = (previous + current * 2f + next) * .25f;
                    previous = current;
                    current = next;
                }
            }, cancel);
        }

        // Project a circular region on the model into the mapped texture. Its
        // long axis can require extra samples on stretched UVs or tiled detail.
        internal static Footprint Measure(NormalMapInput map, V2 ab, V2 ac, Vector3 gradB, Vector3 gradC, float radius)
        {
            Vector3 du = (ab.X * gradB + ac.X * gradC) * (map.Scale.X * radius * map.Image.Width);
            Vector3 dv = (ab.Y * gradB + ac.Y * gradC) * (map.Scale.Y * radius * map.Image.Height);
            float uu = du.sqrMagnitude, vv = dv.sqrMagnitude, uv = Vector3.Dot(du, dv);
            float spread = Mathf.Sqrt((uu - vv) * (uu - vv) + 4f * uv * uv);
            float major = Mathf.Sqrt(Mathf.Max(0, .5f * (uu + vv + spread)));
            float minor = Mathf.Sqrt(Mathf.Max(0, .5f * (uu + vv - spread)));
            float shortAxis = Mathf.Max(minor, major / 5f);
            float extra = Mathf.Sqrt(Mathf.Max(0, major * major - shortAxis * shortAxis));
            int taps = Mathf.Clamp(Mathf.CeilToInt(1.7f * extra / Mathf.Max(.5f, shortAxis)), 1, 8);
            float lod = Mathf.Clamp(.5f * Mathf.Log(1f + shortAxis * shortAxis, 2f), 0f, 20f);
            int lower = Mathf.FloorToInt(lod);
            V2 stride = new V2();
            if (taps > 1)
            {
                float angle = .5f * Mathf.Atan2(2f * uv, uu - vv);
                float length = Mathf.Sqrt(12f) * extra / taps;
                stride = new V2(Mathf.Cos(angle) * length / map.Image.Width, Mathf.Sin(angle) * length / map.Image.Height);
            }
            return new Footprint { Lower = lower, Blend = lod - lower, Taps = taps, Stride = stride };
        }

        internal V3 Sample(V2 uv, Footprint footprint)
        {
            if (footprint.Lower == 0 && footprint.Blend == 0 && footprint.Taps <= 1)
                return NormalMath.Sample(input, uv);
            V2 mapped = new V2(uv.X * input.Scale.X + input.Offset.X, uv.Y * input.Scale.Y + input.Offset.Y);
            V2 first = mapped - footprint.Stride * (.5f * (footprint.Taps - 1));
            int lo = Math.Min(footprint.Lower, levels.Count - 1), hi = Math.Min(lo + 1, levels.Count - 1);
            V3 sum = new V3();
            for (int i = 0; i < footprint.Taps; i++)
            {
                V2 p = first + footprint.Stride * i;
                V3 lower = Read(lo, p);
                sum += hi == lo || footprint.Blend == 0f ? lower : lower + (Read(hi, p) - lower) * footprint.Blend;
            }
            return sum.LengthSquared > 1e-12f ? sum.Normalized : NormalMath.Flat;
        }

        private V3 Read(int index, V2 p)
        {
            if (index == 0) return NormalMath.Decode(NormalMath.SampleMappedRaw(input, p), input.Encoding, input.Strength, input.FlipGreen);
            Level level = levels[index];
            float u = input.Repeat ? p.X - (float)Math.Floor(p.X) : Mathf.Clamp01(p.X);
            float v = input.Repeat ? p.Y - (float)Math.Floor(p.Y) : Mathf.Clamp01(p.Y);
            float px = u * level.Width - .5f, py = v * level.Height - .5f;
            int x = (int)Math.Floor(px), y = (int)Math.Floor(py);
            float fx = px - x, fy = py - y;
            int x0 = Address(x, level.Width), x1 = Address(x + 1, level.Width);
            int y0 = Address(y, level.Height), y1 = Address(y + 1, level.Height);
            V3 a = level.Directions[y0 * level.Width + x0], b = level.Directions[y0 * level.Width + x1];
            V3 c = level.Directions[y1 * level.Width + x0], d = level.Directions[y1 * level.Width + x1];
            return (a + (b - a) * fx) * (1f - fy) + (c + (d - c) * fx) * fy;
        }

        private int Address(int i, int length)
        {
            if (i < 0) return input.Repeat ? length - 1 : 0;
            if (i >= length) return input.Repeat ? 0 : length - 1;
            return i;
        }
    }
}
