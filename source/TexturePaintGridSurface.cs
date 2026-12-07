using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.213): where each texel of a Grid bake lies on the fabric. Measured once when
    // the preview starts, so moving a slider only redraws the lines from these numbers.
    internal sealed class GridTexels
    {
        internal const int Fabric = 0, Wrapped = 1, Flat = 2;
        internal TexturePaintDocument Doc;
        internal int Width, Height, Count;
        internal int[] Pixels;
        internal float[] U, V, W, Scale;   // place (metres, or pixels on Flat), extra wrap part, metres per texel
        internal byte[] Weight;            // how much of the chosen area this texel is (0-255)
        internal byte[] Below;             // the texture under the preview (overlays and normal maps)
        internal long Revision;

        internal GridTexels(TexturePaintDocument doc, int capacity, bool wrapped)
        {
            Doc = doc; Width = doc.Width; Height = doc.Height;
            Pixels = new int[capacity]; U = new float[capacity]; V = new float[capacity];
            W = wrapped ? new float[capacity] : null;
            Scale = new float[capacity]; Weight = new byte[capacity];
        }

        internal long Bytes
        {
            get { return (long)Pixels.Length * (W == null ? 17 : 21) + (Below == null ? 0 : Below.LongLength); }
        }

        internal static long BytesFor(long capacity, bool wrapped) { return capacity * (wrapped ? 21 : 17); }
    }

    internal sealed partial class TexturePaintSurface
    {
        // Every texel of this surface's faces where mask is set and no earlier piece of the
        // same texture has already been measured (taken).
        internal IEnumerable<int> CollectGridTexels(GridTexels output, byte[] mask, bool[] taken, int layout,
            Vector2[] fabric, TexturePatternProjection wrap, bool mirror, Vector3 mirrorOrigin, Vector3 mirrorNormal)
        {
            if (Surface == null || Positions == null || UV == null || Triangles == null) yield break;
            int width = output.Width, height = output.Height, work = 0;
            for (int face = 0; face < Triangles.Length / 3; face++)
            {
                int t = face * 3;
                int ia = Triangles[t], ib = Triangles[t + 1], ic = Triangles[t + 2];
                Vector2 a = Transform(UV[ia]), b = Transform(UV[ib]), c = Transform(UV[ic]);
                float det = Cross(b - a, c - a); if (Mathf.Abs(det) < 1e-12f) continue;
                Vector3 pa = Positions[ia], pb = Positions[ib], pc = Positions[ic];
                float area = Vector3.Cross(pb - pa, pc - pa).magnitude; if (area < 1e-12f) continue;
                float texelArea = Mathf.Abs(det) * width * height;
                float metresPerTexel = layout == GridTexels.Flat ? 1f : Mathf.Sqrt(area / texelArea);
                Vector2 fa = Vector2.zero, fab = Vector2.zero, fac = Vector2.zero;
                if (fabric != null) { fa = fabric[ia]; fab = fabric[ib] - fa; fac = fabric[ic] - fa; }
                int x0 = Mathf.FloorToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x)) * width), x1 = Mathf.CeilToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x)) * width);
                int y0 = Mathf.FloorToInt(Mathf.Min(a.y, Mathf.Min(b.y, c.y)) * height), y1 = Mathf.CeilToInt(Mathf.Max(a.y, Mathf.Max(b.y, c.y)) * height);
                if (((long)x1 - x0 + 1) * ((long)y1 - y0 + 1) > 32000000) throw new InvalidOperationException("Reduce repeated texture tiling before baking a grid here.");
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        if (++work % 4096 == 0) yield return work;
                        if (!Repeat && (x < 0 || y < 0 || x >= width || y >= height)) continue;
                        Vector2 p = new Vector2((x + .5f) / width, (y + .5f) / height);
                        float v = Cross(p - a, c - a) / det, w = Cross(b - a, p - a) / det;
                        if (v < 0 || w < 0 || v + w > 1) continue;
                        int px = Mod(x, width), py = Mod(y, height), pixel = py * width + px;
                        if (mask[pixel] == 0 || taken[pixel]) continue;
                        if (output.Count >= output.Pixels.Length) continue; // the capacity is the mask's size
                        taken[pixel] = true;
                        int k = output.Count++;
                        output.Pixels[k] = pixel; output.Weight[k] = mask[pixel]; output.Scale[k] = metresPerTexel;
                        if (layout == GridTexels.Flat) { output.U[k] = px + .5f; output.V[k] = py + .5f; }
                        else if (layout == GridTexels.Fabric)
                        {
                            Vector2 at = fa + v * fab + w * fac;
                            output.U[k] = at.x; output.V[k] = at.y;
                        }
                        else
                        {
                            Vector3 point = pa * (1 - v - w) + pb * v + pc * w;
                            if (mirror && Vector3.Dot(point - mirrorOrigin, mirrorNormal) < 0)
                                point = ReflectPoint(point, mirrorOrigin, mirrorNormal);
                            if (wrap.FromView)
                            {
                                output.U[k] = Vector3.Dot(point, wrap.Right); output.V[k] = Vector3.Dot(point, wrap.Up); output.W[k] = 0;
                            }
                            else
                            {
                                float turn, extension;
                                wrap.WrapParts(point, out turn, out extension);
                                output.U[k] = turn; output.W[k] = extension; output.V[k] = point.y;
                            }
                        }
                    }
            }
        }

        // The barycentric weights of a point on one face (for the grid start the user clicks).
        internal bool FaceWeights(int face, Vector3 point, out int a, out int b, out int c, out float wb, out float wc)
        {
            a = b = c = 0; wb = wc = 0;
            if (Triangles == null || Positions == null || face < 0 || face * 3 + 2 >= Triangles.Length) return false;
            a = Triangles[face * 3]; b = Triangles[face * 3 + 1]; c = Triangles[face * 3 + 2];
            Vector3 e0 = Positions[b] - Positions[a], e1 = Positions[c] - Positions[a], ep = point - Positions[a];
            float d00 = Vector3.Dot(e0, e0), d01 = Vector3.Dot(e0, e1), d11 = Vector3.Dot(e1, e1);
            float d20 = Vector3.Dot(ep, e0), d21 = Vector3.Dot(ep, e1), den = d00 * d11 - d01 * d01;
            if (Mathf.Abs(den) < 1e-14f) return false;
            wb = (d11 * d20 - d01 * d21) / den; wc = (d00 * d21 - d01 * d20) / den;
            return true;
        }
    }
}
