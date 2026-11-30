using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.122): while Paint across multiple meshes is paused for the UV editor, the edge
    // padding keeps treating the paused checked slots that share the shown texture as one garment, as
    // multi-mesh painting does (Codex 0.50.112). Before, the pause switched to padding for the shown
    // slot alone, and the gaps where its pieces meet the other slots' pieces (the coat's shoulders)
    // showed thin lines for as long as the editor was open. The other slots' previews use the same map.
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class UvGroupSlot { internal Renderer Renderer; internal int Slot; internal Material Original; internal TexturePaintSurface Layout; }
        private readonly List<UvGroupSlot> uvGroupSlots = new List<UvGroupSlot>();
        private TexturePaintDocument uvGroupDocument;
        private int uvGroupVersion, uvGroupCapturedVersion = -1;

        // Taken from the checked targets just before multi-mesh painting pauses.
        private void RememberUvGroup()
        {
            ForgetUvGroup();
            if (document == null) return;
            foreach (var item in multiTargets)
                if (item.Document == document && item.Renderer && item.Original && item.Property == document.Property &&
                    !uvGroupSlots.Exists(g => g.Renderer == item.Renderer && g.Slot == item.Slot))
                    uvGroupSlots.Add(new UvGroupSlot { Renderer = item.Renderer, Slot = item.Slot, Original = item.Original });
            if (uvGroupSlots.Count >= 2) uvGroupDocument = document; else uvGroupSlots.Clear();
        }

        private void ForgetUvGroup()
        {
            uvGroupSlots.Clear(); uvGroupDocument = null; uvGroupCapturedVersion = -1;
        }

        private bool UvGroupActive
        {
            get { return uvResumeMulti && uvGroupDocument != null && uvGroupDocument == document && surface != null && target && mode != ClothingMaskMode; }
        }

        private bool InUvGroup(Renderer renderer, int materialSlot)
        {
            return uvGroupSlots.Exists(g => g.Renderer == renderer && g.Slot == materialSlot);
        }

        // The other slots' layouts, read again after each UV change.
        private void CaptureUvGroupLayouts()
        {
            if (uvGroupCapturedVersion == uvGroupVersion) return;
            foreach (var g in uvGroupSlots)
            {
                g.Layout = null;
                if (!g.Renderer || !g.Original || (g.Renderer == target && g.Slot == slot)) continue;
                var layout = new TexturePaintSurface();
                try
                {
                    CaptureMappedPaintSurface(layout, g.Renderer, g.Slot, g.Original, document.Property, uvChannel);
                    if (layout.MissingHairGlossUvs) continue;
                    Vector2 scale, offset; Texture image;
                    PaintTextureMapping(g.Original, document.Property, out scale, out offset, out image);
                    layout.Scale = scale; layout.Offset = offset; layout.Repeat = !image || image.wrapMode == TextureWrapMode.Repeat;
                    g.Layout = layout;
                }
                catch (InvalidOperationException) { g.Layout = null; } // a slot that cannot be read is left out
            }
            uvGroupCapturedVersion = uvGroupVersion;
        }

        private long UvGroupFingerprint(long single)
        {
            unchecked { return (single ^ 0x5EA77A11L) * 31 + uvGroupVersion * 7919L + uvGroupSlots.Count; }
        }

        private uint[] BuildUvGroupSeams(out string note)
        {
            CaptureUvGroupLayouts();
            var selected = new Dictionary<Renderer, Dictionary<int, Material>>();
            Material anchorMaterial = null;
            foreach (var g in uvGroupSlots)
            {
                if (!g.Renderer || !g.Original) continue;
                Dictionary<int, Material> slots;
                if (!selected.TryGetValue(g.Renderer, out slots)) selected.Add(g.Renderer, slots = new Dictionary<int, Material>());
                slots[g.Slot] = g.Original;
                if (g.Renderer == target && g.Slot == slot) anchorMaterial = g.Original;
            }
            return TexturePaintGpuSeams.BuildWithSharedLayouts(target, slot, anchorMaterial ?? SourceMaterial(), document.Property,
                document.Width, document.Height, surface, SeamOptions, out note, selected, MultiOriginalMaterial,
                (renderer, materialSlot) =>
                {
                    if (renderer == target && materialSlot == slot) return surface;
                    var g = uvGroupSlots.Find(x => x.Renderer == renderer && x.Slot == materialSlot);
                    return g == null ? null : g.Layout;
                });
        }

        // After a UV change: the picture on the model is swapped in place for the newly padded one
        // (the last complete picture stays until then).
        private void RefreshModelPictureAfterUvChange()
        {
            uvGroupVersion++;
            nextReferenceRefresh = 0;
            if (enabled && active && previewEnabled && !originalShown) ApplyPreview();
        }

        // Before the graphics card's copy is released: an edge-padded copy of the same picture, so the
        // model never shows the plain texture in between.
        private void PrepareModelHandover()
        {
            if (!exportPadding || document == null || !previewMaterial) return;
            if (cpuBackingNeedsSync) PresentDeferredCpuImage();
            var padded = CpuPaddedPreview();
            if (padded) { BindLiveTexture(document.Property, padded); cpuPaddedBound = true; }
        }
    }
}
