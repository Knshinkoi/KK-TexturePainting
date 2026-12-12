using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class NativeGarmentGuide
        {
            internal Material Display;
            internal Texture UnderlyingMain;
            internal RenderTexture Image;
            internal bool Used;
        }

        private readonly Dictionary<long, NativeGarmentGuide> nativeGarmentGuides = new Dictionary<long, NativeGarmentGuide>();
        private readonly List<long> staleNativeGuides = new List<long>();

        // At zero raw opacity, keep the same shader, pose, lighting and cutout as
        // the garment itself. Only override the painter's private preview material.
        private void PrepareNativeGarmentGuides(List<RawTextureSource> sources, float rawOpacity)
        {
            foreach (var guide in nativeGarmentGuides.Values) guide.Used = false;
            if (GarmentGuideWanted && document != null)
            {
                for (int i = 0; i < sources.Count; i++)
                {
                    var source = sources[i];
                    if (!source.Guide) continue;
                    bool focused = source.Renderer == target && source.Slot == slot;
                    var item = focused ? null : FindMultiTarget(source.Renderer, source.Slot);
                    TexturePaintDocument working = focused ? document : item == null ? null : item.Document;
                    if (working == null) continue;
                    Texture edited = source.Image ? source.Image : WorkingModelImage(working, item);
                    if (!edited) continue;
                    Material display = focused && previewRenderer == target && previewSlot == slot ? previewMaterial :
                        item == null ? null : item.Preview;
                    if (rawOpacity <= 0f && mode != ClothingMaskMode && !IsOverlayProperty(working.Property) && source.UvChannel == 0 &&
                        ApplyNativeGarmentGuide(source, display, working, edited))
                        source.Guide = null;
                    else if (guideUnderLayers || !guideOnTop)
                    {
                        source.Image = edited;
                        // With matching UVs, sample the guide and its visibility
                        // together directly on the surface, over the shaded/raw mix.
                        bool sameUvs = rawOpacity > 0f && source.UvChannel == 0 && !source.UseSurfaceUvs &&
                            source.Scale == source.GuideScale && source.Offset == source.GuideOffset;
                        source.SeparateGuideMask = rawOpacity > 0f && rawOpacity < 1f && !sameUvs &&
                            (guideUnderLayers || source.GuideOpacity < 1f);
                        if (guideUnderLayers)
                        {
                            long stamp;
                            Texture mask = LiveGuideVisibility(working, out stamp);
                            if (mask && !sameUvs) source.SeparateGuideMask = true;
                            bool visibility = sameUvs || source.SeparateGuideMask;
                            if (!mask) mask = GuideCoverageFor(working, edited, visibility);
                            if (visibility) source.GuideVisibility = mask; else source.PaintCoverage = mask;
                        }
                        else if (rawOpacity > 0f && inspect >= 1 && inspect <= 4)
                        {
                            // The 2D grayscale image is opaque even where the edited alpha is zero.
                            // Blending the guide on top at its strength gives the same Underneath mix.
                            source.SeparateGuideMask = false;
                        }
                        else if (rawOpacity > 0f && rawOpacity < 1f) source.GuideUsesInverseAlpha = true;
                        else source.UseEditedAlpha = true;
                    }
                    sources[i] = source;
                }
            }
            ReleaseNativeGarmentGuides(false);
            ExpireUnderLayersGuides(false);
        }

        private bool ApplyNativeGarmentGuide(RawTextureSource source, Material display, TexturePaintDocument working, Texture edited)
        {
            if (!source.Original || !source.Original.HasProperty("_MainTex")) return false;
            if (!display || display == source.Original || !display.HasProperty("_MainTex")) return false;
            Vector2 mainScale = source.Original.GetTextureScale("_MainTex"), mainOffset = source.Original.GetTextureOffset("_MainTex");
            Rect editCoords, guideCoordsMain;
            if (!GuideCoordinates(mainScale, mainOffset, source.Scale, source.Offset, out editCoords) ||
                !GuideCoordinates(mainScale, mainOffset, source.GuideScale, source.GuideOffset, out guideCoordsMain)) return false;

            long key = GarmentGuideKey(source.Renderer, source.Slot);
            NativeGarmentGuide piece;
            if (!nativeGarmentGuides.TryGetValue(key, out piece))
                nativeGarmentGuides.Add(key, piece = new NativeGarmentGuide());
            Texture underlying = display.GetTexture("_MainTex");
            if (working.Property == "_MainTex") underlying = edited;
            else if (piece.Image && underlying == piece.Image) underlying = piece.UnderlyingMain;
            Texture sizeFrom = underlying ? underlying : edited;
            int width, height;
            GuideSize(sizeFrom.width, sizeFrom.height, out width, out height);
            if (piece.Image && (piece.Display != display || piece.Image.width != width || piece.Image.height != height))
            {
                Material[] loaded = null;
                RemoveNativeGarmentGuide(piece, ref loaded);
            }
            if (!piece.Image)
            {
                piece.Image = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                piece.Image.name = "Texture Painting - garment guide";
                piece.Image.hideFlags = HideFlags.HideAndDontSave;
                piece.Image.filterMode = FilterMode.Bilinear;
                if (!piece.Image.Create()) throw new System.InvalidOperationException("Could not create the garment guide image.");
            }
            piece.Image.wrapMode = !underlying || underlying.wrapMode == TextureWrapMode.Repeat ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
            long stamp;
            Texture visibility = guideUnderLayers ? LiveGuideVisibility(working, out stamp) : null;
            if (guideUnderLayers && !visibility) visibility = OriginalVisibilityFor(working).Mask;
            if (visibility) visibility.wrapMode = edited.wrapMode;
            ComposeNativeGarmentGuide(piece.Image, underlying, edited, editCoords, source.Guide, guideCoordsMain, source.GuideOpacity, visibility);
            piece.Display = display;
            piece.UnderlyingMain = underlying;
            piece.Used = true;
            BindDisplayTexture(display, "_MainTex", piece.Image);
            return true;
        }

        private void ComposeNativeGarmentGuide(RenderTexture image, Texture main, Texture edited, Rect editCoords,
            Texture guide, Rect guideCoordsMain, float strength, Texture visibility)
        {
            if (!garmentGuideDraw) garmentGuideDraw = UiMaterial("Texture Painting - garment guide composer");
            RenderTexture previous = RenderTexture.active, preparedGuide = null;
            bool srgb = GL.sRGBWrite;
            try
            {
                GL.sRGBWrite = QualitySettings.activeColorSpace == ColorSpace.Linear;
                if (visibility || (guideOnTop && strength < 1f))
                {
                    // Give the guide the chosen paint coverage or uniform strength,
                    // including for source texels that store RGB with zero alpha.
                    preparedGuide = RenderTexture.GetTemporary(image.width, image.height, 0,
                        RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                    if (visibility) ComposeUnderLayersGuide(preparedGuide, guide, guideCoordsMain, visibility, editCoords);
                    else
                    {
                        RenderTexture.active = preparedGuide;
                        GL.Clear(false, true, Color.black);
                        DrawGarmentGuideLayer(guide, guideCoordsMain, 1f, true, 15f);
                    }
                }
                if (main) Graphics.Blit(main, image);
                else { RenderTexture.active = image; GL.Clear(false, true, Color.white); }
                RenderTexture.active = image;
                // Write RGB only. The garment shader still receives its own alpha.
                if (preparedGuide)
                {
                    DrawGarmentGuideLayer(edited, editCoords, 1f, true, 14f);
                    DrawGarmentGuideLayer(preparedGuide, new Rect(0, 0, 1, 1), strength, false, 14f);
                }
                else
                {
                    DrawGarmentGuideLayer(guide, guideCoordsMain, 1f, true, 14f);
                    if (!guideOnTop) DrawGarmentGuideLayer(edited, editCoords, 1f - strength, false, 14f);
                }
            }
            finally
            {
                RenderTexture.active = previous;
                GL.sRGBWrite = srgb;
                garmentGuideDraw.mainTexture = null;
                if (preparedGuide) RenderTexture.ReleaseTemporary(preparedGuide);
            }
        }

        private void RemoveNativeGarmentGuide(NativeGarmentGuide piece, ref Material[] loaded)
        {
            if (!piece.Image) return;
            if (piece.Display && piece.Display.HasProperty("_MainTex") && piece.Display.GetTexture("_MainTex") == piece.Image)
            {
                // A completed GPU stroke can replace the editable image while the guide is visible.
                if (piece.Display == previewMaterial && document != null && document.Property == "_MainTex")
                {
                    Texture current = PlacementSource(GpuPreviewCurrent(gpuMain) ? (Texture)gpuMain.Preview : paintedTexture);
                    if (current) piece.UnderlyingMain = current;
                }
                else if (MultiMeshPainting)
                    foreach (var item in multiTargets)
                        if (item.Preview == piece.Display && item.Property == "_MainTex" && item.BoundPreview)
                        { piece.UnderlyingMain = item.BoundPreview; break; }
                BindDisplayTexture(piece.Display, "_MainTex", piece.UnderlyingMain);
            }
            // Another editor can clone a temporary material. Restore its texture
            // too before releasing the private image.
            if (loaded == null) loaded = Resources.FindObjectsOfTypeAll<Material>();
            foreach (var material in loaded)
                if (material && material.HasProperty("_MainTex") && material.GetTexture("_MainTex") == piece.Image)
                    material.SetTexture("_MainTex", piece.UnderlyingMain);
            piece.Image.Release();
            UnityEngine.Object.Destroy(piece.Image);
            piece.Image = null;
            piece.Display = null;
            piece.UnderlyingMain = null;
        }

        private void ReleaseNativeGarmentGuides(bool all)
        {
            if (nativeGarmentGuides.Count == 0) return;
            staleNativeGuides.Clear();
            foreach (var pair in nativeGarmentGuides)
                if (all || !pair.Value.Used) staleNativeGuides.Add(pair.Key);
            Material[] loaded = null;
            foreach (long key in staleNativeGuides)
            {
                RemoveNativeGarmentGuide(nativeGarmentGuides[key], ref loaded);
                nativeGarmentGuides.Remove(key);
            }
        }

        private void ReleaseModelTexturePreviews()
        {
            ReleaseRawTexturePreview();
            ReleaseNativeGarmentGuides(true);
            ReleaseGarmentGuideCopies();
            ExpireUnderLayersGuides(false);
        }
    }
}
