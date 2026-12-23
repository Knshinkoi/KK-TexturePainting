using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private readonly Dictionary<string, Texture2D> fontSamples = new Dictionary<string, Texture2D>();
        private readonly Queue<string> fontSampleOrder = new Queue<string>();
        private GUIStyle warpCursorStyle;
        private static readonly string[] WarpCursorSymbols = { "↔", "+", "−", "↻", "↺", "↶", "≈" };

        private void ClearFontSamples()
        {
            foreach (Texture2D sample in fontSamples.Values)
            if (sample)
                UnityEngine.Object.Destroy(sample);
            fontSamples.Clear();
            fontSampleOrder.Clear();
        }

        private void DrawFontSample(Rect bar, string font)
        {
            if (Event.current.type != EventType.Repaint)
                return;
            if (font == null)
            {
                GUI.Label(bar, editorFonts[editorFontIndex] + "  ▼", GUI.skin.button);
                return;
            }
            string key = font + (editorBold ? "|bold" : "") + (editorItalic ? "|italic" : "");
            Texture2D sample;
            if (!fontSamples.TryGetValue(key, out sample))
            {
                // Cache both successes and unavailable fonts; no rasterization on
                // subsequent frames while the pointer rests on the same entry.
                try
                {
                    const int size = 512;
                    byte[] pixels = GdiTextBrush.Render(size, "Sample text", font, editorBold, editorItalic, 0, 1, 1);
                    int left, bottom, right, top;
                    if (TextBrushCurve.Bounds(pixels, size, out left, out bottom, out right, out top))
                    {
                        int width = right - left + 1, height = top - bottom + 1;
                        var cropped = new byte[width * height * 4];
                        for (int y = 0; y < height; y++)
                            for (int x = 0; x < width; x++)
                            {
                                int at = (y * width + x) * 4;
                                cropped[at] = cropped[at + 1] = cropped[at + 2] = 255;
                                cropped[at + 3] = pixels[((y + bottom) * size + x + left) * 4 + 3];
                            }
                        sample = new Texture2D(width, height, TextureFormat.RGBA32, false, true);
                        sample.hideFlags = HideFlags.HideAndDontSave;
                        sample.wrapMode = TextureWrapMode.Clamp;
                        sample.LoadRawTextureData(cropped);
                        sample.Apply(false, false);
                    }
                }
                catch (Exception) { sample = null; }
                if (fontSampleOrder.Count >= 8)
                {
                    string oldest = fontSampleOrder.Dequeue();
                    if (fontSamples[oldest])
                        UnityEngine.Object.Destroy(fontSamples[oldest]);
                    fontSamples.Remove(oldest);
                }
                fontSamples[key] = sample;
                fontSampleOrder.Enqueue(key);
            }
            if (sample)
                GUI.DrawTexture(new Rect(bar.x + 6, bar.y + 4, bar.width - 12, bar.height - 8), sample, ScaleMode.ScaleToFit, true);
            else
                GUI.Label(bar, font + " · preview unavailable", GUI.skin.button);
        }

        private void DrawWarpCursor(Rect view)
        {
            Event e = Event.current;
            if (e.type != EventType.Repaint || !view.Contains(e.mousePosition))
                return;
            Vector2 pointer = e.mousePosition - view.position;
            if (brushEditor.IsPanning)
            {
                GUI.BeginGroup(view);
                try { ToolCursorBadge.Draw(pointer, new Rect(0, 0, view.width, view.height), ToolCursorKind.DragHeld); }
                finally { GUI.EndGroup(); }
                return;
            }
            if (editorTab == 1 || Input.GetKey(KeyCode.LeftAlt) || Input.GetMouseButton(2))
                return;
            float radius = editorSize * .5f * brushEditor.ViewScale(view);
            GUI.BeginGroup(view);
            try
            {
                int steps = Mathf.Clamp(Mathf.CeilToInt(radius * .8f), 40, 180);
                // A thin white ring inside a black border stays visible on both
                // white artwork and the dark preview. Radius is in artwork pixels.
                for (int pass = 0; pass < 2; pass++)
                    for (int i = 0; i < steps; i++)
                    {
                        float a = i * Mathf.PI * 2 / steps, b = (i + 1) * Mathf.PI * 2 / steps;
                        RawLine(pointer + new Vector2(Mathf.Cos(a), Mathf.Sin(a)) * radius,
                            pointer + new Vector2(Mathf.Cos(b), Mathf.Sin(b)) * radius,
                            pass == 0 ? Color.black : Color.white, pass == 0 ? 3f : 1f);
                    }
                if (editorTab == 2)
                    ToolCursorBadge.Draw(pointer, new Rect(0, 0, view.width, view.height), editorTool == ArtworkTool.Eraser ? ToolCursorKind.Eraser : ToolCursorKind.Paint);
                else if (editorMode == 1 || editorMode == 2)
                    ToolCursorBadge.Draw(pointer, new Rect(0, 0, view.width, view.height), editorMode == 1 ? ToolCursorKind.GrowShape : ToolCursorKind.ShrinkShape);
                else
                {
                    if (warpCursorStyle == null)
                    {
                        warpCursorStyle = new GUIStyle(GUI.skin.box) { alignment = TextAnchor.MiddleCenter, fontSize = 17, padding = new RectOffset(0, 0, 0, 0) };
                        warpCursorStyle.normal.textColor = new Color(.25f, .9f, 1);
                    }
                    Rect beside = PointerSpace.Block(pointer, new Rect(0, 0, view.width, view.height), false, false); // By Claude (0.50.288)
                    GUI.Box(new Rect(beside.x + 2, beside.y + 2, 24, 24), WarpCursorSymbols[editorMode], warpCursorStyle);
                }
            }
            finally { GUI.EndGroup(); }
        }
    }
}
