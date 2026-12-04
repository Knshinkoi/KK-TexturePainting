using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.124): names the texture shown in 2D and the checked targets an action reaches,
    // so hover text can say exactly what a button changes. Shared by Refresh texture now and by the
    // multi-mesh versions of Mirror, Image file, Transform and Send to texture later.
    internal sealed partial class TexturePaintingPanel
    {
        private TexturePaintDocument scopeDocument; private Renderer scopeRenderer; private int scopeSlot = -1, scopeTargets = -1, scopeFrame = -1;
        private string scopeName = ""; private List<string> scopeSharers = new List<string>(); private int scopeOthers;
        // By Claude (0.50.125): checked meshes on the same material as the shown one, and the rest.
        private List<string> scopeMaterialSharers = new List<string>(); private int scopeMaterialOthers;

        private void UpdateActionScope()
        {
            int frame = Time.frameCount;
            if (frame == scopeFrame) return;
            scopeFrame = frame;
            int count = MultiMeshPainting ? multiTargets.Count : 0;
            if (scopeDocument == document && scopeRenderer == target && scopeSlot == slot && scopeTargets == count) return;
            scopeDocument = document; scopeRenderer = target; scopeSlot = slot; scopeTargets = count;
            scopeName = ShownTextureName(); scopeSharers = new List<string>(); scopeOthers = 0;
            scopeMaterialSharers = new List<string>(); scopeMaterialOthers = 0;
            if (!MultiMeshPainting || document == null) return;
            Material shown = target ? LookupOriginalMaskMaterial(target, slot) : null;
            foreach (var item in multiTargets)
            {
                if (item.Renderer == target && item.Slot == slot) continue;
                if (shown && item.Renderer && LookupOriginalMaskMaterial(item.Renderer, item.Slot) == shown)
                { string sharer = TargetName(item.Renderer, item.Slot); if (!scopeMaterialSharers.Contains(sharer)) scopeMaterialSharers.Add(sharer); }
                else scopeMaterialOthers++;
            }
            foreach (var item in multiTargets)
            {
                if (item.Document != document) { scopeOthers++; continue; }
                if (item.Renderer == target && item.Slot == slot) continue;
                string name = TargetName(item.Renderer, item.Slot);
                if (!scopeSharers.Contains(name)) scopeSharers.Add(name);
            }
        }

        private string ShownTextureName()
        {
            if (document == null || !target) return "the texture in the 2D view";
            return "the " + PropertyLabel(document.Property) + " of " + TargetName(target, slot);
        }

        private string TargetName(Renderer piece, int index)
        {
            if (!piece) return "a removed mesh";
            string owner = MeshOwnerLabel(piece);
            if (owner.Length == 0) owner = piece.name;
            var materials = piece.sharedMaterials;
            return materials != null && materials.Length > 1 ? owner + " (material slot " + (index + 1) + ")" : owner;
        }

        // Plain list: "A", "A and B", "A, B and C".
        internal static string JoinNames(IList<string> names)
        {
            if (names == null || names.Count == 0) return "";
            if (names.Count == 1) return names[0];
            return string.Join(", ", ToArray(names, names.Count - 1)) + " and " + names[names.Count - 1];
        }
        private static string[] ToArray(IList<string> names, int count)
        { var result = new string[count]; for (int i = 0; i < count; i++) result[i] = names[i]; return result; }

        // Why Refresh texture is unavailable, or null when it can run.
        internal static string RefreshBlockReason(bool hasTexture, bool overlay, bool multi, bool checkedFocus, bool targetsBusy)
        {
            if (!hasTexture) return "Choose a painting target to refresh its texture.";
            if (overlay) return "Skin overlays are not reread while you edit them. Discard the edits to see the overlay on the card again.";
            if (multi && !checkedFocus) return "Show a checked painting target in the 2D view to refresh its texture.";
            if (multi && targetsBusy) return "Let the current stroke or placement finish before refreshing the texture.";
            return null;
        }

        // What Refresh texture rereads and which checked targets see the change.
        internal static string RefreshScopeText(string shown, IList<string> sharers, int others)
        {
            string text = "Reread the pixels of " + shown + " from its material, for example after an editor changed the same image in place. " +
                "Texture Painting already picks up a replacement image after your stroke ends.";
            if (sharers != null && sharers.Count > 0)
                text += " The checked " + JoinNames(sharers) + (sharers.Count == 1 ? " uses" : " use") + " the same image and update" + (sharers.Count == 1 ? "s" : "") + " with it.";
            if (others > 0)
                text += others == 1 ? " The other checked target is not touched." : " The other " + others + " checked targets are not touched.";
            return text + " Same-size images keep your layers. A different size needs a new set of edits.";
        }

        // By Claude (0.50.125): what Send to another texture reaches, for the hover text of a destination.
        internal static string TransferDestinationText(string label, string mesh, IList<string> materialSharers, int others, bool groupFollows)
        {
            string text = "Send the ticked layers to the " + label + " of " + mesh + ".";
            if (materialSharers != null && materialSharers.Count > 0)
                text += " The checked " + JoinNames(materialSharers) + (materialSharers.Count == 1 ? " uses" : " use") + " the same material and show" + (materialSharers.Count == 1 ? "s" : "") + " them too.";
            if (others > 0)
                text += others == 1 ? " The other checked target is not touched." : " The other " + others + " checked targets are not touched.";
            if (groupFollows)
                text += " Afterwards the checked meshes paint their " + label + ", the same as choosing it in the 2D view.";
            return text;
        }

        // Before replacing anything: every checked mesh painting this image must still show the same one.
        private void CheckMultiRefreshShared(Texture input)
        {
            var differ = new List<string>();
            foreach (var item in multiTargets)
            {
                if (item.Document != document || !item.Renderer) continue;
                var material=LookupOriginalMaskMaterial(item.Renderer,item.Slot);
                if (item.Property==ClothingMaskProperty)
                {
                    var mask=MultiMaskBinding(item.Renderer,item.Slot,material);
                    if (!CurrentMaskForDocument(item.Document,item.Renderer,item.Slot,mask) || mask.Mask!=input ||
                        !SameMultiMaskOwner(activeMaskBinding,target,SourceMaterial(),mask,item.Renderer,material))
                        differ.Add(TargetName(item.Renderer,item.Slot));
                }
                else if (!SameSharedImage(AssignedPaintTexture(material,item.Property),input,item.Property)) differ.Add(TargetName(item.Renderer,item.Slot)); // By Claude (0.50.174)
            }
            if (differ.Count > 0)
                throw new System.InvalidOperationException("Checked meshes that shared this image now show different images (" + JoinNames(differ) +
                    "). Neither image was replaced and your layers were kept. Restore the material or save and close these edits.");
        }

        // After the new pixels are in: the checked meshes of this image take the refreshed source, the
        // same way the automatic refresh does it. True when the image is part of the checked group.
        private bool AdoptMultiRefresh(Texture input)
        {
            bool group = false;
            foreach (var item in multiTargets) if (item.Document == document) group = true;
            if (group) ReleaseMultiPreviews();
            foreach (var item in multiTargets)
            {
                if (item.Document != document || !item.Renderer) continue;
                var current = LookupOriginalMaskMaterial(item.Renderer, item.Slot);
                if (current) item.Original = current;
                if (item.Property==ClothingMaskProperty) item.Mask=MultiMaskBinding(item.Renderer,item.Slot,current);
                item.Source = input;
            }
            foreach (var alias in multiAliases.Values) if (alias.Entry != null && alias.Entry.Document == document) alias.Source = input;
            if (mode == 0)
                foreach (var entry in documents.Values)
                    if (entry.Document == document && entry.Renderer &&
                        AssignedPaintTexture(LookupOriginalMaskMaterial(entry.Renderer, entry.Slot), document.Property) == input)
                        entry.MainSource = input;
            ClearReferencePreviews();
            return group;
        }

        private void FinishMultiRefresh(bool group)
        {
            if (enabled && previewEnabled && !originalShown) ApplyPreview();
            if (group) RefreshMultiPose();
        }
    }
}
