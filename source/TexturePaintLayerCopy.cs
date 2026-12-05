using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.67). Copy layer: an exact copy of a layer (opacity, blend mode,
    // adjustments, baked tag and paint) placed directly above it as one Undo step.
    // Copying the Original texture layer gives an ordinary, unlocked layer. Tiles are
    // shared copy-on-write, so painting on either layer never changes the other.
    // By Claude (0.50.68): with a selection, the button becomes "Copy selection" and the
    // copy holds only the pixels inside it (selected faces and/or Brush selection / Select by color).
    internal sealed partial class TexturePaintDocument
    {
        internal static string CopyName(string name)
        {
            string result = (name ?? "Layer").Trim() + " copy";
            return result.Length > 80 ? result.Substring(0, 80) : result;
        }

        internal void CopyActiveLayer()
        {
            if (Active == null) return;
            AddLayerCopy(Layers[OwnerIndex(ActiveLayer)], null); // By Claude (0.50.109): on a mask, copy its layer (with the mask)
        }

        // tiles == null copies the source paint; otherwise the copy holds these tiles.
        internal void AddLayerCopy(TexturePaintLayer source, Dictionary<int, byte[]> tiles)
        {
            int index = Layers.IndexOf(source);
            if (index < 0) throw new InvalidOperationException("The layer is no longer available.");
            if (InStroke) throw new InvalidOperationException("Finish the current paint stroke before copying the layer.");
            if (Layers.Count + (tiles == null && MaskOf(index) != null ? 2 : 1) > MaxLayers) throw new InvalidOperationException("Each texture supports up to 16 painting layers, masks included. Delete or combine layers to make a copy.");
            long added = (long)(tiles == null ? source.Tiles.Count : tiles.Count) * TileBytes;
            if (LayerBytes(Layers) + added > MaxEditableBytes)
                throw new InvalidOperationException("Copying this layer would exceed the 256 MB editable-paint limit. Your layers have been kept.");
            string name = CopyName(source.Name);
            Structural(delegate
            {
                InsertLayerCopy(index, source, tiles, name);
                // The linked overtex1 stack mirrors the main stack's layer list.
                var linked = Companion;
                if (linked != null)
                    linked.Structural(delegate
                    {
                        if (index < linked.Layers.Count)
                            linked.InsertLayerCopy(index, linked.Layers[index], tiles == null ? null : new Dictionary<int, byte[]>(), name);
                        else { linked.Layers.Add(new TexturePaintLayer(name)); linked.ActiveLayer = linked.Layers.Count - 1; }
                    });
            });
        }

        // The layer's pixels inside the mask (one byte per texture pixel, 0 = outside).
        // Tiles with no paint left are dropped.
        internal Dictionary<int, byte[]> SelectedTiles(TexturePaintLayer layer, byte[] mask)
        {
            if (mask == null || mask.Length != Width * Height) throw new InvalidOperationException("The selection does not match this texture. Make the selection again.");
            var result = new Dictionary<int, byte[]>();
            long editableLeft=MaxEditableBytes-LayerBytes(Layers), allowed=0;
            foreach (var pair in layer.Tiles)
            {
                int x0, y0, x1, y1; GetTileBounds(pair.Key, out x0, out y0, out x1, out y1);
                byte[] source = pair.Value, tile = null;
                for (int y = y0; y < y1; y++)
                    for (int x = x0; x < x1; x++)
                    {
                        if (mask[y * Width + x] == 0) continue;
                        int at = ((y - y0) * TileSize + x - x0) * 8;
                        if (source[at + 4] == 0 && source[at + 5] == 0 && source[at + 6] == 0 && source[at + 7] == 0) continue;
                        if (tile == null)
                        {
                            long required=(result.Count+1L)*TileBytes;
                            if (required>editableLeft) throw new InvalidOperationException("The selected artwork is too large for another editable layer.");
                            if (MemoryAllowance!=null && required>allowed)
                            {
                                allowed=Math.Min(editableLeft,required+1024*1024);
                                if (!MemoryAllowance(mask.LongLength+allowed))
                                {
                                    allowed=required;
                                    if (!MemoryAllowance(mask.LongLength+required))
                                        throw new InvalidOperationException("The selected artwork exceeds the painting memory limit. Save and close another texture edit first.");
                                }
                            }
                            tile = new byte[TileBytes];
                        }
                        Buffer.BlockCopy(source, at, tile, at, 8);
                    }
                if (tile != null) result.Add(pair.Key, tile);
            }
            return result;
        }

        private void InsertLayerCopy(int index, TexturePaintLayer source, Dictionary<int, byte[]> tiles, string name)
        {
            var copy = source.Copy();
            copy.PathRepeatOwner = null; // A user-made copy is independent of the active path result.
            copy.CloneIdentity = new object();
            copy.IsNativeSkinLayer = false;
            copy.LinkGroupId = null; copy.LinkGroupNumber = 0;
            copy.Name = name;
            if (copy.IsOriginal) { copy.IsOriginal = false; copy.Locked = false; copy.ContentPixels = -1; }
            copy.Differs = null;
            if (tiles != null)
            {
                copy.Tiles.Clear();
                foreach (var pair in tiles) copy.Tiles.Add(pair.Key, pair.Value);
                copy.ContentPixels = -1;
            }
            // By Claude (0.50.109): the copy goes above the layer's mask, and a full copy takes a copy of the mask.
            int at = UnitEnd(index) + 1;
            var mask = tiles == null ? MaskOf(index) : null;
            Layers.Insert(at, copy);
            if (mask != null)
            {
                var maskCopy = mask.Copy();
                maskCopy.PathRepeatOwner = null; maskCopy.CloneIdentity = new object();
                maskCopy.LinkGroupId = null; maskCopy.LinkGroupNumber = 0;
                maskCopy.Name = name + " mask";
                Layers.Insert(at + 1, maskCopy);
            }
            ActiveLayer = at;
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        // By Claude (0.50.68): the Copy button in Layers.
        private bool HasCopySelection { get { return PlacementFacesActive || PlacementColorsActive; } }

        private void CopyLayerOrSelection()
        {
            var layer = document.Active;
            if (!HasCopySelection) { document.CopyActiveLayer(); Message("Copied " + layer.Name + " to a new layer above it. Undo removes the copy."); return; }
            CopySelectedLayerArea(false);
        }

        private void CopySelectedLayerArea(bool useAreaRegardlessOfPaintRestriction)
        {
            var layer=document.Layers[document.OwnerIndex(document.ActiveLayer)]; // By Claude (0.50.109): on a mask, its layer
            EnsureWorkspaceGrowth((long)document.Width * document.Height);
            byte[] mask=useAreaRegardlessOfPaintRestriction ? CaptureMask(document,MultiMeshPainting)
                : SelectionPixelMask(PlacementFacesActive,PlacementColorsActive);
            var tiles = document.SelectedTiles(layer, mask);
            if (tiles.Count == 0) throw new InvalidOperationException("The selected area of " + layer.Name + " has no paint, so nothing was copied.");
            EnsureWorkspaceGrowth((long)tiles.Count * TexturePaintDocument.TileBytes);
            document.AddLayerCopy(layer, tiles);
            Message("Copied the selected area of " + layer.Name + " to a new layer above it. Use Transform to flip and move it. Undo removes the copy.");
        }
    }
}
