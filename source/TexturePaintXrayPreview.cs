using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private readonly List<Rect> xrayPreviewRegions = new List<Rect>(16);

        private void PrepareXrayPreviewRegions(Rect bounds)
        {
            xrayPreviewRegions.Clear();
            Rect screen = new Rect(0, 0, Screen.width, Screen.height);
            Rect area = BoxUiIntersection(BoxUiInset(bounds, -2f), screen);
            if (area.width <= 0 || area.height <= 0) return;
            xrayPreviewRegions.Add(area);
            ExcludeXrayPreviewPanel(inputWindow);
            ExcludeXrayPreviewPanel(checklistBounds);
            ExcludeXrayPreviewPanel(customSlotBounds);
            ExcludeXrayPreviewPanel(toolbarBounds);
            ExcludeXrayPreviewPanel(toolbarPopupBounds);
            ExcludeXrayPreviewPanel(floatingToolsBounds);
            ExcludeXrayPreviewPanel(floatingLayersBounds);
            ExcludeXrayPreviewPanel(ReferenceOverlay.InteractiveBounds);
            ExcludeXrayPreviewPanel(QuickColorBounds);
        }

        private void ExcludeXrayPreviewPanel(Rect panel)
        {
            if (panel.width <= 0 || panel.height <= 0) return;
            for (int i = xrayPreviewRegions.Count - 1; i >= 0; i--)
            {
                Rect area = xrayPreviewRegions[i];
                Rect cut = BoxUiIntersection(area, panel);
                if (cut.width <= 0 || cut.height <= 0) continue;
                xrayPreviewRegions.RemoveAt(i);
                // Four disjoint strips: full-width above and below, then either side of the panel.
                if (area.yMin < cut.yMin) xrayPreviewRegions.Add(Rect.MinMaxRect(area.xMin, area.yMin, area.xMax, cut.yMin));
                if (cut.yMax < area.yMax) xrayPreviewRegions.Add(Rect.MinMaxRect(area.xMin, cut.yMax, area.xMax, area.yMax));
                if (area.xMin < cut.xMin) xrayPreviewRegions.Add(Rect.MinMaxRect(area.xMin, cut.yMin, cut.xMin, cut.yMax));
                if (cut.xMax < area.xMax) xrayPreviewRegions.Add(Rect.MinMaxRect(cut.xMax, cut.yMin, area.xMax, cut.yMax));
            }
        }

        private void DrawBrushXrayTrace(BrushXrayStroke stroke, bool remove)
        {
            if (stroke.Count == 0) return;
            PrepareXrayPreviewRegions(stroke.Bounds);
            if (xrayPreviewRegions.Count == 0) return;
            Color previous = GUI.color;
            bool previousAlpha = rawLineKeepsAlpha;
            Color ink = remove ? new Color(1f, .42f, .45f) : selectedEdgeColor;
            try
            {
                ink.a = .34f;
                GUI.color = ink;
                foreach (var tile in stroke.UpdatePreview())
                {
                    Rect rect = tile.Rect;
                    foreach (Rect region in xrayPreviewRegions)
                    {
                        Rect visible = BoxUiIntersection(rect, region);
                        if (visible.width <= 0 || visible.height <= 0) continue;
                        Rect uv = new Rect((visible.x - rect.x) / rect.width, (rect.yMax - visible.yMax) / rect.height,
                            visible.width / rect.width, visible.height / rect.height);
                        GUI.DrawTextureWithTexCoords(visible, tile.Texture, uv, true);
                    }
                }

                rawLineKeepsAlpha = true;
                ink.a = .95f;
                var tip = stroke[stroke.Count - 1];
                float margin = tip.Radius + 2f;
                Rect tipBounds = Rect.MinMaxRect(tip.Point.x - margin, tip.Point.y - margin, tip.Point.x + margin, tip.Point.y + margin);
                foreach (Rect region in xrayPreviewRegions)
                {
                    Rect clip = BoxUiIntersection(tipBounds, region);
                    if (clip.width <= 0 || clip.height <= 0) continue;
                    GUI.BeginGroup(clip);
                    try
                    {
                        Vector2 center = tip.Point - clip.position;
                        Vector2 last = center + Vector2.right * tip.Radius;
                        for (int i = 1; i <= 64; i++)
                        {
                            float angle = i * Mathf.PI / 32f;
                            Vector2 next = center + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * tip.Radius;
                            RawLine(last, next, ink, 2f);
                            last = next;
                        }
                    }
                    finally { GUI.EndGroup(); }
                }
            }
            finally { rawLineKeepsAlpha = previousAlpha; GUI.color = previous; }
        }
    }
}
