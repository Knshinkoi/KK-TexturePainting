using System;
using System.Collections.Generic;

namespace ClothingFitPreview
{
    // By Claude (0.37.0). The "Original texture" layer lets tools that read a
    // layer's own pixels (Smear, Eraser, Fill, color selection) work on the base
    // image itself. It is an ordinary layer at the bottom of the stack holding the
    // base at full coverage, so adding it changes nothing on screen. Layers only
    // replace what lies beneath them: erasing it restores the untouched base and
    // its opacity fades edits back toward the base, never into transparency.
    internal sealed partial class TexturePaintDocument
    {
        // By Claude: shown as "Base texture" (was "Original texture"); saved projects find this layer by its IsOriginal flag.
        internal const string OriginalLayerName = "Base texture";

        internal bool UsesOriginalLayer
        {
            get { foreach (var layer in Layers) if (layer.IsOriginal) return true; return false; }
        }

        internal bool CanAddOriginalLayer { get { return !UsesOriginalLayer && Layers.Count < MaxLayers; } }

        internal void AddOriginalLayer()
        {
            EndStroke(); SyncCompanion();
            if (UsesOriginalLayer) throw new InvalidOperationException("This texture already has a Base texture layer.");
            if (Layers.Count >= MaxLayers) throw new InvalidOperationException("Each texture supports up to 16 painting layers.");
            long bytes = OriginalLayerBytes + (Companion == null ? 0 : Companion.OriginalLayerBytes);
            if (LayerBytes(Layers) + OriginalLayerBytes > MaxEditableBytes ||
                (Companion != null && LayerBytes(Companion.Layers) + Companion.OriginalLayerBytes > MaxEditableBytes))
                throw new InvalidOperationException("The Base texture layer would exceed the 256 MB editable-paint limit. Combine visible layers or remove a layer first.");
            CheckOperationMemory(bytes);
            // Prepare both copies before changing either stack.
            TexturePaintLayer layer = BuildOriginalLayer();
            TexturePaintLayer linked = Companion == null ? null : Companion.BuildOriginalLayer();
            Structural(delegate
            {
                Layers.Insert(0, layer); ActiveLayer = 0;
                if (Companion != null) Companion.Structural(delegate { Companion.Layers.Insert(0, linked); Companion.ActiveLayer = 0; }, false);
            }, false);
        }

        private long OriginalLayerBytes { get { return (long)TileCount * TileBytes; } }
        private int TileCount { get { return columns * ((Height + TileSize - 1) / TileSize); } }

        private TexturePaintLayer BuildOriginalLayer()
        {
            var layer = new TexturePaintLayer(OriginalLayerName) { IsOriginal = true, Locked = true };
            FillOriginalLayer(layer);
            layer.Differs = new HashSet<int>();
            return layer;
        }

        // Fill every tile the layer lacks with the base at full coverage.
        internal void FillOriginalLayer(TexturePaintLayer layer)
        {
            for (int key = 0; key < TileCount; key++)
                if (!layer.Tiles.ContainsKey(key)) layer.Tiles.Add(key, BaseTile(key, Original));
            layer.ContentPixels = -1; layer.Differs = null;
        }

        // Partner stacks (linked overtex1) mirror the main stack's layer list.
        internal void FillOriginalPartners()
        {
            foreach (var layer in Layers) if (layer.IsOriginal) FillOriginalLayer(layer);
        }

        private byte[] BaseTile(int key, byte[] source)
        {
            var tile = new byte[TileBytes];
            int x0, y0, x1, y1; GetTileBounds(key, out x0, out y0, out x1, out y1);
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    int at = ((y - y0) * TileSize + x - x0) * 8, pixel = (y * Width + x) * 4;
                    tile[at] = source[pixel]; tile[at + 1] = source[pixel + 1]; tile[at + 2] = source[pixel + 2]; tile[at + 3] = source[pixel + 3];
                    tile[at + 4] = tile[at + 5] = tile[at + 6] = tile[at + 7] = 255;
                }
            return tile;
        }

        // A covered channel with a different value changes the result; anything
        // else (no coverage, or the base value itself) shows the base unchanged.
        private bool TileDiffers(int key, byte[] tile)
        {
            if (tile == null) return false;
            int x0, y0, x1, y1; GetTileBounds(key, out x0, out y0, out x1, out y1);
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    int at = ((y - y0) * TileSize + x - x0) * 8, pixel = (y * Width + x) * 4;
                    // One level of rounding from resampling is not an edit.
                    for (int c = 0; c < 4; c++)
                        if (tile[at + 4 + c] != 0 && Math.Abs(tile[at + c] - Original[pixel + c]) > 1) return true;
                }
            return false;
        }

        private HashSet<int> OriginalDiffs(TexturePaintLayer layer)
        {
            if (layer.Differs != null) return layer.Differs;
            var result = new HashSet<int>();
            foreach (var pair in layer.Tiles) if (TileDiffers(pair.Key, pair.Value)) result.Add(pair.Key);
            layer.Differs = result;
            return result;
        }

        private void NoteOriginalTiles(TexturePaintLayer layer, IEnumerable<int> keys)
        {
            if (!layer.IsOriginal || layer.Differs == null) return;
            foreach (int key in keys)
            {
                byte[] tile; layer.Tiles.TryGetValue(key, out tile);
                if (TileDiffers(key, tile)) layer.Differs.Add(key); else layer.Differs.Remove(key);
            }
        }

        // The game may replace the base (a new image or a Maker color change). Show
        // it in every tile the user has not edited; edited tiles keep their pixels.
        private void ReseedOriginalLayers(byte[] fresh)
        {
            foreach (var layer in Layers)
            {
                if (!layer.IsOriginal) continue;
                var edited = OriginalDiffs(layer);
                var keys = new List<int>(layer.Tiles.Keys);
                foreach (int key in keys) if (!edited.Contains(key)) layer.Tiles[key] = FreshTile(key, fresh);
                layer.ContentPixels = -1;
            }
        }

        // By Claude (0.50.56, audit #4): the same refresh for the Undo/Redo history. Layer snapshots and
        // stroke tiles of the Original texture layer that still show the untouched OLD base get the new
        // base, so undoing never brings back pixels from before the refresh. Edited tiles keep their
        // pixels, exactly like the live layer. Call before Original is overwritten (TileDiffers compares
        // against it). History older than a resolution change is left alone (different tile layout).
        private void ReseedOriginalHistory(byte[] fresh)
        {
            // Back in time: the stack at each step is the one before any newer structural step.
            bool original = Layers.Count != 0 && Layers[0].IsOriginal;
            for (var node = undo.Last; node != null; node = node.Previous)
            {
                var change = node.Value;
                if (change.OldResolution != null)
                {
                    if (change.NewResolution.SeparatedSkinBase.HasValue)
                        ReseedOriginalSnapshot(change.NewLayers, fresh);
                    break;
                }
                if (change.Selection != null) continue;
                if (change.OldLayers != null)
                {
                    ReseedOriginalSnapshot(change.NewLayers, fresh);
                    ReseedOriginalSnapshot(change.OldLayers, fresh);
                    original = change.OldLayers.Count != 0 && change.OldLayers[0].IsOriginal;
                }
                else if (change.Layer == 0 && original) { ReseedOriginalTiles(change.Before, fresh); ReseedOriginalTiles(change.After, fresh); }
            }
            // Forward in time (Redo): the stack at each step is the one after any nearer structural step.
            original = Layers.Count != 0 && Layers[0].IsOriginal;
            for (var node = redo.Last; node != null; node = node.Previous)
            {
                var change = node.Value;
                if (change.OldResolution != null)
                {
                    if (change.OldResolution.SeparatedSkinBase.HasValue)
                        ReseedOriginalSnapshot(change.OldLayers, fresh);
                    break;
                }
                if (change.Selection != null) continue;
                if (change.OldLayers != null)
                {
                    ReseedOriginalSnapshot(change.OldLayers, fresh);
                    ReseedOriginalSnapshot(change.NewLayers, fresh);
                    original = change.NewLayers.Count != 0 && change.NewLayers[0].IsOriginal;
                }
                else if (change.Layer == 0 && original) { ReseedOriginalTiles(change.Before, fresh); ReseedOriginalTiles(change.After, fresh); }
            }
        }

        // One new base tile per position, shared by the live layer and every history snapshot (tiles are
        // never changed in place), so a refresh does not multiply memory by the depth of the history.
        private Dictionary<int, byte[]> freshTiles;
        private byte[] FreshTile(int key, byte[] fresh)
        {
            if (freshTiles == null) return BaseTile(key, fresh);
            byte[] tile;
            if (!freshTiles.TryGetValue(key, out tile)) freshTiles.Add(key, tile = BaseTile(key, fresh));
            return tile;
        }

        private void ReseedOriginalSnapshot(List<TexturePaintLayer> layers, byte[] fresh)
        {
            if (layers == null) return;
            foreach (var layer in layers)
            {
                if (!layer.IsOriginal) continue;
                var keys = new List<int>(layer.Tiles.Keys);
                foreach (int key in keys) if (!TileDiffers(key, layer.Tiles[key])) layer.Tiles[key] = FreshTile(key, fresh);
                layer.Differs = null; layer.ContentPixels = -1;
            }
        }

        private void ReseedOriginalTiles(Dictionary<int, byte[]> tiles, byte[] fresh)
        {
            var keys = new List<int>(tiles.Keys);
            foreach (int key in keys)
            {
                byte[] tile = tiles[key];
                if (tile != null && !TileDiffers(key, tile)) tiles[key] = FreshTile(key, fresh);
            }
        }

        // Saved Original texture layers are added from a file as ordinary layers
        // holding only their edits, so they never cover the current stack.
        private TexturePaintLayer OriginalEdits(TexturePaintLayer layer)
        {
            var result = new TexturePaintLayer("Base texture edits") { Visible = layer.Visible, Opacity = layer.Opacity, Saturation = layer.Saturation, Hue = layer.Hue, LockTransparency = layer.LockTransparency, Blend = layer.Blend, Brightness = layer.Brightness, Contrast = layer.Contrast, Imported = true };
            foreach (var pair in layer.Tiles)
            {
                var tile = (byte[])pair.Value.Clone(); bool content = false;
                int x0, y0, x1, y1; GetTileBounds(pair.Key, out x0, out y0, out x1, out y1);
                for (int y = y0; y < y1; y++)
                    for (int x = x0; x < x1; x++)
                    {
                        int at = ((y - y0) * TileSize + x - x0) * 8, pixel = (y * Width + x) * 4;
                        for (int c = 0; c < 4; c++)
                        {
                            if ((c==3 || (layer.Saturation==1 && layer.Hue==0 && !layer.HasAdjustments)) && tile[at + 4 + c] != 0 && Math.Abs(tile[at + c] - Original[pixel + c]) <= 1) tile[at + 4 + c] = 0;
                            if (tile[at + 4 + c] != 0) content = true;
                        }
                    }
                if (content) result.Tiles.Add(pair.Key, tile);
            }
            return result;
        }
    }
}
