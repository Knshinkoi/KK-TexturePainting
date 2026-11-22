using UnityEngine;

namespace ClothingFitPreview
{
    internal static class FormLightGuideMath
    {
        // XY is a projection on the image and positive Z identifies the near hemisphere.
        internal static Vector3 Project(Vector3 direction, Vector3 right, Vector3 up, Vector3 forward)
        {
            return new Vector3(Vector3.Dot(direction, right), -Vector3.Dot(direction, up), -Vector3.Dot(direction, forward));
        }

        internal static bool Fits(Rect box, Rect view, Rect[] panels)
        {
            if (box.width <= 0 || box.height <= 0 || box.xMin < view.xMin || box.xMax > view.xMax ||
                box.yMin < view.yMin || box.yMax > view.yMax) return false;
            foreach (Rect panel in panels)
                if (panel.width > 0 && panel.height > 0 && panel.Overlaps(box)) return false;
            return true;
        }

        // Free rectangles start either near the preferred spot or beside a window edge.
        // Light direction never affects the occupied rectangle.
        internal static bool TryPlace(Rect view, Rect[] panels, float width, float height, float gap,
            float[] xs, float[] ys, out Rect box)
        {
            box = new Rect();
            if (view.width < width || view.height < height) return false;

            float xMax = view.xMax - width, yMax = view.yMax - height;
            float xPreferred = Mathf.Clamp(view.xMin + view.width * .22f, view.xMin, xMax);
            float yPreferred = Mathf.Clamp(view.yMin + view.height * .08f, view.yMin, yMax);
            xs[0] = xPreferred; xs[1] = view.xMin; xs[2] = xMax;
            ys[0] = yPreferred; ys[1] = view.yMin; ys[2] = yMax;
            int count = 3;
            foreach (Rect panel in panels)
            {
                if (panel.width <= 0 || panel.height <= 0 || !panel.Overlaps(view)) continue;
                xs[count] = Mathf.Clamp(panel.xMin - width - gap, view.xMin, xMax);
                ys[count++] = Mathf.Clamp(panel.yMin - height - gap, view.yMin, yMax);
                xs[count] = Mathf.Clamp(panel.xMax + gap, view.xMin, xMax);
                ys[count++] = Mathf.Clamp(panel.yMax + gap, view.yMin, yMax);
            }

            float best = float.PositiveInfinity;
            for (int x = 0; x < count; x++)
                for (int y = 0; y < count; y++)
                {
                    float dx = xs[x] - xPreferred, dy = ys[y] - yPreferred;
                    float score = dx * dx + dy * dy;
                    if (score >= best) continue;
                    Rect candidate = new Rect(xs[x], ys[y], width, height);
                    if (!Fits(candidate, view, panels)) continue;
                    box = candidate;
                    best = score;
                    if (score == 0) return true;
                }
            return best < float.PositiveInfinity;
        }
    }
}
