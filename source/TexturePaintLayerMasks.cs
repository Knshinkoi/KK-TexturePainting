using System;
using System.Collections.Generic;

namespace ClothingFitPreview
{
    // By Claude (0.50.109): layer masks and Clip to layer below.
    //
    // A mask is stored as its own layer (IsMask) directly above the layer it masks, so painting,
    // Undo, saving, the GPU helper and the linked overtex1 stack all handle it like any other layer.
    // Its paint is the HIDDEN amount: an empty mask hides nothing and costs no memory. Painting on a
    // mask: Paint hides, the Eraser brings the layer back (0.50.110; the same on an inverted mask).
    // A clipped layer only shows where its clipping base (the nearest unclipped layer under it) shows.
    internal sealed partial class TexturePaintDocument
    {
        internal struct ComposeEntry
        {
            internal byte[] Tile, Mask;
            internal TexturePaintLayer Layer;
            internal int Index, MaskMode, Base; // MaskMode 0 none, 1 normal, 2 inverted; Base = entry index or -1
            internal float Opacity;
        }

        internal delegate bool LayerTileReader(TexturePaintLayer layer, int key, out byte[] tile);

        internal bool HasMasksOrClips
        {
            get { foreach (var layer in Layers) if (layer.IsMask || layer.ClipToBelow) return true; return false; }
        }

        // The mask of the layer at 'index', or null.
        internal TexturePaintLayer MaskOf(int index)
        {
            return index >= 0 && index + 1 < Layers.Count && !Layers[index].IsMask && !Layers[index].IsOriginal && Layers[index + 1].IsMask ? Layers[index + 1] : null;
        }

        // The layer a mask belongs to (the index itself when it is not a mask).
        internal int OwnerIndex(int index)
        {
            return index > 0 && index < Layers.Count && Layers[index].IsMask ? index - 1 : index;
        }

        internal bool ActiveIsMask { get { return ActiveLayer >= 0 && ActiveLayer < Layers.Count && Layers[ActiveLayer].IsMask; } }

        // 1 - hidden for a normal mask, hidden for an inverted one. A missing tile hides nothing
        // (normal) or everything (inverted).
        internal static float MaskFactor(byte[] mask, int local, int mode)
        {
            if (mode == 0) return 1f;
            float hidden = mask == null ? 0f : Math.Max(Math.Max(mask[local + 4], mask[local + 5]), Math.Max(mask[local + 6], mask[local + 7])) / 255f;
            return mode == 2 ? hidden : 1f - hidden;
        }

        // The layers that show at one tile, in compose order, with their masks and clipping bases.
        // Masks never compose as paint. A clipped layer is left out when its base does not show here.
        internal static int GatherCompose(List<TexturePaintLayer> layers, int key, LayerTileReader read, ComposeEntry[] entries,
            bool skipOriginal, TexturePaintLayer skipLayer)
        {
            int count = 0, baseEntry = -1;
            bool baseShown = false;
            for (int i = 0; i < layers.Count && count < entries.Length; i++)
            {
                var layer = layers[i];
                if (layer.IsMask) continue;
                bool clipped = layer.ClipToBelow && !layer.IsOriginal;
                if (!clipped) { baseEntry = -1; baseShown = false; }
                if (clipped && !baseShown) continue;
                byte[] tile;
                if (!layer.Visible || layer == skipLayer || layer.Opacity <= 0 || (skipOriginal && layer.IsOriginal) || !read(layer, key, out tile) || tile == null) continue;
                byte[] mask = null; int mode = 0;
                if (!layer.IsOriginal && i + 1 < layers.Count && layers[i + 1].IsMask && layers[i + 1].Visible)
                {
                    mode = layers[i + 1].MaskInverted ? 2 : 1;
                    byte[] found;
                    if (read(layers[i + 1], key, out found)) mask = found;
                    if (mask == null && mode == 2) continue; // inverted and unpainted: all hidden here
                }
                entries[count] = new ComposeEntry { Tile = tile, Mask = mask, Layer = layer, Index = i, MaskMode = mode, Base = clipped ? baseEntry : -1, Opacity = layer.Opacity / 255f };
                if (!clipped) { baseEntry = count; baseShown = true; }
                count++;
            }
            return count;
        }

        // The four channel weights (0..1) of every gathered entry at one texel. Same steps as the
        // GPU helper: coverage x opacity, x mask, x the clipping base's weight.
        internal static void ComposeWeights(ComposeEntry[] entries, int count, int local, float[] weights)
        {
            for (int i = 0; i < count; i++)
            {
                var e = entries[i];
                float mask = MaskFactor(e.Mask, local, e.MaskMode);
                for (int c = 0; c < 4; c++)
                {
                    float weight = e.Tile[local + 4 + c] * e.Opacity;
                    weight *= mask;
                    if (e.Base >= 0) weight *= weights[e.Base * 4 + c];
                    weights[i * 4 + c] = weight;
                }
            }
        }

        private readonly ComposeEntry[] maskedEntries = new ComposeEntry[MaxLayers];
        private readonly float[] maskedWeights = new float[MaxLayers * 4];
        private bool ReadLayerTile(TexturePaintLayer layer, int key, out byte[] tile) { return layer.Tiles.TryGetValue(key, out tile); }

        // Check the reviewed document, including its masks and clipping, only on Send.
        // A linked overtex1 placeholder can carry the badge while holding no artwork.
        internal bool HasVisibleSkinArtwork()
        {
            HashSet<int> checkedTiles = null;
            foreach (var layer in Layers)
            {
                if (layer.SkinSource == SkinLayerSource.None || layer.IsMask || !layer.Visible ||
                    layer.Opacity <= 0 || layer.Tiles.Count == 0) continue;
                if (checkedTiles == null) checkedTiles = new HashSet<int>();
                foreach (var key in layer.Tiles.Keys)
                    if (checkedTiles.Add(key) && TileShowsSkinArtwork(key)) return true;
            }
            return false;
        }

        private bool TileShowsSkinArtwork(int key)
        {
            int count = GatherCompose(Layers, key, ReadLayerTile, maskedEntries, false, null);
            int first = 0;
            while (first < count && maskedEntries[first].Layer.SkinSource == SkinLayerSource.None) ++first;
            if (first == count) return false;

            int x0, y0, x1, y1;
            GetTileBounds(key, out x0, out y0, out x1, out y1);
            for (int y = 0; y < y1 - y0; ++y)
            for (int x = 0; x < x1 - x0; ++x)
            {
                ComposeWeights(maskedEntries, count, (y * TileSize + x) * 8, maskedWeights);
                for (int channel = 0; channel < 4; ++channel)
                for (int i = count - 1; i >= first; --i)
                {
                    float weight = maskedWeights[i * 4 + channel];
                    if (weight <= 0) continue;
                    var entry = maskedEntries[i];
                    if (entry.Layer.SkinSource != SkinLayerSource.None ||
                        (entry.Base >= 0 && maskedEntries[entry.Base].Layer.SkinSource != SkinLayerSource.None)) return true;
                    // A fully opaque Normal layer replaces everything underneath in this channel.
                    if (weight >= 1f && (channel == 3 || entry.Layer.Blend == 0)) break;
                }
            }
            return false;
        }

        // RecomposeRegion for stacks with masks or clipping. Stacks without them keep the original loop.
        private void RecomposeRegionMasked(int x0, int y0, int x1, int y1)
        {
            for (int ty = y0 / TileSize; ty <= (y1 - 1) / TileSize; ty++)
            for (int tx = x0 / TileSize; tx <= (x1 - 1) / TileSize; tx++)
            {
                int key = ty * columns + tx;
                int count = GatherCompose(Layers, key, ReadLayerTile, maskedEntries, false, TransformHidden);
                if (count == 0 && Object.ReferenceEquals(Composite, Original)) continue;
                int left = Math.Max(x0, tx * TileSize), right = Math.Min(x1, (tx + 1) * TileSize);
                int top = Math.Max(y0, ty * TileSize), bottom = Math.Min(y1, (ty + 1) * TileSize);
                for (int y = top; y < bottom; y++) for (int x = left; x < right; x++)
                {
                    int pixel = (y * Width + x) * 4;
                    int local = ((y % TileSize) * TileSize + x % TileSize) * 8;
                    float r = Original[pixel], g = Original[pixel + 1], b = Original[pixel + 2], a = Original[pixel + 3];
                    ComposeWeights(maskedEntries, count, local, maskedWeights);
                    for (int i = 0; i < count; i++)
                    {
                        var e = maskedEntries[i]; var layer = e.Layer; byte[] tile = e.Tile;
                        float sr, sg, sb;
                        Adjust(tile, local, layer.Hue, layer.Saturation, layer.Brightness, layer.Contrast, out sr, out sg, out sb);
                        BlendPaintRgb(layer, ref r, ref g, ref b, sr, sg, sb,
                            maskedWeights[i*4], maskedWeights[i*4+1], maskedWeights[i*4+2]);
                        a += (tile[local + 3] - a) * maskedWeights[i * 4 + 3];
                    }
                    byte red = RoundByte(r), green = RoundByte(g), blue = RoundByte(b), alpha = RoundByte(a);
                    if (Object.ReferenceEquals(Composite, Original))
                    {
                        if (red == Original[pixel] && green == Original[pixel + 1] && blue == Original[pixel + 2] && alpha == Original[pixel + 3]) continue;
                        if (MemoryAllowance != null && !MemoryAllowance(Original.LongLength))
                            throw new InvalidOperationException("The painting workspace memory limit is reached. Save and close another texture's edits before painting more.");
                        Composite = (byte[])Original.Clone(); estimateDirty = true;
                    }
                    Composite[pixel] = red; Composite[pixel + 1] = green; Composite[pixel + 2] = blue; Composite[pixel + 3] = alpha;
                }
                for (int i = 0; i < count; i++) maskedEntries[i] = default(ComposeEntry);
            }
        }

        // ---------------------------------------------------------------- GPU flags

        internal uint GpuVisibleBits(TexturePaintLayer layer)
        {
            if (layer.IsMask) return 4u | (layer.Visible ? 1u : 0u) | (layer.MaskInverted ? 8u : 0u) | (layer.ShowTint && layer.Visible ? 16u : 0u);
            if (!layer.Visible || layer == TransformHidden) return layer.ClipToBelow && !layer.IsOriginal ? 2u : 0u;
            return 1u | (layer.ClipToBelow && !layer.IsOriginal ? 2u : 0u) | (layer.UsesLinearSkinBlend ? 32u : 0u) | (layer.IsOriginal ? 64u : 0u) |
                ((uint)Math.Max(0, Math.Min(255, layer.Blend)) << 8) | PackHue(layer.Hue);
        }

        // ---------------------------------------------------------------- structure

        // Each layer with its mask is one unit for moving, deleting and copying.
        private int UnitEnd(int index) { return MaskOf(index) != null ? index + 1 : index; }

        // The lowest painted layer has only the protected Original texture (or nothing) below it.
        internal bool CanClipAt(int index)
        {
            index = OwnerIndex(index);
            if (index < 0 || index >= Layers.Count || Layers[index].IsOriginal || Layers[index].IsMask) return false;
            for (int i = index - 1; i >= 0; i--)
                if (!Layers[i].IsMask && !Layers[i].IsOriginal) return true;
            return false;
        }

        // Clipping is cleared where it no longer has a painted layer below to clip to.
        private void ClearImpossibleClips()
        {
            for (int i = 0; i < Layers.Count; i++)
                if (Layers[i].ClipToBelow && !CanClipAt(i)) Layers[i].ClipToBelow = false;
        }

        // A mask whose owner is gone (Original or another mask below it, or nothing) is removed.
        private void RemoveOrphanMasks()
        {
            for (int i = Layers.Count - 1; i >= 0; i--)
                if (Layers[i].IsMask && (i == 0 || Layers[i - 1].IsMask || Layers[i - 1].IsOriginal)) Layers.RemoveAt(i);
            if (ActiveLayer >= Layers.Count) ActiveLayer = Layers.Count - 1;
        }

        internal void AddMask(int index, byte[] selection)
        {
            index = OwnerIndex(index);
            if (index < 0 || index >= Layers.Count || Layers[index].IsOriginal) throw new InvalidOperationException("The Base texture layer cannot have a mask.");
            if (MaskOf(index) != null) throw new InvalidOperationException("This layer already has a mask.");
            if (Layers.Count >= MaxLayers) throw new InvalidOperationException("Each texture supports up to 16 layers, masks included. Free a layer first.");
            if (Layers[index].Locked) throw new InvalidOperationException("Unlock the layer before adding a mask.");
            var mask = NewMask(Layers[index].Name, selection);
            Structural(delegate
            {
                Layers.Insert(index + 1, mask);
                ActiveLayer = index;
                if (Companion != null) Companion.InsertCompanionMask(index);
            });
        }

        private void InsertCompanionMask(int index)
        {
            Structural(delegate { Layers.Insert(Math.Min(index + 1, Layers.Count), NewMask(Layers[Math.Min(index, Layers.Count - 1)].Name, null)); ActiveLayer = Math.Min(index, Layers.Count - 1); });
        }

        // From a selection (one byte per pixel, 255 = selected): an inverted mask whose paint is the
        // selection, so only the selected area shows and nothing else needs memory.
        private TexturePaintLayer NewMask(string owner, byte[] selection)
        {
            var mask = new TexturePaintLayer((owner ?? "Layer") + " mask") { IsMask = true, ContentPixels = 0 };
            if (selection == null) return mask;
            if (selection.Length != Width * Height) throw new InvalidOperationException("The selection does not match this texture's size.");
            mask.MaskInverted = true;
            int rows = (Height + TileSize - 1) / TileSize;
            for (int ty = 0; ty < rows; ty++)
            for (int tx = 0; tx < columns; tx++)
            {
                byte[] tile = null;
                for (int y = ty * TileSize; y < Math.Min(Height, (ty + 1) * TileSize); y++)
                for (int x = tx * TileSize; x < Math.Min(Width, (tx + 1) * TileSize); x++)
                {
                    byte value = selection[y * Width + x];
                    if (value == 0) continue;
                    if (tile == null) tile = new byte[TileBytes];
                    int local = ((y % TileSize) * TileSize + x % TileSize) * 8;
                    tile[local] = tile[local + 1] = tile[local + 2] = tile[local + 3] = 255;
                    tile[local + 4] = tile[local + 5] = tile[local + 6] = tile[local + 7] = value;
                }
                if (tile != null) mask.Tiles.Add(ty * columns + tx, tile);
            }
            mask.ContentPixels = -1;
            return mask;
        }

        internal void DeleteMask(int index)
        {
            index = OwnerIndex(index);
            if (MaskOf(index) == null) return;
            if (Layers[index].Locked) throw new InvalidOperationException("Unlock the layer before deleting its mask.");
            Structural(delegate { Layers.RemoveAt(index + 1); ActiveLayer = index; if (Companion != null) Companion.DeleteCompanionMask(index); });
        }

        private void DeleteCompanionMask(int index)
        {
            if (MaskOf(index) == null) return;
            Structural(delegate { Layers.RemoveAt(index + 1); ActiveLayer = Math.Min(index, Layers.Count - 1); });
        }

        // Turn off keeps the mask but ignores it.
        internal void SetMaskEnabled(int index, bool value)
        {
            index = OwnerIndex(index);
            var mask = MaskOf(index);
            if (mask == null || mask.Visible == value) return;
            Structural(delegate { mask.Visible = value; if (Companion != null) Companion.SetMaskEnabled(index, value); });
        }

        internal void InvertMask(int index)
        {
            index = OwnerIndex(index);
            var mask = MaskOf(index);
            if (mask != null) SetMaskInverted(index, !mask.MaskInverted);
        }

        private void SetMaskInverted(int index, bool value)
        {
            var mask = MaskOf(index);
            if (mask == null || mask.MaskInverted == value) return;
            Structural(delegate { mask.MaskInverted = value; if (Companion != null) Companion.SetMaskInverted(index, value); });
        }

        // Bake the mask into the layer's coverage, then remove it. One Undo step.
        internal void ApplyMask(int index)
        {
            index = OwnerIndex(index);
            if (MaskOf(index) == null) return;
            if (Layers[index].Locked) throw new InvalidOperationException("Unlock the layer before applying its mask.");
            var owner = Layers[index];
            var applied = MaskedCopy(owner, Layers[index + 1]);
            TexturePaintLayer companionApplied = null;
            if (Companion != null && Companion.MaskOf(index) != null) companionApplied = Companion.MaskedCopy(Companion.Layers[index], Companion.Layers[index + 1]);
            Structural(delegate
            {
                Layers[index] = applied; Layers.RemoveAt(index + 1); ActiveLayer = index;
                if (companionApplied != null) Companion.Structural(delegate { Companion.Layers[index] = companionApplied; Companion.Layers.RemoveAt(index + 1); Companion.ActiveLayer = index; });
            });
        }

        private TexturePaintLayer MaskedCopy(TexturePaintLayer owner, TexturePaintLayer mask)
        {
            var result = owner.Copy();
            result.Tiles.Clear();
            int mode = mask.Visible ? (mask.MaskInverted ? 2 : 1) : 0;
            foreach (var pair in owner.Tiles)
            {
                byte[] maskTile; mask.Tiles.TryGetValue(pair.Key, out maskTile);
                if (mode == 0 || (mode == 1 && maskTile == null)) { result.Tiles.Add(pair.Key, pair.Value); continue; }
                if (mode == 2 && maskTile == null) continue;
                var tile = (byte[])pair.Value.Clone();
                bool content = false;
                for (int local = 0; local < TileBytes; local += 8)
                {
                    float factor = MaskFactor(maskTile, local, mode);
                    for (int c = 4; c < 8; c++) { tile[local + c] = RoundByte(tile[local + c] * factor); content |= tile[local + c] != 0; }
                }
                if (content) result.Tiles.Add(pair.Key, tile);
            }
            result.ContentPixels = -1;
            return result;
        }

        // A view only (never saved, no Undo step): the GPU preview tints the hidden parts red.
        internal void SetMaskTint(int index, bool value)
        {
            var mask = MaskOf(OwnerIndex(index));
            if (mask == null || mask.ShowTint == value) return;
            mask.ShowTint = value; AdvanceGpuRevision(); DirtyAll();
        }

        internal void SetMaskFromSelection(int index, byte[] selection)
        {
            index = OwnerIndex(index);
            var mask = MaskOf(index);
            if (mask == null) return;
            if (Layers[index].Locked) throw new InvalidOperationException("Unlock the layer before changing its mask.");
            var replacement = NewMask(Layers[index].Name, selection);
            replacement.Visible = mask.Visible; replacement.ShowTint = mask.ShowTint;
            Structural(delegate { Layers[index + 1] = replacement; ActiveLayer = index; });
        }

        internal void SetClipToBelow(int index, bool value)
        {
            index = OwnerIndex(index);
            if (index < 0 || index >= Layers.Count || Layers[index].ClipToBelow == value) return;
            if (value && !CanClipAt(index)) throw new InvalidOperationException("There is no painted layer below this one to clip to.");
            Structural(delegate { Layers[index].ClipToBelow = value; if (Companion != null && (!value || Companion.CanClipAt(index))) Companion.SetClipToBelow(index, value); });
        }

        // The layer and its mask (if any) are deleted together; deleting while on the mask deletes only the mask.
        private void DeleteActiveUnit()
        {
            if (ActiveIsMask) { int owner = ActiveLayer - 1; Layers.RemoveAt(ActiveLayer); ActiveLayer = owner; }
            else
            {
                int end = UnitEnd(ActiveLayer);
                Layers.RemoveRange(ActiveLayer, end - ActiveLayer + 1);
                if (Layers.Count == 0) Layers.Add(new TexturePaintLayer("Layer 1"));
                ActiveLayer = Math.Min(ActiveLayer, Layers.Count - 1);
                if (Layers[ActiveLayer].IsMask) ActiveLayer--;
            }
            RemoveOrphanMasks();
            ClearImpossibleClips();
        }

        // Move the active layer (with its mask) past the next layer unit up (+1) or down (-1).
        private bool MoveActiveUnit(int offset)
        {
            int start = OwnerIndex(ActiveLayer), end = UnitEnd(start);
            bool onMask = ActiveIsMask;
            if (offset > 0)
            {
                int otherStart = end + 1; if (otherStart >= Layers.Count) return false;
                int otherEnd = UnitEnd(otherStart);
                var unit = Layers.GetRange(start, end - start + 1);
                Layers.RemoveRange(start, unit.Count);
                int insert = otherEnd - unit.Count + 1;
                Layers.InsertRange(insert, unit);
                ActiveLayer = insert + (onMask ? 1 : 0);
            }
            else
            {
                int otherEnd = start - 1; if (otherEnd < 0) return false;
                int otherStart = OwnerIndex(otherEnd);
                if (Layers[otherStart].IsOriginal) throw new InvalidOperationException("The Base texture layer always stays at the bottom.");
                var unit = Layers.GetRange(start, end - start + 1);
                Layers.RemoveRange(start, unit.Count);
                Layers.InsertRange(otherStart, unit);
                ActiveLayer = otherStart + (onMask ? 1 : 0);
            }
            ClearImpossibleClips();
            return true;
        }
    }
}
