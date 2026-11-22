using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.30): "flow" drawing for the Paint toolbar's option row.
    // While it is active, the plugin's layout calls (Label, Toggle, Button,
    // slider...) place their controls left to right at fixed positions and wrap
    // to the next line when the row is full. The main window's own option code
    // runs unchanged, so the toolbar always shows the same options it does.
    // Nothing here uses Unity's automatic layout: every position is computed the
    // same way in every event, so the row cannot grow or shift by itself.
    internal static class UiFlow
    {
        internal const float LineHeight = 38f, LineGap = 6f, Gap = 12f, ControlHeight = 24f;
        internal static bool Active;
        internal static Rect LastRect;
        private static float left, right, top, x, y;
        private static bool hasPending, wantSeparator, hasSliderRect;
        private static GUIContent pendingLabel;
        private static GUIStyle pendingStyle;
        private static Rect sliderRect;
        private static bool sliderShort;
        private static readonly Dictionary<GUIStyle, GUIStyle> wrapped = new Dictionary<GUIStyle, GUIStyle>(), single = new Dictionary<GUIStyle, GUIStyle>();
        private static GUIStyle valueStyle;
        private static readonly GUIContent measure = new GUIContent();
        private static readonly FieldInfo optionType = typeof(GUILayoutOption).GetField("type", BindingFlags.NonPublic | BindingFlags.Instance);
        private static readonly FieldInfo optionValue = typeof(GUILayoutOption).GetField("value", BindingFlags.NonPublic | BindingFlags.Instance);

        internal static void Begin(float x0, float y0, float width)
        {
            Active = true; left = x = x0; top = y = y0; right = x0 + Math.Max(60f, width);
            hasPending = false; wantSeparator = false; hasSliderRect = false;
        }

        // Returns the height the flowed controls used.
        internal static float End()
        {
            Flush(); Active = false; hasSliderRect = false; wantSeparator = false;
            if (x > left) return y + LineHeight - top;
            return Math.Max(0f, y - LineGap - top);
        }

        // A thin divider before the next control, unless that control starts a line.
        internal static void Separator() { if (Active) { Flush(); wantSeparator = x > left; } }

        internal static Rect Place(float width, float height)
        {
            width = Mathf.Clamp(width, 4f, right - left); height = Mathf.Min(height, LineHeight);
            float separator = wantSeparator ? Gap : 0f;
            if (x > left && x + separator + width > right) { x = left; y += LineHeight + LineGap; separator = 0f; }
            if (separator > 0f && x > left)
            {
                if (Event.current.type == EventType.Repaint)
                {
                    Color previous = GUI.color; GUI.color = new Color(.16f, .26f, .4f, 1f);
                    GUI.DrawTexture(new Rect(x - Gap * .5f + separator * .5f, y + 4f, 1f, LineHeight - 8f), Texture2D.whiteTexture);
                    GUI.color = previous;
                }
                x += separator;
            }
            wantSeparator = false;
            Rect rect = new Rect(x, y + (LineHeight - height) * .5f, width, height);
            x += width + Gap; LastRect = rect; return rect;
        }

        // The toolbar's first row gives a slider its exact place this way.
        internal static void NextSlider(Rect rect, bool shortValue) { sliderRect = rect; sliderShort = shortValue; hasSliderRect = true; }
        internal static bool TakeSlider(out Rect rect, out bool shortValue)
        {
            rect = sliderRect; shortValue = sliderShort; bool had = hasSliderRect; hasSliderRect = false; return had;
        }

        private static GUIStyle Wrapped(GUIStyle source)
        {
            GUIStyle style;
            if (wrapped.TryGetValue(source, out style)) return style;
            style = new GUIStyle(source) { wordWrap = true, clipping = TextClipping.Clip, alignment = TextAnchor.MiddleLeft, stretchWidth = false, fixedWidth = 0, fixedHeight = 0 };
            style.margin = new RectOffset(0, 0, 0, 0);
            wrapped[source] = style; return style;
        }
        private static GUIStyle Single(GUIStyle source)
        {
            GUIStyle style;
            if (single.TryGetValue(source, out style)) return style;
            style = new GUIStyle(source) { wordWrap = false, clipping = TextClipping.Clip, alignment = TextAnchor.MiddleLeft, stretchWidth = false, fixedWidth = 0, fixedHeight = 0 };
            style.margin = new RectOffset(0, 0, 0, 0);
            single[source] = style; return style;
        }
        internal static GUIStyle ValueStyle
        {
            get
            {
                if (valueStyle == null) valueStyle = new GUIStyle(GUI.skin.label) { wordWrap = false, clipping = TextClipping.Clip, alignment = TextAnchor.MiddleRight };
                return valueStyle;
            }
        }
        internal static GUIStyle SingleLine(GUIStyle source) { return Single(source); }

        // The theme's sliders are 30 px tall for the main window. The toolbar
        // uses the same look at a smaller size so a name and its slider fit one line.
        internal const float SliderHeight = 18f;
        private static readonly Dictionary<GUIStyle, GUIStyle> slim = new Dictionary<GUIStyle, GUIStyle>();
        internal static GUIStyle SlimTrack(GUIStyle source)
        {
            GUIStyle style;
            if (slim.TryGetValue(source, out style)) return style;
            style = new GUIStyle(source) { fixedHeight = SliderHeight, margin = new RectOffset(0, 0, 0, 0), padding = new RectOffset(0, 0, 2, 2) };
            slim[source] = style; return style;
        }
        internal static GUIStyle SlimThumb(GUIStyle source)
        {
            GUIStyle style;
            if (slim.TryGetValue(source, out style)) return style;
            // Shares the source's textures, so a color-following thumb keeps following.
            style = new GUIStyle(source) { fixedWidth = 14f, fixedHeight = SliderHeight };
            slim[source] = style; return style;
        }

        internal static void Flush()
        {
            if (!hasPending) return;
            hasPending = false;
            GUIStyle style = Single(pendingStyle);
            float width = style.CalcSize(pendingLabel).x + 2f, limit = Math.Min(460f, right - left);
            if (width <= limit) { GUI.Label(Place(width, ControlHeight), pendingLabel, style); return; }
            // Long notes use two lines instead of one very wide one.
            width = Mathf.Min(right - left, Math.Max(limit, width * .5f + 48f));
            GUI.Label(Place(width, LineHeight), pendingLabel, Wrapped(pendingStyle));
        }

        private static float Option(GUILayoutOption[] options, int kind)
        {
            if (options == null || optionType == null || optionValue == null) return -1f;
            for (int i = 0; i < options.Length; i++)
            {
                if (options[i] == null) continue;
                try
                {
                    if (Convert.ToInt32(optionType.GetValue(options[i])) != kind) continue;
                    object value = optionValue.GetValue(options[i]);
                    if (value is float) return (float)value;
                }
                catch (Exception) { return -1f; }
            }
            return -1f;
        }

        private static Rect ControlRect(GUIContent content, GUIStyle style, GUILayoutOption[] options, float defaultHeight)
        {
            float width = Option(options, 0), height = Option(options, 1);
            if (width <= 0f)
            {
                bool empty = string.IsNullOrEmpty(content.text) && !content.image;
                width = empty ? 44f : style.CalcSize(content).x + 4f;
            }
            if (height <= 0f)
                height = style.fixedHeight > 0f ? style.fixedHeight : Mathf.Clamp(style.CalcHeight(content, width), Math.Min(defaultHeight, 22f), LineHeight);
            return Place(width, height);
        }

        internal static void Label(GUIContent content, GUIStyle style)
        {
            Flush();
            if (content == null || (string.IsNullOrEmpty(content.text) && !content.image)) return;
            pendingLabel = content; pendingStyle = style ?? GUI.skin.label; hasPending = true;
        }
        internal static void Label(Texture texture, GUIStyle style)
        {
            Flush(); if (!texture) return;
            float size = Math.Min(LineHeight, Math.Max(texture.width, texture.height));
            GUI.Label(Place(size, size), texture, style ?? GUI.skin.label);
        }
        internal static bool Button(GUIContent content, GUIStyle style, GUILayoutOption[] options)
        {
            Flush(); style = style ?? GUI.skin.button;
            return GUI.Button(ControlRect(content, style, options, 26f), content, style);
        }
        internal static bool RepeatButton(GUIContent content, GUIStyle style, GUILayoutOption[] options)
        {
            Flush(); style = style ?? GUI.skin.button;
            return GUI.RepeatButton(ControlRect(content, style, options, 26f), content, style);
        }
        internal static bool Toggle(bool value, GUIContent content, GUIStyle style, GUILayoutOption[] options)
        {
            Flush(); style = style ?? GUI.skin.toggle;
            return GUI.Toggle(ControlRect(content, style, options, ControlHeight), value, content, style);
        }
        internal static int Toolbar(int selected, GUIContent[] contents, GUIStyle style, GUILayoutOption[] options)
        {
            Flush(); style = style ?? GUI.skin.button;
            float each = 30f;
            for (int i = 0; i < contents.Length; i++) each = Math.Max(each, style.CalcSize(contents[i]).x + 6f);
            return GUI.Toolbar(Place(each * contents.Length, 26f), selected, contents, style);
        }
        internal static int SelectionGrid(int selected, GUIContent[] contents, int columns, GUIStyle style)
        {
            Flush(); style = style ?? GUI.skin.button;
            float each = 30f;
            for (int i = 0; i < contents.Length; i++) each = Math.Max(each, style.CalcSize(contents[i]).x + 6f);
            return GUI.SelectionGrid(Place(each * contents.Length, 26f), selected, contents, Math.Max(1, contents.Length), style);
        }
        internal static float HorizontalSlider(float value, float minimum, float maximum, GUIStyle slider, GUIStyle thumb)
        {
            slider = slider ?? GUI.skin.horizontalSlider; thumb = thumb ?? GUI.skin.horizontalSliderThumb;
            slider = SlimTrack(slider); thumb = SlimThumb(thumb);
            if (!hasPending)
            {
                Rect bare = Place(150f, SliderHeight);
                return GUI.HorizontalSlider(bare, value, minimum, maximum, slider, thumb);
            }
            // A label directly followed by a slider is one unit: name above, track below.
            hasPending = false;
            GUIStyle style = Single(pendingStyle);
            // By Claude (0.43.31): the width comes from the label with its digits
            // flattened to zeros, so the number can change while dragging without the
            // slider resizing, and a word after the value (for example "% of image
            // width") is measured in and not cut off.
            string text = pendingLabel.text ?? string.Empty;
            char[] flattened = text.ToCharArray();
            for (int i = 0; i < flattened.Length; i++) if (flattened[i] >= '0' && flattened[i] <= '9') flattened[i] = '0';
            measure.text = new string(flattened);
            float width = Mathf.Clamp(style.CalcSize(measure).x + 12f, 160f, 460f);
            Rect unit = Place(width, LineHeight);
            GUI.Label(new Rect(unit.x, unit.y, unit.width, 19f), pendingLabel, style);
            Rect track = new Rect(unit.x, unit.y + 20f, unit.width, SliderHeight);
            LastRect = track;
            return GUI.HorizontalSlider(track, value, minimum, maximum, slider, thumb);
        }
        internal static string TextField(string text, int max, GUIStyle style)
        {
            Flush(); style = style ?? GUI.skin.textField;
            Rect rect = Place(170f, ControlHeight);
            return max > 0 ? GUI.TextField(rect, text, max, style) : GUI.TextField(rect, text, style);
        }
        internal static Rect GetRect(float width, float height)
        {
            Flush(); return Place(Math.Max(width, 120f), Math.Max(4f, height));
        }
    }
}
