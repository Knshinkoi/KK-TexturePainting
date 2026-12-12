using System;
using System.Collections.Generic;

namespace ClothingFitPreview
{
    internal sealed class TextureColorSelection
    {
        private readonly byte[] pixels, previous;
        private readonly int width, height, seed, channels, operation;
        private readonly bool connected;
        private readonly byte[] reference = new byte[4]; // the color matched against
        internal byte[] Result { get; private set; }

        internal TextureColorSelection(byte[] pixels, int width, int height, int x, int y,
            int channels, bool connected, int operation, byte[] previous)
        {
            int count = checked(width * height);
            if (width < 1 || height < 1 || width > 4096 || height > 4096 || pixels == null || pixels.Length != count * 4 ||
                x < 0 || y < 0 || x >= width || y >= height || (channels & 15) == 0 || operation < 0 || operation > 2 ||
                (previous != null && previous.Length != count)) throw new ArgumentException("Invalid color selection image or settings.");
            this.pixels = pixels; this.width = width; this.height = height; seed = y * width + x;
            this.channels = channels; this.connected = connected; this.operation = operation; this.previous = previous;
            for (int c = 0; c < 4; c++) reference[c] = pixels[seed * 4 + c];
        }

        // By Claude (0.43.88): matches a given color (picked on another texture) everywhere in
        // this one (Select by color on all checked textures while painting across meshes).
        internal TextureColorSelection(byte[] pixels, int width, int height, byte[] color, int channels, int operation, byte[] previous)
        {
            int count = checked(width * height);
            if (width < 1 || height < 1 || width > 4096 || height > 4096 || pixels == null || pixels.Length != count * 4 || color == null || color.Length < 4 ||
                (channels & 15) == 0 || operation < 0 || operation > 2 || (previous != null && previous.Length != count))
                throw new ArgumentException("Invalid color selection image or settings.");
            this.pixels = pixels; this.width = width; this.height = height; seed = 0;
            this.channels = channels; connected = false; this.operation = operation; this.previous = previous;
            for (int c = 0; c < 4; c++) reference[c] = color[c];
        }

        internal byte[] ReferenceColor { get { return (byte[])reference.Clone(); } }

        // Work yields to the existing paint-job pump. A partially computed mask
        // is never published, so cancellation keeps the previous selection intact.
        internal IEnumerable<int> Build(float tolerance)
        {
            if (float.IsNaN(tolerance) || tolerance < 0 || tolerance > 1) throw new ArgumentOutOfRangeException("tolerance");
            int count = width * height, work = 0;
            byte[] matches = new byte[count];
            float limit = tolerance * 255f;
            if (connected)
            {
                var visited = new byte[count]; var pending = new int[count]; int head = 0, tail = 0;
                pending[tail++] = seed; visited[seed] = 1;
                while (head < tail)
                {
                    int at = pending[head++];
                    if (Matches(at, limit))
                    {
                        matches[at] = 255; int x = at % width;
                        if (x > 0) Enqueue(at - 1, visited, pending, ref tail);
                        if (x + 1 < width) Enqueue(at + 1, visited, pending, ref tail);
                        if (at >= width) Enqueue(at - width, visited, pending, ref tail);
                        if (at + width < count) Enqueue(at + width, visited, pending, ref tail);
                    }
                    if (++work % 4096 == 0) yield return work;
                }
            }
            else for (int at = 0; at < count; at++)
            {
                if (Matches(at, limit)) matches[at] = 255;
                if (++work % 4096 == 0) yield return work;
            }
            if (operation != 0) for (int at = 0; at < count; at++)
            {
                bool old = previous != null && previous[at] != 0;
                bool selected = operation == 1 ? old || matches[at] != 0 : old && matches[at] == 0;
                matches[at] = selected ? (byte)255 : (byte)0;
                if (++work % 4096 == 0) yield return work;
            }
            Result = matches;
        }

        private bool Matches(int pixel, float tolerance)
        {
            for (int channel = 0; channel < 4; channel++)
                if ((channels & (1 << channel)) != 0 && Math.Abs(pixels[pixel * 4 + channel] - reference[channel]) > tolerance) return false;
            return true;
        }

        private static void Enqueue(int pixel, byte[] visited, int[] pending, ref int tail)
        { if (visited[pixel] == 0) { visited[pixel] = 1; pending[tail++] = pixel; } }
    }

    internal sealed partial class TexturePaintDocument
    {
        internal byte[] ColorSelectionMask { get; private set; }
        internal bool ColorSelectionEnabled = true;
        internal int ColorSelectionCount { get; private set; }
        internal bool HasColorRestriction { get { return ColorSelectionEnabled && ColorSelectionMask != null; } }
        internal void SetColorSelection(byte[] mask)
        {
            SetCountedColorSelection(mask, -1);
        }

        private void SetCountedColorSelection(byte[] mask, int count)
        {
            if (mask != null && mask.Length != Width * Height) throw new ArgumentException("The selection has different texture dimensions.");
            if (InStroke) throw new InvalidOperationException("Finish the current stroke before changing the color selection.");
            if (count < 0)
            {
                count = 0;
                if (mask != null) foreach (byte value in mask) if (value != 0) count++;
            }
            ColorSelectionMask = mask; ColorSelectionCount = count; estimateDirty = true;
            selectionDirtyX0 = selectionDirtyY0 = int.MaxValue; selectionDirtyX1 = selectionDirtyY1 = -1; // By Claude (0.47.2)
            if (mask == null) SelectionByBrush = SelectionByColor = false;
        }
        // By Claude (0.43.18): Brush selection and Select by color share this pixel
        // selection. These remember which of them added to it, for the ✓ marks.
        internal bool SelectionByBrush, SelectionByColor;
        // By Claude (0.43.18): one pixel changed by Brush selection. The mask is
        // a private copy made when the brush stroke started.
        internal void MarkColorSelection(int pixel, bool selected)
        {
            byte old = ColorSelectionMask[pixel];
            if (selected) { if (old == 0) { ColorSelectionMask[pixel] = 255; ColorSelectionCount++; NoteSelectionChange(pixel); } }
            else if (old != 0) { ColorSelectionMask[pixel] = 0; ColorSelectionCount--; NoteSelectionChange(pixel); }
        }
        // By Claude (0.47.2): the area brush selection changed since the display last took it,
        // so the display can redraw just that area instead of the whole texture.
        private int selectionDirtyX0 = int.MaxValue, selectionDirtyY0 = int.MaxValue, selectionDirtyX1 = -1, selectionDirtyY1 = -1;
        private void NoteSelectionChange(int pixel)
        {
            int x = pixel % Width, y = pixel / Width;
            if (x < selectionDirtyX0) selectionDirtyX0 = x; if (x > selectionDirtyX1) selectionDirtyX1 = x;
            if (y < selectionDirtyY0) selectionDirtyY0 = y; if (y > selectionDirtyY1) selectionDirtyY1 = y;
        }
        internal bool TakeSelectionChange(out int x0, out int y0, out int x1, out int y1)
        {
            x0 = selectionDirtyX0; y0 = selectionDirtyY0; x1 = selectionDirtyX1; y1 = selectionDirtyY1;
            selectionDirtyX0 = selectionDirtyY0 = int.MaxValue; selectionDirtyX1 = selectionDirtyY1 = -1;
            return x1 >= 0;
        }
        // Only the active 2D stroke sees the intersection. Selection controls,
        // outlines, Undo and saved selections keep the user's original mask.
        internal byte[] CanvasStrokeMask;
        internal byte[] PaintPixelMask { get { return CanvasStrokeMask ?? (HasColorRestriction ? ColorSelectionMask : null); } }
        internal bool ColorAllowsPixel(int x, int y)
        {
            var mask = PaintPixelMask;
            return mask == null || mask[y * Width + x] != 0;
        }
    }
}
