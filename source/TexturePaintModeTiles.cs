using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class PaintTile
        {
            internal readonly DrawMode Mode;
            internal readonly string Label;
            internal readonly ToolbarGlyph Glyph;
            internal readonly GUIContent Tip, EraseTip;

            internal PaintTile(DrawMode mode, string label, ToolbarGlyph glyph, string tip, string eraseTip = null)
            {
                Mode = mode; Label = label; Glyph = glyph; Tip = new GUIContent("", tip);
                EraseTip = eraseTip == null ? Tip : new GUIContent("", eraseTip);
            }
        }

        // Visual order is independent of the numeric modes consumed by the GPU.
        private static readonly PaintTile[][] PaintTileGroups = {
            new[] {
                new PaintTile(DrawMode.Freehand, "Freehand", ToolbarGlyph.Paint, "Paint along the pointer's path. Press Q twice quickly for Freehand with the round brush.", "Erase along the pointer's path."),
                new PaintTile(DrawMode.Line, "Line", ToolbarGlyph.Straight, "Drag between two points to draw a line.", "Drag between two points to erase a line."),
                new PaintTile(DrawMode.Curve, "Curve", ToolbarGlyph.PaintCurve, "Drag between the endpoints, then move the pink handle to bend the curve."),
                new PaintTile(DrawMode.Spray, "Spray", ToolbarGlyph.Spray, "Hold the left mouse button to scatter copies of the brush inside the circle. Hold still for a denser spray.", "Hold the left mouse button to erase scattered dots inside the brush circle. Hold still for a denser spray.")
            },
            new[] {
                new PaintTile(DrawMode.Rectangle, "Rectangle", ToolbarGlyph.PaintRectangle, "Drag to draw a rectangle. Hold Shift for a square."),
                new PaintTile(DrawMode.Ellipse, "Ellipse", ToolbarGlyph.PaintEllipse, "Drag to draw an ellipse. Hold Shift for a circle."),
                new PaintTile(DrawMode.BrushShape, "Brush shape", ToolbarGlyph.PaintBrushShape,
                    "Drag from the center to stamp the current brush once. Hold Shift to keep its proportions.",
                    "Drag from the center to erase with the current brush shape. Hold Shift to keep its proportions.")
            },
            new[] {
                new PaintTile(DrawMode.Bucket, "Bucket", ToolbarGlyph.Fill, "Click to fill a connected area of matching color.", "Click to erase a connected area of matching color.")
            }
        };
        private static readonly GUIContent[] PaintGroupNames = {
            new GUIContent("Strokes"), new GUIContent("Shapes"), new GUIContent("Fills")
        };
        private static readonly Color[] PaintGroupColors = {
            new Color32(128, 218, 250, 255), new Color32(198, 187, 250, 255), new Color32(137, 221, 204, 255)
        };

        // Reserve a single rect before drawing the controls. Both floating and
        // docked windows use their known width so Layout and Repaint always agree.
        private static float PaintModeTilesHeight(float width)
        {
            return width > 0 && width < 600 ? 162f : 80f;
        }

        // The last Shapes tile needs room for its two-word label, even in bold.
        private const float BrushShapeExtraWidth = 18f;

        private void DrawPaintModeTiles(UiTheme theme, float width)
        {
            float height = PaintModeTilesHeight(width);
            Rect area = GUILayoutUtility.GetRect(1f, height, GUILayout.ExpandWidth(true));
            const float gap = 12f;
            float left = area.x, right = area.xMax, y = area.y;
            if (height > 80f)
            {
                DrawPaintGroup(theme, 0, left, right, y);
                y += 82f;
            }
            else
            {
                float strokeWidth = Mathf.Round((area.width - 2 * gap - BrushShapeExtraWidth) * .5f);
                DrawPaintGroup(theme, 0, left, left + strokeWidth, y);
                left += strokeWidth + gap;
            }
            float bucketWidth = Mathf.Round((right - left - gap - BrushShapeExtraWidth) * .25f);
            DrawPaintGroup(theme, 1, left, right - bucketWidth - gap, y);
            DrawPaintGroup(theme, 2, right - bucketWidth, right, y);
        }

        private void DrawPaintGroup(UiTheme theme, int group, float left, float right, float y)
        {
            Color accent = PaintGroupColors[group];
            bool repaint = Event.current.type == EventType.Repaint;
            if (repaint)
            {
                GUIStyle heading = theme.PaintModeHeading(accent);
                GUIContent title = PaintGroupNames[group];
                ScaledWindowControls.Label(new Rect(left, y, right - left, 16), title, heading);
                float start = left + Mathf.Ceil(heading.CalcSize(title).x) + 6;
                if (right > start)
                {
                    Color previous = GUI.color;
                    GUI.color = previous * new Color(accent.r, accent.g, accent.b, .4f);
                    GUI.DrawTexture(new Rect(start, y + 8, right - start, 1), Texture2D.whiteTexture);
                    GUI.color = previous;
                }
            }

            PaintTile[] tiles = PaintTileGroups[group];
            float extra = group == 1 ? BrushShapeExtraWidth : 0f;
            float step = (right - left + 4f - extra) / tiles.Length;
            for (int i = 0; i < tiles.Length; ++i)
            {
                PaintTile item = tiles[i];
                DrawMode choice = item.Mode;
                bool selected = drawMode == choice;
                float x = Mathf.Round(left + i * step);
                float end = i == tiles.Length - 1 ? right : left + (i + 1) * step - 4f;
                Rect tile = new Rect(x, y + 19, Mathf.Max(1f, Mathf.Round(end) - x), 56);
                bool available = choice != DrawMode.Bucket || !BucketUnavailable;
                using (new EditingUi.ToolScope(available))
                {
                    GUIStyle style = selected ? theme.ToolTile(ToolAccent(tool), true) : theme.PaintModeTile(accent);
                    if (GUI.Button(tile, tool == 1 ? item.EraseTip : item.Tip, style) && !selected) nextDrawingMode = choice;
                    if (OptionHighlight.On) OptionHighlight.Seen("Stroke " + item.Label, tile); // By Claude (0.50.283)
                    if (!repaint) continue;
                    if (!available) UiExplanations.HintRect(tile, "Bucket fill is unavailable for normal maps. Use Eraser to remove a connected area.", false);
                    Texture2D icon = ToolCursorBadge.ToolbarIcon(item.Glyph);
                    Color previous = GUI.color;
                    if (!GUI.enabled) GUI.color = previous * new Color(1, 1, 1, .45f);
                    if (icon) GUI.DrawTexture(new Rect(Mathf.Round(tile.center.x) - 13, tile.y + 6, 26, 26), icon, ScaleMode.ScaleToFit);
                    GUI.color = previous;
                    ScaledWindowControls.Label(new Rect(x, tile.y + 34, tile.width, 17), item.Label, ToolTileLabel(selected, accent));
                }
            }
        }
    }

    internal sealed partial class UiTheme
    {
        internal GUIStyle PaintModeHeading(Color accent)
        {
            GUIStyle style;
            long key = ToolKey(7, accent);
            if (toolStyles.TryGetValue(key, out style)) return style;
            style = new GUIStyle(Skin.label) { alignment = TextAnchor.MiddleLeft, wordWrap = false, padding = new RectOffset(), margin = new RectOffset() };
            style.normal.textColor = accent;
            style.fontSize = Mathf.Max(10, (Skin.label.fontSize > 0 ? Skin.label.fontSize : 13) - 1);
            return toolStyles[key] = style;
        }

        internal GUIStyle PaintModeTile(Color accent)
        {
            GUIStyle style;
            long key = ToolKey(8, accent);
            if (toolStyles.TryGetValue(key, out style)) return style;
            style = new GUIStyle(Skin.button) { border = new RectOffset(1, 1, 1, 1) };
            Color fill = Color.Lerp(Rgb(15,24,39), accent, .07f);
            Color line = Color.Lerp(Rgb(18,27,42), accent, .36f);
            States(style, Bordered(fill, line, 1), Bordered(Color.Lerp(fill, accent, .10f), accent, 1),
                Bordered(Color.Lerp(fill, accent, .2f), accent, 1), Rgb(218,228,242));
            return toolStyles[key] = style;
        }
    }
}
