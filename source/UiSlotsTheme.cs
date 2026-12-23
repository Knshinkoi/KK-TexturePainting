using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.1): the Saved selections grid: square slot tiles with a line icon for what each
    // slot holds (brushed area, color-picked area, faces, several meshes or kinds, not open now), the
    // chosen tile outlined pink, and the "Save current" tile. Built once per theme, on first use.
    internal sealed partial class UiTheme
    {
        internal GUIStyle SlotTile, SlotTileOn, SlotTileOff, SlotTileAdd, SlotTileDelete, SlotName, SlotNameMuted, SlotBar;
        internal Texture2D SlotBrush, SlotPicker, SlotFaces, SlotStack, SlotClosed, SlotPlus, SlotTrash, SlotDelete;
        internal Texture2D SlotBrushSmall, SlotPickerSmall, SlotFacesSmall, SlotStackSmall, SlotClosedSmall;

        internal void PrepareSlotStyles()
        {
            if (SlotTile != null) return;
            Color pink = Rgb(255, 138, 192), dim = Rgb(94, 111, 132), green = Rgb(95, 224, 163);
            int[] brush = { 20, 3, 11, 12, -1, -1, 11, 12, 13, 14, 9, 20, 4, 21, 5, 16, 11, 12 };
            int[] picker = { 4, 20, 6, 16, 13, 9, 15, 11, 8, 18, 4, 20, -1, -1, 13, 9, 17, 5, 19, 7, 15, 11 };
            int[] faces = { 12, 4, 21, 19, 3, 19, 12, 4, -1, -1, 3, 19, 12, 13, 21, 19, -1, -1, 12, 4, 12, 13 };
            int[] stack = { 12, 3, 21, 8, 12, 13, 3, 8, 12, 3, -1, -1, 3, 12, 12, 17, 21, 12, -1, -1, 3, 16, 12, 21, 21, 16 };
            int[] closed = { 2, 12, 7, 7, 12, 6, 17, 7, 22, 12, 17, 17, 12, 18, 7, 17, 2, 12, -1, -1, 10, 10, 14, 10, 14, 14, 10, 14, 10, 10, -1, -1, 4, 4, 20, 20 };
            int[] plus = { 12, 5, 12, 19, -1, -1, 5, 12, 19, 12 };
            int[] trash = { 5, 7, 19, 7, -1, -1, 10, 7, 10, 4, 14, 4, 14, 7, -1, -1, 7, 7, 8, 20, 16, 20, 17, 7, -1, -1, 11, 10, 11, 17, -1, -1, 13, 10, 13, 17 };
            SlotBrush = LineIcon(brush, pink, 30); SlotPicker = LineIcon(picker, pink, 30); SlotFaces = LineIcon(faces, pink, 30);
            SlotStack = LineIcon(stack, pink, 30); SlotClosed = LineIcon(closed, dim, 30); SlotPlus = LineIcon(plus, green, 30);
            SlotTrash = LineIcon(trash, Rgb(255, 179, 189), 16);
            SlotDelete = LineIcon(trash, Rgb(255, 179, 189), 30);
            SlotBrushSmall = LineIcon(brush, pink, 14); SlotPickerSmall = LineIcon(picker, pink, 14); SlotFacesSmall = LineIcon(faces, pink, 14);
            SlotStackSmall = LineIcon(stack, pink, 14); SlotClosedSmall = LineIcon(closed, dim, 14);

            SlotTile = TileStyle(Rgb(19, 32, 51), Rgb(43, 59, 82), Rgb(24, 42, 66), 1, Rgb(159, 179, 200));
            SlotTileOn = TileStyle(Rgb(26, 36, 64), pink, Rgb(30, 42, 72), 2, Rgb(230, 236, 244));
            SlotTileOff = TileStyle(Rgb(17, 26, 40), Rgb(36, 48, 66), Rgb(21, 32, 48), 1, Rgb(111, 130, 150));
            SlotTileAdd = TileStyle(Rgb(17, 30, 40), Rgb(46, 110, 84), Rgb(22, 42, 52), 1, green);
            SlotTileDelete = TileStyle(Rgb(42, 23, 34), Rgb(141, 65, 85), Rgb(77, 30, 49), 1, Rgb(255, 179, 189));
            SlotName = new GUIStyle(GUI.skin.label) { fontSize = 12, alignment = TextAnchor.UpperCenter, clipping = TextClipping.Clip, wordWrap = false };
            SlotName.normal.textColor = Rgb(199, 211, 224);
            SlotNameMuted = new GUIStyle(SlotName); SlotNameMuted.normal.textColor = Rgb(111, 130, 150);
            SlotBar = new GUIStyle(GUI.skin.box) { padding = new RectOffset(8, 8, 8, 8), margin = new RectOffset(0, 0, 4, 4) };
            Texture2D bar = Bordered(Rgb(17, 30, 49), Rgb(51, 70, 95), 1);
            States(SlotBar, bar, bar, bar, Rgb(217, 226, 236)); SlotBar.border = new RectOffset(1, 1, 1, 1);
        }

        // By Claude (0.50.284): the rows of the Paths list, in the tiles' colors.
        internal GUIStyle PathRow, PathRowOn, PathRowOff;
        internal void PreparePathStyles()
        {
            if (PathRow != null) return;
            PathRow = RowStyle(SlotTile); PathRowOn = RowStyle(SlotTileOn); PathRowOff = RowStyle(SlotTileOff);
        }

        private static GUIStyle RowStyle(GUIStyle tile)
        {
            return new GUIStyle(tile)
            {
                alignment = TextAnchor.MiddleLeft, fontSize = 12, fixedWidth = 0, fixedHeight = 0, stretchWidth = true,
                padding = new RectOffset(9, 6, 3, 3), margin = new RectOffset(0, 4, 2, 2)
            };
        }

        private GUIStyle TileStyle(Color fill, Color border, Color hover, int thickness, Color text)
        {
            var style = new GUIStyle(GUI.skin.button)
            {
                imagePosition = ImagePosition.ImageAbove, alignment = TextAnchor.MiddleCenter, fontSize = 11, wordWrap = false,
                clipping = TextClipping.Clip, fixedWidth = 92, fixedHeight = 72, padding = new RectOffset(3, 3, 9, 5), margin = new RectOffset(0, 0, 0, 0)
            };
            Texture2D normal = Bordered(fill, border, thickness), over = Bordered(hover, border, thickness);
            States(style, normal, over, over, text);
            style.border = new RectOffset(thickness, thickness, thickness, thickness);
            return style;
        }

        // A line icon of 'size' pixels from a path on a 24 x 24 grid (y down); -1,-1 starts a new line.
        private Texture2D LineIcon(int[] path, Color color, int size)
        {
            float scale = 24f / size;
            var tex = Texture(size, size);
            for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
            {
                var point = new Vector2((x + .5f) * scale, (size - 1 - y + .5f) * scale);
                float distance = 9;
                for (int i = 2; i + 1 < path.Length; i += 2)
                {
                    if (path[i] < 0 || path[i - 2] < 0) continue;
                    var a = new Vector2(path[i - 2], path[i - 1]);
                    var edge = new Vector2(path[i], path[i + 1]) - a;
                    float t = edge.sqrMagnitude > 0 ? Mathf.Clamp01(Vector2.Dot(point - a, edge) / edge.sqrMagnitude) : 0;
                    distance = Mathf.Min(distance, (point - a - edge * t).magnitude);
                }
                float width = size >= 24 ? 1.6f : 1.25f;
                tex.SetPixel(x, y, new Color(color.r, color.g, color.b, Mathf.Clamp01(width - distance / scale * 1.1f)));
            }
            tex.Apply();
            return tex;
        }
    }
}
