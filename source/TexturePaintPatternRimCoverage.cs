using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal static partial class PatternBorder
    {
        internal struct OpenRimUvEdge
        {
            internal MeshPart Part;
            internal Vector2 A, B, Third;
            internal float Altitude;
        }

        private static void CollectOpenRimEdges(Prepared prepared, List<OpenRimUvEdge> edges)
        {
            if (prepared.OpenRimEdges == null)
                prepared.OpenRimEdges = new Dictionary<MeshPart, List<OpenRimUvEdge>>();
            foreach (var edge in edges)
            {
                List<OpenRimUvEdge> partEdges;
                if (!prepared.OpenRimEdges.TryGetValue(edge.Part, out partEdges))
                    prepared.OpenRimEdges.Add(edge.Part, partEdges = new List<OpenRimUvEdge>());
                partEdges.Add(edge);
            }
        }

        private static void AddOpenRimCoverage(Prepared prepared, List<MeshPart> parts, List<Vector2> scales,
            List<Vector2> offsets, List<bool> repeats, int width, int height, float strength, float[] image,
            byte[] rgba, Func<bool> cancel)
        {
            float halfWidth = prepared.Settings.PipingWidth * .5f;
            if (!(halfWidth > 0) || !(strength > 0)) return;
            var ink = (Color32)prepared.Settings.PipingColor;
            // Bound the extra pass even for damaged UVs or many repeated tiles.
            long budget = 4L * width * height;
            for (int i = 0; i < parts.Count; i++)
            {
                List<OpenRimUvEdge> edges;
                if (!prepared.OpenRimEdges.TryGetValue(parts[i], out edges)) continue;
                foreach (var edge in edges)
                {
                    if (cancel != null && cancel()) throw new OperationCanceledException();
                    if (budget <= 0) return;
                    Vector2 a = Pix(edge.A, scales[i], offsets[i], width, height);
                    Vector2 b = Pix(edge.B, scales[i], offsets[i], width, height);
                    Vector2 c = Pix(edge.Third, scales[i], offsets[i], width, height);
                    AddOpenRimEdge(a, b, c, edge.Altitude, halfWidth, strength, repeats[i], width, height,
                        image, rgba, ink, ref budget, cancel);
                }
            }
        }

        private static void AddOpenRimEdge(Vector2 a, Vector2 b, Vector2 c, float altitudeWorld, float halfWidth,
            float strength, bool repeat, int width, int height, float[] image, byte[] rgba, Color32 ink,
            ref long budget, Func<bool> cancel)
        {
            if (!(altitudeWorld > 0) || !RimCoordinatesUsable(a) || !RimCoordinatesUsable(b) || !RimCoordinatesUsable(c)) return;
            if (repeat)
            {
                var tile = new Vector2(Mathf.Floor(a.x / width) * width, Mathf.Floor(a.y / height) * height);
                a -= tile; b -= tile; c -= tile;
            }
            float length = (b - a).magnitude;
            if (!(length > 1e-5f)) return;
            Vector2 tangent = (b - a) / length;
            Vector2 inward = new Vector2(-tangent.y, tangent.x);
            float altitudeUv = Vector2.Dot(c - a, inward);
            if (altitudeUv < 0) { altitudeUv = -altitudeUv; inward = -inward; }
            if (!(altitudeUv > 1e-5f)) return;
            // A narrow line can lie between all texel centers. Deposit its
            // footprint on texels that cross the true UV edge. A third of a
            // texel keeps the thinnest sections visible after filtering.
            float span = Mathf.Min(altitudeUv, Mathf.Max(.33f, halfWidth * altitudeUv / altitudeWorld));
            float acrossHalf = RimTexelHalf(inward);
            float alongHalf = RimTexelHalf(tangent);
            Vector2 origin = a - tangent * alongHalf - inward * acrossHalf;
            Vector2 run = tangent * (length + 2f * alongHalf);
            Vector2 band = inward * (span + 2f * acrossHalf);
            Vector2 min = origin + Vector2.Min(Vector2.zero, run) + Vector2.Min(Vector2.zero, band);
            Vector2 max = origin + Vector2.Max(Vector2.zero, run) + Vector2.Max(Vector2.zero, band);
            int y0 = Mathf.CeilToInt(min.y - .5f), y1 = Mathf.FloorToInt(max.y - .5f);
            int x0 = Mathf.CeilToInt(min.x - .5f), x1 = Mathf.FloorToInt(max.x - .5f);
            if (!repeat)
            {
                x0 = Math.Max(x0, 0); x1 = Math.Min(x1, width - 1);
                y0 = Math.Max(y0, 0); y1 = Math.Min(y1, height - 1);
            }
            if (x0 > x1 || y0 > y1 || (long)y1 - y0 + 1 > 4L * height) return;
            // Scan only the narrow band, including at a diagonal. For repeated
            // charts the complete band must fit the work budget.
            if (repeat && (length + 4f) * (span + 4f) > 16L * (width + height)) return;
            Vector2 aSide = RimToward(c - a, b - a);
            Vector2 bSide = RimToward(c - b, a - b);
            float aLimit = -RimTexelHalf(aSide);
            float bLimit = Vector2.Dot(b - a, bSide) - RimTexelHalf(bSide);
            for (int y = y0; y <= y1; y++)
            {
                if ((y & 63) == 0 && cancel != null && cancel()) throw new OperationCanceledException();
                float py = y + .5f - a.y;
                float left = x0 + .5f - a.x, right = x1 + .5f - a.x;
                if (!ClipRimScanline(tangent, py, -alongHalf, length + alongHalf, ref left, ref right) ||
                    !ClipRimScanline(inward, py, -acrossHalf, span + acrossHalf, ref left, ref right) ||
                    !ClipRimScanline(aSide, py, aLimit, float.PositiveInfinity, ref left, ref right) ||
                    !ClipRimScanline(bSide, py, bLimit, float.PositiveInfinity, ref left, ref right)) continue;
                int xmin = Math.Max(x0, Mathf.CeilToInt(left + a.x - .5f));
                int xmax = Math.Min(x1, Mathf.FloorToInt(right + a.x - .5f));
                if (xmin > xmax) continue;
                budget -= xmax - xmin + 1;
                if (budget < 0) return;
                int row = (repeat ? Mod(y, height) : y) * width;
                for (int x = xmin; x <= xmax; x++)
                {
                    float across = inward.x * (x + .5f - a.x) + inward.y * py;
                    float overlap = Mathf.Min(span, across + acrossHalf) - Mathf.Max(0f, across - acrossHalf);
                    float cover = Mathf.Clamp01(overlap * strength / (2f * acrossHalf));
                    int at = row + (repeat ? Mod(x, width) : x);
                    if (cover <= image[at]) continue;
                    image[at] = cover;
                    if (rgba == null) continue;
                    rgba[at * 4] = ink.r;
                    rgba[at * 4 + 1] = ink.g;
                    rgba[at * 4 + 2] = ink.b;
                    rgba[at * 4 + 3] = (byte)Mathf.Clamp(Mathf.RoundToInt(cover * 255), 0, 255);
                }
            }
        }

        private static bool RimCoordinatesUsable(Vector2 point)
        {
            return Mathf.Abs(point.x) <= 1048576f && Mathf.Abs(point.y) <= 1048576f;
        }

        private static float RimTexelHalf(Vector2 unit)
        {
            return .5f * (Mathf.Abs(unit.x) + Mathf.Abs(unit.y));
        }

        private static Vector2 RimToward(Vector2 edge, Vector2 toward)
        {
            Vector2 side = new Vector2(-edge.y, edge.x).normalized;
            return Vector2.Dot(side, toward) < 0 ? -side : side;
        }

        private static bool ClipRimScanline(Vector2 axis, float y, float min, float max,
            ref float left, ref float right)
        {
            float fixedPart = axis.y * y;
            if (Mathf.Abs(axis.x) < 1e-6f) return fixedPart >= min && fixedPart <= max;
            float lo = (min - fixedPart) / axis.x, hi = (max - fixedPart) / axis.x;
            left = Mathf.Max(left, Mathf.Min(lo, hi));
            right = Mathf.Min(right, Mathf.Max(lo, hi));
            return left <= right;
        }
    }
}
