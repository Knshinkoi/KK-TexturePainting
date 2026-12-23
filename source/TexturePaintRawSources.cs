using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private struct RawTextureSource
        {
            internal Renderer Renderer;
            internal int Slot, UvChannel;
            internal Material Original;
            internal Texture Image;
            internal TexturePaintDocument Document;
            internal Vector2 Scale, Offset;
            internal TexturePaintSurface Surface;
            internal bool UseSurfaceUvs;
            internal Texture Guide;
            internal Vector2 GuideScale, GuideOffset;
            internal float GuideOpacity;
            internal bool UseEditedAlpha;
            internal Texture PaintCoverage, GuideVisibility;
            internal bool GuideUsesInverseAlpha, SeparateGuideMask;
        }

        private void CollectRawTextureSources(List<RawTextureSource> results)
        {
            results.Clear();
            if (!target || document == null) return;
            if (MultiMeshPainting && (emptyViewReason != null || !WorkChecklistChecked(target, slot))) return;

            if (!MultiMeshPainting || mode != multiMode)
            {
                // A texture such as a skin overlay can be opened separately from the
                // texture type the multi-mesh brush is currently prepared to paint.
                AddRawSource(results, target, slot, LookupOriginalMaskMaterial(target, slot), surface, document, null);
            }
            else foreach (var item in multiTargets)
            {
                if (!item.Visible || item.Property != document.Property || !WorkChecklistChecked(item.Renderer, item.Slot)) continue;
                AddRawSource(results, item.Renderer, item.Slot, item.Original,
                    IsPrimaryGroupPreview(item) ? surface : item.Surface, item.Document, item);
            }
            ExpireGarmentGuideCopies();
        }

        private void AddRawSource(List<RawTextureSource> results, Renderer renderer, int index,
            Material original, TexturePaintSurface geometry, TexturePaintDocument working, MultiPaintTarget item)
        {
            if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy || working == null || geometry == null ||
                geometry.MissingHairGlossUvs || !PaintSurfaceVisibility.DrawsPaintSurface(renderer, original)) return;

            // Read the full-color composite used by the canvas. Looking up the
            // material's assigned texture here would miss uncommitted GPU strokes,
            // and could pick up a guide or the recolored Maker clothing preview.
            Texture image = rawTextureOn3D && rawTextureOpacity > 0f ? WorkingModelImage(working, item) : null;

            // Use the coordinates used for picking and painting. This also covers
            // Maker's clothing-mask mapping and the shifted hair gloss UVs.
            var source = new RawTextureSource {
                Renderer = renderer, Slot = index, Original = original, Image = image, Document = working,
                Scale = geometry.Scale, Offset = geometry.Offset, UvChannel = geometry.UvChannel,
                Surface = geometry, UseSurfaceUvs = UsesHairGlossShaderMapping(original, working.Property)
            };
            AddGarmentGuide(ref source, working.Property);
            if (source.Image || source.Guide || (renderer == target && index == slot && HeightPickingWanted())) results.Add(source);
        }

        private Texture WorkingModelImage(TexturePaintDocument working, MultiPaintTarget item)
        {
            if (working != document) return PreviewForTarget(item);
            bool gpu = GpuPreviewCurrent(gpuMain);
            if (!gpu && cpuBackingNeedsSync) PresentDeferredCpuImage();
            return PlacementSource(gpu ? (Texture)gpuMain.Preview : paintedTexture);
        }
    }
}
