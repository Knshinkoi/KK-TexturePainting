using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        // A Maker garment's visible main image is the output of its color generator.
        // Slots using that generator can share one private render of their painted mask.
        private sealed class MultiMaskPreview
        {
            internal TexturePaintDocument Document;
            internal Material Generator;
            internal RenderTexture Image, Original;
            internal Texture LastInput;
            internal float NextCheck;
            internal int Stamp, Frame = -1;
            internal bool Dirty = true;
            internal long Bytes;
        }

        private readonly Dictionary<CustomTextureCreate,MultiMaskPreview> multiMaskPreviews = new Dictionary<CustomTextureCreate,MultiMaskPreview>();
        private long multiMaskPreviewBytes;

        private void DirtyMultiClothingMask(TexturePaintDocument working)
        {
            foreach (var preview in multiMaskPreviews.Values)
                if (preview.Document == working) preview.Dirty = true;
        }

        private static string MultiDisplayProperty(MultiPaintTarget item)
        {
            return item.Mask != null && !item.Mask.IsMaterialMask ? "_MainTex" : item.Property;
        }

        private Texture MultiGeneratedMaskImage(MultiPaintTarget item, Texture input)
        {
            var binding = item.Mask;
            var original = binding.Output;
            MultiMaskPreview preview;
            if (multiMaskPreviews.TryGetValue(binding.Generator, out preview) &&
                (preview.Document != item.Document || preview.Original != original || preview.Image.width != original.width || preview.Image.height != original.height))
            {
                Material[] copies = null;
                ReleaseMultiMaskImage(preview, ref copies);
                multiMaskPreviews.Remove(binding.Generator);
                preview = null;
            }
            if (preview == null)
            {
                // Reserve space before allocating another full-size garment output.
                long bytes = (long)original.width * original.height * (original.useMipMap ? 6 : 4);
                EnsureWorkspaceGrowth(bytes);
                preview = new MultiMaskPreview { Document = item.Document, Original = original, Bytes = bytes };
                try
                {
                    preview.Generator = new Material(binding.Creator) { hideFlags = HideFlags.HideAndDontSave };
                    preview.Image = CreateClothingMaskImage(original);
                    multiMaskPreviews.Add(binding.Generator, preview);
                    multiMaskPreviewBytes += bytes;
                }
                catch
                {
                    if (preview.Image) UnityEngine.Object.Destroy(preview.Image);
                    if (preview.Generator) UnityEngine.Object.Destroy(preview.Generator);
                    throw;
                }
            }
            if (Time.realtimeSinceStartup >= preview.NextCheck)
            {
                int stamp = GeneratorStamp(binding);
                if (stamp != preview.Stamp) preview.Dirty = true;
                preview.Stamp = stamp;
                preview.NextCheck = Time.realtimeSinceStartup + .2f;
            }
            if ((preview.Dirty || input != preview.LastInput) && preview.Frame != Time.frameCount)
            {
                BlitClothingMask(binding, preview.Generator, input, preview.Image);
                preview.Frame = Time.frameCount;
                preview.LastInput = input;
                preview.Dirty = false;
            }
            return preview.Image;
        }

        private void ReleaseMultiMaskImage(MultiMaskPreview preview, ref Material[] copies)
        {
            // A material editor can clone a preview material while the painter owns it.
            // Restore copies as well before destroying an image, including after a resize.
            if (preview.Image)
            {
                if (copies == null) copies = Resources.FindObjectsOfTypeAll<Material>();
                foreach (var copy in copies)
                    if (copy && copy.HasProperty("_MainTex") && copy.GetTexture("_MainTex") == preview.Image)
                        BindDisplayTexture(copy, "_MainTex", preview.Original);
                UnityEngine.Object.Destroy(preview.Image);
            }
            if (preview.Generator) UnityEngine.Object.Destroy(preview.Generator);
            multiMaskPreviewBytes -= preview.Bytes;
        }
    }
}
