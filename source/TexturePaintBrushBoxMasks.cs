using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private void CompleteCanvasBrushBox(Rect image, Vector2 start, Vector2 end, bool add, bool remove)
        {
            var owner = document;
            if (owner == null || image.width <= 0 || image.height <= 0) return;
            EnsureWorkspaceGrowth((long)owner.Width * owner.Height);
            int[] rectangles = CanvasBrushBoxRects(owner, image, start, end);
            IntPtr anchor;
            string reason = preferGpu ? "fast 2D rectangle" : "CPU selected";
            long deviceBytes = 8L * (((long)owner.Width * owner.Height + 31) / 32);
            if (forceGpuBrushBoxes && TryBrushBoxDevice(out anchor, out reason) &&
                deviceBytes <= PaintMemoryPreferences.Bytes - (long)GpuWorkspaceBytes())
            {
                var request = new CanvasBoxRequest { Owner = owner, Renderer = target, Slot = slot, Project = activeProject,
                    Grouped = MultiMeshPainting, Revision = owner.SelectionRevision, Mask = owner.ColorSelectionMask,
                    Width = owner.Width, Height = owner.Height };
                pendingCanvasBrushBox = request;
                jobs.Enqueue(FinishCanvasBrushBox(request, anchor, rectangles, add, remove).GetEnumerator());
                return;
            }
            var hits = CanvasBrushBoxCoverage(owner.Width, owner.Height, rectangles);
            ApplyBrushBoxMasks(new Dictionary<TexturePaintDocument, byte[]> { { owner, hits } }, add, remove, MultiMeshPainting);
            lastBrushBoxEngine = "CPU · " + (reason ?? "GPU memory allowance reached");
        }

        private static int[] CanvasBrushBoxRects(TexturePaintDocument owner, Rect image, Vector2 start, Vector2 end)
        {
            var rectangles = new List<int>(16);
            Vector2 a = new Vector2((start.x - image.x) * owner.Width / image.width, (image.yMax - start.y) * owner.Height / image.height);
            Vector2 b = new Vector2((end.x - image.x) * owner.Width / image.width, (image.yMax - end.y) * owner.Height / image.height);
            // A click selects its texel, even at the top or right edge. Mirroring
            // its centre makes a clicked texel and its reflection symmetric.
            if ((end - start).sqrMagnitude < 25)
            {
                a.x = Mathf.Clamp(Mathf.FloorToInt(b.x), 0, owner.Width - 1) + .5f;
                a.y = Mathf.Clamp(Mathf.FloorToInt(b.y), 0, owner.Height - 1) + .5f;
                b = a;
            }
            for (int mirror = 0; mirror < 4; mirror++)
            {
                bool flipX = (mirror & 1) != 0, flipY = (mirror & 2) != 0;
                if ((flipX && !owner.MirrorX) || (flipY && !owner.MirrorY)) continue;
                Vector2 first = a, last = b;
                if (flipX) { float axis = 2 * owner.MirrorU * owner.Width; first.x = axis - a.x; last.x = axis - b.x; }
                if (flipY) { float axis = 2 * owner.MirrorV * owner.Height; first.y = axis - a.y; last.y = axis - b.y; }
                int left, right, bottom, top;
                if (!BrushBoxPixelRange(first.x, last.x, owner.Width, out left, out right) ||
                    !BrushBoxPixelRange(first.y, last.y, owner.Height, out bottom, out top)) continue;
                rectangles.Add(left); rectangles.Add(bottom); rectangles.Add(right); rectangles.Add(top);
            }
            return rectangles.ToArray();
        }

        private static bool BrushBoxPixelRange(float first, float last, int size, out int low, out int high)
        {
            float min = Mathf.Min(first, last), max = Mathf.Max(first, last);
            low = Mathf.Max(0, Mathf.CeilToInt(min - .5f));
            high = Mathf.Min(size - 1, Mathf.FloorToInt(max - .5f));
            if (low <= high) return true;
            if (max <= 0 || min >= size) return false;
            // A narrow strip can lie between two texel centres at high zoom.
            low = high = Mathf.Clamp(Mathf.FloorToInt((min + max) * .5f), 0, size - 1);
            return true;
        }

        private static byte[] CanvasBrushBoxCoverage(int width, int height, int[] rectangles)
        {
            var hits = new byte[checked(width * height)];
            for (int i = 0; i < rectangles.Length; i += 4)
            {
                int left = rectangles[i], bottom = rectangles[i+1], right = rectangles[i+2], top = rectangles[i+3];
                int rowStart = bottom * width + left, count = right - left + 1;
                for (int x = 0; x < count; x++) hits[rowStart + x] = 255;
                for (int y = bottom + 1; y <= top; y++)
                    Buffer.BlockCopy(hits, rowStart, hits, y * width + left, count);
            }
            return hits;
        }

        // Coverage belongs to this operation. A null value means that the
        // checked texture had no hits. It still participates in plain Replace.
        private void ApplyBrushBoxMasks(Dictionary<TexturePaintDocument, byte[]> coverage, bool add, bool remove, bool grouped)
        {
            if (coverage == null || coverage.Count == 0) return;
            FlushSelectionRecord();
            var docs = new List<TexturePaintDocument>();
            var installs = new List<Action>();
            long scratch = 0, count = 0;
            foreach (var pair in coverage)
                if (pair.Value != null) scratch += pair.Value.LongLength;
            foreach (var pair in coverage)
            {
                int selected;
                var install = pair.Key.PrepareBrushBoxSelection(pair.Value, add, remove, EnsureWorkspaceGrowth, ref scratch, out selected);
                count += selected;
                if (install == null) continue;
                docs.Add(pair.Key);
                installs.Add(install);
            }
            if (installs.Count != 0)
            {
                foreach (var doc in docs) doc.CommitOpacity();
                if (grouped) multiHistory.ApplyPreparedResizes(docs, installs, HistoryDocument);
                else foreach (var install in installs) install();
                NotePaintForPathUndo();
                AfterSelectionHistory();
            }
            Message(count.ToString("N0") + (count == 1 ? " texture pixel selected." : " texture pixels selected."));
        }
    }

    internal sealed partial class TexturePaintDocument
    {
        // Build the final mask and its sparse undo tiles for every document
        // before installing any of them. Shared textures enter the group once.
        internal Action PrepareBrushBoxSelection(byte[] hits, bool add, bool remove, Action<long> reserve, ref long scratch, out int selected)
        {
            if (InStroke) throw new InvalidOperationException("Finish the current stroke before changing the selection.");
            if (hits != null && hits.Length != Width * Height) throw new ArgumentException("The selection has different texture dimensions.");
            bool replace = !add && !remove;
            byte[] old = ColorSelectionMask;
            selected = ColorSelectionCount;
            if ((hits == null && (!replace || old == null)) || (remove && old == null)) return null;
            if (hits != null && hits == old) throw new ArgumentException("Box coverage must be independent of the live selection.");

            var changedTiles = new List<int>();
            int columns = (Width + TileSize - 1) / TileSize;
            bool added = false;
            selected = 0;
            for (int top = 0; top < Height; top += TileSize)
                for (int left = 0; left < Width; left += TileSize)
                {
                    bool tileChanged = false;
                    int bottom = Math.Min(top + TileSize, Height), right = Math.Min(left + TileSize, Width);
                    // With no previous mask the raster has already produced the final binary values.
                    // Only count them and record the tiles Undo will need.
                    if (old == null)
                    {
                        int beforeTile = selected;
                        for (int y = top; y < bottom; y++)
                            for (int i = y * Width + left, limit = y * Width + right; i < limit; i++)
                                if (hits[i] != 0) selected++;
                        if (selected != beforeTile) { added = true; tileChanged = true; }
                    }
                    else
                    {
                        for (int y = top; y < bottom; y++)
                            for (int x = left, i = y * Width + left; x < right; x++, i++)
                            {
                                byte previous = old[i];
                                bool hit = hits != null && hits[i] != 0;
                                byte pixel = previous;
                                if (replace) pixel = hit ? (byte)255 : (byte)0;
                                else if (hit && remove) pixel = 0;
                                else if (hit && previous == 0) pixel = 255;
                                if (hits != null) hits[i] = pixel;
                                if (pixel != 0) selected++;
                                if (previous == pixel) continue;
                                tileChanged = true;
                                if (pixel != 0 && previous == 0) added = true;
                            }
                    }
                    if (tileChanged) changedTiles.Add((top / TileSize) * columns + left / TileSize);
                }
            byte[] next = selected == 0 ? null : changedTiles.Count == 0 ? old : hits;
            bool brush = next != null && (replace || added || SelectionByBrush);
            bool color = next != null && !replace && SelectionByColor;
            bool enabled = ColorSelectionEnabled || (old == null && next != null);
            if (old == next && brush == SelectionByBrush && color == SelectionByColor && enabled == ColorSelectionEnabled) return null;

            long historyBytes = 512L + changedTiles.Count * 2L * TileSize * TileSize;
            scratch += historyBytes + 128L * changedTiles.Count;
            reserve(scratch);
            var before = MarkSelection(null);
            before.TrackEnabled = true;
            var step = BuildSelectionStep(before, next, brush, color, enabled, changedTiles);
            var change = new Change { Selection = step, Layer = ActiveLayer, OldActive = ActiveLayer, NewActive = ActiveLayer, Bytes = historyBytes, Appearance = false };
            var node = new LinkedListNode<Change>(change);
            int finalCount = selected;
            return delegate
            {
                SetCountedColorSelection(next, finalCount);
                SelectionByBrush = brush;
                SelectionByColor = color;
                ColorSelectionEnabled = enabled;
                Push(change, node);
            };
        }
    }
}
