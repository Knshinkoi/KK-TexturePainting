using System;
using System.Collections.Generic;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintDocument
    {
        internal bool HasNativeSkinLayer(SkinLayerSource source)
        {
            return Layers.Exists(layer => layer.IsNativeSkinLayer && layer.SkinSource == source);
        }

        internal void AddSkinLayers(List<TexturePaintLayer> layers, byte[] cleanBase, List<int> replaceIndices = null, bool restoring = false)
        {
            if (layers == null || layers.Count == 0) return;
            if (cleanBase != null && (Property != "_MainTex" || cleanBase.Length != Original.Length))
                throw new InvalidOperationException("The generated skin does not match this Main texture.");
            if (InStroke || HasPendingOpacity || (Companion != null && (Companion.InStroke || Companion.HasPendingOpacity)))
                throw new InvalidOperationException("Finish the current edit before adding skin layers.");
            if (Companion != null && Companion.Layers.Count != Layers.Count)
                throw new InvalidOperationException("The linked overtex1 layers no longer match the Main texture.");

            var replace = replaceIndices == null ? new List<int>() : new List<int>(replaceIndices);
            replace.Sort();
            for (int i = 0; i < replace.Count; i++)
            {
                int at = replace[i];
                if (at < 0 || at >= Layers.Count || (i > 0 && at == replace[i - 1]) ||
                    Layers[at].SkinSource == SkinLayerSource.None || Layers[at].IsMask || Layers[at].ClipToBelow ||
                    MaskOf(at) != null || (at + 1 < Layers.Count && Layers[at + 1].ClipToBelow))
                    throw new InvalidOperationException("A previous skin layer has masking or linked paint. Keep it separately before replacing it.");
                if (Companion != null && Companion.LayerHasContent(at))
                    throw new InvalidOperationException("A previous skin layer has paint on the linked overtex1 texture. Save that paint separately before replacing it.");
            }
            if (Layers.Count - replace.Count + layers.Count > MaxLayers)
                throw new InvalidOperationException("The texture needs more free layers for the skin artwork (16 at most).");
            long growth = LayerBytes(layers);
            if (cleanBase != null)
            {
                growth += cleanBase.LongLength;
                if (UsesOriginalLayer) growth += OriginalLayerBytes;
                if (UvBaseCoverage != null) growth += cleanBase.LongLength;
            }
            CheckOperationMemory(growth);
            int insert = SkinInsertionIndex(layers, restoring);
            var change = PrepareSkinStack(layers, cleanBase, replace, insert, cleanBase != null || restoring);
            if (Companion != null)
            {
                var linked = new List<TexturePaintLayer>(layers.Count);
                foreach (var layer in layers) linked.Add(layer.EmptyCompanion());
                change.Linked = Companion.PrepareSkinStack(linked, null, replace, insert, false);
            }
            var install = PrepareResizeInstallation(change);
            var node = new LinkedListNode<Change>(change);
            install();
            Push(change, node);
        }

        private int SkinInsertionIndex(List<TexturePaintLayer> layers, bool restoring)
        {
            if (restoring && layers.Count == 1)
            {
                bool above = layers[0].SkinSource == SkinLayerSource.Overlay;
                var other = above ? SkinLayerSource.Underlay : SkinLayerSource.Overlay;
                int partner = Layers.FindIndex(layer => layer.IsNativeSkinLayer && layer.SkinSource == other);
                if (partner >= 0)
                {
                    if (!above)
                    {
                        // Keep the surviving overlay clipped to the same parent if the user moved it.
                        while (partner > 0 && Layers[partner].ClipToBelow) partner = OwnerIndex(partner - 1);
                        return partner;
                    }
                    // Keep the underlay's mask and its entire clipped group attached.
                    int next = UnitEnd(partner) + 1;
                    while (next < Layers.Count && Layers[next].ClipToBelow) next = UnitEnd(next) + 1;
                    return next;
                }
            }
            return UsesOriginalLayer ? 1 : 0;
        }

        private Change PrepareSkinStack(List<TexturePaintLayer> added, byte[] cleanBase, List<int> replace, int insert, bool native)
        {
            var change = new Change {
                OldLayers = CopyLayers(), NewLayers = CopyLayers(), OldActive = ActiveLayer,
                ActionName = "Add overlay and underlay"
            };
            for (int i = replace.Count - 1; i >= 0; i--) change.NewLayers.RemoveAt(replace[i]);
            foreach (var source in added)
            {
                var layer = source.Copy();
                layer.Locked = true;
                layer.IsNativeSkinLayer = native;
                change.NewLayers.Insert(insert++, layer);
            }
            long nextBytes = LayerBytes(change.NewLayers);
            if (nextBytes > MaxEditableBytes) throw new InvalidOperationException("The editable layer limit is reached.");
            var activeId = Active.CloneIdentity;
            int active = change.NewLayers.FindIndex(layer => layer.CloneIdentity == activeId);
            change.NewActive = active >= 0 ? active : change.NewLayers.Count - 1;
            change.Bytes = LayerBytes(change.OldLayers) + nextBytes;
            if (cleanBase != null)
            {
                cleanBase = PreserveUvBase(cleanBase);
                if (UsesOriginalLayer) RebaseSkinOriginalLayer(change.NewLayers[0], cleanBase);
                change.OldResolution = SkinBaseState(Original, HasSeparatedSkinBase);
                change.NewResolution = SkinBaseState(cleanBase, true);
                change.Bytes += Original.LongLength + cleanBase.LongLength;
            }
            return change;
        }

        private ResolutionState SkinBaseState(byte[] pixels, bool separated)
        {
            return new ResolutionState {
                Width = Width, Height = Height, Original = pixels, Selection = ColorSelectionMask,
                UvBaseCoverage = UvBaseCoverage, AtlasX = atlasX, AtlasY = atlasY, AtlasRepeats = atlasRepeats,
                SeparatedSkinBase = separated
            };
        }

        // A Base texture layer can contain earlier brush edits. Refresh unchanged channels
        // individually, even in a tile that also contains edited pixels.
        private void RebaseSkinOriginalLayer(TexturePaintLayer layer, byte[] cleanBase)
        {
            var keys = new List<int>(layer.Tiles.Keys);
            foreach (int key in keys)
            {
                byte[] originalTile = layer.Tiles[key], updated = null;
                int x0, y0, x1, y1;
                GetTileBounds(key, out x0, out y0, out x1, out y1);
                for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    int at = ((y - y0) * TileSize + x - x0) * 8, pixel = (y * Width + x) * 4;
                    for (int c = 0; c < 4; c++)
                    {
                        if (originalTile[at + c] != Original[pixel + c] || originalTile[at + c] == cleanBase[pixel + c]) continue;
                        if (updated == null) updated = (byte[])originalTile.Clone();
                        updated[at + c] = cleanBase[pixel + c];
                    }
                }
                if (updated != null) layer.Tiles[key] = updated;
            }
            layer.Differs = null;
        }
    }
}
