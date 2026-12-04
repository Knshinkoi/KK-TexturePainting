using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.178): when the game reloads a top's parts it reads renderer.material, and Unity
    // then puts its own copy of our preview material on the mesh. The copy keeps the image it had at
    // that moment, while the live stroke kept going to our old preview, which the mesh no longer
    // shows: the model only changed when the click was released, and without the edge padding
    // (seams). Multi-mesh painting already continued on such a copy; single-mesh painting now does too.
    internal sealed partial class TexturePaintingPanel
    {
        private void AdoptCopiedSinglePreview()
        {
            if (!previewMaterial || !previewRenderer || !originalMaterial || previewSlot < 0) return;
            // A checked mesh of multi-mesh painting is handled by AdoptCopiedMultiMaterials.
            if (MultiMeshPainting && FindMultiTarget(previewRenderer, previewSlot) != null) return;
            var slots = previewRenderer.sharedMaterials;
            var copied = previewSlot < slots.Length ? slots[previewSlot] : null;
            if (!copied || copied == previewMaterial || copied == originalMaterial || previewSources.ContainsKey(copied)) return;
            if (!IsCopyOf(copied, previewMaterial, originalMaterial) && !ShowsOwnPreviewImage(copied)) return;
            // The same limit as multi-mesh painting: 5 copies in 10 seconds, then the safety check stops editing.
            if (Time.realtimeSinceStartup - adoptedMaterialWindow > 10f) { adoptedMaterialWindow = Time.realtimeSinceStartup; adoptedMaterialCopies.Clear(); }
            if (!AllowCopyAdoption(previewRenderer)) return;
            previewMaterial = TakeOverPreviewCopy(previewMaterial, copied, originalMaterial, previewRenderer);
            // Bind the live images (stroke, edge padding) to the material the mesh really shows.
            if (enabled && previewEnabled && !originalShown) ApplyPreview();
        }

        // A copy Unity made earlier and that was already renamed still holds one of this preview's images.
        private bool ShowsOwnPreviewImage(Material material)
        {
            if (document == null || !material.HasProperty(document.Property)) return false;
            Texture shown = material.GetTexture(document.Property);
            return shown && (OwnPreviewImages().Contains(shown) || OwnPreviewImage(shown));
        }
    }
}
