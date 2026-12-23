using System;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.287): a pointer icon for each way of painting, erasing and selecting (user request; the
    // batch was approved on a sheet first). The paint and erase ones are the pictures on the mode tiles. Same
    // canvas, pale fill, dark edge and red sign as the rest of the cursor family.
    internal static partial class ToolCursorBadge
    {
        private static readonly Color Pink = new Color(1, .57f, .75f, 1);
        private static readonly Color Lavender = new Color32(198, 187, 250, 255);
        private static readonly Color Lime = new Color32(196, 222, 110, 255);
        private static readonly Color NormalBlue = new Color32(122, 162, 255, 255);
        private static readonly Color Mint = new Color32(110, 226, 160, 255);
        // In the order of PaintLine to PaintBucket and of EraseLine to EraseBucket.
        private static readonly ToolbarGlyph[] ModeGlyphs = { ToolbarGlyph.Straight, ToolbarGlyph.PaintCurve, ToolbarGlyph.Spray,
            ToolbarGlyph.PaintRectangle, ToolbarGlyph.PaintEllipse, ToolbarGlyph.PaintBrushShape, ToolbarGlyph.Fill };
        private static readonly Vector2[] BoxPointer = Points(11,11, 11,24.5f, 14.5f,21.5f, 17,26.5f, 20,25, 17.5f,20, 22.5f,20);
        private static readonly Vector2[] FaceChosen = Points(4,6, 20,23, 3,21), FaceOther = Points(4,6, 24,4, 20,23);
        private static readonly Vector2[] Island = Points(7,4, 15,3, 18,8, 24,10, 24,18, 17,20, 14,25, 6,22, 8,15, 3,10);
        // These icons have their own blocked picture: the red sign takes the place of the small eraser or plus sign.
        private static readonly Texture2D[] blockedModes = new Texture2D[Enum.GetValues(typeof(ToolCursorKind)).Length];

        internal static bool IsModeIcon(ToolCursorKind kind) { return kind >= ToolCursorKind.PaintLine && kind <= ToolCursorKind.SelectIslandRemove; }

        private static Texture2D BlockedMode(ToolCursorKind kind)
        {
            int index = (int)kind;
            if (!blockedModes[index]) blockedModes[index] = Create(kind, true);
            return blockedModes[index];
        }

        private static void ReleaseModeIcons()
        {
            for (int i = 0; i < blockedModes.Length; i++)
            {
                if (blockedModes[i]) UnityEngine.Object.Destroy(blockedModes[i]);
                blockedModes[i] = null;
            }
        }

        private static Color ModePixel(ToolCursorKind kind, Vector2 p, bool blocked)
        {
            bool erase = kind >= ToolCursorKind.EraseLine && kind <= ToolCursorKind.EraseBucket;
            int sign = 0; // 1 adds to the selection, 2 removes from it
            if (kind >= ToolCursorKind.SelectBrush) { sign = (kind - ToolCursorKind.SelectBrush) % 3; kind -= sign; }
            float distance = ModeDistance(kind, p, erase || blocked || sign != 0);
            Color color = distance <= 0 ? ModeFill(kind, p) : Dark;
            color.a = Clamp((1.15f - distance) * 2);
            if (blocked) return Over(color, Sign(p, false, true));
            if (erase)
            {
                Vector2 q = (p - new Vector2(21.2f, 21.4f)) / .56f + new Vector2(14, 15);
                float small = Polygon(q, Eraser) * .56f;
                Color mini = small <= 0 ? (q.x + q.y < 29 ? Pink : Light) : Dark;
                mini.a = Clamp((1.25f - small) * 2);
                return Over(color, mini);
            }
            return sign == 0 ? color : Over(color, Sign(p, sign == 1, false));
        }

        private static float Dashes(Vector2 p, float x, float y, float radius, int count, float width)
        {
            float distance = 100;
            for (int i = 0; i < count; i++) distance = Min(distance, Arc(p, x, y, radius, i * 360f / count, (i + .55f) * 360f / count, width));
            return distance;
        }

        // corner: the lower right holds an eraser or a sign, so nothing of the picture may peek out from behind it.
        private static float ModeDistance(ToolCursorKind kind, Vector2 p, bool corner)
        {
            if (kind <= ToolCursorKind.EraseBucket)
            {
                switch (ModeGlyphs[(kind - ToolCursorKind.PaintLine) % 7])
                {
                    // Stronger outlines than on the tiles: this icon sits on the model, not on a dark panel.
                    case ToolbarGlyph.PaintRectangle: return Math.Abs(Box(p, 3.5f, 6, 24.5f, 21, 2)) - 1.6f;
                    case ToolbarGlyph.PaintEllipse: return Math.Abs(Circle(new Vector2(p.x, 13.5f + (p.y - 13.5f) * 1.3f), 14, 13.5f, 10.5f)) - 1.7f;
                    case ToolbarGlyph.Fill: if (corner) return Polygon(p, Bucket); break;
                    case ToolbarGlyph.PaintBrushShape: if (corner && p.x > 18.5f && p.y > 18.5f) return 100; break;
                }
                return ToolbarDistance(ModeGlyphs[(kind - ToolCursorKind.PaintLine) % 7], p);
            }
            switch (kind)
            {
                case ToolCursorKind.CloneStamp: // a rubber stamp over its print
                    float stamp = Min(Circle(p, 14, 6.5f, 3.8f), Polygon(p, StampHandle));
                    stamp = Min(stamp, Box(p, 4.5f, 14, 23.5f, 20, 1.5f));
                    return Min(stamp, Min(Segment(p, 5.5f, 24.5f, 9, 24.5f), Min(Segment(p, 12.3f, 24.5f, 15.7f, 24.5f), Segment(p, 19, 24.5f, 22.5f, 24.5f))) - 1.1f);
                case ToolCursorKind.CloneSource: // the spot to copy from
                    float aim = Math.Abs(Circle(p, 14, 14, 7.5f)) - 1.3f;
                    aim = Min(aim, Min(Segment(p, 14, 2.5f, 14, 8), Segment(p, 14, 20, 14, 25.5f)) - 1.2f);
                    aim = Min(aim, Min(Segment(p, 2.5f, 14, 8, 14), Segment(p, 20, 14, 25.5f, 14)) - 1.2f);
                    return Min(aim, Circle(p, 14, 14, 2.2f));
                case ToolCursorKind.NormalsBrush: // a curved surface with the directions it faces
                    return Min(CurveLine(p, 23, -6), Min(ArrowLine(p, 14, 13, 14, 3, 1.3f), Min(ArrowLine(p, 7.5f, 15, 4, 6.5f, 1.2f), ArrowLine(p, 20.5f, 15, 24, 6.5f, 1.2f))));
                case ToolCursorKind.SelectBrush: // a round area with a dashed edge
                    return Min(Dashes(p, 13, 13, 10, 9, 1.2f), Circle(p, 13, 13, 5.2f));
                case ToolCursorKind.SelectBox: // a dashed box pulled by the pointer
                    float frame = Polygon(p, BoxPointer);
                    for (int i = 0; i < 3; i++)
                    {
                        float from = 3 + i * 7, to = from + 3.6f;
                        frame = Min(frame, Min(Segment(p, from, 3, to, 3), Segment(p, 3, from, 3, to)) - 1.15f);
                        if (i == 0) frame = Min(frame, Min(Segment(p, 20.6f, from, 20.6f, to), Segment(p, from, 20.6f, to, 20.6f)) - 1.15f);
                    }
                    return frame;
                case ToolCursorKind.SelectFace: // one of two faces is chosen
                    float chosen = Polygon(p, FaceChosen);
                    return Min(chosen, Min(Math.Abs(chosen), Math.Abs(Polygon(p, FaceOther))) - 1.1f);
                case ToolCursorKind.SelectIsland: // a whole loose piece
                    return Polygon(p, Island);
                default: return 100;
            }
        }

        private static readonly Vector2[] StampHandle = Points(12.2f,9, 15.8f,9, 17,15, 11,15);

        private static Color ModeFill(ToolCursorKind kind, Vector2 p)
        {
            if (kind <= ToolCursorKind.EraseBucket)
            {
                bool erase = kind >= ToolCursorKind.EraseLine;
                ToolbarGlyph glyph = ModeGlyphs[(kind - ToolCursorKind.PaintLine) % 7];
                if (glyph == ToolbarGlyph.PaintRectangle || glyph == ToolbarGlyph.PaintEllipse) return erase ? Pink : Lavender;
                Color fill = ToolbarFill(glyph, p);
                return erase && fill != Light ? Pink : fill;
            }
            switch (kind)
            {
                case ToolCursorKind.CloneStamp: return p.y > 13.8f ? Lime : Light;
                case ToolCursorKind.CloneSource: return Circle(p, 14, 14, 3.4f) < 0 ? Lime : Light;
                case ToolCursorKind.NormalsBrush: return CurveLine(p, 23, -6) <= 0 ? Light : NormalBlue;
                case ToolCursorKind.SelectBrush: return Circle(p, 13, 13, 5.2f) < 0 ? Mint : Light;
                case ToolCursorKind.SelectBox: return Polygon(p, BoxPointer) <= 0 ? Light : Mint;
                case ToolCursorKind.SelectFace: return Polygon(p, FaceChosen) < -1.1f ? Mint : Light;
                case ToolCursorKind.SelectIsland: return Polygon(p, Island) < -2 ? Mint : Light;
            }
            return Light;
        }
    }
}
