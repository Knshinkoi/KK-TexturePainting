using System;
using System.Collections.Generic;

namespace ClothingFitPreview
{
    // By Claude (0.43.34): Undo/Redo for Brush selection, Select by color and Face
    // selection, in the same Ctrl+Z list as painting and in the same order. A step
    // keeps only the 32x32 blocks of the pixel selection that changed, plus the
    // selected face lists. It counts toward the normal Undo memory budget and never
    // marks the texture as having unsaved changes.
    internal sealed partial class TexturePaintDocument
    {
        internal sealed class SelectionMark
        {
            internal byte[] Mask;
            internal bool ByBrush, ByColor, TrackEnabled, Enabled;
            internal int Width, Height;
            internal HashSet<int> FaceSet;
            internal int[] Faces;
            // By Claude (0.43.89): the face lists of other meshes that share this texture
            // (painting across meshes), restored together with the first one.
            internal List<SelectionMark> More;
        }

        private sealed class FaceChange { internal HashSet<int> Set; internal int[] Before, After; }

        private sealed class SelectionStep
        {
            internal int Width, Height;
            internal bool BeforeNull, AfterNull, BeforeByBrush, BeforeByColor, AfterByBrush, AfterByColor;
            internal bool? BeforeEnabled, AfterEnabled;
            internal readonly Dictionary<int, byte[]> BeforeTiles = new Dictionary<int, byte[]>();
            internal readonly Dictionary<int, byte[]> AfterTiles = new Dictionary<int, byte[]>();
            internal HashSet<int> FaceSet;
            internal int[] BeforeFaces, AfterFaces;
            internal List<FaceChange> MoreFaces; // By Claude (0.43.89)
            // While this is the newest step, a repeat of the same action (for
            // example a new tolerance for the same color click) replaces it.
            internal object Coalesce;
            internal SelectionMark Base;
        }

        // Undo history that holds paint or layer changes, not only selections.
        internal bool HasContentUndo
        {
            get
            {
                foreach (Change change in undo) if (change.Selection == null) return true;
                return false;
            }
        }

        internal SelectionMark MarkSelection(HashSet<int> faces)
        {
            var mark = new SelectionMark { Mask = ColorSelectionMask, ByBrush = SelectionByBrush, ByColor = SelectionByColor, Enabled = ColorSelectionEnabled, Width = Width, Height = Height, FaceSet = faces };
            if (faces != null) { mark.Faces = new int[faces.Count]; faces.CopyTo(mark.Faces); }
            return mark;
        }

        // By Claude (0.43.89): several meshes' face lists (painting across meshes).
        internal SelectionMark MarkSelections(List<HashSet<int>> faceSets)
        {
            var mark = MarkSelection(faceSets != null && faceSets.Count > 0 ? faceSets[0] : null);
            if (faceSets != null && faceSets.Count > 1)
            {
                mark.More = new List<SelectionMark>();
                for (int i = 1; i < faceSets.Count; i++)
                {
                    var more = new SelectionMark { FaceSet = faceSets[i], Faces = new int[faceSets[i].Count] };
                    faceSets[i].CopyTo(more.Faces);
                    mark.More.Add(more);
                }
            }
            return mark;
        }

        // Adds one Undo step from "before" to the current selection. Returns false
        // when nothing changed.
        internal bool RecordSelection(SelectionMark before, object coalesce)
        {
            if (before == null || InStroke || before.Width != Width || before.Height != Height) return false;
            CommitOpacity();
            Change last = undo.Last == null ? null : undo.Last.Value;
            if (coalesce != null && redo.Count == 0 && last != null && last.Selection != null &&
                last.Selection.Coalesce == coalesce && last.Selection.Base != null)
            {
                before = last.Selection.Base;
                historyBytes -= last.Bytes; undo.RemoveLast(); estimateDirty = true;
            }
            SelectionStep step = BuildSelectionStep(before, ColorSelectionMask, SelectionByBrush, SelectionByColor, ColorSelectionEnabled);
            if (step == null) return false;
            step.Coalesce = coalesce; step.Base = coalesce != null ? before : null;
            long bytes = 512 + (long)(step.BeforeTiles.Count + step.AfterTiles.Count) * TileSize * TileSize;
            if (step.BeforeFaces != null) bytes += step.BeforeFaces.LongLength * 4;
            if (step.AfterFaces != null) bytes += step.AfterFaces.LongLength * 4;
            if (step.MoreFaces != null) foreach (var change in step.MoreFaces) bytes += (change.Before.LongLength + change.After.LongLength) * 4;
            Push(new Change { Selection = step, Layer = ActiveLayer, OldActive = ActiveLayer, NewActive = ActiveLayer, Bytes = bytes, Appearance = false });
            return true;
        }

        private SelectionStep BuildSelectionStep(SelectionMark before, byte[] afterMask, bool afterBrush, bool afterColor, bool afterEnabled, List<int> changedTiles = null)
        {
            byte[] a = before.Mask, b = afterMask;
            var step = new SelectionStep
            {
                Width = Width, Height = Height, BeforeNull = a == null, AfterNull = b == null,
                BeforeByBrush = before.ByBrush, BeforeByColor = before.ByColor,
                AfterByBrush = afterBrush, AfterByColor = afterColor
            };
            bool changed = step.BeforeNull != step.AfterNull || step.BeforeByBrush != step.AfterByBrush || step.BeforeByColor != step.AfterByColor;
            if (before.TrackEnabled)
            {
                step.BeforeEnabled = before.Enabled;
                step.AfterEnabled = afterEnabled;
                changed |= before.Enabled != afterEnabled;
            }
            if (a != b)
            {
                int cols = (Width + TileSize - 1) / TileSize, rows = (Height + TileSize - 1) / TileSize;
                int count = changedTiles == null ? cols * rows : changedTiles.Count;
                for (int n = 0; n < count; n++)
                {
                    int key = changedTiles == null ? n : changedTiles[n];
                    int tx = key % cols, ty = key / cols;
                    int x0 = tx * TileSize, y0 = ty * TileSize, x1 = Math.Min(Width, x0 + TileSize), y1 = Math.Min(Height, y0 + TileSize);
                    bool differs = changedTiles != null;
                    for (int y = y0; y < y1 && !differs; y++)
                    {
                        int row = y * Width;
                        for (int x = x0; x < x1; x++)
                        {
                            int i = row + x;
                            if ((a == null ? 0 : a[i]) != (b == null ? 0 : b[i])) { differs = true; break; }
                        }
                    }
                    if (!differs) continue;
                    byte[] old = new byte[TileSize * TileSize], now = new byte[TileSize * TileSize];
                    for (int y = y0; y < y1; y++)
                    {
                        int src = y * Width + x0, dest = (y - y0) * TileSize;
                        if (a != null) Buffer.BlockCopy(a, src, old, dest, x1 - x0);
                        if (b != null) Buffer.BlockCopy(b, src, now, dest, x1 - x0);
                    }
                    step.BeforeTiles.Add(key, old); step.AfterTiles.Add(key, now);
                    changed = true;
                }
            }
            if (before.FaceSet != null)
            {
                bool facesChanged = before.FaceSet.Count != before.Faces.Length;
                if (!facesChanged) foreach (int face in before.Faces) if (!before.FaceSet.Contains(face)) { facesChanged = true; break; }
                if (facesChanged)
                {
                    step.FaceSet = before.FaceSet; step.BeforeFaces = before.Faces;
                    step.AfterFaces = new int[before.FaceSet.Count]; before.FaceSet.CopyTo(step.AfterFaces);
                    changed = true;
                }
            }
            if (before.More != null)
                foreach (var more in before.More)
                {
                    bool moved = more.FaceSet.Count != more.Faces.Length;
                    if (!moved) foreach (int face in more.Faces) if (!more.FaceSet.Contains(face)) { moved = true; break; }
                    if (!moved) continue;
                    var after = new int[more.FaceSet.Count]; more.FaceSet.CopyTo(after);
                    if (step.MoreFaces == null) step.MoreFaces = new List<FaceChange>();
                    step.MoreFaces.Add(new FaceChange { Set = more.FaceSet, Before = more.Faces, After = after });
                    changed = true;
                }
            return changed ? step : null;
        }

        private void ApplySelection(SelectionStep step, bool forward)
        {
            step.Base = null;
            if (step.Width == Width && step.Height == Height)
            {
                Dictionary<int, byte[]> tiles = forward ? step.AfterTiles : step.BeforeTiles;
                if (forward ? step.AfterNull : step.BeforeNull) SetColorSelection(null);
                else if (tiles.Count != 0 || ColorSelectionMask == null)
                {
                    // A fresh array tells every cache that the selection changed.
                    byte[] mask = ColorSelectionMask == null ? new byte[Width * Height] : (byte[])ColorSelectionMask.Clone();
                    int cols = (Width + TileSize - 1) / TileSize;
                    foreach (var pair in tiles)
                    {
                        int x0 = pair.Key % cols * TileSize, y0 = pair.Key / cols * TileSize;
                        int x1 = Math.Min(Width, x0 + TileSize), y1 = Math.Min(Height, y0 + TileSize);
                        for (int y = y0; y < y1; y++)
                            for (int x = x0; x < x1; x++) mask[y * Width + x] = pair.Value[(y - y0) * TileSize + (x - x0)];
                    }
                    SetColorSelection(mask);
                }
                SelectionByBrush = forward ? step.AfterByBrush : step.BeforeByBrush;
                SelectionByColor = forward ? step.AfterByColor : step.BeforeByColor;
                bool? enabled = forward ? step.AfterEnabled : step.BeforeEnabled;
                if (enabled.HasValue) ColorSelectionEnabled = enabled.Value;
            }
            int[] faces = forward ? step.AfterFaces : step.BeforeFaces;
            if (step.FaceSet != null && faces != null)
            {
                step.FaceSet.Clear();
                foreach (int face in faces) step.FaceSet.Add(face);
            }
            if (step.MoreFaces != null)
                foreach (var change in step.MoreFaces)
                {
                    change.Set.Clear();
                    foreach (int face in forward ? change.After : change.Before) change.Set.Add(face);
                }
            SelectionRevision++;
        }

        private static void AddSelectionArrays(HashSet<byte[]> arrays, SelectionStep step)
        {
            foreach (byte[] bytes in step.BeforeTiles.Values) arrays.Add(bytes);
            foreach (byte[] bytes in step.AfterTiles.Values) arrays.Add(bytes);
        }

        // Increases whenever Undo or Redo changes a selection.
        internal int SelectionRevision { get; private set; }
    }
}
