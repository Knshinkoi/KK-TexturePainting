using System;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.27): icons for the detachable Paint toolbar. They reuse the
    // cursor family's 28-unit glyphs, pale fill, dark edge and cyan accent, so
    // the toolbar and the pointer reminders look like one set. Each icon is made
    // once, cached, and released together with the cursor icons.
    internal enum ToolbarGlyph
    {
        Paint, Eraser, Smear, Select, Eyedropper, Mirror, Eye, EyeHidden,
        Undo, Redo, Steady, Straight, Add, Dock, Detach, Original, Fill, Pen,
        Blur, // By Claude (0.43.55)
        Path, // By Claude (0.43.62)
        PaintCurve, PaintRectangle, PaintEllipse, DragFill, Spray, PaintBrushShape
    }

    internal static partial class ToolCursorBadge
    {
        private static readonly Texture2D[] toolbarIcons = new Texture2D[Enum.GetValues(typeof(ToolbarGlyph)).Length];

        internal static Texture2D ToolbarIcon(ToolbarGlyph glyph)
        {
            int index = (int)glyph;
            if (index < 0 || index >= toolbarIcons.Length) return null;
            if (toolbarIcons[index]) return toolbarIcons[index];
            var texture = new Texture2D(Side, Side, TextureFormat.RGBA32, false);
            texture.name = "Clothing Fit toolbar " + glyph;
            texture.hideFlags = HideFlags.HideAndDontSave;
            texture.filterMode = FilterMode.Bilinear;
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.SetPixels32(BuildToolbarPixels(glyph));
            texture.Apply(false, true);
            toolbarIcons[index] = texture;
            return texture;
        }

        internal static void ReleaseToolbarIcons()
        {
            for (int i = 0; i < toolbarIcons.Length; i++)
            {
                if (toolbarIcons[i]) UnityEngine.Object.Destroy(toolbarIcons[i]);
                toolbarIcons[i] = null;
            }
            if (roundBrush) UnityEngine.Object.Destroy(roundBrush);
            roundBrush = null;
        }

        // Pure raster math, like BuildPixels, so it can be checked outside the game.
        internal static Color32[] BuildToolbarPixels(ToolbarGlyph glyph)
        {
            switch (glyph)
            {
                case ToolbarGlyph.Paint: return BuildPixels(ToolCursorKind.Paint, false);
                case ToolbarGlyph.Eraser: return BuildPixels(ToolCursorKind.Eraser, false);
                case ToolbarGlyph.Smear: return BuildPixels(ToolCursorKind.Smear, false);
                case ToolbarGlyph.Blur: return BuildPixels(ToolCursorKind.Blur, false);
                case ToolbarGlyph.Path: return BuildPixels(ToolCursorKind.Path, false); // By Claude (0.43.62)
                case ToolbarGlyph.Select: return BuildPixels(ToolCursorKind.Select, false);
                case ToolbarGlyph.Eyedropper: return BuildPixels(ToolCursorKind.Eyedropper, false);
                case ToolbarGlyph.Mirror: return BuildPixels(ToolCursorKind.MirrorPosition, false);
                case ToolbarGlyph.EyeHidden: return BuildPixels(ToolCursorKind.LayerHidden, false);
            }
            var pixels = new Color32[Side * Side];
            for (int y = 0; y < Side; y++) for (int x = 0; x < Side; x++)
            {
                Vector2 p = new Vector2((x + .5f) * .5f, (y + .5f) * .5f);
                float distance = ToolbarDistance(glyph, p);
                Color color = distance <= 0 ? ToolbarFill(glyph, p) : Dark;
                color.a = Clamp((1.15f - distance) * 2);
                pixels[(Side - y - 1) * Side + x] = color;
            }
            return pixels;
        }

        // By Claude (0.43.30): a tilted paint bucket with a drip, and a pen with a colored tip.
        private static readonly Vector2[] Bucket = Points(5,13, 14,4, 23,13, 14,22);
        private static readonly Vector2[] PenShape = Points(18,3, 25,10, 12,23, 5,23, 5,16);
        private static readonly Vector2[] DragPointer = Points(13,13, 26,18, 20,20, 18,26);
        private static Texture2D roundBrush;

        // A soft round dot: the toolbar's picture for the round brush.
        internal static Texture2D ToolbarRoundBrush()
        {
            if (roundBrush) return roundBrush;
            const int size = 48;
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            texture.name = "Clothing Fit toolbar round brush";
            texture.hideFlags = HideFlags.HideAndDontSave;
            texture.filterMode = FilterMode.Bilinear;
            texture.wrapMode = TextureWrapMode.Clamp;
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
            {
                float dx = x + .5f - size * .5f, dy = y + .5f - size * .5f;
                float distance = (float)Math.Sqrt(dx * dx + dy * dy) / (size * .5f - 2f);
                float alpha = Clamp((1f - distance) * 2.2f);
                pixels[y * size + x] = new Color(.93f, .95f, .98f, alpha);
            }
            texture.SetPixels32(pixels);
            texture.Apply(false, true);
            roundBrush = texture;
            return texture;
        }

        private static float Arc(Vector2 p, float x, float y, float radius, float fromDegrees, float toDegrees, float width)
        {
            float distance = 100;
            const int steps = 24;
            for (int i = 0; i < steps; i++)
            {
                double a = (fromDegrees + (toDegrees - fromDegrees) * i / steps) * Math.PI / 180;
                double b = (fromDegrees + (toDegrees - fromDegrees) * (i + 1) / steps) * Math.PI / 180;
                distance = Min(distance, Segment(p, x + radius * (float)Math.Cos(a), y + radius * (float)Math.Sin(a),
                    x + radius * (float)Math.Cos(b), y + radius * (float)Math.Sin(b)) - width);
            }
            return distance;
        }

        private static float UndoArrow(Vector2 p)
        {
            float distance = Arc(p, 15, 15, 8, 150, 400, 1.5f);
            float ax = 15 + 8 * (float)Math.Cos(150 * Math.PI / 180), ay = 15 + 8 * (float)Math.Sin(150 * Math.PI / 180);
            return Min(distance, Polygon(p, new[] { new Vector2(ax - 5, ay - 2.5f), new Vector2(ax + 4.5f, ay - 3.5f), new Vector2(ax, ay + 5) }));
        }

        private static float Frame(Vector2 p, float x0, float y0, float x1, float y1)
        {
            return Math.Max(Box(p, x0, y0, x1, y1, 1.5f), -Box(p, x0 + 2.5f, y0 + 5, x1 - 2.5f, y1 - 2.5f, 0));
        }

        private static float ToolbarDistance(ToolbarGlyph glyph, Vector2 p)
        {
            switch (glyph)
            {
                case ToolbarGlyph.Eye: return Eye(p);
                case ToolbarGlyph.Undo: return UndoArrow(p);
                case ToolbarGlyph.Redo: return UndoArrow(new Vector2(28 - p.x, p.y));
                case ToolbarGlyph.Steady:
                    float wave = 100;
                    for (int i = 0; i < 10; i++)
                    {
                        float a = 3 + i, b = a + 1;
                        wave = Min(wave, Segment(p, a, 17 + 3 * (float)Math.Sin((a - 3) * 1.2f), b, 17 + 3 * (float)Math.Sin((b - 3) * 1.2f)) - 1.3f);
                    }
                    return Min(wave, Segment(p, 13, 17, 25, 8) - 1.6f);
                case ToolbarGlyph.Straight:
                    return Min(Segment(p, 6, 22, 22, 6) - 1.3f, Min(Circle(p, 5, 23, 3), Circle(p, 23, 5, 3)));
                case ToolbarGlyph.PaintCurve:
                    return Min(Arc(p, 23, 23, 18, 180, 270, 1.3f), Min(Circle(p, 5, 23, 3), Circle(p, 23, 5, 3)));
                case ToolbarGlyph.Spray:
                    float can = Min(Box(p, 3.5f, 10, 15, 25.5f, 2), Box(p, 5, 8, 13.5f, 12, 2));
                    can = Min(can, Box(p, 7, 4, 12, 8.5f, .8f));
                    float mist = Min(Circle(p, 15.5f, 6, 1.4f), Min(Circle(p, 20, 4, 1.25f), Circle(p, 20, 8.5f, 1.25f)));
                    mist = Min(mist, Min(Circle(p, 24.5f, 2.5f, 1.1f), Min(Circle(p, 25, 6.5f, 1.2f), Circle(p, 24, 11, 1.1f))));
                    return Min(can, mist);
                case ToolbarGlyph.PaintRectangle:
                    return Math.Abs(Box(p, 3, 7, 25, 21, 2)) - 1.15f;
                case ToolbarGlyph.PaintEllipse:
                    return Math.Abs(Circle(new Vector2(p.x, 14f + (p.y - 14f) * 1.4f), 14, 14, 11)) - 1.3f;
                case ToolbarGlyph.PaintBrushShape:
                    return GrowShrink(p, true);
                case ToolbarGlyph.DragFill:
                    float frame = Polygon(p, DragPointer);
                    for (int i = 3; i <= 23; i += 5)
                    {
                        frame = Min(frame, Min(Circle(p, i, 3, 1.45f), Circle(p, 3, i, 1.45f)));
                        if (i <= 13) frame = Min(frame, Min(Circle(p, i, 23, 1.45f), Circle(p, 23, i, 1.45f)));
                    }
                    return frame;
                case ToolbarGlyph.Add:
                    return Min(Segment(p, 14, 5, 14, 23), Segment(p, 5, 14, 23, 14)) - 2.3f;
                case ToolbarGlyph.Dock:
                    return Min(Frame(p, 3, 4, 25, 24), Min(ArrowLine(p, 14, 3, 14, 15, 1.4f), Box(p, 7, 17.5f, 21, 20, 0)));
                case ToolbarGlyph.Detach:
                    return Min(Frame(p, 3, 8, 21, 25), ArrowLine(p, 11, 17, 24, 4, 1.4f));
                case ToolbarGlyph.Original: return Box(p, 4, 4, 24, 24, 1.5f);
                case ToolbarGlyph.Fill: return Min(Polygon(p, Bucket), Segment(p, 24.5f, 17, 24.5f, 22) - 1.6f);
                case ToolbarGlyph.Pen: return Polygon(p, PenShape);
                default: return 100;
            }
        }

        private static Color ToolbarFill(ToolbarGlyph glyph, Vector2 p)
        {
            switch (glyph)
            {
                case ToolbarGlyph.Eye: if (Circle(p, 14, 16, 3.5f) < 0) return Accent; break;
                case ToolbarGlyph.Undo: if (p.x < 11 && p.y > 10) return Accent; break;
                case ToolbarGlyph.Redo: if (p.x > 17 && p.y > 10) return Accent; break;
                case ToolbarGlyph.Steady: if (p.x > 14) return Accent; break;
                case ToolbarGlyph.PaintCurve:
                case ToolbarGlyph.Straight: if (Circle(p, 5, 23, 3) < 0 || Circle(p, 23, 5, 3) < 0) return Accent; break;
                case ToolbarGlyph.Spray: if (p.x > 15 || (p.y > 13 && p.y < 21)) return Accent; break;
                case ToolbarGlyph.PaintBrushShape:
                case ToolbarGlyph.PaintRectangle:
                case ToolbarGlyph.PaintEllipse:
                    if (glyph == ToolbarGlyph.PaintBrushShape && (Math.Abs(p.x - 14) > 6 || Math.Abs(p.y - 14) > 7)) return Light;
                    return new Color32(198, 187, 250, 255);
                case ToolbarGlyph.DragFill: if (Polygon(p, DragPointer) > 0) return new Color32(137, 221, 204, 255); break;
                case ToolbarGlyph.Add: return AddColor;
                case ToolbarGlyph.Dock: if (p.y > 10 && Box(p, 5.5f, 9, 22.5f, 21.5f, 0) < 0) return Accent; break;
                case ToolbarGlyph.Detach: if (p.x > 12 && p.y < 16 && Box(p, 5.5f, 13, 18.5f, 22.5f, 0) > 0) return Accent; break;
                case ToolbarGlyph.Original: if (p.x + p.y > 28) return Accent; break;
                case ToolbarGlyph.Fill: if (p.x > 22.5f || p.y > 13) return Accent; break;
                case ToolbarGlyph.Pen: if (p.y - p.x > 10.5f) return Accent; break;
            }
            return Light;
        }
    }
}
