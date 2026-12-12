using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.54): seamless pattern fill. The current image brush repeats over
    // the garment laid out in 3D (each painted pixel looks up the pattern at its own
    // position on the character), not in the texture layout, so the pattern does not
    // break where the texture's pieces meet, and continues from one checked piece to
    // the next in multi-mesh painting.
    internal struct TexturePatternProjection
    {
        internal bool FromView;          // flat from the camera; otherwise from three sides
        internal bool Wrapped;
        internal bool Fabric;
        private Vector2 wrapCenter, wrapRadius, winding;
        internal float WrapLength; // By Claude (0.50.213): once around the fitted belt, in metres
        internal Vector3 Right, Up;      // camera axes for FromView
        internal float Width, Height;    // size of one repeat on the character, in meters
        internal float Cos, Sin;         // pattern rotation
        // By Claude (0.43.61): blend between the three sides (All around). 0 = soft (the
        // original |n|^4 weights), up to 1 = hard (each face takes only the side it faces
        // most: no doubled motifs, a visible cut where the surface turns).
        internal float Sharpness;

        // Tile coordinates of a point seen on one projection plane.
        internal Vector2 Tile(float s, float t)
        {
            float rs = s * Cos - t * Sin, rt = s * Sin + t * Cos;
            return new Vector2(rs / Width, rt / Height);
        }

        // Fit one belt to a horizontal slice through the garment. On a jacket
        // this measures the torso rather than the span of the extended sleeves.
        internal void FitWrap(List<TexturePaintSurface> pieces)
        {
            Bounds bounds = new Bounds();
            bool started = false;
            foreach (var piece in pieces)
                foreach (int i in piece.Triangles)
                {
                    Vector3 p = piece.Positions[i];
                    if (!started) { bounds = new Bounds(p, Vector3.zero); started = true; }
                    else bounds.Encapsulate(p);
                }
            if (!started) throw new InvalidOperationException("There are no visible faces to wrap.");
            Vector3 size = bounds.size;
            // A flat card or horizontal lid has no useful belt. Use its plane.
            if (Mathf.Min(size.x, Mathf.Min(size.y, size.z)) <= .01f * Mathf.Max(size.x, Mathf.Max(size.y, size.z)))
            {
                FromView = true;
                Right = size.x <= size.z && size.x <= size.y ? Vector3.forward : Vector3.right;
                Up = size.y < size.x && size.y <= size.z ? Vector3.forward : Vector3.up;
                return;
            }
            float mid = bounds.center.y;
            Vector2 low = new Vector2(float.PositiveInfinity, float.PositiveInfinity), high = -low;
            foreach (var piece in pieces)
            {
                int[] tri = piece.Triangles;
                for (int t = 0; t < tri.Length; t += 3)
                    for (int j = 0; j < 3; j++)
                    {
                        Vector3 a = piece.Positions[tri[t+j]], b = piece.Positions[tri[t+(j+1)%3]];
                        if ((a.y <= mid) == (b.y <= mid)) continue;
                        Vector3 p = a + (b-a) * ((mid-a.y)/(b.y-a.y));
                        low.x = Mathf.Min(low.x,p.x); low.y = Mathf.Min(low.y,p.z);
                        high.x = Mathf.Max(high.x,p.x); high.y = Mathf.Max(high.y,p.z);
                    }
            }
            if (high.x-low.x < .0001f || high.y-low.y < .0001f)
            {
                low = new Vector2(bounds.min.x, bounds.min.z);
                high = new Vector2(bounds.max.x, bounds.max.z);
            }
            wrapRadius = (high-low)*.5f; wrapCenter = (high+low)*.5f;
            float aRadius = wrapRadius.x, bRadius = wrapRadius.y;
            float wrapLength = Mathf.PI * (3*(aRadius+bRadius) - Mathf.Sqrt((3*aRadius+bRadius)*(aRadius+3*bRadius)));
            WrapLength = wrapLength; // By Claude (0.50.213)
            // A full turn must advance whole tiles on both axes, even with a
            // rotated or non-square stamp. The two sides of the closure then match.
            Vector2 ideal = Tile(wrapLength, 0);
            winding = new Vector2(Mathf.Round(ideal.x), Mathf.Round(ideal.y));
            if (winding.x == 0 && winding.y == 0)
            {
                if (Mathf.Abs(ideal.x) >= Mathf.Abs(ideal.y)) winding.x = Mathf.Sign(ideal.x);
                else winding.y = Mathf.Sign(ideal.y);
            }
            Wrapped = true;
        }

        // By Claude (0.50.213): the parts of WrapTile before repeats are applied: how far around the
        // belt (-0.5 to 0.5 of a turn) and how far along an outstretched sleeve (metres).
        internal void WrapParts(Vector3 point, out float turn, out float extension)
        {
            float dx = point.x-wrapCenter.x, x = dx/wrapRadius.x, z = (point.z-wrapCenter.y)/wrapRadius.y;
            turn = Mathf.Atan2(x,-z) / (2f*Mathf.PI);
            float reach = Mathf.Max(0, Mathf.Abs(dx) - 1.5f*wrapRadius.x);
            extension = Mathf.Sign(dx) * reach*reach / (reach + .25f*wrapRadius.x);
        }

        internal Vector2 WrapTile(Vector3 point)
        {
            float dx = point.x-wrapCenter.x, x = dx/wrapRadius.x, z = (point.z-wrapCenter.y)/wrapRadius.y;
            float turn = Mathf.Atan2(x,-z) / (2f*Mathf.PI);
            // Beyond the torso, advance along an outstretched sleeve. Base this
            // on lateral reach only: changing depth at the bust or hem must not
            // reverse the circumferential mapping across the front of the print.
            float reach = Mathf.Max(0, Mathf.Abs(dx) - 1.5f*wrapRadius.x);
            float extension = Mathf.Sign(dx) * reach*reach / (reach + .25f*wrapRadius.x);
            return winding*turn + Tile(extension,point.y);
        }
    }

    internal sealed partial class TexturePaintSurface
    {
        // Paints pattern coverage over this surface's faces (all faces, or only the
        // selected ones and the selected area, as Fill does). From three sides, each
        // face blends the views along the X, Y and Z axes by how much it faces each.
        internal IEnumerable<int> PatternFill(TexturePaintDocument document, TextureBrushShape pattern, TexturePatternProjection projection,
            Color color, bool useColors, int channels, float opacity, TexturePaintSurface sharedMarks = null, Vector2[] fabric = null)
        {
            if (Surface == null || pattern == null || projection.Width <= 0 || projection.Height <= 0) yield break;
            Color32 value = color;
            var marks = sharedMarks ?? this;
            if (sharedMarks == null) ClearStamp(document.Width * document.Height);
            float patternPixel = Mathf.Min(projection.Width / pattern.Width, projection.Height / pattern.Height); // meters per image pixel
            if (projection.Fabric && fabric == null) fabric = TexturePaintFabricPattern.TileCoordinates(this, projection);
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
                // Image pixels covered by one texel here (for the pre-shrunk copies).
                float texelArea = Mathf.Abs(det) * document.Width * document.Height;
                float pixelsPerTexel = texelArea > 0 ? Mathf.Sqrt(area / texelArea) / patternPixel : 1f;
                float wx = 0, wy = 0, wz = 1;
                Vector2 fabricA = Vector2.zero, fabricAB = Vector2.zero, fabricAC = Vector2.zero;
                if (fabric != null)
                {
                    fabricA = fabric[Triangles[t]];
                    fabricAB = fabric[Triangles[t+1]] - fabricA;
                    fabricAC = fabric[Triangles[t+2]] - fabricA;
                }
                else if (!projection.FromView && !projection.Wrapped)
                {
                    float ax = Mathf.Abs(normal.x), ay = Mathf.Abs(normal.y), az = Mathf.Abs(normal.z);
                    if (projection.Sharpness >= .999f)
                    {
                        // Hard: only the side this face looks at most.
                        wx = ax >= ay && ax >= az ? 1 : 0; wy = wx == 0 && ay >= az ? 1 : 0; wz = wx == 0 && wy == 0 ? 1 : 0;
                    }
                    else
                    {
                        // Soft at 0 (power 4, as before 0.43.61), sharper toward 1 (power up to 64).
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
                    int px = Mod(x, document.Width), py = Mod(y, document.Height);
                    if (!marks.Mark(py * document.Width + px)) continue;
                    if (!document.ColorAllowsPixel(px, py)) continue;
                    Vector3 point = pa * (1 - v - w) + pb * v + pc * w;
                    float coverage = 0, red = 0, green = 0, blue = 0;
                    if (fabric != null)
                        SamplePatternPlane(pattern, fabricA + v*fabricAB + w*fabricAC, 1f, pixelsPerTexel, ref coverage, ref red, ref green, ref blue);
                    else if (projection.Wrapped)
                        SamplePatternPlane(pattern, projection.WrapTile(point), 1f, pixelsPerTexel, ref coverage, ref red, ref green, ref blue);
                    else if (projection.FromView)
                        SamplePatternPlane(pattern, projection.Tile(Vector3.Dot(point, projection.Right), Vector3.Dot(point, projection.Up)), 1f, pixelsPerTexel, ref coverage, ref red, ref green, ref blue);
                    else
                    {
                        if (wx > .001f) SamplePatternPlane(pattern, projection.Tile(point.z, point.y), wx, pixelsPerTexel, ref coverage, ref red, ref green, ref blue);
                        if (wy > .001f) SamplePatternPlane(pattern, projection.Tile(point.x, point.z), wy, pixelsPerTexel, ref coverage, ref red, ref green, ref blue);
                        if (wz > .001f) SamplePatternPlane(pattern, projection.Tile(point.x, point.y), wz, pixelsPerTexel, ref coverage, ref red, ref green, ref blue);
                    }
                    if (coverage <= 0) continue;
                    byte r = value.r, g = value.g, bl = value.b;
                    if (useColors)
                    {
                        r = (byte)Mathf.Clamp(Mathf.RoundToInt(red / coverage), 0, 255);
                        g = (byte)Mathf.Clamp(Mathf.RoundToInt(green / coverage), 0, 255);
                        bl = (byte)Mathf.Clamp(Mathf.RoundToInt(blue / coverage), 0, 255);
                    }
                    document.PaintPixel(px, py, r, g, bl, value.a, channels, Mathf.Min(1f, coverage), opacity, false);
                }
            }
        }

        private static void SamplePatternPlane(TextureBrushShape pattern, Vector2 tile, float weight, float pixelsPerTexel,
            ref float coverage, ref float red, ref float green, ref float blue)
        {
            byte r, g, b;
            float sample = pattern.SampleTiled(tile.x, tile.y, pixelsPerTexel, out r, out g, out b) * weight;
            coverage += sample; red += r * sample; green += g * sample; blue += b * sample;
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private float patternSizeCm = 10f;
        private bool patternFromView;
        private const int FabricUvPatternLayout = 3;
        private int colorPatternLayout = FabricUvPatternLayout;
        private float patternBlendSharpness; // By Claude (0.43.61): 0 soft (default) .. 1 hard
        private bool showPatternFill;

        private static readonly GUIContent[] PatternProjectionContent = {
            new GUIContent("All around", "Lay the pattern over the garment from three sides (front/back, left/right, top/bottom), blended where the surface turns. Good for prints that should cover the whole piece evenly."),
            new GUIContent("From this view", "Lay the pattern flat from the current camera angle, like a projector. Good for a print you want straight as you see it, such as stripes on the front. Surfaces seen from the side are stretched.")
        };
        private static readonly GUIContent[] ColorPatternLayouts = {
            new GUIContent("Wrap around", "Wrap one continuous print around an upright garment. Repeats meet at the back. The size is approximate so a whole number of tiles fits around the body."),
            new GUIContent("Three sides", "The previous All around fill. Blend projections from three directions, with adjustable softness."),
            PatternProjectionContent[1],
            new GUIContent("Follow fabric UVs", "Repeat the image along each UV island, sized from the fabric in 3D. Good for sleeves and shoulders. The print can change direction or start at a different point where two islands meet.")
        };

        // Shown with the Paint tool when an image brush is loaded.
        private void DrawPatternFill(UiTheme theme)
        {
            if (tool != 0 || document == null) return;
            if (IsNormalTarget) { DrawReliefPatternFill(theme); return; } // By Claude (0.43.69)
            if (GUILayout.Button(new GUIContent((showPatternFill ? "▼  " : "▶  ") + "Seamless pattern fill",
                "Repeat the current image brush across the garment. Choose how the print follows the surface."))) showPatternFill = !showPatternFill;
            if (!showPatternFill) return;
            if (brushShape == null)
            {
                GUILayout.Label("Choose an image brush first. A black-and-white image fills with the paint color; an image brush with Keep original colors fills with its own colors. Tileable images repeat without visible joins.", theme.MeshDetail);
                return;
            }
            colorPatternLayout = GUILayout.Toolbar(colorPatternLayout, ColorPatternLayouts);
            DrawCategoryToolbarColors(ColorPatternLayouts, colorPatternLayout, theme);
            if (colorPatternLayout == FabricUvPatternLayout)
                GUILayout.Label("Follows each UV piece. Prints can meet at different points along a seam.", theme.MeshDetail);
            if (colorPatternLayout == 1)
            {
                int percent = Mathf.RoundToInt(patternBlendSharpness * 100);
                patternBlendSharpness = PaintSlider("Blend between sides: " + (percent <= 0 ? "Soft" : percent >= 100 ? "Hard" : percent + "% hard"),
                    patternBlendSharpness * 100, 0, 100, "%",
                    "All around lays the pattern from the front, the sides and above, and blends them where the surface turns. Soft blends over a wide band, which can show two faint, offset copies of a motif on diagonal surfaces. Higher values narrow the band; Hard uses only one side per face: every motif is single and sharp, with a visible cut where the surface turns.", theme, false) / 100f;
            }
            patternSizeCm = PaintSlider("Pattern size", patternSizeCm, 1, 100, " cm",
                "How big one repeat of the image is on the character. Brush rotation and Brush aspect ratio also turn and stretch the pattern.", theme, false);
            bool colored = PaintAcrossCheckedMeshes ? GroupBrushHasColors && MultiPaintsMainColor : UsesOriginalBrushColors;
            GUILayout.Label(colored ? "Uses the image's own colors and Stroke opacity." : "Uses the paint color and Stroke opacity.", theme.MeshDetail);
            bool before = GUI.enabled;
            if (PaintAcrossCheckedMeshes)
            {
                GUI.enabled = before && !Busy && multiTargets.Count > 0;
                if (GUILayout.Button(new GUIContent(HasCheckedPaintSelection() ? "Fill selection with pattern" : "Fill checked pieces with pattern",
                    "Fill the selected areas on the checked pieces. With no active selection, fill every visible checked piece. One Undo covers all of them."),
                    GUI.enabled ? theme.PendingWrappedButton : theme.WrappedButton)) // By Claude (0.43.55): orange, like other action buttons
                    Attempt(delegate { BeginPatternFill(); });
            }
            else
            {
                bool pixels = document.HasColorRestriction;
                GUI.enabled = before && !Busy && (!restrict || (surface != null && surface.SelectedFaces.Count > 0)) && (!pixels || document.ColorSelectionCount > 0);
                string label = pixels && restrict ? "Pattern where selections overlap" : restrict ? "Pattern on selected faces" : pixels ? "Pattern on selected area" : "Fill whole material with pattern";
                if (GUILayout.Button(new GUIContent(label,
                    "Fill with the pattern on the active layer, limited to the selected faces and selected area like Fill. With nothing selected, the whole material is filled. Undo is available."),
                    GUI.enabled ? theme.PendingWrappedButton : theme.WrappedButton)) // By Claude (0.43.55): orange
                    Attempt(delegate { BeginPatternFill(); });
            }
            GUI.enabled = before;
        }

        private TexturePatternProjection CurrentPatternProjection(bool fromView)
        {
            float size = Mathf.Max(.0001f, patternSizeCm / 100f);
            // By Claude (0.43.74): a repeat keeps the image's own proportions (times Brush aspect ratio).
            float imageAspect = brushShape != null ? brushShape.Width / (float)brushShape.Height : 1f;
            float aspect = Mathf.Clamp(brushAspect * imageAspect, .05f, 20f);
            float angle = brushRotation * Mathf.Deg2Rad;
            var projection = new TexturePatternProjection
            {
                Width = aspect >= 1 ? size * aspect : size, Height = aspect >= 1 ? size : size / aspect,
                Cos = Mathf.Cos(angle), Sin = Mathf.Sin(angle), FromView = fromView, Sharpness = patternBlendSharpness
            };
            if (fromView)
            {
                Camera camera = Camera.main;
                if (!camera) throw new InvalidOperationException("There is no camera to project the pattern from.");
                projection.Right = camera.transform.right; projection.Up = camera.transform.up;
            }
            return projection;
        }

        private void BeginPatternFill()
        {
            NotePaintForPathUndo(); // By Claude (0.43.65)
            if (brushShape == null) throw new InvalidOperationException("Choose an image brush first.");
            if (IsNormalTarget) throw new InvalidOperationException("Patterns are color images; normal maps store directions.");
            if (Busy || multiHistory.IsOpen) throw new InvalidOperationException("Let the current stroke finish first.");
            if (!enabled || !CanEditTarget || !textureGeometryReady) throw new InvalidOperationException("Turn editing on and wait for the garment to be ready.");
            TexturePatternProjection projection = CurrentPatternProjection(colorPatternLayout == 2);
            projection.Fabric = colorPatternLayout == FabricUvPatternLayout;
            if (colorPatternLayout == 0)
            {
                var pieces = new List<TexturePaintSurface>();
                if (PaintAcrossCheckedMeshes)
                {
                    foreach (var item in multiTargets)
                        if (item.Visible && item.Document != null && item.Surface != null && item.Surface.Surface != null && !pieces.Contains(item.Surface))
                            pieces.Add(item.Surface);
                }
                else if (surface != null && surface.Surface != null) pieces.Add(surface);
                projection.FitWrap(pieces);
            }
            TextureBrushShape pattern = brushShape;
            if (PaintAcrossCheckedMeshes)
            {
                BeginMultiStroke("Pattern fill");
                finishStroke = true;
                jobs.Enqueue(MultiPatternFill(pattern, projection, WorldBrushColor, MultiPaintsMainColor ? 7 : ChannelBits,
                    MultiPaintsMainColor && GroupBrushHasColors, opacity).GetEnumerator());
                return;
            }
            if (surface == null) return;
            if (document.Active.Locked || !document.Active.Visible) throw new InvalidOperationException("Choose an unlocked, visible painting layer.");
            SyncFaceRestriction();
            bool linked = PrepareCompanion();
            bool colored = UsesOriginalBrushColors;
            Color color = paintColor; int bits = ChannelBits; float strength = opacity;
            BeginModelPaintStroke("Pattern fill"); finishStroke = true;
            jobs.Enqueue(PatternFillLinked(pattern, projection, color, bits, colored, strength, linked).GetEnumerator());
        }

        private IEnumerable<int> PatternFillLinked(TextureBrushShape pattern, TexturePatternProjection projection, Color color, int bits, bool colored, float strength, bool linked)
        {
            foreach (int work in surface.PatternFill(document, pattern, projection, color, colored, bits, strength)) yield return work;
            if (linked) foreach (int work in companionSurface.PatternFill(document.Companion, pattern, projection, color, colored, 7, strength)) yield return work;
        }

        private IEnumerable<int> MultiPatternFill(TextureBrushShape pattern, TexturePatternProjection projection, Color color, int bits, bool colored, float strength)
        {
            // Pieces sharing one texture share their marks, so a pixel used by both is filled once.
            var marks = new Dictionary<TexturePaintDocument, TexturePaintSurface>();
            var fabric = new Dictionary<TexturePaintSurface,Vector2[]>();
            if (projection.Fabric)
            {
                var groups = new Dictionary<TexturePaintDocument,List<TexturePaintSurface>>();
                foreach (var item in multiTargets)
                {
                    if (!item.Visible || item.Document == null || item.Surface == null || item.Surface.Surface == null) continue;
                    List<TexturePaintSurface> group;
                    if (!groups.TryGetValue(item.Document, out group))
                        groups[item.Document] = group = new List<TexturePaintSurface>();
                    if (!group.Contains(item.Surface)) group.Add(item.Surface);
                }
                foreach (var group in groups.Values)
                    if (group.Count > 1) TexturePaintFabricPattern.FitShared(group, projection, fabric);
            }
            foreach (var item in multiTargets)
            {
                if (!item.Visible || item.Surface == null || item.Surface.Surface == null || item.Document == null) continue;
                TexturePaintSurface owner;
                if (!marks.TryGetValue(item.Document, out owner))
                {
                    owner = item.Surface; marks.Add(item.Document, owner);
                    owner.ClearStamp(item.Document.Width * item.Document.Height);
                }
                Vector2[] tiles;
                fabric.TryGetValue(item.Surface, out tiles);
                foreach (int work in item.Surface.PatternFill(item.Document, pattern, projection, color, colored, bits, strength, owner, tiles)) yield return work;
            }
        }
    }
}
