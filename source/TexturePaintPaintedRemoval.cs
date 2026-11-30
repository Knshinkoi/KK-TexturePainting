using System;
using System.Collections.Generic;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class PaintedRemoval
        {
            internal readonly HashSet<TexturePaintDocument> Documents = new HashSet<TexturePaintDocument>();
            internal readonly HashSet<string> Keys = new HashSet<string>(StringComparer.Ordinal);
            internal readonly HashSet<string> SavedKeys = new HashSet<string>(StringComparer.Ordinal);
            internal readonly HashSet<string> SharedSlots = new HashSet<string>(StringComparer.Ordinal);
            internal int TextureCount;
        }

        private bool SavedTextureHasPaint(TextureProjectEntry entry)
        {
            if (entry.HasPaint.HasValue) return entry.HasPaint.Value;
            // Older inventories predate the paint flag. Inspect one payload at a time.
            long pixelBytes = 0;
            using (var stream = TextureProjectStore.OpenTexture(activeProject, entry))
                return TexturePaintDocument.Load(stream, entry.SavedIdentity, entry.Property,
                    delegate(int w, int h) { pixelBytes += (long)w * h * 16; EnsureWorkspaceGrowth(pixelBytes); },
                    delegate(long bytes) { EnsureWorkspaceGrowth(pixelBytes + bytes); }).HasLayerPaint;
        }

        private static bool SameCleanupMaterial(TextureProjectEntry selected, TextureProjectEntry saved)
        {
            return selected.ItemKey == saved.ItemKey && selected.CharacterKey == saved.CharacterKey &&
                (!selected.IsAccessory || selected.ItemSlot == saved.ItemSlot) && selected.MeshPath == saved.MeshPath &&
                selected.Geometry == saved.Geometry && selected.Slot == saved.Slot && selected.Material == saved.Material;
        }

        private static string CleanupSlotLabel(TextureProjectEntry info)
        {
            string item = info.IsAccessory ? "Accessory " + (info.ItemSlot + 1) + " · " + info.Garment : info.Garment;
            string mesh = string.IsNullOrEmpty(item) ? info.Mesh : item + " / " + info.Mesh;
            return mesh + " · Slot " + (info.Slot + 1) + " · " + info.Material;
        }

        private HashSet<string> MaterialCleanupKeys(out string label)
        {
            if (!HasCleanupMaterial) throw new InvalidOperationException("Choose a mesh and material slot to review its textures.");
            var material = MultiOriginalMaterial(browsedWorkMesh, browsedWorkSlot);
            var selected = DescribeProjectTarget(browsedWorkMesh, browsedWorkSlot, material, "", "");
            label = CleanupSlotLabel(selected);
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var record in namedTextures.Values)
                if (WorkCleanupInScope(record)) keys.Add(record.Info.Key);
            foreach (var saved in activeProject.Entries)
                if (!namedTextures.ContainsKey(saved.Key) && SameCleanupMaterial(selected, saved)) keys.Add(saved.Key);
            return keys;
        }

        // Null scope means the whole project. Live documents are authoritative for open
        // rows; an unloaded alias is identified by the immutable payload it shares.
        private PaintedRemoval PlanPaintedRemoval(HashSet<string> scope)
        {
            var plan = new PaintedRemoval();
            var payloads = new HashSet<Guid>();
            var paintedByDocument = new Dictionary<TexturePaintDocument,bool>();
            var savedPaint = new Dictionary<Guid,bool>();
            foreach (var record in namedTextures.Values)
            {
                if (scope != null && !scope.Contains(record.Info.Key)) continue;
                var doc = record.Edit.Document;
                bool painted;
                if (!paintedByDocument.TryGetValue(doc, out painted)) paintedByDocument.Add(doc, painted = doc.HasLayerPaint);
                if (painted) plan.Documents.Add(doc);
            }
            foreach (var record in namedTextures.Values)
            {
                if (!plan.Documents.Contains(record.Edit.Document)) continue;
                plan.Keys.Add(record.Info.Key);
                if (record.Info.Payload != Guid.Empty) payloads.Add(record.Info.Payload);
                if (scope != null && !scope.Contains(record.Info.Key)) plan.SharedSlots.Add(CleanupSlotLabel(record.Info));
            }
            plan.TextureCount = plan.Documents.Count;
            foreach (var entry in activeProject.Entries)
            {
                if (removedEmptyKeys.Contains(entry.Key) || namedTextures.ContainsKey(entry.Key) ||
                    (scope != null && !scope.Contains(entry.Key))) continue;
                bool painted;
                if (!savedPaint.TryGetValue(entry.Payload, out painted))
                    savedPaint.Add(entry.Payload, painted = SavedTextureHasPaint(entry));
                if (painted && payloads.Add(entry.Payload)) plan.TextureCount++;
            }
            foreach (var entry in activeProject.Entries)
            {
                if (removedEmptyKeys.Contains(entry.Key)) continue;
                if (!namedTextures.ContainsKey(entry.Key) && payloads.Contains(entry.Payload))
                {
                    plan.Keys.Add(entry.Key);
                    if (scope != null && !scope.Contains(entry.Key)) plan.SharedSlots.Add(CleanupSlotLabel(entry));
                }
                if (plan.Keys.Contains(entry.Key)) plan.SavedKeys.Add(entry.Key);
            }
            return plan;
        }

        private void ReviewPaintedRemoval()
        {
            CheckProjectIdle();
            var project = activeProject;
            if (project == null) return;
            TextureProjectStore.VerifyCleanupProject(project);
            bool whole = wholeProjectCleanup;
            var mesh = browsedWorkMesh;
            int materialSlot = browsedWorkSlot;
            string scopeLabel = "the whole project “" + project.Name + "”";
            var scope = whole ? null : MaterialCleanupKeys(out scopeLabel);
            var review = PlanPaintedRemoval(scope);
            if (review.TextureCount == 0)
            {
                cleanupReviewNote = "No painted textures in " + scopeLabel + ".";
                Message(cleanupReviewNote);
                return;
            }
            Guid revision = project.Revision;
            string count = review.TextureCount + (review.TextureCount == 1 ? " painted texture" : " painted textures");
            string description = "Removing paint from " + scopeLabel + (whole ? ", including unequipped items." : ".");
            if (review.SharedSlots.Count != 0)
            {
                var shared = new List<string>(review.SharedSlots);
                shared.Sort(StringComparer.Ordinal);
                int shown = Math.Min(shared.Count, 6);
                description += "\nThese edits are also shared with " + string.Join(", ", shared.GetRange(0, shown).ToArray()) +
                    (shown < shared.Count ? " and " + (shared.Count - shown) + " more." : ".");
            }
            AskProject("Remove " + count + "?", description +
                "\nAll layers on these textures, including unsaved paint, will be discarded from Work. Save the project to keep the removals on disk. Exported images and edits already sent to the game are kept.",
                "Remove " + count, delegate {
                    CheckProjectIdle();
                    if (activeProject != project || revision != project.Revision || whole != wholeProjectCleanup ||
                        (!whole && (mesh != browsedWorkMesh || materialSlot != browsedWorkSlot)))
                        throw new InvalidOperationException("The project or material changed. Review the painted textures again.");
                    TextureProjectStore.VerifyCleanupProject(project);
                    var current = PlanPaintedRemoval(whole ? null : MaterialCleanupKeys(out scopeLabel));
                    if (!current.Keys.SetEquals(review.Keys) || !current.Documents.SetEquals(review.Documents) ||
                        !current.SavedKeys.SetEquals(review.SavedKeys) || !current.SharedSlots.SetEquals(review.SharedSlots) ||
                        current.TextureCount != review.TextureCount)
                        throw new InvalidOperationException("The painted textures changed. Review the list again.");
                    ApplyPaintedRemoval(current);
                    cleanupReviewNote = "Removed " + count + ". Save project to keep the removals.";
                    Message(cleanupReviewNote);
                }, null, null, true);
        }

        private void ApplyPaintedRemoval(PaintedRemoval plan)
        {
            if (plan.Documents.Count > 0)
            {
                // Drop the live receivers first. The checklist can bind fresh documents after the removal.
                if (multiTargets.Exists(t => plan.Documents.Contains(t.Document))) ClearMultiBindings();
                if (document != null && plan.Documents.Contains(document)) ChooseTarget(null, 0, 0, true);
                ClearReferencePreviews();
                cloneStroke = null;
                cloneCanvasMoved = false;
                if (cloneLayerDocument != null && plan.Documents.Contains(cloneLayerDocument)) PinCloneLayer(null);
                if (clonePinDocument != null && plan.Documents.Contains(clonePinDocument))
                {
                    clonePinDocument = null; clonePinSurface = null; clonePinCoverage = null;
                    clonePinOnModel = clonePinInTexture = false;
                }
                foreach (var doc in plan.Documents)
                {
                    ForgetProjectTexture(doc);
                    ReleaseCleanedDocument(doc);
                }
                if (MultiMeshPainting) InvalidateChecklistBindings();
            }
            removedEmptyKeys.UnionWith(plan.SavedKeys);
            removedWorkingItem = true;
            InvalidateWorkGarments();
            nextExportCount = 0;
        }
    }
}
