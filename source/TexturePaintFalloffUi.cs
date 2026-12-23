using System;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    // By Claude (0.50.277): the Falloff bar under Softness and its curve editor. The detached
    // toolbar opens the same editor from the curve button beside its Softness slider.
    internal sealed partial class TexturePaintingPanel
    {
        private const float FalloffRowHeight = 26f, FalloffGraphHeight = 140f, FalloffLabelHeight = 20f, FalloffGap = 6f;
        private const float FalloffEditorHeight = FalloffRowHeight * 2 + FalloffGraphHeight + FalloffLabelHeight * 2 + FalloffGap * 5;
        private static readonly Color FalloffPink = new Color(.97f, .56f, .75f, 1f);
        private static readonly string[] FalloffPresetTips = {
            "A strong center that thins out quickly, like an airbrush held close.",
            "An even fade from the center to the edge.",
            "The original soft fade.",
            "Full paint over most of the brush, then a quick drop near the edge."
        };
        private bool showFalloff;
        private int falloffPoint = -1;
        private Vector2 falloffGrab;
        private Texture2D falloffGraph, falloffIcon, falloffDab;
        private BrushFalloff falloffGraphCurve, falloffIconCurve, falloffDabCurve;
        private float falloffDabSoftness = -1f;

        // Image brushes fade the way their own picture does.
        private bool FalloffApplies { get { return BrushUsesSoftness && (brushShape == null || (SolidDrawing && !StretchDrawing)); } }

        // Strokes keep the curve they started with: a new one waits until painting is idle.
        private void TickFalloff()
        {
            if (!Busy && BrushFalloff.Apply()) TexturePaintGpuNative.SendFalloff();
            BrushFalloff.SaveWhenIdle();
        }

        private void DrawFalloff(UiTheme theme)
        {
            if (GUILayout.Button(new GUIContent((showFalloff ? "▼  " : "▶  ") + "Falloff: " + BrushFalloff.Edited.Name,
                "Choose how the paint fades between the solid middle of the brush and its edge. Softness sets how wide that fade is. All brush tools share this curve.")))
            { showFalloff = !showFalloff; falloffPoint = -1; }
            if (Event.current.type == EventType.Repaint)
            {
                Rect bar = GUILayoutUtility.GetLastRect();
                if (bar.width >= 220f) DrawFalloffIcon(new Rect(bar.xMax - 50f, bar.y + (bar.height - 16f) * .5f, 40f, 16f));
            }
            if (showFalloff) DrawFalloffEditor(theme);
        }

        private void DrawFalloffIcon(Rect at)
        {
            if (!ReferenceEquals(falloffIconCurve, BrushFalloff.Edited) || !falloffIcon)
            {
                PaintFalloffLine(ref falloffIcon, 80, 32, BrushFalloff.Edited, 3.4f, 0f, false);
                falloffIconCurve = BrushFalloff.Edited;
            }
            Color before = GUI.color;
            if (!GUI.enabled) GUI.color = new Color(1, 1, 1, .45f);
            GUI.DrawTexture(at, falloffIcon);
            GUI.color = before;
        }

        // Every part sits at a fixed place inside one area, so the panel never shifts while dragging.
        private void DrawFalloffEditor(UiTheme theme)
        {
            Rect area = GUILayoutUtility.GetRect(200f, FalloffEditorHeight, GUILayout.ExpandWidth(true));
            BrushFalloff curve = BrushFalloff.Edited;
            float y = area.y + FalloffGap, cell = (area.width - 4f * 3f) / 4f;
            for (int i = 0; i < BrushFalloff.PresetNames.Length; i++)
                if (GUI.Button(new Rect(area.x + i * (cell + 4f), y, cell, FalloffRowHeight), new GUIContent(BrushFalloff.PresetNames[i], FalloffPresetTips[i]),
                    curve.Preset == i ? theme.SubTabSelected : theme.SubTab))
                { BrushFalloff.ChoosePreset(i); falloffPoint = -1; }
            y += FalloffRowHeight + FalloffGap;

            float picture = area.width >= 330f ? FalloffGraphHeight : 0f;
            Rect graph = new Rect(area.x, y, area.width - (picture > 0 ? picture + 10f : 0f), FalloffGraphHeight);
            DrawFalloffGraph(graph);
            if (picture > 0) DrawFalloffDab(new Rect(graph.xMax + 10f, y, picture, picture));
            y += FalloffGraphHeight;

            GUI.Label(new Rect(graph.x, y, graph.width * .5f, FalloffLabelHeight), "Center", theme.MeshDetail);
            Vector2 edge = theme.MeshDetail.CalcSize(new GUIContent("Edge"));
            GUI.Label(new Rect(graph.xMax - edge.x, y, edge.x, FalloffLabelHeight), "Edge", theme.MeshDetail);
            y += FalloffLabelHeight + FalloffGap;

            bool enabledBefore = GUI.enabled;
            float half = (area.width - 4f) * .5f;
            GUI.enabled = enabledBefore && !BrushFalloff.Edited.IsSmooth;
            if (GUI.Button(new Rect(area.x, y, half, FalloffRowHeight), new GUIContent("Reset", "Go back to the original Smooth fade.")))
            { BrushFalloff.ChoosePreset(BrushFalloff.SmoothPreset); falloffPoint = -1; }
            GUI.enabled = enabledBefore && BrushFalloff.CanRemove(falloffPoint);
            if (GUI.Button(new Rect(area.x + half + 4f, y, half, FalloffRowHeight), new GUIContent("Remove point", "Remove the point you clicked last. The first and last points always stay.")))
            { BrushFalloff.RemovePoint(falloffPoint); falloffPoint = -1; }
            GUI.enabled = enabledBefore;
            y += FalloffRowHeight + FalloffGap;

            string note = TexturePaintGpuNative.FalloffOutdated ? "Needs the TexturePaintingGpu.dll that came with this version." :
                softness <= .001f ? "Raise Softness to use this: at 0% the edge has no fade." :
                BrushFalloff.Edited.Points.Length >= BrushFalloff.MaxPoints ? "Drag a point to move it. This curve has all 8 points." :
                "Drag a point, or click the graph to add one.";
            GUI.Label(new Rect(area.x, y, area.width, FalloffLabelHeight), note, theme.MeshDetail);
        }

        private static Rect FalloffPlot(Rect graph) { return new Rect(graph.x + 8f, graph.y + 8f, graph.width - 16f, graph.height - 16f); }

        private void DrawFalloffGraph(Rect graph)
        {
            Rect plot = FalloffPlot(graph);
            int id = GUIUtility.GetControlID("TexturePaintFalloff".GetHashCode(), FocusType.Passive, graph);
            Event e = Event.current;
            Vector2[] points = BrushFalloff.Edited.Points;
            if (falloffPoint >= points.Length) falloffPoint = -1;
            switch (e.GetTypeForControl(id))
            {
                case EventType.MouseDown:
                    if (e.button != 0 || !GUI.enabled || GUIUtility.hotControl != 0 || !graph.Contains(e.mousePosition)) break;
                    int nearest = -1; float best = 11f;
                    for (int i = 0; i < points.Length; i++)
                    {
                        float distance = (FalloffPosition(plot, points[i]) - e.mousePosition).magnitude;
                        if (distance < best) { best = distance; nearest = i; }
                    }
                    if (nearest < 0)
                    {
                        nearest = BrushFalloff.AddPoint(FalloffValue(plot, e.mousePosition));
                        points = BrushFalloff.Edited.Points;
                    }
                    if (nearest >= 0)
                    {
                        falloffPoint = nearest;
                        falloffGrab = FalloffPosition(plot, points[nearest]) - e.mousePosition;
                        GUIUtility.hotControl = id;
                    }
                    e.Use();
                    break;
                case EventType.MouseDrag:
                    if (GUIUtility.hotControl != id) break;
                    BrushFalloff.MovePoint(falloffPoint, FalloffValue(plot, e.mousePosition + falloffGrab));
                    e.Use();
                    break;
                case EventType.MouseUp:
                    if (GUIUtility.hotControl != id) break;
                    GUIUtility.hotControl = 0;
                    e.Use();
                    break;
                case EventType.Repaint:
                    int width = Mathf.Clamp(Mathf.RoundToInt(graph.width), 32, 1024), height = Mathf.RoundToInt(graph.height);
                    if (!falloffGraph || falloffGraph.width != width || !ReferenceEquals(falloffGraphCurve, BrushFalloff.Edited))
                    {
                        PaintFalloffLine(ref falloffGraph, width, height, BrushFalloff.Edited, 2.4f, 8f, true);
                        falloffGraphCurve = BrushFalloff.Edited;
                    }
                    Color before = GUI.color;
                    float alpha = GUI.enabled && softness > .001f ? 1f : .45f;
                    GUI.color = new Color(1, 1, 1, alpha);
                    GUI.DrawTexture(graph, falloffGraph);
                    for (int i = 0; i < points.Length; i++)
                    {
                        Vector2 at = FalloffPosition(plot, points[i]);
                        float size = i == falloffPoint ? 12f : 9f;
                        GUI.color = new Color(.04f, .06f, .1f, alpha);
                        GUI.DrawTexture(new Rect(at.x - size * .5f - 1f, at.y - size * .5f - 1f, size + 2f, size + 2f), Texture2D.whiteTexture);
                        GUI.color = i == falloffPoint ? new Color(1, 1, 1, alpha) : new Color(FalloffPink.r, FalloffPink.g, FalloffPink.b, alpha);
                        GUI.DrawTexture(new Rect(at.x - size * .5f, at.y - size * .5f, size, size), Texture2D.whiteTexture);
                    }
                    GUI.color = before;
                    break;
            }
        }
        private static Vector2 FalloffPosition(Rect plot, Vector2 point) { return new Vector2(plot.x + point.x * plot.width, plot.yMax - point.y * plot.height); }
        private static Vector2 FalloffValue(Rect plot, Vector2 mouse) { return new Vector2((mouse.x - plot.x) / plot.width, (plot.yMax - mouse.y) / plot.height); }

        private void DrawFalloffDab(Rect at)
        {
            if (Event.current.type != EventType.Repaint) return;
            BrushFalloff curve = BrushFalloff.Edited;
            const int size = 128;
            if (!falloffDab || !ReferenceEquals(falloffDabCurve, curve) || falloffDabSoftness != softness)
            {
                if (!falloffDab) falloffDab = FalloffTexture(size, size);
                var pixels = new Color32[size * size];
                Color32 back = new Color32(20, 27, 40, 255);
                for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
                {
                    float u = (x + .5f - size * .5f) / (size * .46f), v = (y + .5f - size * .5f) / (size * .46f);
                    pixels[y * size + x] = Color32.Lerp(back, new Color32(255, 255, 255, 255), RoundBrushWeight(Mathf.Sqrt(u * u + v * v), softness, curve));
                }
                falloffDab.SetPixels32(pixels); falloffDab.Apply(false, false);
                falloffDabCurve = curve; falloffDabSoftness = softness;
            }
            GUI.DrawTexture(at, falloffDab);
        }

        // The round brush as the pictures show it. Distance is 1 at the brush edge.
        private static float RoundBrushWeight(float distance, float soft, BrushFalloff curve)
        {
            if (distance > 1f) return 0f;
            if (soft <= .001f) return 1f;
            float t = Mathf.Clamp01((distance - (1f - soft)) / soft);
            return curve.IsSmooth ? 1f - Mathf.SmoothStep(0, 1, t) : curve.At(t);
        }

        private static Texture2D FalloffTexture(int width, int height)
        {
            return new Texture2D(width, height, TextureFormat.RGBA32, false, PaintGameTarget.LinearUiTextures) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
        }

        // The curve as a smooth line, with the graph's background and grid when asked.
        private static void PaintFalloffLine(ref Texture2D picture, int width, int height, BrushFalloff curve, float thickness, float margin, bool grid)
        {
            if (picture && (picture.width != width || picture.height != height)) { UnityEngine.Object.Destroy(picture); picture = null; }
            if (!picture) picture = FalloffTexture(width, height);
            var pixels = new Color32[width * height];
            float inset = Mathf.Max(margin, thickness * .5f + 1f), w = width - 2 * inset, h = height - 2 * inset;
            if (grid)
                for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
                {
                    bool line = false;
                    for (int i = 0; i <= 4; i++)
                        line |= x == Mathf.RoundToInt(inset + w * i / 4f) || y == Mathf.RoundToInt(inset + h * i / 4f);
                    bool border = x == 0 || y == 0 || x == width - 1 || y == height - 1;
                    pixels[y * width + x] = border ? new Color32(43, 68, 99, 255) : line ? new Color32(27, 41, 60, 255) : new Color32(10, 15, 24, 255);
                }
            else
                for (int i = 0; i < pixels.Length; i++) pixels[i] = new Color32(247, 143, 191, 0);
            const int parts = 128;
            Vector2 a = new Vector2(inset, inset + curve.At(0) * h);
            for (int k = 1; k <= parts; k++)
            {
                float t = k / (float)parts;
                Vector2 b = new Vector2(inset + t * w, inset + curve.At(t) * h), step = b - a;
                int x0 = Mathf.Max(0, Mathf.FloorToInt(a.x - thickness)), x1 = Mathf.Min(width - 1, Mathf.CeilToInt(b.x + thickness));
                int y0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.y, b.y) - thickness)), y1 = Mathf.Min(height - 1, Mathf.CeilToInt(Mathf.Max(a.y, b.y) + thickness));
                for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++)
                {
                    Vector2 p = new Vector2(x + .5f, y + .5f);
                    float along = Mathf.Clamp01(Vector2.Dot(p - a, step) / Mathf.Max(1e-6f, step.sqrMagnitude));
                    float cover = Mathf.Clamp01(thickness * .5f + .5f - (p - a - step * along).magnitude);
                    if (cover <= 0f) continue;
                    int at = y * width + x;
                    if (grid) pixels[at] = Color32.Lerp(pixels[at], new Color32(247, 143, 191, 255), cover);
                    else pixels[at].a = (byte)Math.Max(pixels[at].a, (byte)Mathf.RoundToInt(255 * cover));
                }
                a = b;
            }
            picture.SetPixels32(pixels); picture.Apply(false, false);
        }

        private void DisposeFalloffPictures()
        {
            if (falloffGraph) UnityEngine.Object.Destroy(falloffGraph);
            if (falloffIcon) UnityEngine.Object.Destroy(falloffIcon);
            if (falloffDab) UnityEngine.Object.Destroy(falloffDab);
            falloffGraph = falloffIcon = falloffDab = null;
            falloffGraphCurve = falloffIconCurve = falloffDabCurve = null;
        }
    }
}
