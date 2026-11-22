using System;
using System.Collections.Generic;
using UnityEngine;
namespace ClothingFitPreview
{
    internal sealed partial class BrushWarpEditor : IDisposable
    {
        internal int Size
        {
            get; private set;
        }
        internal bool Colors
        {
            get; private set;
        }
        internal bool Limit;
        private float viewZoom = 1; private Vector2 viewPan;
        internal bool IsPanning { get; private set; }
        private int sourceSize; private byte[] source; private Vector2[] displacement; private int origin; private Texture2D preview;
        // By Claude (0.43.37): drawing re-rendered and re-allocated the whole canvas
        // (up to 2048x2048) on every mouse move. Now only the changed rectangle is
        // rendered into one reused buffer. "dirty" still means "redo everything".
        private bool dirty = true;
        private int dirtyX0 = int.MaxValue, dirtyY0 = int.MaxValue, dirtyX1 = -1, dirtyY1 = -1;
        private byte[] previewPixels;
        // False while every displacement is zero (always true right after drawing
        // flattens the canvas); then a canvas pixel shows exactly one source pixel.
        private bool warped;
        private Vector2[] warpWindow = new Vector2[0];
        private void MarkDirty(int x0, int y0, int x1, int y1)
        {
            dirtyX0 = Math.Min(dirtyX0, Math.Max(0, x0)); dirtyY0 = Math.Min(dirtyY0, Math.Max(0, y0));
            dirtyX1 = Math.Max(dirtyX1, Math.Min(Size - 1, x1)); dirtyY1 = Math.Max(dirtyY1, Math.Min(Size - 1, y1));
        }
        private sealed class State
        {
            // Values is null when nothing was warped (saves a Size x Size copy per Undo step).
            internal int Size, Origin, SourceSize; internal Vector2[] Values; internal byte[] Source; internal bool Colors; internal float Zoom; internal Vector2 Pan;
        }
        private readonly List<State> undo = new List<State>(), redo = new List<State>();
        internal BrushWarpEditor(TextureBrushShape shape)
        {
            sourceSize = shape == null ? 512 : Math.Max(shape.Width, shape.Height);
            Size = Math.Min(2048, sourceSize + 128);
            origin = (Size - sourceSize) / 2;
            Colors = shape != null && shape.HasColors;
            source = new byte[sourceSize * sourceSize * 4];
            displacement = new Vector2[Size * Size];
            for (int y = 0; y < sourceSize; y++)
                for (int x = 0; x < sourceSize; x++)
                {
                    int at = (y * sourceSize + x) * 4;
                    if (shape == null)
                    {
                        source[at + 3] = (byte)((new Vector2(x - sourceSize / 2, y - sourceSize / 2)).magnitude < sourceSize * .4f ? 255 : 0);
                    }
                    else if (x - (sourceSize - shape.Width) / 2 >= 0 && x - (sourceSize - shape.Width) / 2 < shape.Width && y - (sourceSize - shape.Height) / 2 >= 0 && y - (sourceSize - shape.Height) / 2 < shape.Height)
                    {
                        // By Claude (0.43.74): a non-square image is centered on the square canvas.
                        int p = (y - (sourceSize - shape.Height) / 2) * shape.Width + x - (sourceSize - shape.Width) / 2;
                        if (Colors)
                            Buffer.BlockCopy(shape.ColorRgba, p * 4, source, at, 4);
                        else
                            source[at + 3] = shape.Coverage[p];
                    }
                }
        }
        internal bool HasHistory
        {
            get
            {
                return undo.Count != 0;
            }
        }
        internal void Checkpoint()
        {
            undo.Add(Snapshot());
            redo.Clear();
            long bytes = 0;
            for (int i = undo.Count - 1; i >= 0; i--)
            {
                bytes += (undo[i].Values == null ? 0 : undo[i].Values.LongLength * 8) + undo[i].Source.LongLength;
                if (bytes > 96L * 1024 * 1024)
                {
                    undo.RemoveRange(0, i + 1);
                    break;
                }
            }
        }
        internal void Undo(bool forward)
        {
            var from = forward ? redo : undo;
            var to = forward ? undo : redo;
            if (from.Count == 0)
                return;
            to.Add(Snapshot());
            var state = from[from.Count - 1];
            from.RemoveAt(from.Count - 1);
            Size = state.Size;
            origin = state.Origin;
            warped = state.Values != null;
            displacement = state.Values ?? new Vector2[state.Size * state.Size];
            source = state.Source;
            sourceSize = state.SourceSize;
            Colors = state.Colors;
            viewZoom = state.Zoom;
            viewPan = state.Pan;
            dirty = true;
            Limit = false;
        }
        internal void Reset()
        {
            Array.Clear(displacement, 0, displacement.Length);
            warped = false;
            dirty = true;
            Limit = false;
        }
        internal void Navigate(Rect view, Event e)
        {
            // Observe the existing navigation gesture without taking ownership
            // of input or changing when the preview can pan.
            if (!Input.GetMouseButton(2) || (e.rawType == EventType.MouseUp && e.button == 2))
                IsPanning = false;
            if (!view.Contains(e.mousePosition))
                return;
            if (e.type == EventType.ScrollWheel && Input.GetKey(KeyCode.LeftAlt))
            {
                var at = e.mousePosition - view.center - viewPan;
                float old = viewZoom;
                viewZoom = Mathf.Clamp(viewZoom * Mathf.Pow(1.12f, -e.delta.y), .1f, 8f);
                viewPan += at * (1 - viewZoom / old);
                e.Use();
            }
            else if (e.type == EventType.MouseDrag && e.button == 2)
            {
                viewPan += e.delta;
                IsPanning = true;
                e.Use();
            }
        }
        internal float ViewScale(Rect view)
        {
            return Math.Min(view.width, view.height) / sourceSize * viewZoom;
        }
        internal Vector2 Point(Rect view, Vector2 mouse)
        {
            float zoom = Math.Min(view.width, view.height) / sourceSize * viewZoom;
            return new Vector2((mouse.x - view.center.x - viewPan.x) / zoom + sourceSize * .5f, (view.center.y + viewPan.y - mouse.y) / zoom + sourceSize * .5f);
        }
        internal void Draw(Rect view)
        {
            bool partial = !dirty && dirtyX1 >= dirtyX0 && dirtyY1 >= dirtyY0;
            if (dirty || partial)
            {
                if (previewPixels == null || previewPixels.Length != Size * Size * 4) { previewPixels = new byte[Size * Size * 4]; dirty = true; }
                if (!preview || preview.width != Size)
                {
                    if (preview)
                        UnityEngine.Object.Destroy(preview);
                    preview = new Texture2D(Size, Size, TextureFormat.RGBA32, false, true);
                    preview.hideFlags = HideFlags.HideAndDontSave;
                    dirty = true;
                }
                int x0 = dirty ? 0 : dirtyX0, y0 = dirty ? 0 : dirtyY0, x1 = dirty ? Size - 1 : dirtyX1, y1 = dirty ? Size - 1 : dirtyY1;
                RenderRegion(previewPixels, x0, y0, x1, y1);
                if (!Colors)
                    for (int y = y0; y <= y1; y++)
                        for (int i = (y * Size + x0) * 4, end = (y * Size + x1) * 4; i <= end; i += 4)
                            previewPixels[i] = previewPixels[i + 1] = previewPixels[i + 2] = 240;
                preview.LoadRawTextureData(previewPixels);
                preview.Apply(false, false);
                dirty = false;
                dirtyX0 = dirtyY0 = int.MaxValue; dirtyX1 = dirtyY1 = -1;
            }
            if (Event.current.type != EventType.Repaint)
                return;
            float zoom = Math.Min(view.width, view.height) / sourceSize * viewZoom;
            GUI.BeginGroup(view);
            var rect = new Rect(view.width / 2 + viewPan.x - (sourceSize * .5f + origin) * zoom, view.height / 2 + viewPan.y - (sourceSize * .5f + origin) * zoom, Size * zoom, Size * zoom);
            GUI.DrawTexture(rect, preview);
            GUI.EndGroup();
        }
        private Vector2 Sample(Vector2[] data, float x, float y)
        {
            x = Mathf.Clamp(x, 0, Size - 1);
            y = Mathf.Clamp(y, 0, Size - 1);
            int ix = (int)x, iy = (int)y;
            int jx = Math.Min(Size - 1, ix + 1), jy = Math.Min(Size - 1, iy + 1);
            return Vector2.Lerp(Vector2.Lerp(data[iy * Size + ix], data[iy * Size + jx], x - ix), Vector2.Lerp(data[jy * Size + ix], data[jy * Size + jx], x - ix), y - iy);
        }
        internal void Warp(Vector2 point, Vector2 last, float diameter, float strength, float softness, int mode)
        {
            float r = diameter * .5f;
            Vector2 p = point + Vector2.one * origin;
            if (p.x - r < 16 || p.y - r < 16 || p.x + r > Size - 16 || p.y + r > Size - 16)
                if (Size >= 2048) Limit = true; // At the canvas limit the visible area remains editable.
            // By Claude (0.43.37): at the limit this used to copy the whole canvas
            // into an equal-size array on every mouse move near the edge.
            if ((p.x - r < 16 || p.y - r < 16 || p.x + r > Size - 16 || p.y + r > Size - 16) && Size < 2048)
            {
                int newSize = Math.Min(2048, Size + 256);
                int add = (newSize - Size) / 2;
                int old = Size;
                var grown = new Vector2[newSize * newSize];
                for (int y = 0; y < old; y++)
                    Array.Copy(displacement, y * old, grown, (y + add) * newSize + add, old);
                Size = newSize;
                origin += add;
                displacement = grown;
                p = point + Vector2.one * origin;
                dirty = true;
            }
            int x0 = Math.Max(0, (int)(p.x - r)), x1 = Math.Min(Size - 1, (int)(p.x + r)), y0 = Math.Max(0, (int)(p.y - r)), y1 = Math.Min(Size - 1, (int)(p.y + r));
            if (x1 < x0 || y1 < y0) return;
            // By Claude (0.43.37): copy only the window this warp can read (the brush
            // area plus its largest sampling shift) instead of the whole canvas.
            int margin = (int)Math.Ceiling(Math.Max((last - point).magnitude, r * .1f) * Math.Max(1f, strength)) + 2;
            int wx0 = Math.Max(0, x0 - margin), wy0 = Math.Max(0, y0 - margin), wx1 = Math.Min(Size - 1, x1 + margin), wy1 = Math.Min(Size - 1, y1 + margin);
            int ww = wx1 - wx0 + 1, wh = wy1 - wy0 + 1;
            if (warpWindow.Length < ww * wh) warpWindow = new Vector2[ww * wh];
            var before = warpWindow;
            for (int y = wy0; y <= wy1; y++) Array.Copy(displacement, y * Size + wx0, before, (y - wy0) * ww, ww);
            Vector2 average = Vector2.zero;
            int count = 0;
            if (mode == 6)
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                        if ((new Vector2(x, y) - p).sqrMagnitude <= r * r)
                        {
                            average += before[(y - wy0) * ww + (x - wx0)];
                            count++;
                        }
            if (count > 0)
                average /= count;
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    Vector2 d = new Vector2(x, y) - p;
                    float distance = d.magnitude / r;
                    if (distance > 1)
                        continue;
                    float w = strength * (softness <= 0 ? 1 : 1 - Mathf.SmoothStep(0, 1, Mathf.Clamp01((distance - (1 - softness)) / softness)));
                    int at = y * Size + x, local = (y - wy0) * ww + (x - wx0);
                    if (mode == 5)
                    {
                        displacement[at] = before[local] * (1 - w);
                        continue;
                    }
                    if (mode == 6)
                    {
                        displacement[at] = Vector2.Lerp(before[local], average, w);
                        continue;
                    }
                    Vector2 shift = mode == 0 ? (last - point) * w : mode == 1 ? d * (-.1f * w) : mode == 2 ? d * (.1f * w) : new Vector2(-d.y, d.x) * (w * .08f * (mode == 3 ? -1 : 1));
                    displacement[at] = SampleWindow(before, ww, wx0, wy0, wx1, wy1, x + shift.x, y + shift.y) + shift;
                }
            warped = true;
            MarkDirty(x0, y0, x1, y1);
        }
        // Same as Sample() on the whole canvas: the clamp to the canvas edge is kept,
        // and the window covers every texel the clamped position can reach.
        private static Vector2 SampleWindow(Vector2[] data, int ww, int wx0, int wy0, int wx1, int wy1, float x, float y)
        {
            x = Mathf.Clamp(x, wx0, wx1);
            y = Mathf.Clamp(y, wy0, wy1);
            int ix = (int)x, iy = (int)y;
            int jx = Math.Min(wx1, ix + 1), jy = Math.Min(wy1, iy + 1);
            return Vector2.Lerp(Vector2.Lerp(data[(iy - wy0) * ww + ix - wx0], data[(iy - wy0) * ww + jx - wx0], x - ix),
                Vector2.Lerp(data[(jy - wy0) * ww + ix - wx0], data[(jy - wy0) * ww + jx - wx0], x - ix), y - iy);
        }
        internal byte[] Render()
        {
            var result = new byte[Size * Size * 4];
            RenderRegion(result, 0, 0, Size - 1, Size - 1);
            return result;
        }
        // Renders canvas pixels x0..x1, y0..y1 (inclusive) into result (Size x Size RGBA).
        private void RenderRegion(byte[] result, int x0, int y0, int x1, int y1)
        {
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    var p = new Vector2(x - origin, y - origin) + displacement[y * Size + x];
                    int ix = Mathf.FloorToInt(p.x), iy = Mathf.FloorToInt(p.y);
                    float fx = p.x - ix, fy = p.y - iy;
                    float alpha = 0, r = 0, g = 0, b = 0;
                    for (int dy = 0; dy < 2; dy++)
                        for (int dx = 0; dx < 2; dx++)
                        {
                            int sx = ix + dx, sy = iy + dy;
                            if (sx < 0 || sy < 0 || sx >= sourceSize || sy >= sourceSize)
                                continue;
                            float w = (dx == 0 ? 1 - fx : fx) * (dy == 0 ? 1 - fy : fy);
                            int at = (sy * sourceSize + sx) * 4;
                            float a = source[at + 3] * w;
                            alpha += a;
                            r += source[at] * a;
                            g += source[at + 1] * a;
                            b += source[at + 2] * a;
                        }
                    int dest = (y * Size + x) * 4;
                    if (alpha > 0)
                    {
                        result[dest] = (byte)Mathf.Clamp(Mathf.RoundToInt(r / alpha), 0, 255);
                        result[dest + 1] = (byte)Mathf.Clamp(Mathf.RoundToInt(g / alpha), 0, 255);
                        result[dest + 2] = (byte)Mathf.Clamp(Mathf.RoundToInt(b / alpha), 0, 255);
                    }
                    else result[dest] = result[dest + 1] = result[dest + 2] = 0; // a reused buffer keeps no stale color
                    result[dest + 3] = (byte)Mathf.Clamp(Mathf.RoundToInt(alpha), 0, 255);
                }
        }
        internal void SetText(string text, string font, bool bold, bool italic, float spacing, float lineSpacing, int alignment = 0, float curve = 0)
        {
            source = TextBrushCurve.Apply(GdiTextBrush.Render(sourceSize, text, font, bold, italic, spacing, lineSpacing, alignment), sourceSize, curve);
            Colors = false;
            dirty = true;
        }
        public void Dispose()
        {
            if (preview)
                UnityEngine.Object.Destroy(preview);
            preview = null;
        }
    }
}
