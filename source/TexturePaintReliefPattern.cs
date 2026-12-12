using System;
using System.Collections.Generic;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.69): Relief pattern fill. The normal-map version of Seamless pattern
    // fill: the current brush's relief (best: a relief brush made with "Normal map as
    // brush", e.g. knit or leather) repeats over the garment laid out in 3D, so it
    // continues across texture seams, and is added to the normal detail already there.
    internal sealed class ReliefPattern
    {
        // Height slopes per repeat (tile units), one set per size (largest first).
        private readonly List<float[]> slopeU = new List<float[]>(), slopeV = new List<float[]>();
        private readonly List<int> widths = new List<int>(), heights = new List<int>();
        internal int Width { get { return widths[0]; } }
        internal int Height { get { return heights[0]; } }

        // Height of each brush pixel: relief brushes use their brightness (signed ones around
        // 0.5); other image brushes their brightness; black-and-white brushes their coverage.
        // depthPixels: how tall height 1 is, in brush pixels (relief brushes know theirs).
        internal static ReliefPattern From(TextureBrushShape shape)
        {
            int w = shape.Width, h = shape.Height;
            var height = new float[w * h];
            for (int i = 0; i < height.Length; i++)
            {
                if (shape.HasColors)
                {
                    int at = i * 4;
                    float alpha = shape.ColorRgba[at + 3] / 255f;
                    float brightness = (shape.ColorRgba[at] * .2126f + shape.ColorRgba[at + 1] * .7152f + shape.ColorRgba[at + 2] * .0722f) / 255f;
                    height[i] = alpha * (shape.SignedRelief ? brightness * 2f - 1f : brightness);
                }
                else height[i] = shape.Coverage[i] / 255f;
            }
            float depthPixels = shape.ReliefDepth > 0 ? shape.ReliefDepth : 4f;
            return new ReliefPattern(height, w, h, depthPixels);
        }

        internal ReliefPattern(float[] height, int w, int h, float depthPixels)
        {
            float[] level = height; int lw = w, lh = h;
            while (true)
            {
                var su = new float[lw * lh]; var sv = new float[lw * lh];
                // Height in repeat units is height * depthPixels / w; a slope per repeat unit
                // is that height's change per 1/lw of a repeat. Wraps around (tiles).
                float scaleU = depthPixels / w * lw * .5f, scaleV = depthPixels / w * lh * .5f;
                for (int y = 0; y < lh; y++)
                    for (int x = 0; x < lw; x++)
                    {
                        int p = y * lw + x;
                        su[p] = (level[y * lw + (x + 1) % lw] - level[y * lw + (x + lw - 1) % lw]) * scaleU;
                        sv[p] = (level[((y + 1) % lh) * lw + x] - level[((y + lh - 1) % lh) * lw + x]) * scaleV;
                    }
                slopeU.Add(su); slopeV.Add(sv); widths.Add(lw); heights.Add(lh);
                if (lw == 1 && lh == 1) break;
                int nw = Math.Max(1, (lw + 1) / 2), nh = Math.Max(1, (lh + 1) / 2);
                var next = new float[nw * nh];
                for (int y = 0; y < nh; y++)
                    for (int x = 0; x < nw; x++)
                    {
                        float sum = 0; int k = 0;
                        for (int iy = y * 2; iy < Math.Min(lh, y * 2 + 2); iy++)
                            for (int ix = x * 2; ix < Math.Min(lw, x * 2 + 2); ix++) { sum += level[iy * lw + ix]; k++; }
                        next[y * nw + x] = sum / k;
                    }
                level = next; lw = nw; lh = nh;
            }
        }

        // Slopes (per repeat unit) at tile coordinates u, v; pixelsPerTexel picks the size.
        internal Vector2 Slope(float u, float v, float pixelsPerTexel)
        {
            int index = 0;
            if (pixelsPerTexel > 1) index = Math.Min(widths.Count - 1, (int)(Math.Log(pixelsPerTexel) / Math.Log(2)));
            int w = widths[index], h = heights[index];
            float fx = (u - (float)Math.Floor(u)) * w - .5f, fy = (v - (float)Math.Floor(v)) * h - .5f;
            int x0 = (int)Math.Floor(fx), y0 = (int)Math.Floor(fy);
            float tx = fx - x0, ty = fy - y0;
            int xa = ((x0 % w) + w) % w, xb = (xa + 1) % w, ya = ((y0 % h) + h) % h, yb = (ya + 1) % h;
            float[] su = slopeU[index], sv = slopeV[index];
            float a = su[ya * w + xa] + (su[ya * w + xb] - su[ya * w + xa]) * tx, b = su[yb * w + xa] + (su[yb * w + xb] - su[yb * w + xa]) * tx;
            float c = sv[ya * w + xa] + (sv[ya * w + xb] - sv[ya * w + xa]) * tx, d = sv[yb * w + xa] + (sv[yb * w + xb] - sv[yb * w + xa]) * tx;
            return new Vector2(a + (b - a) * ty, c + (d - c) * ty);
        }
    }

    internal static partial class NormalPaintMathRelief
    {
        // The normal at a pixel (before this stroke) as slopes along the texture's u and v.
        internal static Vector2 BaseSlope(TexturePaintDocument doc, int pixel)
        {
            byte[] before = doc.NormalBefore ?? doc.Composite;
            int at = pixel * 4;
            float x = before[at + 3] / 255f * 2 - 1, g = before[at + 1] / 255f;
            if (doc.NormalLinear) g = g <= .04045f ? g / 12.92f : Mathf.Pow((g + .055f) / 1.055f, 2.4f);
            float y = g * 2 - 1;
            float z = Mathf.Sqrt(Mathf.Max(.0001f, 1 - x * x - y * y));
            return new Vector2(x / z, y / z);
        }

        // Green and alpha (Koikatsu's layout) for a normal given as slopes.
        internal static void Encode(TexturePaintDocument doc, Vector2 slope, out byte green, out byte alpha)
        {
            var normal = new Vector3(slope.x, slope.y, 1).normalized;
            float g = normal.y * .5f + .5f;
            if (doc.NormalLinear) g = g <= .0031308f ? g * 12.92f : 1.055f * Mathf.Pow(g, 1 / 2.4f) - .055f;
            green = (byte)Mathf.Clamp(Mathf.RoundToInt(g * 255), 0, 255);
            alpha = (byte)Mathf.Clamp(Mathf.RoundToInt((normal.x * .5f + .5f) * 255), 0, 255);
        }
    }

    internal sealed partial class TexturePaintSurface
    {
        // By Claude (0.43.70): the typical size of one texture pixel on the garment, in
        // meters (total surface area over total texture-pixel area); 0 when unknown.
        internal float AverageTexelSize(int width, int height)
        {
            if (Positions == null || Triangles == null || UV == null || width < 1 || height < 1) return 0;
            double world = 0, texels = 0;
            for (int face = 0; face < Triangles.Length / 3; face++)
            {
                int t = face * 3, ia = Triangles[t], ib = Triangles[t + 1], ic = Triangles[t + 2];
                if (ia >= UV.Length || ib >= UV.Length || ic >= UV.Length || ia >= Positions.Length || ib >= Positions.Length || ic >= Positions.Length) continue;
                Vector2 a = Vector2.Scale(UV[ia], Scale), b = Vector2.Scale(UV[ib], Scale), c = Vector2.Scale(UV[ic], Scale);
                world += Vector3.Cross(Positions[ib] - Positions[ia], Positions[ic] - Positions[ia]).magnitude;
                texels += Mathf.Abs(Cross(b - a, c - a)) * (double)width * height;
            }
            return texels > 0 && world > 0 ? (float)Math.Sqrt(world / texels) : 0;
        }

        // strength: how much of the pattern's own depth (1 = as made); negative = pushed in.
        internal IEnumerable<int> ReliefPatternFill(TexturePaintDocument document, ReliefPattern pattern, TexturePatternProjection projection,
            float strength, float opacity, TexturePaintSurface sharedMarks = null)
        {
            if (Surface == null || pattern == null || projection.Width <= 0 || projection.Height <= 0 || !document.IsNormalMap) yield break;
            var marks = sharedMarks ?? this;
            if (sharedMarks == null) ClearStamp(document.Width * document.Height);
            float patternPixel = Mathf.Min(projection.Width / pattern.Width, projection.Height / pattern.Height);
            Vector3 viewS = projection.Right, viewT = projection.Up;
            int work = 0;
            for (int face = 0; face < Triangles.Length / 3; face++)
            {
                if (Restrict && !SelectedFaces.Contains(SourceFaces == null ? face : SourceFaces[face])) continue;
                int t = face * 3;
                Vector2 a = Transform(UV[Triangles[t]]), b = Transform(UV[Triangles[t + 1]]), c = Transform(UV[Triangles[t + 2]]);
                float det = Cross(b - a, c - a); if (Mathf.Abs(det) < 1e-12f) continue;
                Vector3 pa = Positions[Triangles[t]], pb = Positions[Triangles[t + 1]], pc = Positions[Triangles[t + 2]];
                Vector3 cross = Vector3.Cross(pb - pa, pc - pa);
                float area = cross.magnitude; if (area < 1e-12f) continue;
                Vector3 normal = cross / area;
                // The face's directions of increasing u and v (the normal map's x and y).
                Vector3 e1 = pb - pa, e2 = pc - pa;
                float du1 = b.x - a.x, dv1 = b.y - a.y, du2 = c.x - a.x, dv2 = c.y - a.y, r = du1 * dv2 - du2 * dv1;
                if (Mathf.Abs(r) < 1e-12f) continue;
                Vector3 alongU = ((e1 * dv2 - e2 * dv1) / r).normalized, alongV = ((e2 * du1 - e1 * du2) / r).normalized;
                float texelArea = Mathf.Abs(det) * document.Width * document.Height;
                float pixelsPerTexel = texelArea > 0 ? Mathf.Sqrt(area / texelArea) / patternPixel : 1f;
                float wx = 0, wy = 0, wz = 1;
                if (!projection.FromView)
                {
                    float ax = Mathf.Abs(normal.x), ay = Mathf.Abs(normal.y), az = Mathf.Abs(normal.z);
                    if (projection.Sharpness >= .999f) { wx = ax >= ay && ax >= az ? 1 : 0; wy = wx == 0 && ay >= az ? 1 : 0; wz = wx == 0 && wy == 0 ? 1 : 0; }
                    else
                    {
                        float power = 4f * Mathf.Pow(2f, Mathf.Clamp01(projection.Sharpness) * 4f);
                        wx = Mathf.Pow(ax, power); wy = Mathf.Pow(ay, power); wz = Mathf.Pow(az, power);
                        float sum = wx + wy + wz; wx /= sum; wy /= sum; wz /= sum;
                    }
                }
                int x0 = Mathf.FloorToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x)) * document.Width), x1 = Mathf.CeilToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x)) * document.Width);
                int y0 = Mathf.FloorToInt(Mathf.Min(a.y, Mathf.Min(b.y, c.y)) * document.Height), y1 = Mathf.CeilToInt(Mathf.Max(a.y, Mathf.Max(b.y, c.y)) * document.Height);
                if (((long)x1 - x0 + 1) * ((long)y1 - y0 + 1) > 32000000) throw new InvalidOperationException("Reduce repeated texture tiling before filling this area.");
                for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++)
                {
                    if (!Repeat && (x < 0 || y < 0 || x >= document.Width || y >= document.Height)) continue;
                    if (++work % 512 == 0) yield return work;
                    Vector2 p = new Vector2((x + .5f) / document.Width, (y + .5f) / document.Height);
                    float v = Cross(p - a, c - a) / det, w = Cross(b - a, p - a) / det;
                    if (v < 0 || w < 0 || v + w > 1) continue;
                    int px = Mod(x, document.Width), py = Mod(y, document.Height), pixel = py * document.Width + px;
                    if (!marks.Mark(pixel)) continue;
                    if (!document.ColorAllowsPixel(px, py)) continue;
                    Vector3 point = pa * (1 - v - w) + pb * v + pc * w;
                    // The relief's slope on the character (world direction of rising height).
                    Vector3 rise = Vector3.zero;
                    if (projection.FromView) rise = PlaneRise(pattern, projection, Vector3.Dot(point, viewS), Vector3.Dot(point, viewT), viewS, viewT, 1f, pixelsPerTexel);
                    else
                    {
                        if (wx > .001f) rise += PlaneRise(pattern, projection, point.z, point.y, Vector3.forward, Vector3.up, wx, pixelsPerTexel);
                        if (wy > .001f) rise += PlaneRise(pattern, projection, point.x, point.z, Vector3.right, Vector3.forward, wy, pixelsPerTexel);
                        if (wz > .001f) rise += PlaneRise(pattern, projection, point.x, point.y, Vector3.right, Vector3.up, wz, pixelsPerTexel);
                    }
                    Vector2 slope = NormalPaintMathRelief.BaseSlope(document, pixel) - new Vector2(Vector3.Dot(rise, alongU), Vector3.Dot(rise, alongV)) * strength;
                    byte green, alpha;
                    NormalPaintMathRelief.Encode(document, slope, out green, out alpha);
                    document.PaintPixel(px, py, 255, green, 255, alpha, 15, 1f, opacity, false);
                }
            }
        }

        // Height slope seen on one projection plane, as a world direction (h = height in
        // repeat units times the repeat's width, so slopes are true on the character).
        private static Vector3 PlaneRise(ReliefPattern pattern, TexturePatternProjection projection, float s, float t, Vector3 sAxis, Vector3 tAxis, float weight, float pixelsPerTexel)
        {
            Vector2 tile = projection.Tile(s, t);
            Vector2 slope = pattern.Slope(tile.x, tile.y, pixelsPerTexel);
            // u = (s cos - t sin) / W, v = (s sin + t cos) / H; height in meters = H_tile * W.
            float ratio = projection.Width / projection.Height;
            float ds = slope.x * projection.Cos + slope.y * projection.Sin * ratio;
            float dt = -slope.x * projection.Sin + slope.y * projection.Cos * ratio;
            return (sAxis * ds + tAxis * dt) * weight;
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private float reliefPatternDepth = 1f; // 1 = the relief as deep as in its source image
        // By Claude (0.43.70): texture pixel size on the garment, refreshed every few seconds.
        private float reliefTexelSize, reliefTexelAt = -10f;
        private object reliefTexelFor;

        private float ReliefTexelSize()
        {
            TexturePaintSurface owner = surface; TexturePaintDocument doc = document;
            if (PaintAcrossCheckedMeshes) foreach (var item in multiTargets) if (item.Visible && item.Surface != null && item.Document != null) { owner = item.Surface; doc = item.Document; break; }
            if (owner == null || doc == null) return 0;
            if (!ReferenceEquals(reliefTexelFor, doc) || Time.realtimeSinceStartup - reliefTexelAt > 3f)
            {
                reliefTexelSize = owner.AverageTexelSize(doc.Width, doc.Height);
                reliefTexelFor = doc; reliefTexelAt = Time.realtimeSinceStartup;
            }
            return reliefTexelSize;
        }

        private void DrawReliefPatternFill(UiTheme theme)
        {
            if (GUILayout.Button(new GUIContent((showPatternFill ? "▼  " : "▶  ") + "Relief pattern fill",
                "Repeat the current brush's relief across the garment as a seamless pattern, added to the detail already there. Best with an all-over relief brush made with Normal map as brush (fabric, knit, leather). The pattern is laid out on the character in 3D, so it continues across the texture's seams" +
                (PaintAcrossCheckedMeshes ? " and from one checked piece to the next." : ".")))) showPatternFill = !showPatternFill;
            if (!showPatternFill) return;
            if (brushShape == null)
            {
                GUILayout.Label("Choose a brush first: a relief brush from Normal map as brush works best. Other image brushes use their brightness as height; black-and-white brushes their shape.", theme.MeshDetail);
                return;
            }
            patternFromView = GUILayout.Toolbar(patternFromView ? 1 : 0, PatternProjectionContent) == 1;
            if (!patternFromView)
            {
                int percent = Mathf.RoundToInt(patternBlendSharpness * 100);
                patternBlendSharpness = PaintSlider("Blend between sides: " + (percent <= 0 ? "Soft" : percent >= 100 ? "Hard" : percent + "% hard"),
                    patternBlendSharpness * 100, 0, 100, "%",
                    "All around lays the relief from the front, the sides and above, and blends them where the surface turns. Soft blends over a wide band; Hard uses one side per face, with a visible cut where the surface turns.", theme, false) / 100f;
            }
            // By Claude (0.43.70): up to 300 cm; fine relief needs a large repeat to stay sharper than the texture's pixels.
            patternSizeCm = PaintSlider("Pattern size", patternSizeCm, 1, 300, " cm",
                "How big one repeat of the image is on the character. Fine detail (stitches, grain) only shows when it is bigger than the texture's own pixels, so relief patterns often need a large size. Brush rotation and Brush aspect ratio also turn and stretch the pattern.", theme, false);
            float texel = ReliefTexelSize();
            if (texel > 0)
            {
                float imagePixel = patternSizeCm / 100f / Mathf.Max(1, brushShape.Width);
                float perTexel = texel / imagePixel;
                float keepAll = Mathf.Min(300f, Mathf.Ceil(brushShape.Width * texel * 100f));
                if (perTexel > 1.5f)
                {
                    GUILayout.Label("At this size about " + Mathf.RoundToInt(perTexel) + " image pixels fall into each texture pixel, so fine detail is averaged away and looks faint. " +
                        (keepAll < 300f ? "Around " + keepAll + " cm keeps all of it." : "Even 300 cm cannot keep all of it on this texture; the largest size keeps the most."), theme.MeshDetail);
                    if (GUILayout.Button(new GUIContent("Use " + keepAll + " cm", "Set Pattern size so one image pixel is about one texture pixel on the garment: all of the relief's detail stays visible.")))
                        patternSizeCm = keepAll;
                }
            }
            reliefPatternDepth = PaintSlider("Relief depth", reliefPatternDepth * 100, 0, 1000, "%",
                "How deep the relief is. 100% keeps the depth of the normal map the brush was made from (fabric maps are usually subtle; raise it for a stronger look). Other brushes: a gentle default. Raise or Recess sets the direction.", theme, false) / 100f;
            GUILayout.Label(brushShape.IsRelief ? "Uses the relief brush, Raise/Recess and Stroke opacity." : "Uses the brush's brightness (or shape) as height, Raise/Recess and Stroke opacity.", theme.MeshDetail);
            bool before = GUI.enabled;
            if (PaintAcrossCheckedMeshes)
            {
                GUI.enabled = before && !Busy && multiTargets.Count > 0;
                if (GUILayout.Button(new GUIContent(HasCheckedPaintSelection() ? "Fill selection with relief" : "Fill checked pieces with relief",
                    "Apply relief to the selected areas on checked pieces. With no active selection, fill every visible checked piece. One Undo covers all of them."),
                    GUI.enabled ? theme.PendingWrappedButton : theme.WrappedButton))
                    Attempt(delegate { BeginReliefPatternFill(); });
            }
            else
            {
                bool pixels = document.HasColorRestriction;
                GUI.enabled = before && !Busy && (!restrict || (surface != null && surface.SelectedFaces.Count > 0)) && (!pixels || document.ColorSelectionCount > 0);
                string label = pixels && restrict ? "Relief where selections overlap" : restrict ? "Relief on selected faces" : pixels ? "Relief on selected area" : "Fill whole material with relief";
                if (GUILayout.Button(new GUIContent(label,
                    "Add the relief pattern on the active layer, limited to the selected faces and selected area like Fill. With nothing selected, the whole material gets it. Undo is available."),
                    GUI.enabled ? theme.PendingWrappedButton : theme.WrappedButton))
                    Attempt(delegate { BeginReliefPatternFill(); });
            }
            GUI.enabled = before;
        }

        private void BeginReliefPatternFill()
        {
            NotePaintForPathUndo();
            if (brushShape == null) throw new InvalidOperationException("Choose a brush first.");
            if (!IsNormalTarget) throw new InvalidOperationException("Relief pattern fill is for normal maps.");
            if (Busy || multiHistory.IsOpen) throw new InvalidOperationException("Let the current stroke finish first.");
            if (!enabled || !CanEditTarget || !textureGeometryReady) throw new InvalidOperationException("Turn editing on and wait for the garment to be ready.");
            TexturePatternProjection projection = CurrentPatternProjection(patternFromView);
            ReliefPattern pattern = ReliefPattern.From(brushShape);
            float strength = reliefPatternDepth * (normalAction == 1 ? -1f : 1f);
            float strokeOpacity = opacity;
            if (PaintAcrossCheckedMeshes)
            {
                BeginMultiStroke("Relief pattern");
                finishStroke = true;
                jobs.Enqueue(MultiReliefPatternFill(pattern, projection, strength, strokeOpacity).GetEnumerator());
                return;
            }
            if (surface == null) return;
            if (document.Active.Locked || !document.Active.Visible) throw new InvalidOperationException("Choose an unlocked, visible painting layer.");
            SyncFaceRestriction();
            BeginModelPaintStroke("Relief pattern"); finishStroke = true;
            jobs.Enqueue(surface.ReliefPatternFill(document, pattern, projection, strength, strokeOpacity).GetEnumerator());
        }

        private IEnumerable<int> MultiReliefPatternFill(ReliefPattern pattern, TexturePatternProjection projection, float strength, float strokeOpacity)
        {
            var marks = new Dictionary<TexturePaintDocument, TexturePaintSurface>();
            foreach (var item in multiTargets)
            {
                if (!item.Visible || item.Surface == null || item.Surface.Surface == null || item.Document == null || !item.Document.IsNormalMap) continue;
                TexturePaintSurface owner;
                if (!marks.TryGetValue(item.Document, out owner))
                {
                    owner = item.Surface; marks.Add(item.Document, owner);
                    owner.ClearStamp(item.Document.Width * item.Document.Height);
                }
                foreach (int work in item.Surface.ReliefPatternFill(item.Document, pattern, projection, strength, strokeOpacity, owner)) yield return work;
            }
        }
    }
}
