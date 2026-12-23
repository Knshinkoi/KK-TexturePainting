using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.276): the largest size the plugin paints at, and the size a larger image is reduced to.
    internal static class LargeTexture
    {
        internal const int Limit = 4096;

        internal static bool TooLarge(int width, int height) { return width > Limit || height > Limit; }

        // Same proportions, with the longest side at the limit. Smaller images keep their size.
        internal static void Fit(int width, int height, out int fittedWidth, out int fittedHeight)
        {
            fittedWidth = width; fittedHeight = height;
            if (!TooLarge(width, height)) return;
            int longest = Math.Max(width, height);
            fittedWidth = Math.Max(1, (int)Math.Round(width * (double)Limit / longest));
            fittedHeight = Math.Max(1, (int)Math.Round(height * (double)Limit / longest));
        }
    }

    // By Claude (0.50.276): user request. An image above the painting limit used to be refused. The plugin
    // now asks first and, on Yes, paints on a reduced copy. The original image is never changed.
    internal sealed partial class TexturePaintingPanel
    {
        private const string LargeTextureTitle = "Texture too large";
        private const string LargeTextureQuestion = "Texture too large, it will be reduced to a manageable size by the plugin, otherwise it is recommended you edit in an external image editing software, proceed?";
        private const string LargeTextureNote = "Texture too large. Open it from its texture tab to use a reduced copy.";
        private const string LargeCheckedNote = "Texture too large. Uncheck this material and check it again to use a reduced copy.";
        private readonly HashSet<int> acceptedLargeTextures = new HashSet<int>(); // instance IDs answered with Yes in this project
        private bool largeTextureDeclined; // No was just chosen: carry on without the large ones

        private static bool TooLarge(Texture image) { return image && LargeTexture.TooLarge(image.width, image.height); }

        // The size an image is painted at.
        private static void WorkingSize(Texture image, out int width, out int height)
        { LargeTexture.Fit(image.width, image.height, out width, out height); }

        private void CheckLargeTexture(Texture image)
        {
            if (TooLarge(image) && !acceptedLargeTextures.Contains(image.GetInstanceID())) throw new InvalidOperationException(LargeTextureNote);
        }

        // The large image a new edit of this slot would start from, when the user has not accepted reducing it.
        // A slot that already has an edit continues that edit, so it never asks again.
        private Texture LargeTextureWaiting(Renderer piece, int index, int paintMode)
        {
            if (!piece || paintMode < 0 || paintMode >= Properties.Count || paintMode == ClothingMaskMode || paintMode == OverlayMode) return null;
            string property = Properties[paintMode];
            Material material = MultiOriginalMaterial(piece, index);
            Texture image = AssignedPaintTexture(material, property);
            if (!image) return null;
            image = CustomAlphaMaskFromSiblings(piece, index, material, property, image);
            if (!TooLarge(image) || acceptedLargeTextures.Contains(image.GetInstanceID())) return null;
            if (ExistingMultiEntry(MultiDocumentKey(piece, index, property), image) != null) return null;
            foreach (var record in namedTextures.Values)
                if (record.Edit.Renderer == piece && record.Edit.Slot == index && record.Info.Property == property) return null;
            return SharedMaterialEntry(piece, index, material, property, image) != null ? null : image;
        }

        // Returns true when the question is now on screen; the caller stops and yes (or no) continues later.
        private bool AskToReduce(List<Texture> images, Action yes, Action no)
        {
            images.RemoveAll(image => !image);
            if (images.Count == 0) return false;
            if (HasPendingConfirmation) return true;
            AskProject(LargeTextureTitle, LargeTextureQuestion, "Yes", delegate
            {
                foreach (var image in images) if (image) acceptedLargeTextures.Add(image.GetInstanceID());
                foreach (var row in checklist) row.BindFailure = null;
                yes();
            }, null, null);
            projectPromptCancel = "No";
            projectPromptDeclined = no;
            return true;
        }

        private Action WithoutLargeTextures(Action action)
        {
            return delegate
            {
                largeTextureDeclined = true;
                try { action(); }
                finally { largeTextureDeclined = false; }
            };
        }

        // Before a texture is shown in 2D. No keeps the texture shown now. When only other checked
        // materials have a large image, No switches anyway and leaves those out.
        private bool AskToReduceView(Renderer piece, int index, int paintMode, Action proceed)
        {
            var images = new List<Texture>();
            Texture viewed = LargeTextureWaiting(piece, index, paintMode);
            if (viewed) images.Add(viewed);
            if (!viewed && largeTextureDeclined) return false;
            if (MultiMeshPainting && paintMode != multiMode)
                foreach (var row in checklist)
                    if (row.Checked && row.Renderer) images.Add(LargeTextureWaiting(row.Renderer, row.Info.Slot, paintMode));
            return AskToReduce(images, proceed, viewed ? null : WithoutLargeTextures(proceed));
        }
    }
}
