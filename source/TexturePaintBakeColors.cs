using System;
using System.Collections.Generic;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.94): bake effects can take their colors from the texture under them:
    // shading on red cloth is darker red, a highlight on a pink stripe lighter pink. The
    // colors are worked out from the current picture when the layer is made (the preview
    // re-applies them whenever these options change).
    internal static class BakeTextureColor
    {
        // A darker or lighter version of a texture color, with saturation and an optional tint.
        internal static Color32 Shift(byte r, byte g, byte b, bool lighter, float saturation, Color tint, float tintAmount)
        {
            Color c = new Color(r / 255f, g / 255f, b / 255f, 1);
            c = lighter ? c + (Color.white - c) * .65f : c * .28f;
            float lum = c.r * .299f + c.g * .587f + c.b * .114f;
            c = new Color(lum + (c.r - lum) * saturation, lum + (c.g - lum) * saturation, lum + (c.b - lum) * saturation, 1);
            if (tintAmount > 0) c = Color.Lerp(c, tint, tintAmount);
            return new Color32((byte)Mathf.Clamp(Mathf.RoundToInt(c.r * 255), 0, 255), (byte)Mathf.Clamp(Mathf.RoundToInt(c.g * 255), 0, 255),
                (byte)Mathf.Clamp(Mathf.RoundToInt(c.b * 255), 0, 255), 255);
        }

        // Layer tiles whose colors follow 'picture' (the texture under the new layer, RGBA).
        // signed (Top light): above half lighter, below half darker; otherwise 'lighter' decides.
        internal static Dictionary<int, byte[]> Tiles(float[] image, int w, int h, byte[] picture, bool signed, bool lighter, float saturation, Color tint, float tintAmount,
            float strength, Func<int, int, bool> allows)
        {
            int size = TexturePaintDocument.TileSize, columns = (w + size - 1) / size;
            var tiles = new Dictionary<int, byte[]>();
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    float o = image[i];
                    if (o < 0) continue; // not on the mesh
                    float amount; bool light = lighter;
                    if (signed) { float s = o * 2 - 1; amount = Mathf.Abs(s); light = s > 0; }
                    else amount = o;
                    int cover = Mathf.Clamp(Mathf.RoundToInt(amount * strength * 255), 0, 255);
                    if (cover == 0 || (allows != null && !allows(x, y))) continue;
                    Color32 c = Shift(picture[i * 4], picture[i * 4 + 1], picture[i * 4 + 2], light, saturation, tint, tintAmount);
                    int key = y / size * columns + x / size;
                    byte[] tile;
                    if (!tiles.TryGetValue(key, out tile)) tiles[key] = tile = new byte[TexturePaintDocument.TileBytes];
                    int at = (y % size * size + x % size) * 8;
                    tile[at] = c.r; tile[at + 1] = c.g; tile[at + 2] = c.b; tile[at + 3] = 255;
                    tile[at + 4] = tile[at + 5] = tile[at + 6] = (byte)cover;
                }
            return tiles;
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        // Per effect (same order as BakeLayerNames): colors from the texture, lighter, saturation %, tint %.
        private readonly bool[] bakeFromTexture = { true, true, false, true, true, true, true, false, true, true, false, false };
        private readonly bool[] bakeLighter = { false, true, false, false, false, true, false, false, true, false, true, true };
        private readonly float[] bakeSaturation = { 120f, 100f, 100f, 120f, 110f, 100f, 120f, 100f, 90f, 120f, 100f, 100f };
        private readonly float[] bakeTint = new float[BakeEffectContent.Length];
        // By Claude (0.43.95): the blend mode the baked layer gets (Normal, Multiply, Screen, Overlay, Soft light).
        private readonly int[] bakeBlend = { 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0 }; // Gloss starts with Screen.
        private static readonly GUIContent[] BakeBlendContent = {
            new GUIContent("Normal", "The baked layer covers what is under it."),
            new GUIContent("Multiply", "The baked layer darkens what is under it and lets the pattern show through. Repainting underneath updates it live. Pairs well with Single color shading."),
            new GUIContent("Screen", "The baked layer lightens what is under it. Good for highlights and glow."),
            new GUIContent("Overlay", "The baked layer adds contrast to what is under it."),
            new GUIContent("Soft light", "Soft light and shade over what is under it.")
        };
        private static readonly GUIContent[] BakeColorModeContent = {
            new GUIContent("Single color", "Use one color everywhere, chosen below."),
            new GUIContent("From the texture", "Use the colors already on the garment: a darker or lighter version of the color under each spot (shading on red cloth becomes darker red). Worked out when the layer is made; bake again after repainting underneath.")
        };
        private static readonly GUIContent[] BakeShiftContent = {
            new GUIContent("Darker", "A darker version of the color under each spot, like shadow."),
            new GUIContent("Lighter", "A lighter version of the color under each spot, like light.")
        };

        private void DrawBakeColorOptions(UiTheme theme, int effect)
        {
            bool gradient = effect == BakeOmbre && ombreTwoPoints;
            if (bakePreview != null || gradient || !BakeOutputsSelection)
            {
                bakeBlend[effect] = GUILayout.Toolbar(Mathf.Clamp(bakeBlend[effect], 0, 4), BakeBlendContent, theme.BakeSetting);
                if (!gradient && bakeBlend[effect] != 0 && bakeFromTexture[effect])
                    GUILayout.Label("Tip: with a blend mode, Single color usually works best (the mode already mixes with the colors under it).", theme.MeshDetail);
            }
            if (gradient) return;
            if (effect == BakePattern && patternPainted && !patternNone) return; // By Claude (0.50.5): the picture's own colors (0.50.8: not for No pattern)
            bool from = GUILayout.Toolbar(bakeFromTexture[effect] ? 1 : 0, BakeColorModeContent, theme.BakeSetting) == 1;
            bakeFromTexture[effect] = from;
            if (!from)
            {
                string label = effect == BakeCavity && CreaseShadows ? "Shadow color" : BakeColorLabels[effect];
                bakeColors[effect] = picker.Draw(BakeColorIds[effect], label, bakeColors[effect], theme, "Display color");
                return;
            }
            if (effect == BakeTopLight)
                GUILayout.Label("Lighter where the light falls, darker where it does not.", theme.MeshDetail);
            else
                bakeLighter[effect] = GUILayout.Toolbar(bakeLighter[effect] ? 1 : 0, BakeShiftContent, theme.BakeSetting) == 1;
            bakeSaturation[effect] = Mathf.Round(PaintSlider("Saturation", bakeSaturation[effect], 0, 200, "%", "How colorful the darker or lighter colors are: 100% keeps the texture's own, more makes shadows richer, less makes them grayer.", theme, false));
            bakeTint[effect] = Mathf.Round(PaintSlider("Tint", bakeTint[effect], 0, 100, "%", "Mix the colors toward the tint color below, for example a little blue for cool shadows or warm yellow for sunny highlights. 0% keeps the texture's own colors.", theme, false));
            if (bakeTint[effect] > 0)
                bakeColors[effect] = picker.Draw(BakeColorIds[effect], "Tint color", bakeColors[effect], theme, "Display color");
        }

        // Colors-from-texture part of the preview's look key.
        private int BakeColorModeKey(int effect)
        {
            unchecked
            {
                return ((bakeFromTexture[effect] ? 1 : 0) + (bakeLighter[effect] ? 2 : 0) + Mathf.RoundToInt(bakeSaturation[effect]) * 4 + Mathf.RoundToInt(bakeTint[effect]) * 4096) * 8 + bakeBlend[effect];
            }
        }
    }
}
