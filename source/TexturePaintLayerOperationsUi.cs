using System;
namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private void ResizePaintingTexture(bool doubleSize)
        {
            if (document == null || Busy || gesture) return;
            long pixels = (long)document.Width * document.Height;
            if (document.Companion != null) pixels += (long)document.Companion.Width * document.Companion.Height;
            if (doubleSize && WorkspaceBytes(true) + pixels * 24 > WorkspacePixelBudget)
                throw new InvalidOperationException("The larger textures exceed the painting workspace pixel limit. Save and close another texture edit first.");
            document.ResizeTexture(doubleSize);
            RefreshResizedPreviews();
            Message("Texture resized to " + document.Width + " × " + document.Height + " pixels, including all layers. Undo restores the previous size and pixels.");
        }
        private void RefreshPaintingDimensions()
        {
            if (document == null || !paintedTexture ||
                (paintedTexture.width == document.Width && paintedTexture.height == document.Height)) return;
            if (MultiMeshPainting) ReleaseMultiPreviews();
            DestroyTextures(); nextUpload = 0;
        }

        private void RefreshResizedPreviews(bool viewedTextureChanged = true)
        {
            nextExportCount=0;recheckEquippedAt=0;
            ClearReferencePreviews();
            if (MultiMeshPainting)
            {
                // Secondary CPU images can still hold tiles queued for their old dimensions.
                ReleaseMultiPreviews();
                RefreshMultiPose();
            }
            if (viewedTextureChanged) DestroyTextures();
            else ReleaseInspectionGuide(); // The guide may use one of the resized textures.
            nextUpload=0;
            textureGeometryReady=false;nextCapture=0;
        }
    }
}
