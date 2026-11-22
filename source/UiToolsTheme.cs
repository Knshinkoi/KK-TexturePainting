using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.84): styles for the redesigned "3. Paint tools" section: tool tiles,
    // cards with a colored top or left edge, card titles and on/off chips, each in the
    // chosen tool's accent color. Made on first use and kept per color.
    internal sealed partial class UiTheme
    {
        private readonly Dictionary<long, GUIStyle> toolStyles = new Dictionary<long, GUIStyle>();
        internal Texture2D IconChipOn, IconChipOff, IconFlip, IconFolder;

        private static long ToolKey(int kind, Color c)
        {
            return kind * 16777216L + Mathf.Clamp(Mathf.RoundToInt(c.r * 255), 0, 255) * 65536L + Mathf.Clamp(Mathf.RoundToInt(c.g * 255), 0, 255) * 256L + Mathf.Clamp(Mathf.RoundToInt(c.b * 255), 0, 255);
        }

        internal void PrepareToolStyles()
        {
            PrepareLayerStyles();
            if (IconChipOn != null) return;
            IconChipOn = Icon(new[] { 5, 12, 10, 17, 19, 7 }, Rgb(255, 255, 255));
            IconChipOff = Icon(new[] { 12, 6, 17, 8, 18, 12, 17, 16, 12, 18, 7, 16, 6, 12, 7, 8, 12, 6 }, Rgb(110, 120, 138));
            IconFlip = Icon(new[] { 12, 2, 12, 22, -1, -1, 2, 12, 8, 12, -1, -1, 5, 9, 2, 12, 5, 15, -1, -1, 16, 12, 22, 12, -1, -1, 19, 9, 22, 12, 19, 15 }, Rgb(207, 214, 226));
            IconFolder = Icon(new[] { 3, 6, 9, 6, 11, 8, 21, 8, 21, 19, 3, 19, 3, 6 }, Rgb(207, 214, 226));
        }

        // kind 0: colored top edge; 1: colored left edge; 2: plain.
        internal GUIStyle ToolCard(int kind, Color accent)
        {
            GUIStyle style; long key = ToolKey(kind, accent);
            if (toolStyles.TryGetValue(key, out style)) return style;
            Color fill = Rgb(15, 24, 36), line = Rgb(36, 50, 74);
            var tex = Texture(7, 7);
            for (int y = 0; y < 7; y++) for (int x = 0; x < 7; x++)
            {
                bool edge = x == 0 || x == 6 || y == 0 || y == 6;
                Color c = edge ? line : fill;
                if (kind == 0 && y >= 5) c = accent;
                if (kind == 1 && x <= 2) c = accent;
                tex.SetPixel(x, y, c);
            }
            tex.Apply();
            style = Panel(tex, new RectOffset(kind == 1 ? 12 : 9, 9, kind == 0 ? 9 : 7, 8), new RectOffset(0, 0, 3, 5));
            style.border = kind == 0 ? new RectOffset(1, 1, 2, 1) : kind == 1 ? new RectOffset(3, 1, 1, 1) : new RectOffset(1, 1, 1, 1);
            toolStyles[key] = style;
            return style;
        }

        internal GUIStyle ToolTitle(Color accent)
        {
            GUIStyle style; long key = ToolKey(3, accent);
            if (toolStyles.TryGetValue(key, out style)) return style;
            style = new GUIStyle(Skin.label);
            style.fontStyle = FontStyle.Bold; style.normal.textColor = Color.Lerp(accent, Color.white, .3f);
            style.wordWrap = false; style.padding = new RectOffset(1, 2, 0, 4);
            toolStyles[key] = style;
            return style;
        }

        // A tool tile; the picked tool is filled with a tint of its color and outlined in it.
        internal GUIStyle ToolTile(Color accent, bool on)
        {
            GUIStyle style; long key = ToolKey(on ? 5 : 4, accent);
            if (toolStyles.TryGetValue(key, out style)) return style;
            Color fill = on ? Color.Lerp(Rgb(18, 28, 43), accent, .22f) : Rgb(18, 28, 43);
            Color line = on ? accent : Rgb(42, 58, 85);
            style = new GUIStyle(Skin.button);
            States(style, Bordered(fill, line, 1), Bordered(Color.Lerp(fill, accent, .12f), Color.Lerp(line, accent, .6f), 1), Bordered(Color.Lerp(fill, accent, .3f), accent, 1),
                on ? Rgb(255, 255, 255) : Rgb(200, 208, 222));
            style.border = new RectOffset(1, 1, 1, 1); style.padding = new RectOffset(2, 2, 2, 2); style.margin = new RectOffset(2, 2, 2, 6);
            toolStyles[key] = style;
            return style;
        }

        // An on/off chip (a toggle): outlined in the accent color while on.
        internal GUIStyle ToolChip(Color accent)
        {
            GUIStyle style; long key = ToolKey(6, accent);
            if (toolStyles.TryGetValue(key, out style)) return style;
            style = new GUIStyle(Skin.button);
            Texture2D off = Bordered(Rgb(17, 27, 41), Rgb(48, 64, 92), 1), offHover = Bordered(Rgb(24, 36, 54), Rgb(80, 100, 132), 1);
            Texture2D on = Bordered(Color.Lerp(Rgb(17, 27, 41), accent, .2f), accent, 1), onHover = Bordered(Color.Lerp(Rgb(17, 27, 41), accent, .3f), Color.Lerp(accent, Color.white, .3f), 1);
            style.normal.background = off; style.hover.background = offHover; style.active.background = on; style.focused.background = offHover;
            style.onNormal.background = on; style.onHover.background = onHover; style.onActive.background = off; style.onFocused.background = onHover;
            foreach (var s in States(style)) s.textColor = Rgb(178, 188, 204);
            style.onNormal.textColor = style.onHover.textColor = style.onActive.textColor = style.onFocused.textColor = Rgb(255, 255, 255);
            style.border = new RectOffset(1, 1, 1, 1); style.imagePosition = ImagePosition.ImageLeft;
            style.padding = new RectOffset(7, 10, 4, 4); style.margin = new RectOffset(0, 6, 2, 4); style.wordWrap = false;
            toolStyles[key] = style;
            return style;
        }
    }
}
