using System;
using System.Collections.Generic;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.91): how a selected area is shown on the meshes and in the 2D view.
    // The grid hid thin details (a 1-pixel line could fall between grid lines), so the
    // default is now an outline of every edge pixel plus a light tint inside.
    //   0 Outline + tint, 1 Two-tone outline (black / white, visible on any fabric),
    //   2 Tint only, 3 Grid (the earlier look).
    // The picture is baked into an RGBA texture (colors and opacity included).
    internal static class SelectionLook
    {
        internal static void Build(byte[] mask, int w, int h, int style, Color outline, Color fill, float opacity, int thickness, int period, byte[] rgba)
        { Build(mask, w, h, style, outline, fill, opacity, thickness, period, rgba, 0, 0, w - 1, h - 1); }

        // By Claude (0.47.2): only the pixels from (x0, y0) to (x1, y1) (clamped).
        internal static void Build(byte[] mask, int w, int h, int style, Color outline, Color fill, float opacity, int thickness, int period, byte[] rgba, int x0, int y0, int x1, int y1)
        { Build(mask, w, h, style, outline, fill, opacity, thickness, period, rgba, x0, y0, x1, y1, null); }

        // By Claude (0.49.5): 'covered' (one bit per pixel, or null) marks the pixels the mesh covers.
        // Pixels outside it (the gaps between UV pieces, where a UV seam splits the surface) never make
        // an outline: the selection only "ends" where it meets unselected pixels of the mesh itself.
        // An outside pixel touching a selected pixel takes the inside look, so the seam shows no gap.
        internal static bool Inside(uint[] inside, int i) { return inside == null || ((inside[i >> 5] >> (i & 31)) & 1u) != 0; }
        internal static void Build(byte[] mask, int w, int h, int style, Color outline, Color fill, float opacity, int thickness, int period, byte[] rgba, int x0, int y0, int x1, int y1, uint[] covered)
        {
            if (covered != null && covered.Length < (mask.Length + 31) / 32) covered = null;
            x0 = Math.Max(0, x0); y0 = Math.Max(0, y0); x1 = Math.Min(w - 1, x1); y1 = Math.Min(h - 1, y1);
            Color32 line = outline, inside = fill;
            byte fillAlpha = (byte)Mathf.Clamp(Mathf.RoundToInt(opacity * 255), 0, 255);
            byte tintAlpha = (byte)Mathf.Clamp(Mathf.RoundToInt(opacity * 255 * .5f), 0, 255);
            // Edge band: selected pixels within 'thickness' pixels of an unselected one.
            // 1 px (the default) is checked directly; thicker bands use the shrink distance.
            int band = Math.Max(1, Math.Min(3, thickness));
            byte[] core = null;
            if ((style == 0 || style == 1) && band > 1)
            {
                byte[] source = mask;
                if (covered != null) // outside pixels count as selected, so no band forms along a seam
                {
                    source = (byte[])mask.Clone();
                    for (int i = 0; i < source.Length; i++) if (source[i] == 0 && !Inside(covered, i)) source[i] = 255;
                }
                core = SelectionCleanup.Shrink(source, w, h, band);
            }
            int gridLine = Math.Max(1, period / 10);
            for (int y = y0; y <= y1; y++)
            {
                bool gridRow = style == 3 && y % period < gridLine;
                for (int x = x0, i = y * w + x0; x <= x1; x++, i++)
                {
                    int at = i * 4;
                    bool extended = false;
                    if (mask[i] == 0)
                    {
                        extended = covered != null && !Inside(covered, i) &&
                            ((x > 0 && mask[i - 1] != 0) || (x + 1 < w && mask[i + 1] != 0) || (y > 0 && mask[i - w] != 0) || (y + 1 < h && mask[i + w] != 0));
                        if (!extended) { rgba[at] = rgba[at + 1] = rgba[at + 2] = rgba[at + 3] = 0; continue; }
                    }
                    Color32 c; byte a;
                    if (style == 3)
                    {
                        if (gridRow || x % period < gridLine) { c = inside; a = fillAlpha; }
                        else { rgba[at] = rgba[at + 1] = rgba[at + 2] = rgba[at + 3] = 0; continue; }
                    }
                    else if (style == 2) { c = inside; a = fillAlpha; }
                    else if (!extended && (core != null ? core[i] == 0 :
                        (x > 0 && mask[i - 1] == 0 && Inside(covered, i - 1)) || (x + 1 < w && mask[i + 1] == 0 && Inside(covered, i + 1)) ||
                        (y > 0 && mask[i - w] == 0 && Inside(covered, i - w)) || (y + 1 < h && mask[i + w] == 0 && Inside(covered, i + w)))) // edge
                    {
                        if (style == 1) { byte v = ((x + y) / 3) % 2 == 0 ? (byte)255 : (byte)16; c = new Color32(v, v, v, 255); }
                        else c = line;
                        a = 255;
                    }
                    else if (style == 1) { c = new Color32(255, 255, 255, 255); a = tintAlpha; }
                    else { c = inside; a = fillAlpha; }
                    rgba[at] = c.r; rgba[at + 1] = c.g; rgba[at + 2] = c.b; rgba[at + 3] = a;
                }
            }
        }

        // Changes whenever anything that affects the picture changes.
        internal static int Signature(int style, Color outline, Color fill, float opacity, int thickness, int period)
        {
            unchecked
            {
                int s = style * 31 + thickness;
                s = s * 397 + ((Color32)outline).GetHashCodeFixed();
                s = s * 397 + ((Color32)fill).GetHashCodeFixed();
                s = s * 397 + Mathf.RoundToInt(opacity * 1000);
                return s * 397 + (style == 3 ? period : 0);
            }
        }

        private static int GetHashCodeFixed(this Color32 c) { return c.r | c.g << 8 | c.b << 16 | c.a << 24; }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private bool selectionLookOpen;
        private int selectionLookStyle;
        private const float DefaultSelectionOutlineWidth = 1f;
        private const float DefaultSelectionFillOpacity = .04f;
        private float selectionOutlineWidth = DefaultSelectionOutlineWidth;
        private float colorSelectionOpacity = DefaultSelectionFillOpacity;
        private const string SelectionOutlineColorId = "texture-paint-selection-outline";
        private static readonly GUIContent[] SelectionLookContent = {
            new GUIContent("Outline + tint", "A solid line on every edge pixel of the selection and a light tint inside. Thin lines and single pixels stay visible, and you see exactly where the selection ends."),
            new GUIContent("Two-tone outline", "A black and white edge that shows on light and dark fabric alike, with a faint tint inside."),
            new GUIContent("Tint only", "Fill the selected area with a see-through color, without an edge line. Calm for large areas."),
            new GUIContent("Grid", "The earlier look: grid lines inside the selected area. Very thin details can fall between the lines.")
        };
        private Color SelectionOutlineColor
        {
            get { return ColorPreferences.Get(SelectionOutlineColorId, new Color(1f, .55f, 0f, 1f)); }
            set { ColorPreferences.Set(SelectionOutlineColorId, value); }
        }
        private int SelectionLookPeriod(int width, int height) { return Math.Max(4, (int)Math.Round(Math.Min(width, height) / (double)colorSelectionGridDensity)); }
        private int SelectionLookSignature(int period)
        {
            return SelectionLook.Signature(selectionLookStyle, SelectionOutlineColor, SelectionGridColor, colorSelectionOpacity, Mathf.RoundToInt(selectionOutlineWidth), period);
        }
        private void BuildSelectionLook(byte[] mask, int w, int h, int period, byte[] rgba, uint[] inside = null)
        {
            SelectionLook.Build(mask, w, h, selectionLookStyle, SelectionOutlineColor, SelectionGridColor, colorSelectionOpacity, Mathf.RoundToInt(selectionOutlineWidth), period, rgba, 0, 0, w - 1, h - 1, inside);
        }

        // By Claude (0.49.5): the pixels the shown meshes cover in this texture (all checked meshes
        // sharing it in multi-mesh), or null when unknown. Cached by the surfaces.
        private readonly List<uint[]> insideParts = new List<uint[]>();
        private uint[] insideUnion; private readonly List<uint[]> insideUnionParts = new List<uint[]>();
        private uint[] SelectionInsideMask(TexturePaintDocument doc)
        {
            if (doc == null) return null;
            insideParts.Clear();
            try
            {
                if (!PaintAcrossCheckedMeshes) { if (surface != null && doc == document && surface.Triangles != null && surface.UV != null) insideParts.Add(surface.PaintedTexelMask(doc.Width, doc.Height)); }
                else foreach (var item in multiTargets)
                    if (item.Document == doc && item.Surface != null && item.Surface.Triangles != null && item.Surface.UV != null)
                    { uint[] part = item.Surface.PaintedTexelMask(doc.Width, doc.Height); if (!insideParts.Contains(part)) insideParts.Add(part); }
            }
            catch (Exception) { return null; } // a heavily repeated mapping: show the plain picture
            if (insideParts.Count == 0) return null;
            if (insideParts.Count == 1) return insideParts[0];
            bool same = insideUnion != null && insideUnionParts.Count == insideParts.Count;
            for (int i = 0; same && i < insideParts.Count; i++) same = ReferenceEquals(insideUnionParts[i], insideParts[i]);
            if (same) return insideUnion;
            var union = new uint[insideParts[0].Length];
            foreach (var part in insideParts) for (int i = 0; i < union.Length && i < part.Length; i++) union[i] |= part[i];
            insideUnion = union; insideUnionParts.Clear(); insideUnionParts.AddRange(insideParts);
            return union;
        }

        // "Show selected area" and the Selection display fold-out. Not shown for Face selection
        // (faces have their own edge display).
        private void DrawSelectionDisplayOptions(UiTheme theme)
        {
            showColorSelection = GUILayout.Toggle(showColorSelection, new GUIContent("Show selected area", "Mark the selected pixels on the mesh and in the 2D view. Choose how under Selection display. This changes only the guide, not the selection."));
            if (showColorSelection)
                selectionLookOpen = GUILayout.Toggle(selectionLookOpen, new GUIContent((selectionLookOpen ? "▼  " : "▶  ") + "Selection display", "Choose how the selected area looks: outline, tint or grid, with your colors, thickness and opacity."), GUI.skin.button);
            if (!showColorSelection || !selectionLookOpen)
            {
                if (picker.OpenId == SelectionGridColorPreference || picker.OpenId == SelectionOutlineColorId) picker.Close();
                return;
            }
            GUILayout.BeginVertical(theme.OptionPanel);
            int style = GUILayout.Toolbar(Mathf.Clamp(selectionLookStyle, 0, 3), SelectionLookContent);
            if (style != selectionLookStyle) { selectionLookStyle = style; colorDisplayDirty = true; colorDisplayRefreshAt = 0; }
            if ((style != 0 && picker.OpenId == SelectionOutlineColorId) ||
                (style == 1 && picker.OpenId == SelectionGridColorPreference)) picker.Close();
            if (selectionLookStyle == 0)
                SelectionOutlineColor = picker.Draw(SelectionOutlineColorId, "Outline color", SelectionOutlineColor, theme, "Display color");
            if (selectionLookStyle <= 1)
                selectionOutlineWidth = Mathf.Round(PaintSlider("Outline thickness", selectionOutlineWidth, 1, 3, " px", "How many texture pixels wide the edge line is, inside the selection.", theme, false));
            if (selectionLookStyle != 1)
                SelectionGridColor = picker.Draw(SelectionGridColorPreference, selectionLookStyle == 3 ? "Grid color" : "Fill color", SelectionGridColor, theme, "Display color");
            colorSelectionOpacity = PaintSlider(selectionLookStyle == 3 ? "Grid opacity" : "Fill opacity", colorSelectionOpacity * 100, 0, 100, "%",
                selectionLookStyle == 3 ? "How strongly the grid lines show." : "How strongly the inside of the selection is tinted. The outline always shows fully.", theme, false) / 100;
            if (selectionLookStyle == 3)
                colorSelectionGridDensity = PaintSlider("Grid density", colorSelectionGridDensity, 32, MaxColorSelectionGridDensity, "", "Starts at the densest grid. Lower it to spread the lines out.", theme, false);
            GUILayout.EndVertical();
        }
    }
}
