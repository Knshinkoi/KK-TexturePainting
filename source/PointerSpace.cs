using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.288): where things go beside the mouse pointer, so the pointer never covers them (user
    // video "offset icons a little bit": they started 16 pixels from its tip, under the pointer itself).
    // Everything that follows the pointer asks here.
    internal static class PointerSpace
    {
        // The game's own pointer reaches 28 pixels right of and 39 below its tip, as measured in the video. The
        // Windows arrow reaches 25 and 38 at 200% display size. The icon starts well clear of both, because it
        // also trails a little behind a fast pointer.
        internal const float Right = 36f, Down = 28f, Left = 10f, Up = 8f;
        internal const float IconSize = 28f, MarkerRight = 21f, MarkerDown = 13f, ValueDown = 15f, LabelGap = 6f;

        // A window drawn smaller also shrinks these distances, but never the pointer.
        private static float Unit { get { return 1f / Mathf.Clamp(ScaledWindowText.Scale, .25f, 1f); } }

        // The icon with what hangs on it: a warning sign at its lower right, or a percentage under it. It moves to
        // the other side of the pointer near the right or lower edge, where it would be cut off.
        internal static Rect Block(Vector2 pointer, Rect bounds, bool marker, bool value) { return Block(pointer, bounds, marker, value, Unit); }

        internal static Rect Block(Vector2 pointer, Rect bounds, bool marker, bool value, float unit)
        {
            float width = IconSize + (marker ? MarkerRight : 0f), height = IconSize + (marker ? MarkerDown : value ? ValueDown : 0f);
            float x = pointer.x + Right * unit, y = pointer.y + Down * unit;
            if (x + width > bounds.xMax && pointer.x - Left * unit - width >= bounds.x) x = pointer.x - Left * unit - width;
            if (y + height > bounds.yMax && pointer.y - Up * unit - height >= bounds.y) y = pointer.y - Up * unit - height;
            return new Rect(x, y, width, height);
        }

        // Text beside that block: right of it, else on the free side, else under or above it.
        internal static Rect Label(Vector2 pointer, Rect bounds, Rect block, float width, float height)
        {
            float x, y = block.y;
            if (block.x < pointer.x) x = block.x - LabelGap - width;
            else
            {
                x = block.xMax + LabelGap;
                if (x + width > bounds.xMax - 4f) x = pointer.x - 12f - width;
            }
            if (x < bounds.x + 4f)
            {
                x = Mathf.Clamp(block.x, bounds.x + 4f, Mathf.Max(bounds.x + 4f, bounds.xMax - 4f - width));
                y = block.yMax + LabelGap;
                if (y + height > bounds.yMax - 4f) y = Mathf.Min(pointer.y, block.y) - 12f - height;
            }
            return new Rect(x, Mathf.Clamp(y, bounds.y + 4f, Mathf.Max(bounds.y + 4f, bounds.yMax - 4f - height)), width, height);
        }

        internal static Rect ScreenBounds { get { return new Rect(0, 0, Screen.width, Screen.height); } }
    }
}
