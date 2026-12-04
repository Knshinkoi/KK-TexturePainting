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

        // Dock to an edge of the main window. Slide along that edge around open panels.
        internal static bool TryDock(Rect view, Rect main, Rect[] panels, float width, float height, float gap, out Rect box, float? anchorY = null)
        {
            box = new Rect();
            if (width <= 0 || height <= 0 || view.width < width || view.height < height ||
                main.width <= 0 || main.height <= 0 || !main.Overlaps(view)) return false;

            return TryEdge(true, main.xMax + gap, view, main, panels, width, height, gap, out box, anchorY) ||
                TryEdge(true, main.xMin - gap - width, view, main, panels, width, height, gap, out box, anchorY) ||
                TryEdge(false, main.yMax + gap, view, main, panels, width, height, gap, out box) ||
                TryEdge(false, main.yMin - gap - height, view, main, panels, width, height, gap, out box);
        }

        private static bool TryEdge(bool vertical, float fixedPosition, Rect view, Rect main,
            Rect[] panels, float width, float height, float gap, out Rect box, float? anchor = null)
        {
            box = new Rect();
            if (vertical ? fixedPosition < view.xMin || fixedPosition + width > view.xMax
                         : fixedPosition < view.yMin || fixedPosition + height > view.yMax) return false;

            float length = vertical ? height : width;
            float start = vertical ? main.yMin : main.xMin;
            float end = vertical ? main.yMax : main.xMax;
            // Keep at least half the card (or the entire shorter edge) alongside the window.
            float overlap = Mathf.Min(length * .5f, end - start);
            float low = Mathf.Max(vertical ? view.yMin : view.xMin, start + overlap - length);
            float high = Mathf.Min((vertical ? view.yMax : view.xMax) - length, end - overlap);
            if (low > high) return false;
            float preferred = Mathf.Clamp(anchor ?? start, low, high);
            float best = float.PositiveInfinity;
            for (int i = -1; i < panels.Length * 2; i++)
            {
                float position = preferred;
                if (i >= 0)
                {
                    Rect obstacle = panels[i / 2];
                    if (obstacle.width <= 0 || obstacle.height <= 0) continue;
                    position = (i % 2 == 0) ? (vertical ? obstacle.yMin : obstacle.xMin) - length - gap
                                             : (vertical ? obstacle.yMax : obstacle.xMax) + gap;
                    position = Mathf.Clamp(position, low, high);
                }
                float distance = Mathf.Abs(position - preferred);
                if (distance >= best) continue;
                Rect candidate = vertical ? new Rect(fixedPosition, position, width, height)
                                          : new Rect(position, fixedPosition, width, height);
                if (!Fits(candidate, view, panels)) continue;
                box = candidate;
                if (distance == 0) return true;
                best = distance;
            }
            return best < float.PositiveInfinity;
        }
    }
}
