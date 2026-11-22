using System;
using System.Collections.Generic;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintDocument
    {
        // By Claude (0.43.21): adds one finished layer on top of the stack as a
        // single Undo step. Tiles hold RGBA values followed by RGBA coverage.
        // A linked overtex1 document receives its own matching layer.
        internal void AddPreparedLayer(string name, Dictionary<int, byte[]> tiles, Dictionary<int, byte[]> linkedTiles)
        {
            AddPreparedLayer(name, tiles, linkedTiles, 0);
        }

        // By Claude (0.43.95): with a blend mode.
        internal void AddPreparedLayer(string name, Dictionary<int, byte[]> tiles, Dictionary<int, byte[]> linkedTiles, int blend)
        {
            if (tiles == null) throw new ArgumentNullException("tiles");
            if (Layers.Count >= MaxLayers) throw new InvalidOperationException("this texture already has 16 layers");
            if (Companion != null && (linkedTiles == null || Companion.Layers.Count >= MaxLayers))
                throw new InvalidOperationException("its linked overtex1 texture could not take the new layer");
            long added = (long)tiles.Count * TileBytes;
            if (LayerBytes(Layers) + added > MaxEditableBytes)
                throw new InvalidOperationException("the editable layer limit is reached");
            if (MemoryAllowance != null && !MemoryAllowance(added + (linkedTiles == null ? 0 : (long)linkedTiles.Count * TileBytes)))
                throw new InvalidOperationException("the painting memory limit is reached");
            Structural(delegate
            {
                var layer = new TexturePaintLayer(name) { Blend = blend };
                foreach (var pair in tiles) layer.Tiles.Add(pair.Key, pair.Value);
                Layers.Add(layer);
                ActiveLayer = Layers.Count - 1;
                if (Companion != null) Companion.AddPreparedLayer(name, linkedTiles, null, blend);
            });
        }

        internal bool CanReplaceBakeLayer(object token)
        {
            return token != null && token == UndoToken && !InStroke && !HasPendingOpacity &&
                (Companion == null || (!Companion.InStroke && !Companion.HasPendingOpacity));
        }

        // Prepare the live layers and the Undo step before changing any texture in the bake.
        // A replacement uses the current layers beneath the preview (including refreshed originals).
        internal Action PrepareBakeLayerChange(object token, string name, Dictionary<int, byte[]> tiles, int blend, out long added)
        {
            if (InStroke || HasPendingOpacity || (Companion != null && (Companion.InStroke || Companion.HasPendingOpacity)) ||
                (token != null && !CanReplaceBakeLayer(token)))
                throw new InvalidOperationException("the texture changed while baking");
            var previous = token == null ? null : undo.Last.Value;
            bool replacing = previous != null;
            added = tiles == null ? 0 : (long)tiles.Count * TileBytes;
            var layer = tiles == null ? null : new TexturePaintLayer(name) { Blend = blend, Baked = true };
            if (layer != null)
                foreach (var pair in tiles) layer.Tiles.Add(pair.Key, pair.Value);

            var change = MakeBakeLayerChange(previous, layer);
            if (Companion != null)
            {
                var linked = layer == null ? null : new TexturePaintLayer(name) { Blend = blend };
                change.Linked = Companion.MakeBakeLayerChange(replacing ? previous.Linked : null, linked);
            }
            if (added > 0 && MemoryAllowance != null && !MemoryAllowance(added))
                throw new InvalidOperationException("the painting memory limit is reached");

            Action install = PrepareResizeInstallation(change);
            var node = layer == null ? null : new LinkedListNode<Change>(change);
            return delegate
            {
                if (replacing)
                {
                    historyBytes -= previous.Bytes;
                    undo.RemoveLast();
                }
                install();
                if (node != null) Push(change, node);
            };
        }

        private Change MakeBakeLayerChange(Change previous, TexturePaintLayer layer)
        {
            var lower = CopyLayers();
            int active = ActiveLayer;
            if (previous != null)
            {
                lower.RemoveAt(lower.Count - 1);
                if (active == lower.Count) active = previous.OldActive;
            }
            var next = new List<TexturePaintLayer>(lower);
            if (layer != null)
            {
                if (next.Count >= MaxLayers) throw new InvalidOperationException("this texture already has 16 layers");
                next.Add(layer);
                if (LayerBytes(next) > MaxEditableBytes) throw new InvalidOperationException("the editable layer limit is reached");
            }
            return new Change
            {
                OldLayers = lower, OldActive = active,
                NewLayers = next, NewActive = layer == null ? active : next.Count - 1,
                Bytes = LayerBytes(lower) + LayerBytes(next)
            };
        }

        // By Claude (0.43.23): adds several finished layers on top as one Undo step.
        // A linked overtex1 document gets matching empty layers, so both stacks stay paired.
        internal void AddPreparedLayers(List<TexturePaintLayer> added)
        {
            if (added == null || added.Count == 0) return;
            if (Layers.Count + added.Count > MaxLayers)
                throw new InvalidOperationException("it has room for only " + Math.Max(0, MaxLayers - Layers.Count) + " more layer(s) (16 at most)");
            long bytes = LayerBytes(added);
            if (LayerBytes(Layers) + bytes > MaxEditableBytes) throw new InvalidOperationException("the editable layer limit is reached");
            if (MemoryAllowance != null && !MemoryAllowance(bytes)) throw new InvalidOperationException("the painting memory limit is reached");
            Structural(delegate
            {
                foreach (var layer in added) Layers.Add(layer);
                ActiveLayer = Layers.Count - 1;
                if (Companion != null)
                {
                    var empty = new List<TexturePaintLayer>();
                    foreach (var layer in added)
                        empty.Add(new TexturePaintLayer(layer.Name) { Visible = layer.Visible, Locked = layer.Locked, Opacity = layer.Opacity, Saturation = layer.Saturation, Blend = layer.Blend, Brightness = layer.Brightness, Contrast = layer.Contrast });
                    Companion.AddPreparedLayers(empty);
                }
            });
        }

        // By Claude (0.43.23): removes the given layers as one Undo step.
        internal void RemoveLayers(List<int> indices)
        {
            if (indices == null || indices.Count == 0) return;
            var order = new List<int>(indices); order.Sort();
            foreach (int index in order)
            {
                if (index < 0 || index >= Layers.Count) throw new InvalidOperationException("a chosen layer no longer exists");
                if (Layers[index].Locked) throw new InvalidOperationException("unlock \"" + Layers[index].Name + "\" first");
            }
            Structural(delegate
            {
                for (int k = order.Count - 1; k >= 0; k--) Layers.RemoveAt(order[k]);
                if (Layers.Count == 0) Layers.Add(new TexturePaintLayer("Layer 1"));
                ActiveLayer = Math.Min(ActiveLayer, Layers.Count - 1);
                if (Companion != null) Companion.RemoveLayers(order);
            });
        }
    }
}
