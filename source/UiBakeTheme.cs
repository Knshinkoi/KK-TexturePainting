using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.64): the Bake effects look agreed with the user. The effect buttons are tiles with an
    // icon, coloured in a repeating six-colour sequence (one colour per column, so both rows line up). Every
    // setting inside an effect uses one consistent steel-blue style: segmented choices (filled when chosen)
    // and outlined action buttons. Final actions (Preview, Keep, Discard, Bake) keep their own colours.
    internal sealed partial class UiTheme
    {
        internal GUIStyle[] BakeEffectTiles, BakeEffectTilesOn;
        internal Texture2D[] BakeEffectIcons, BakeEffectIconsOn;
        internal GUIStyle BakeSetting, BakeSettingOn, BakeSettingAction;

        // fill, outline, text (dark theme): rose, amber, green, teal, blue, violet
        private static readonly int[][] BakeTileColors = {
            new[] { 42, 21, 32, 168, 71, 110, 244, 163, 194 },
            new[] { 42, 29, 16, 176, 122, 42, 245, 194, 122 },
            new[] { 24, 36, 15, 111, 154, 46, 185, 221, 132 },
            new[] { 15, 36, 34, 46, 154, 140, 143, 224, 212 },
            new[] { 16, 32, 47, 58, 128, 192, 156, 202, 242 },
            new[] { 29, 22, 48, 122, 98, 200, 196, 181, 245 },
            new[] { 23, 36, 47, 91, 144, 173, 167, 220, 238 }
        };

        internal void PrepareBakeStyles()
        {
            if (BakeSetting != null) return;
            BakeEffectTiles = new GUIStyle[BakeTileColors.Length]; BakeEffectTilesOn = new GUIStyle[BakeTileColors.Length];
            for (int i = 0; i < BakeTileColors.Length; i++)
            {
                int[] c = BakeTileColors[i];
                Color fill = Rgb(c[0], c[1], c[2]), line = Rgb(c[3], c[4], c[5]), text = Rgb(c[6], c[7], c[8]);
                BakeEffectTiles[i] = BakeTile(fill, line, text, text);
                Color onFill = Color.Lerp(fill, line, .72f);
                BakeEffectTilesOn[i] = BakeTile(onFill, text, Color.white, Color.white);
            }
            BakeEffectIcons = new Texture2D[17]; BakeEffectIconsOn = new Texture2D[17]; // 0.50.248: + Water runs // By Claude (0.50.213): + Grid
            for (int k = 0; k < BakeEffectIcons.Length; k++)
            {
                int[] c = BakeTileColors[k == 14 ? 0 : k == 15 ? 1 : k == 16 ? 4 : k < 12 ? k % 6 : 6]; // By Claude (0.50.213): Grid in the amber column
                BakeEffectIcons[k] = BakeIcon(BakeIconStrokes(k), Rgb(c[6], c[7], c[8]));
                BakeEffectIconsOn[k] = BakeIcon(BakeIconStrokes(k), Color.white);
            }
            Color steelFill = Rgb(17, 27, 43), steelLine = Rgb(46, 69, 102), steelHover = Rgb(86, 128, 176), steelText = Rgb(165, 184, 208);
            Color chosenFill = Rgb(47, 111, 158), chosenLine = Rgb(140, 195, 240);
            BakeSetting = BakeSegment(steelFill, steelLine, steelHover, steelText, chosenFill, chosenLine);
            BakeSettingOn = BakeSegment(chosenFill, chosenLine, chosenLine, Color.white, chosenFill, chosenLine);
            BakeSettingAction = BakeSegment(Rgb(14, 24, 38), Rgb(58, 100, 145), steelHover, Rgb(176, 204, 232), chosenFill, chosenLine);
        }

        private GUIStyle BakeTile(Color fill, Color line, Color text, Color hoverText)
        {
            var style = ProjectStyle(Skin.button, fill, line, Color.Lerp(line, Color.white, .35f), text);
            style.alignment = TextAnchor.MiddleCenter;
            style.imagePosition = ImagePosition.ImageAbove;
            style.wordWrap = true;
            style.fontSize = Mathf.Max(11, Skin.button.fontSize - 1);
            style.padding = new RectOffset(4, 4, 5, 4);
            style.margin = new RectOffset(2, 2, 2, 2);
            style.hover.textColor = hoverText;
            return style;
        }

        // A choice: normal = steel outline; chosen (on) = filled steel blue with white text.
        private GUIStyle BakeSegment(Color fill, Color line, Color hover, Color text, Color chosenFill, Color chosenLine)
        {
            var style = ProjectStyle(Skin.button, fill, line, hover, text);
            var chosen = RoundedProjectSurface(chosenFill, chosenLine);
            foreach (var state in new[] { style.onNormal, style.onHover, style.onActive, style.onFocused }) { state.background = chosen; state.textColor = Color.white; }
            style.alignment = TextAnchor.MiddleCenter;
            style.wordWrap = true;
            style.padding = new RectOffset(6, 6, 5, 5);
            style.margin = new RectOffset(2, 2, 2, 2);
            return style;
        }

        // Thin line icons (24 x 24, y down), drawn in one colour with soft edges.
        private Texture2D BakeIcon(List<Vector2[]> strokes, Color color)
        {
            const int N = 24;
            var tex = Texture(N, N);
            for (int y = 0; y < N; y++)
                for (int x = 0; x < N; x++)
                {
                    var p = new Vector2(x + .5f, N - 1 - y + .5f);
                    float distance = 3f;
                    foreach (var stroke in strokes)
                        for (int i = 1; i < stroke.Length; i++)
                        {
                            Vector2 a = stroke[i - 1], edge = stroke[i] - a;
                            float t = edge.sqrMagnitude < 1e-6f ? 0 : Mathf.Clamp01(Vector2.Dot(p - a, edge) / edge.sqrMagnitude);
                            distance = Mathf.Min(distance, (p - a - edge * t).magnitude);
                        }
                    tex.SetPixel(x, y, new Color(color.r, color.g, color.b, Mathf.Clamp01(1.6f - distance)));
                }
            tex.filterMode = FilterMode.Bilinear; tex.wrapMode = TextureWrapMode.Clamp;
            tex.Apply(false, true);
            return tex;
        }

        private static Vector2[] Arc(float cx, float cy, float r, float from, float to, int steps)
        {
            var points = new Vector2[steps + 1];
            for (int i = 0; i <= steps; i++)
            {
                float a = Mathf.Deg2Rad * Mathf.Lerp(from, to, i / (float)steps);
                points[i] = new Vector2(cx + Mathf.Cos(a) * r, cy + Mathf.Sin(a) * r);
            }
            return points;
        }

        private static Vector2[] Line(params float[] xy)
        {
            var points = new Vector2[xy.Length / 2];
            for (int i = 0; i < points.Length; i++) points[i] = new Vector2(xy[i * 2], xy[i * 2 + 1]);
            return points;
        }

        // In the order of the effect tiles: row 1 then row 2.
        private static List<Vector2[]> BakeIconStrokes(int k)
        {
            var s = new List<Vector2[]>();
            switch (k)
            {
                case 0: // Shading: a fold with its shadow
                    s.Add(Arc(12, 8, 8, 0, 180, 16)); s.Add(Arc(12, 8, 4.5f, 20, 160, 10)); s.Add(Line(4, 8, 20, 8)); break;
                case 1: // Edge highlights: a small sun
                    s.Add(Arc(12, 12, 3.6f, 0, 360, 16));
                    for (int i = 0; i < 8; i++) { float a = i * Mathf.PI / 4; s.Add(Line(12 + Mathf.Cos(a) * 6.5f, 12 + Mathf.Sin(a) * 6.5f, 12 + Mathf.Cos(a) * 9.5f, 12 + Mathf.Sin(a) * 9.5f)); }
                    break;
                case 2: // Dirt lines: a scribbled crease
                    s.Add(Line(3, 15, 7, 8, 11, 16, 15, 8, 19, 16, 21, 12)); break;
                case 3: // Top light: light falling on a surface
                    s.Add(Line(12, 3, 12, 15)); s.Add(Line(8, 11, 12, 15, 16, 11)); s.Add(Line(4, 20, 20, 20)); break;
                case 4: // Thickness glow: a glow inside a shape
                    s.Add(Line(4, 4, 20, 4, 20, 20, 4, 20, 4, 4)); s.Add(Line(8.5f, 8.5f, 15.5f, 8.5f, 15.5f, 15.5f, 8.5f, 15.5f, 8.5f, 8.5f)); break;
                case 5: // Gloss accents: a gem with a glint
                    s.Add(Line(12, 3, 20, 12, 12, 21, 4, 12, 12, 3)); s.Add(Line(9, 9, 11, 7)); break;
                case 6: // Stitches: a dashed seam
                    s.Add(Line(3, 20, 6, 17)); s.Add(Line(8.5f, 14.5f, 11.5f, 11.5f)); s.Add(Line(14, 9, 17, 6)); s.Add(Line(19, 4, 21, 2)); break;
                case 7: // Hem fade: lines fading out
                    s.Add(Line(3, 6, 21, 6)); s.Add(Line(6, 12, 18, 12)); s.Add(Line(9, 18, 15, 18)); break;
                case 8: // Ombre: a swatch with a gradient
                    s.Add(Line(4, 4, 20, 4, 20, 20, 4, 20, 4, 4)); s.Add(Line(4, 12, 12, 4)); s.Add(Line(4, 20, 20, 4)); s.Add(Line(12, 20, 20, 12)); break;
                case 9: // Dust: specks
                    float[] specks = { 5, 6, 12, 4, 18, 8, 8, 13, 15, 15, 6, 19, 19, 19, 12, 11 };
                    for (int i = 0; i < specks.Length; i += 2) s.Add(Line(specks[i] - .9f, specks[i + 1], specks[i] + .9f, specks[i + 1]));
                    break;
                case 10: // Wet: a drop
                    var drop = new List<Vector2> { new Vector2(12, 3) };
                    drop.AddRange(Arc(12, 14.5f, 6, -30, 210, 18));
                    drop.Add(new Vector2(12, 3));
                    s.Add(drop.ToArray()); break;
                case 12: // Raised cross-section
                    s.Add(Line(2,17, 6,17, 9,9, 15,9, 18,17, 22,17)); s.Add(Line(4,20,20,20)); break;
                case 13: // Fine grain
                    for (int row=0; row<4; row++) for (int col=0; col<4; col++)
                    {
                        float x=4+col*5+(row%2), y=4+row*5+(col%2);
                        s.Add(Line(x,y,x+1+(col+row)%2,y));
                    }
                    break;
                case 14: // Two surfaces with detail projected onto the upper one
                    s.Add(Line(3,8, 8,8, 11,5, 14,8, 21,8));
                    s.Add(Line(3,20, 8,20, 11,17, 14,20, 21,20));
                    s.Add(Line(17,16, 17,11)); s.Add(Line(14,14, 17,11, 20,14)); break;
                case 16: // By Claude (0.50.248): Water runs, a drop with a run above it
                    s.Add(Line(12, 3, 12.6f, 7, 11.6f, 10, 12, 12));
                    s.Add(Line(12, 12, 8.6f, 16.5f, 9, 19.6f, 12, 21, 15, 19.6f, 15.4f, 16.5f, 12, 12)); break;
                case 15: // By Claude (0.50.213): Grid, a square of nine cells
                    s.Add(Line(4, 4, 20, 4, 20, 20, 4, 20, 4, 4));
                    s.Add(Line(9.33f, 4, 9.33f, 20)); s.Add(Line(14.67f, 4, 14.67f, 20));
                    s.Add(Line(4, 9.33f, 20, 9.33f)); s.Add(Line(4, 14.67f, 20, 14.67f)); break;
                default: // Pattern border: a pattern along an edge
                    var wave = new Vector2[13];
                    for (int i = 0; i < wave.Length; i++) wave[i] = new Vector2(3 + i * 1.5f, 10 + Mathf.Sin(i * Mathf.PI / 3) * 3.5f);
                    s.Add(wave); s.Add(Line(3, 18, 21, 18)); break;
            }
            return s;
        }
    }
}
