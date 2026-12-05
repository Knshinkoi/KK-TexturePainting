using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class SharedPaddedPreview
        {
            internal Texture2D Image;
            internal Texture Original;
            internal string Property;
            internal int PadVersion, MemberCount;
            internal int Width, Height;
            internal long Revision = -1;
            internal uint[] Pairs;
        }

        private readonly Dictionary<TexturePaintDocument,SharedPaddedPreview> sharedPaddedPreviews =
            new Dictionary<TexturePaintDocument,SharedPaddedPreview>();

        // Keep edge padding on the model while checked targets use their CPU image
        // (for example, immediately after a checklist change retires the GPU context).
        private Texture SharedPaddedModelImage(MultiPaintTarget item, Texture image)
        {
            var working = item.Document;
            if (!exportPadding || !PaintAcrossCheckedMeshes || !image || PlacementOnModel ||
                !textureGeometryReady || working.Property == ClothingMaskProperty ||
                IsOverlayProperty(working.Property) || working.IsNormalMap)
                return image;
            if (item.Document == document ? GpuPreviewCurrent(gpuMain) : image == ExtraGpuPreview(working))
                return image;

            SharedPaddedPreview padded;
            sharedPaddedPreviews.TryGetValue(working, out padded);
            if (padded != null && (padded.PadVersion != referencePadVersion || padded.MemberCount != multiTargets.Count ||
                padded.Width != working.Width || padded.Height != working.Height))
            {
                ReleaseSharedPaddedPreview(padded);
                sharedPaddedPreviews.Remove(working);
                padded = null;
            }
            if (padded != null && padded.Revision == working.GpuRevision)
                return padded.Image ? padded.Image : image;
            if (Busy || gesture || working.HasDirty || (working == document && composing) || !working.HasLayerPaint)
                return image;
            MultiPaintImage pending;
            if (multiImages.TryGetValue(working, out pending) && pending.NextTile < pending.Tiles.Count)
                return image;

            long pixelCount = working.Width * (long)working.Height;
            if (padded == null)
            {
                int members = 0;
                foreach (var part in multiTargets)
                    if (part.Document == working && part.Renderer && part.Original && ++members == 2) break;
                if (members < 2 || 16 * pixelCount > WorkspaceBudget - WorkspaceBytes(false))
                    return image;
                var anchor = FindSeamAnchor(working);
                if (anchor == null || anchor.Surface == null || anchor.Surface.UV == null)
                    return image;
                uint[] pairs;
                if (working == document)
                {
                    EnsureGpuSeams();
                    pairs = gpuSeamPairs;
                }
                else
                {
                    string note;
                    pairs = BuildMultiDocumentSeams(working, anchor, out note);
                }
                padded = new SharedPaddedPreview
                {
                    PadVersion = referencePadVersion, MemberCount = multiTargets.Count, Pairs = pairs,
                    Original = item.Source, Property = working.Property, Width = working.Width, Height = working.Height
                };
                sharedPaddedPreviews.Add(working, padded);
            }
            if (padded.Pairs == null || padded.Pairs.Length == 0)
            {
                padded.Revision = working.GpuRevision;
                return image;
            }
            long needed = pixelCount * (padded.Image ? 4 : 12);
            if (needed > WorkspaceBudget - WorkspaceBytes(false)) return image;
            byte[] pixels = working.PaddedPixels(padded.Pairs);
            if (!padded.Image)
            {
                padded.Image = new Texture2D(working.Width, working.Height, TextureFormat.RGBA32, false, false);
                padded.Image.name = "Texture Painting - shared padded preview";
                padded.Image.hideFlags = HideFlags.HideAndDontSave;
                padded.Image.wrapMode = image.wrapMode;
                padded.Image.filterMode = image.filterMode;
            }
            padded.Image.LoadRawTextureData(pixels);
            padded.Image.Apply(false, false);
            padded.Revision = working.GpuRevision;
            return padded.Image;
        }

        private bool IsSharedPaddedPreview(Texture image)
        {
            if (!image) return false;
            foreach (var padded in sharedPaddedPreviews.Values)
                if (image == padded.Image) return true;
            return false;
        }

        private long SharedPaddedPreviewBytes()
        {
            long bytes = CpuPaddedPreviewBytes(); // By Claude (0.50.121)
            foreach (var part in multiTargets)
                if (part.SkinStrokePairs != null) bytes += part.SkinStrokePairs.LongLength * sizeof(uint);
            foreach (var padded in sharedPaddedPreviews.Values)
            {
                if (padded.Pairs != null) bytes += padded.Pairs.LongLength * sizeof(uint);
                if (padded.Image) bytes += padded.Width * (long)padded.Height * 8;
            }
            return bytes;
        }

        private void ReleaseSharedPaddedPreviews()
        {
            if (sharedPaddedPreviews.Count == 0) return;
            foreach (var padded in sharedPaddedPreviews.Values) ReleaseSharedPaddedPreview(padded);
            sharedPaddedPreviews.Clear();
        }

        private void ReleaseSharedPaddedPreview(SharedPaddedPreview padded)
        {
            if (!padded.Image) return;
            foreach (var material in Resources.FindObjectsOfTypeAll<Material>())
                if (material && material.HasProperty(padded.Property) && material.GetTexture(padded.Property) == padded.Image)
                    BindDisplayTexture(material, padded.Property, padded.Original);
            Object.Destroy(padded.Image);
            padded.Image = null;
        }
    }
}
