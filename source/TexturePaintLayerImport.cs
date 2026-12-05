using System;
using System.Collections.Generic;
using System.IO;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintDocument
    {
        // A saved base is deliberately not imported. Sparse paint is added over
        // this document's current base, and both linked stacks share one history
        // action. All validation and allocations precede the stack mutation.
        internal int AddSavedLayers(TexturePaintDocument saved, TexturePaintDocument preparedCompanion = null)
        {
            if (saved == null || Object.ReferenceEquals(saved, this)) throw new IOException("Choose a saved texture-edits file to add.");
            ValidateSavedStack(saved, this);
            if (Layers.Count + saved.Layers.Count > MaxLayers)
                throw new IOException("Adding these layers would exceed the 16-layer limit. Your current layers have been kept.");
            if (LayerBytes(Layers) + LayerBytes(saved.Layers) > MaxEditableBytes)
                throw new IOException("Adding these layers would exceed the 256 MB editable-paint limit. Your current layers have been kept.");
            if (Companion != null && preparedCompanion != null)
                throw new IOException("The current linked texture must be preserved when adding saved layers.");
            TexturePaintDocument linked = Companion ?? preparedCompanion;
            if (saved.Companion != null && linked == null)
                throw new IOException("These saved layers include overtex1. Its current texture and mapping must be available before adding them.");
            if (saved.Companion != null && (Property != "_MainTex" || saved.Companion.Companion != null || saved.Companion.Layers.Count != saved.Layers.Count))
                throw new IOException("The saved linked texture layers do not match.");
            if (linked != null)
            {
                if (Property != "_MainTex" || linked.Property != "_overtex1" || linked.Identity != Identity ||
                    linked.Layers.Count != Layers.Count || linked.Companion != null || Object.ReferenceEquals(linked, saved.Companion))
                    throw new IOException("The current linked texture layers do not match. Your current layers have been kept.");
                if (saved.Companion != null) ValidateSavedStack(saved.Companion, linked);
                long added = saved.Companion == null ? 0 : LayerBytes(saved.Companion.Layers);
                if (LayerBytes(linked.Layers) + added > MaxEditableBytes)
                    throw new IOException("Adding these linked layers would exceed the 256 MB editable-paint limit. Your current layers have been kept.");
            }
            if (InStroke || (linked != null && linked.InStroke))
                throw new InvalidOperationException("Finish the current paint stroke before adding saved layers.");

            // Loaded files are not registered in the workspace. Include their
            // temporary buffers as well as any new composite/base allocations.
            long extra = saved.EstimatedBytes + (long)(Layers.Count + saved.Layers.Count) * 4096;
            if (Object.ReferenceEquals(Composite, Original)) extra += Original.LongLength;
            if (preparedCompanion != null) extra += preparedCompanion.EstimatedBytes;
            if (linked != null && Object.ReferenceEquals(linked.Composite, linked.Original)) extra += linked.Original.LongLength;
            if (MemoryAllowance != null && !MemoryAllowance(extra))
                throw new InvalidOperationException("The painting memory limit is reached. Save and close another texture edit before adding these layers. Your current layers have been kept.");

            var addedLayers = ImportedCopies(saved, false);
            var linkedLayers = linked == null ? null : ImportedCopies(saved.Companion ?? saved, saved.Companion == null);
            var change = new Change { OldLayers = CopyLayers(), OldActive = ActiveLayer, NewActive = Layers.Count + saved.ActiveLayer };
            change.NewLayers = CopyLayers(); foreach (var layer in addedLayers) change.NewLayers.Add(layer.Copy());
            change.Bytes = LayerBytes(change.OldLayers) + LayerBytes(change.NewLayers) + 4096;
            if (linked != null)
            {
                change.Linked = new Change { OldLayers = linked.CopyLayers(), OldActive = linked.ActiveLayer, NewActive = change.NewActive };
                change.Linked.NewLayers = linked.CopyLayers(); foreach (var layer in linkedLayers) change.Linked.NewLayers.Add(layer.Copy());
                change.Linked.Bytes = LayerBytes(change.Linked.OldLayers) + LayerBytes(change.Linked.NewLayers) + 4096;
            }
            if (preparedCompanion != null)
            {
                change.AddedCompanion = preparedCompanion;
                change.Bytes += preparedCompanion.PixelBytes;
            }
            var node = new LinkedListNode<Change>(change);
            // Reserve list growth before the atomic commit below.
            Layers.Capacity = Math.Max(Layers.Capacity, change.NewLayers.Count);
            if (linked != null) linked.Layers.Capacity = Math.Max(linked.Layers.Capacity, change.Linked.NewLayers.Count);
            CommitOpacity();
            if (preparedCompanion != null) Companion = preparedCompanion;
            Layers.AddRange(addedLayers); ActiveLayer = change.NewActive;
            if (linked != null)
            {
                linked.Layers.AddRange(linkedLayers); linked.ActiveLayer = change.NewActive;
                linked.Modified = true; linked.estimateDirty = true; linked.AdvanceGpuRevision(); linked.DirtyAll();
            }
            SyncCompanion(); Push(change, node); Modified = true; AdvanceGpuRevision(); DirtyAll();
            return addedLayers.Count;
        }

        private static List<TexturePaintLayer> ImportedCopies(TexturePaintDocument source, bool empty)
        {
            var layers = source.Layers;
            var result = new List<TexturePaintLayer>(layers.Count);
            bool firstPainted = true; // By Claude (0.50.109): the lowest imported layer has nothing of its own stack to clip to
            foreach (var layer in layers)
            {
                if (!empty)
                {
                    var added = layer.IsOriginal ? source.OriginalEdits(layer) : ImportedCopy(layer);
                    if (!added.IsMask) { if (firstPainted) added.ClipToBelow = false; firstPainted = false; }
                    result.Add(added);
                    continue;
                }
                var partner = layer.EmptyCompanion();
                partner.Imported = true;
                if (partner.IsOriginal)
                {
                    partner.Name = "Base texture edits";
                    partner.Locked = partner.IsOriginal = false;
                }
                result.Add(partner);
            }
            return result;
        }
        private static TexturePaintLayer ImportedCopy(TexturePaintLayer layer)
        {
            var copy = layer.Copy();
            copy.CloneIdentity = new object();
            copy.IsNativeSkinLayer = false;
            copy.LinkGroupId = null; copy.LinkGroupNumber = 0;
            copy.Imported = true;
            return copy;
        }

        private static void ValidateSavedStack(TexturePaintDocument saved, TexturePaintDocument target)
        {
            if (saved.Identity != target.Identity || saved.Property != target.Property)
                throw new IOException("Choose the mesh, material slot and texture these layers were saved for before adding them.");
            if (saved.Width != target.Width || saved.Height != target.Height)
                throw new IOException("The saved image size differs from the current texture. Your current layers have been kept.");
            if (saved.Layers.Count < 1 || saved.Layers.Count > MaxLayers || saved.ActiveLayer < 0 || saved.ActiveLayer >= saved.Layers.Count)
                throw new IOException("The saved layer stack is invalid.");
            int tiles = target.columns * ((target.Height + TileSize - 1) / TileSize);
            foreach (var layer in saved.Layers)
            {
                if (layer == null || layer.Name == null || layer.Name.Length > 512 || float.IsNaN(layer.Opacity) || layer.Opacity < 0 || layer.Opacity > 1)
                    throw new IOException("The saved layer settings are invalid.");
                foreach (var tile in layer.Tiles)
                    if (tile.Key < 0 || tile.Key >= tiles || tile.Value == null || tile.Value.Length != TileBytes)
                        throw new IOException("The saved layer pixels are invalid.");
            }
        }
    }
}
