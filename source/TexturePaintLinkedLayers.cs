using System;
using System.Collections.Generic;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintDocument
    {
        internal int LinkedLayerIndex(string id)
        {
            if (String.IsNullOrEmpty(id)) return -1;
            return Layers.FindIndex(layer => layer.LinkGroupId == id);
        }

        internal long LinkedLayerSnapshotBytes()
        {
            // Snapshots share the tile byte arrays. Each stack copies the sparse
            // dictionaries and the Original layer's optional differing-tile set.
            long bytes = 4096;
            foreach (var layer in Layers)
                bytes += 256L + 64L * layer.Tiles.Count + (layer.Differs == null ? 0 : 40L * layer.Differs.Count);
            return bytes + (Companion == null ? 0 : Companion.LinkedLayerSnapshotBytes());
        }

        // Prepare both stacks and their Undo record before the first document in the
        // checklist changes. Unaffected live layers retain their identities.
        internal Action PrepareLinkedLayerEdit(string groupId, int number, bool add)
        {
            if (String.IsNullOrEmpty(groupId) || number < 1) throw new ArgumentException("Invalid layer group.");
            int index = add ? Layers.Count : LinkedLayerIndex(groupId);
            if (Companion != null && Companion.Layers.Count != Layers.Count)
                throw new InvalidOperationException("The overtex1 layer stack no longer matches the main texture.");
            string name = add ? "Layer " + (Layers.Count + 1) : null;
            Change change;
            Action install = PrepareLinkedLayerStack(index, name, groupId, number, out change);
            Action paired = Companion == null ? null :
                Companion.PrepareLinkedLayerStack(index, name, null, number, out change.Linked);
            var node = new LinkedListNode<Change>(change);
            return delegate
            {
                install();
                if (paired != null) { paired(); SyncCompanion(); }
                Push(change, node);
            };
        }

        private Action PrepareLinkedLayerStack(int index, string newName, string id, int number, out Change step)
        {
            bool add = newName != null;
            if (InStroke || HasPendingOpacity)
                throw new InvalidOperationException("Finish the current stroke or layer adjustment first.");
            if (add && Layers.Count >= MaxLayers)
                throw new InvalidOperationException("This texture already has 16 layers. Free a layer or uncheck that target first.");
            if (!add && (index < 0 || index >= Layers.Count))
                throw new InvalidOperationException("The linked layer no longer exists on this texture.");
            if (!add && (Layers[index].Locked || Layers[index].IsOriginal))
                throw new InvalidOperationException("Unlock \"" + Layers[index].Name + "\" on the checked texture before deleting this group.");

            var before = CopyLayers();
            var after = new List<TexturePaintLayer>(before);
            TexturePaintLayer insert = null;
            int next;
            if (add)
            {
                insert = new TexturePaintLayer(newName) { LinkGroupId = id, LinkGroupNumber = id == null ? 0 : number };
                after.Add(insert.Copy());
                next = after.Count - 1;
            }
            else
            {
                after.RemoveAt(index);
                bool withMask = index < after.Count && after[index].IsMask; // By Claude (0.50.109): the mask goes too
                if (withMask) after.RemoveAt(index);
                if (after.Count == 0) { insert = new TexturePaintLayer("Layer 1"); after.Add(insert.Copy()); }
                int removed = withMask ? 2 : 1;
                next = index + removed <= ActiveLayer ? ActiveLayer - removed : Math.Min(index > ActiveLayer ? ActiveLayer : index, after.Count - 1);
                if (next >= 0 && next < after.Count && after[next].IsMask) next--;
            }
            if (Layers.Capacity < after.Count) Layers.Capacity = after.Count;
            step = new Change {
                OldLayers = before, NewLayers = after, OldActive = ActiveLayer, NewActive = next,
                ActionName = (add ? "Add" : "Delete") + " Linked #" + number, Appearance = !add,
                Bytes = LayerBytes(before) + LayerBytes(after) + 4096
            };
            return delegate
            {
                if (!add) { Layers.RemoveAt(index); if (index < Layers.Count && Layers[index].IsMask) Layers.RemoveAt(index); } // By Claude (0.50.109): with its mask
                if (insert != null) Layers.Add(insert);
                if (!add) { RemoveOrphanMasks(); ClearImpossibleClips(); if (ActiveLayer >= Layers.Count) ActiveLayer = Layers.Count - 1; }
                ActiveLayer = next;
                Modified = estimateDirty = true;
                AdvanceGpuRevision();
                if (!add) DirtyAll();
            };
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private bool linkMultiLayers;
        private bool LinkingCheckedLayers
        {
            get { return linkMultiLayers && LinkControlsAvailable; }
        }

        private List<TexturePaintDocument> CheckedLayerDocuments(out int slots)
        {
            return CollectLayerDocuments(out slots, false);
        }

        private List<TexturePaintDocument> CollectLayerDocuments(out int slots, bool skipUnchecked)
        {
            if (Busy || gesture || multiHistory.IsOpen)
                throw new InvalidOperationException("Finish the current stroke before changing linked layers.");
            var docs = new List<TexturePaintDocument>();
            slots = 0;
            AdoptCopiedMultiMaterials();
            foreach (var item in multiTargets)
            {
                if (item.Property != MultiProperty || item.Document == null || item.Document.Property != MultiProperty) continue;
                bool selected = WorkChecklistChecked(item.Renderer, item.Slot);
                if (!selected && skipUnchecked) continue;
                if (!selected || !MultiTargetCurrent(item))
                    throw new InvalidOperationException("The checked painting targets changed. Review the checklist and try again.");
                slots++;
                if (!docs.Contains(item.Document)) docs.Add(item.Document);
            }
            if (!docs.Contains(document))
                throw new InvalidOperationException("Choose a checked texture in the 2D view first.");
            return docs;
        }

        // Resolve by the saved link ID once per drag. A peer may have a different active
        // layer (even a mask), a different layer order, or several slots on the same texture.
        private sealed class LinkedLayerSettings
        {
            internal TexturePaintDocument Source;
            internal TexturePaintLayer Owner;
            internal readonly List<TexturePaintDocument> Documents = new List<TexturePaintDocument>();
            internal readonly List<int> Indices = new List<int>();
            internal readonly List<object> Before = new List<object>();
        }
        private LinkedLayerSettings linkedSettings;

        private bool LinkLayerSettings(TexturePaintLayer layer)
        {
            return !layer.IsMask && !layer.IsOriginal && !String.IsNullOrEmpty(layer.LinkGroupId) &&
                PaintAcrossCheckedMeshes && LinkingCheckedLayers;
        }

        private static bool HasLayerSettingsToReset(TexturePaintLayer layer, bool color, bool tone)
        {
            return (tone && layer.HasAdjustments) || (color && (layer.Saturation != 1 || layer.Hue != 0));
        }

        private bool CanResetLayerSettings(TexturePaintLayer layer, bool color, bool tone)
        {
            if (HasLayerSettingsToReset(layer, color, tone)) return true;
            if ((!color && !tone) || !LinkLayerSettings(layer)) return false;
            // Older projects can have a neutral layer here but adjusted members elsewhere.
            foreach (var item in multiTargets)
            {
                var doc = item.Document;
                if (doc == null || doc == document || item.Property != MultiProperty || doc.Property != MultiProperty) continue;
                foreach (var peer in doc.Layers)
                    if (peer.LinkGroupId == layer.LinkGroupId && HasLayerSettingsToReset(peer, color, tone) &&
                        WorkChecklistChecked(item.Renderer, item.Slot)) return true;
            }
            return false;
        }

        private LinkedLayerSettings BeginLinkedSettings(TexturePaintLayer owner)
        {
            var group = new LinkedLayerSettings { Source = document, Owner = owner };
            int slots;
            long extra = 0;
            foreach (var doc in CollectLayerDocuments(out slots, true))
            {
                int index = doc == document ? doc.ActiveLayer : doc.LinkedLayerIndex(owner.LinkGroupId);
                if (index < 0 || doc.Layers[index].IsMask || doc.Layers[index].IsOriginal) continue;
                if (doc.InStroke || (doc.Companion != null && (doc.Companion.InStroke ||
                    index >= doc.Companion.Layers.Count || doc.Companion.Layers[index].IsMask || doc.Companion.Layers[index].IsOriginal)))
                    throw new InvalidOperationException("Finish painting and check the linked layers before adjusting them.");
                group.Documents.Add(doc);
                group.Indices.Add(index);
                extra += 2 * doc.LinkedLayerSnapshotBytes();
            }
            if (group.Documents.Count < 2) return null;
            FlushSelectionRecord();
            EnsureWorkspaceGrowth(extra);
            foreach (var doc in group.Documents)
            {
                doc.CommitOpacity();
                group.Before.Add(doc.UndoToken);
            }
            return group;
        }

        private void ChangeLayerSetting(LayerSetting setting, float value)
        {
            if (document == null || document.ActiveIsMask) return;
            var layer = document.Active;
            bool linked = LinkLayerSettings(layer);
            if (linkedSettings != null && (!linked || linkedSettings.Source != document || linkedSettings.Owner != layer))
                CommitLayerSettings();
            if (linked && linkedSettings == null) linkedSettings = BeginLinkedSettings(layer);
            if (linkedSettings == null)
                document.SetLayerSettingAt(document.ActiveLayer, setting, value);
            else
            {
                for (int i = 0; i < linkedSettings.Documents.Count; i++)
                    linkedSettings.Documents[i].SetLayerSettingAt(linkedSettings.Indices[i], setting, value);
                nextUpload = 0;
            }
            if (setting == LayerSetting.Blend) CommitLayerSettings();
        }

        private void ResetLayerSettings(bool saturationAllowed, bool adjustAllowed)
        {
            if (saturationAllowed)
            {
                ChangeLayerSetting(LayerSetting.Saturation, 1);
                ChangeLayerSetting(LayerSetting.Hue, 0);
            }
            if (adjustAllowed)
            {
                ChangeLayerSetting(LayerSetting.Brightness, 0);
                ChangeLayerSetting(LayerSetting.Contrast, 1);
            }
            CommitLayerSettings();
        }

        private void CommitLayerSettings()
        {
            var group = linkedSettings;
            if (group == null)
            {
                if (document != null) document.CommitOpacity();
                return;
            }
            linkedSettings = null;
            var after = new List<object>(group.Documents.Count);
            foreach (var doc in group.Documents)
            {
                doc.CommitOpacity();
                after.Add(doc.UndoToken);
            }
            multiHistory.RecordFinishedGroup(group.Documents, group.Before, after, group.Source);
            InvalidateWorkGarments();
        }

        private void ApplyLinkedLayerEdit(List<TexturePaintDocument> docs, string id, int number, bool add)
        {
            FlushSelectionRecord();
            long extra = 0;
            foreach (var doc in docs) extra += doc.LinkedLayerSnapshotBytes();
            EnsureWorkspaceGrowth(extra);
            var changes = new List<Action>(docs.Count);
            foreach (var doc in docs)
            {
                try { changes.Add(doc.PrepareLinkedLayerEdit(id, number, add)); }
                catch (InvalidOperationException ex) { throw new InvalidOperationException(LinkedTargetName(doc) + " — " + ex.Message, ex); }
            }
            multiHistory.ApplyPreparedResizes(docs, changes, document);
            nextUpload = 0;
            InvalidateWorkGarments();
        }

        private string LinkedTargetName(TexturePaintDocument doc)
        {
            var entries = new List<TextureProjectEntry>();
            foreach (var record in namedTextures.Values)
                if (!record.CleanupHidden && record.Edit.Document == doc) entries.Add(record.Info);
            return entries.Count == 0 ? doc.Identity : LinkedMemberNames(entries);
        }

        private void AddLayerFromControls()
        {
            int slots = 0;
            var docs = LinkingCheckedLayers ? CheckedLayerDocuments(out slots) : null;
            if (slots >= 2)
            {
                int number = activeProject.NextLinkGroupNumber();
                ApplyLinkedLayerEdit(docs, Guid.NewGuid().ToString("N"), number, true);
                activeProject.LastLinkGroupNumber = number;
                Message("Added Linked #" + number + " on " + docs.Count + (docs.Count == 1 ? " shared texture." : " checked textures."));
            }
            else document.AddLayer();
            rename = document.Active.Name;
            layerRenaming = false;
        }

        private sealed class LinkedDeleteReview
        {
            internal TextureProject Project;
            internal TexturePaintDocument Viewed;
            internal object Selected;
            internal readonly List<TexturePaintDocument> Documents = new List<TexturePaintDocument>();
            internal readonly HashSet<long> CheckedSlots = new HashSet<long>();
            internal readonly HashSet<string> AffectedEntries = new HashSet<string>(StringComparer.Ordinal);
            internal string Id;
            internal int Number;

            internal bool Matches(LinkedDeleteReview other)
            {
                return Project == other.Project && Viewed == other.Viewed && Selected == other.Selected && Id == other.Id &&
                    Documents.Count == other.Documents.Count && Documents.TrueForAll(other.Documents.Contains) &&
                    CheckedSlots.SetEquals(other.CheckedSlots) && AffectedEntries.SetEquals(other.AffectedEntries);
            }
        }

        private LinkedDeleteReview ReviewLinkedLayerDeletion()
        {
            if (!LinkingCheckedLayers || document == null || String.IsNullOrEmpty(document.Active.LinkGroupId))
                throw new InvalidOperationException("The selected layer changed. Review the deletion again.");
            var review = new LinkedDeleteReview { Project = activeProject, Viewed = document, Selected = document.Active.CloneIdentity,
                Id = document.Active.LinkGroupId, Number = document.Active.LinkGroupNumber };
            int slots;
            foreach (var doc in CheckedLayerDocuments(out slots))
            {
                int at = doc.LinkedLayerIndex(review.Id);
                if (at < 0) continue;
                if (doc.Layers[at].Locked || doc.Layers[at].IsOriginal)
                    throw new InvalidOperationException("Unlock \"" + doc.Layers[at].Name + "\" on " + LinkedTargetName(doc) + " before deleting Linked #" + review.Number + ".");
                review.Documents.Add(doc);
            }
            foreach (var item in multiTargets)
                if (item.Property == MultiProperty && review.Documents.Contains(item.Document))
                    review.CheckedSlots.Add(ChecklistSlot(item.Renderer, item.Slot));
            foreach (var named in namedTextures.Values)
                if (!named.CleanupHidden && review.Documents.Contains(named.Edit.Document))
                    review.AffectedEntries.Add(named.Info.Key);
            return review;
        }

        private void DeleteReviewedLinkedLayers(LinkedDeleteReview review)
        {
            ApplyLinkedLayerEdit(review.Documents, review.Id, review.Number, false);
            rename = document.Active.Name;
            layerRenaming = false;
            Message("Deleted Linked #" + review.Number + " from " + review.Documents.Count + (review.Documents.Count == 1 ? " texture." : " textures."));
        }

        private void DeleteLayerFromControls()
        {
            if (LinkingCheckedLayers && LinkLive(document.Active)) // By Claude (0.50.109): a group with no other layer left deletes like an ordinary layer
            {
                var reviewed = ReviewLinkedLayerDeletion();
                if (reviewed.Project.SkipLinkedDeleteConfirmation)
                {
                    DeleteReviewedLinkedLayers(reviewed);
                    return;
                }
                AskLinkedDeleteConfirmation("Delete Linked #" + reviewed.Number + "?",
                    "Layer linking is on. Delete this layer and its linked layers on checked meshes and any meshes that share those textures?",
                    delegate(bool dontShowAgain)
                    {
                        var current = ReviewLinkedLayerDeletion();
                        if (!reviewed.Matches(current))
                            throw new InvalidOperationException("The selected layer or checked textures changed. Review the deletion again.");
                        DeleteReviewedLinkedLayers(current);
                        if (dontShowAgain) TextureProjectStore.RememberLinkedDeleteConfirmation(current.Project);
                    });
                return;
            }
            document.DeleteLayer();
            rename = document.Active.Name;
            layerRenaming = false;
        }
    }
}
