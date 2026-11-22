using UnityEngine;

namespace ClothingFitPreview
{
    internal static class WindowScaleMath
    {
        internal const float MinimumScale = .7f, MaximumScale = 1.5f;

        internal static float SanitizeScale(float scale)
        {
            return float.IsNaN(scale) || float.IsInfinity(scale) ? 1f : Mathf.Clamp(scale, MinimumScale, MaximumScale);
        }

        // The position is already in screen pixels. Only the layout size is scaled.
        internal static Rect ToScreenRect(Rect window, float scale)
        {
            return new Rect(window.x, window.y, window.width * scale, window.height * scale);
        }

        internal static Rect LocalToScreenRect(Rect window, Rect local, float scale)
        {
            return new Rect(window.x + local.x * scale, window.y + local.y * scale, local.width * scale, local.height * scale);
        }

        internal static float DragScale(Vector2 logicalSize, Vector2 pointerDelta, float startScale, Vector2 screenSize)
        {
            if (logicalSize.x <= 0 || logicalSize.y <= 0) return SanitizeScale(startScale);
            // The grip moves along the diagonal. Motion perpendicular to it does
            // not change the scale, and both axes always use the same factor.
            float growth = Vector2.Dot(pointerDelta, logicalSize) / logicalSize.sqrMagnitude;
            float fit = Mathf.Min((screenSize.x - 10) / logicalSize.x, (screenSize.y - 10) / logicalSize.y);
            float maximum = Mathf.Clamp(fit, MinimumScale, MaximumScale);
            return Mathf.Clamp(SanitizeScale(startScale) + growth, MinimumScale, maximum);
        }

        internal static Rect Clamp(Rect window, Vector2 screenSize, float scale, bool minimized)
        {
            if (scale == 1f) return WindowPlacement.Clamp(window, screenSize.x, screenSize.y, minimized);
            window.x /= scale;
            window.y /= scale;
            window = WindowPlacement.ClampWithMargin(window, screenSize.x / scale, screenSize.y / scale,
                minimized, 10f / scale, screenSize.y);
            window.x *= scale;
            window.y *= scale;
            return window;
        }
    }
}
