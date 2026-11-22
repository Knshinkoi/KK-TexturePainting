using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.18): Brush selection paints a hard-edged area into the
    // document's pixel selection (the same one Select by color uses). This
    // follows the round brush's reach on the model, without softness.
    internal sealed partial class TexturePaintSurface
    {
        // By Claude (0.43.38): within one selection stroke the camera does not move,
        // so a texel that failed the view-only checks (alpha cutout, own-surface
        // visibility, other meshes) fails them for every later overlapping dab too.
        // Rejected[pixel] remembers face+1 (bit 30 = mirrored view) for that stroke.
        internal sealed class SelectionRejects
        {
            internal readonly int[] Rejected; internal readonly int Width, Height;
            internal SelectionRejects(int width, int height) { Width = width; Height = height; Rejected = new int[width * height]; }
        }

        internal IEnumerable<int> StampSelection(TexturePaintDocument document, Hit hit, Vector3 viewOrigin, float radius, bool erase, TexelBlocked blocked = null, SelectionRejects rejects = null, bool mirrored = false)
        {
            // A repeating texture maps several surface points of one face to the same texel.
            int[] rejected = !Repeat && rejects != null && rejects.Width == document.Width && rejects.Height == document.Height ? rejects.Rejected : null;
            if (radius <= 0 || Surface == null || document.ColorSelectionMask == null) yield break;
            int width = document.Width, height = document.Height, work = 0;
            byte[] mask = document.ColorSelectionMask;
            EnsureCoefficients();
            PaintCutout cutout = Surface.Cutout;
            VisibilityCache visibility = VisibilityFor(viewOrigin, width, height);
            Surface.QuerySphere(hit.Point, radius, candidateFaces);
            var faces = new List<int>(candidateFaces);
            bool trimSizes = (width & (width - 1)) == 0 && (height & (height - 1)) == 0;
            foreach (int face in faces)
            {
                if (++work % 32 == 0) yield return work;
                if (document.ColorSelectionMask != mask) yield break;
                int at = face * 3, ia = Triangles[at], ib = Triangles[at + 1], ic = Triangles[at + 2];
                Vector3 a = Positions[ia], b = Positions[ib], c = Positions[ic];
                Vector3 normal = TexturePaintGeometryNormals.Unit(Vector3.Cross(b - a, c - a));
                if (Mathf.Abs(Vector3.Dot(normal, hit.Normal)) < .2f) continue;
                if ((Closest(hit.Point, a, b, c) - hit.Point).sqrMagnitude > radius * radius) continue;
                FaceCoefficients cached = GetCoefficients(face, ia, ib, ic, a, b, c);
                Vector2 ua = cached.A, ub = cached.B, uc = cached.C;
                float det = cached.Det; if (Mathf.Abs(cached.Gram) < 1e-18f || Mathf.Abs(det) < 1e-12f) continue;
                Vector3 centerBary = Barycentric(hit.Point, a, b, c);
                Vector2 centerUV = ua * centerBary.x + ub * centerBary.y + uc * centerBary.z;
                float umin = Mathf.Max(Mathf.Min(ua.x, Mathf.Min(ub.x, uc.x)), centerUV.x - radius * cached.GradientU);
                float umax = Mathf.Min(Mathf.Max(ua.x, Mathf.Max(ub.x, uc.x)), centerUV.x + radius * cached.GradientU);
                float vmin = Mathf.Max(Mathf.Min(ua.y, Mathf.Min(ub.y, uc.y)), centerUV.y - radius * cached.GradientV);
                float vmax = Mathf.Min(Mathf.Max(ua.y, Mathf.Max(ub.y, uc.y)), centerUV.y + radius * cached.GradientV);
                int x0 = Mathf.FloorToInt(umin * width), x1 = Mathf.CeilToInt(umax * width);
                int y0 = Mathf.FloorToInt(vmin * height), y1 = Mathf.CeilToInt(vmax * height);
                if (!Repeat) { x0 = Mathf.Max(0, x0); x1 = Mathf.Min(width - 1, x1); y0 = Mathf.Max(0, y0); y1 = Mathf.Min(height - 1, y1); }
                if (x1 < x0 || y1 < y0) continue;
                long spanX = (long)x1 - x0 + 1, spanY = (long)y1 - y0 + 1;
                if (spanX > 16000000L / spanY) throw new System.InvalidOperationException("This brush covers too much repeated texture space. Reduce brush size or texture tiling.");
                bool trimRows = trimSizes && spanX * spanY > 64;
                int tag = (face + 1) | (mirrored ? 1 << 30 : 0);
                for (int y = y0; y <= y1; y++)
                {
                    if (trimRows && ++work % 32 == 0) yield return work;
                    int rowMin = x0, rowMax = x1;
                    if (trimRows && !GetTriangleRowBounds(ua, ub, uc, width, height, y, ref rowMin, ref rowMax)) continue;
                    for (int x = rowMin; x <= rowMax; x++)
                    {
                        if (++work % 256 == 0) yield return work;
                        // By Claude (0.43.38): cheap per-pixel skips first; most texels under
                        // an overlapping dab are already selected or already ruled out.
                        int px = Mod(x, width), py = Mod(y, height), pixel = py * width + px;
                        // Already in the wanted state: skip the visibility test.
                        if ((mask[pixel] != 0) != erase) continue;
                        if (rejected != null && rejected[pixel] == tag) continue;
                        Vector2 uv = new Vector2((x + .5f) / width, (y + .5f) / height);
                        float v = Cross(uv - ua, uc - ua) / det, w = Cross(ub - ua, uv - ua) / det, u = 1 - v - w;
                        if (u < -.00001f || v < -.00001f || w < -.00001f) continue;
                        Vector3 point = a * u + b * v + c * w, delta = point - hit.Point;
                        if (Mathf.Abs(Vector3.Dot(delta, hit.Normal)) > radius * .45f) continue;
                        if (delta.sqrMagnitude > radius * radius) continue;
                        // View-only checks: remember a failure for the rest of this stroke.
                        if (cutout != null && !cutout.IsVisible(ia, ib, ic, v, w)) { if (rejected != null) rejected[pixel] = tag; continue; }
                        if (VisibilityError(visibility, face, x, y, point) > Mathf.Max(.000015f, radius * .001f)) { if (rejected != null) rejected[pixel] = tag; continue; }
                        // By Claude (0.43.36): other meshes (the body, other clothing) block the selection brush too.
                        if (blocked != null) { var footprint = new BrushSurface.TexelFootprint(); if (blocked(point, ref footprint)) { if (rejected != null) rejected[pixel] = tag; continue; } }
                        document.MarkColorSelection(pixel, !erase);
                    }
                }
            }
        }
    }
}
