using System;
using System.Reflection;
using UnityEngine;

namespace ClothingFitPreview
{
    internal static class ScaledWindowText
    {
        internal static float Scale = 1f;

        private static GUIStyle pixelStyle;
        private static Font defaultFont;
        private delegate Rect VisibleRectGetter();
        private static readonly VisibleRectGetter getVisibleRect = FindVisibleRect();

        // Unity 5.6 has no public getter for the current nested scroll/window clip.
        // Bind its read-only getter once. If it is unavailable, use Unity's normal drawing.
        private static VisibleRectGetter FindVisibleRect()
        {
            Type type = typeof(GUIUtility).Assembly.GetType("UnityEngine.GUIClip");
            if (type == null) return null;
            PropertyInfo property = type.GetProperty("visibleRect",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            MethodInfo getter = property == null ? null : property.GetGetMethod(true);
            if (getter == null) return null;
            return (VisibleRectGetter)Delegate.CreateDelegate(typeof(VisibleRectGetter), getter, false);
        }

        internal static bool TryDraw(Rect position, GUIContent content, GUIStyle style,
            bool hover, bool active, bool on, bool focus)
        {
            float scale = Scale;
            if (scale >= 1f || scale <= 0f || getVisibleRect == null || Event.current.type != EventType.Repaint ||
                style == null || content == null || content.image != null ||
                string.IsNullOrEmpty(content.text) || style.imagePosition == ImagePosition.ImageOnly ||
                position.width <= 0f || position.height <= 0f)
                return false;

            // Explicit point sizes inside rich text would also need to be rescaled.
            if (style.richText && content.text.IndexOf("<size", StringComparison.OrdinalIgnoreCase) >= 0)
                return false;

            Matrix4x4 previous = GUI.matrix;
            if (!Mathf.Approximately(previous.m00, scale) || !Mathf.Approximately(previous.m11, scale) ||
                !Mathf.Approximately(previous.m01, 0f) || !Mathf.Approximately(previous.m10, 0f))
                return false;

            Rect visible = getVisibleRect();
            if (style.clipping == TextClipping.Clip)
            {
                RectOffset overflow = style.overflow;
                if (position.xMax + overflow.right < visible.xMin || position.xMin - overflow.left > visible.xMax ||
                    position.yMax + overflow.bottom < visible.yMin || position.yMin - overflow.top > visible.yMax)
                    return true;
            }

            Font font = style.font;
            if (font == null) font = GUI.skin.font;
            if (font == null)
            {
                if (defaultFont == null) defaultFont = Resources.GetBuiltinResource<Font>("Arial.ttf");
                font = defaultFont;
            }
            if (font == null || !font.dynamic) return false;
            int baseSize = style.fontSize > 0 ? style.fontSize : font.fontSize;
            if (baseSize <= 0) return false;

            if (pixelStyle == null) pixelStyle = new GUIStyle();
            GUIStyle text = pixelStyle;
            text.font = font;
            text.fontSize = Mathf.Max(1, Mathf.RoundToInt(baseSize * scale));
            text.fontStyle = style.fontStyle;
            text.alignment = style.alignment;
            text.richText = style.richText;
            text.wordWrap = style.wordWrap;
            text.clipping = style.clipping;
            text.contentOffset = style.contentOffset * scale;
            RectOffset pad = style.padding, dest = text.padding;
            dest.left = Mathf.RoundToInt(pad.left * scale);
            dest.right = Mathf.RoundToInt(pad.right * scale);
            dest.top = Mathf.RoundToInt(pad.top * scale);
            dest.bottom = Mathf.RoundToInt(pad.bottom * scale);

            // Copy the native states so Unity resolves hover, press, focus, and toggle
            // colors in exactly the same order as the original control.
            text.normal = style.normal;
            if (hover) text.hover = style.hover;
            if (active) text.active = style.active;
            if (focus) text.focused = style.focused;
            if (on)
            {
                text.onNormal = style.onNormal;
                if (hover) text.onHover = style.onHover;
                if (active) text.onActive = style.onActive;
                if (focus) text.onFocused = style.onFocused;
            }

            Color background = GUI.backgroundColor;
            try
            {
                GUI.matrix = Matrix4x4.identity;
                // In 5.6, GUIToScreenPoint under a scaled matrix adds the scroll/window
                // offset AFTER scaling. The actual draw scales that offset as well.
                Vector2 origin = GUIUtility.GUIToScreenPoint(Vector2.zero);
                Vector2 first = previous.MultiplyPoint3x4(origin + position.min);
                Vector2 last = previous.MultiplyPoint3x4(origin + position.max);
                Vector2 clipFirst = previous.MultiplyPoint3x4(origin + visible.min);
                Vector2 clipLast = previous.MultiplyPoint3x4(origin + visible.max);
                // Text is rasterized relative to the current clip. A fractional clip
                // origin would soften every glyph again, even with a snapped text rect.
                clipFirst = RoundToPixels(clipFirst);
                clipLast = RoundToPixels(clipLast);
                Matrix4x4 pixels = Matrix4x4.Translate(clipFirst - (origin + visible.min));
                GUI.matrix = pixels;
                Vector2 localClipFirst = GUIUtility.ScreenToGUIPoint(clipFirst);
                Vector2 localClipLast = GUIUtility.ScreenToGUIPoint(clipLast);
                Rect clip = Rect.MinMaxRect(localClipFirst.x, localClipFirst.y, localClipLast.x, localClipLast.y);
                first = GUIUtility.ScreenToGUIPoint(RoundToPixels(first)) - localClipFirst;
                last = GUIUtility.ScreenToGUIPoint(RoundToPixels(last)) - localClipFirst;
                Rect physical = Rect.MinMaxRect(first.x, first.y, last.x, last.y);
                if (physical.width <= 0f || physical.height <= 0f) return false;
                if (style.wordWrap)
                {
                    float height = text.CalcHeight(content, physical.width);
                    float tolerance = Mathf.Max(2f, text.fontSize * 0.5f);
                    if (height > physical.height + tolerance &&
                        height > style.CalcHeight(content, position.width) * scale + tolerance)
                        return false;
                }

                GUI.matrix = previous;
                style.Draw(position, GUIContent.none, hover, active, on, focus);
                GUI.matrix = pixels;
                GUI.backgroundColor = Color.clear;
                GUI.BeginClip(clip);
                try
                {
                    text.Draw(physical, content, hover, active, on, focus);
                }
                finally { GUI.EndClip(); }
                return true;
            }
            finally
            {
                GUI.backgroundColor = background;
                GUI.matrix = previous;
            }
        }

        private static Vector2 RoundToPixels(Vector2 point)
        {
            return new Vector2(Mathf.Round(point.x), Mathf.Round(point.y));
        }
    }
}
