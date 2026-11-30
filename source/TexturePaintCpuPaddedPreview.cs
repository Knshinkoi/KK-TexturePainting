using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.121): while the graphics card's copy of the shown texture is not ready (after a
    // UV change, after leaving multi-mesh painting, before the first stroke), the model showed the
    // plain composite, without edge padding, so seams came back at those steps. The model now gets
    // the same edge padding there, worked out once per texture change while nothing is being painted.
    internal sealed partial class TexturePaintingPanel
    {
        private Texture2D cpuPaddedPreview;
        private TexturePaintDocument cpuPaddedDocument;
        private long cpuPaddedRevision = -1;
        private uint[] cpuPaddedPairs;
        private bool cpuPaddedBound;

        private Texture CpuPaddedPreview()
        {
            if (!exportPadding || document == null || !paintedTexture || mode == ClothingMaskMode || IsOverlayProperty(document.Property)) return null;
            if (Busy || gesture || composing || document.HasDirty || cpuBackingNeedsSync || textureUploadPending || PlacementOnModel) return null;
            if (paintedTexture.width != document.Width || paintedTexture.height != document.Height) return null;
            EnsureGpuSeams();
            var pairs = gpuSeamPairs;
            if (pairs == null || pairs.Length == 0) return null;
            if (cpuPaddedPreview && cpuPaddedDocument == document && cpuPaddedRevision == document.GpuRevision && cpuPaddedPairs == pairs)
                return cpuPaddedPreview;
            long pixels = (long)document.Width * document.Height;
            if (8 * pixels > WorkspaceBudget - WorkspaceBytes(false)) return null;
            byte[] padded = document.PaddedPixels(pairs);
            if (!cpuPaddedPreview || cpuPaddedPreview.width != document.Width || cpuPaddedPreview.height != document.Height)
            {
                ReleaseCpuPaddedPreview();
                cpuPaddedPreview = new Texture2D(document.Width, document.Height, TextureFormat.RGBA32, false, false);
                cpuPaddedPreview.name = "Texture Painting - padded preview";
                cpuPaddedPreview.hideFlags = HideFlags.HideAndDontSave;
            }
            cpuPaddedPreview.wrapMode = paintedTexture.wrapMode;
            cpuPaddedPreview.filterMode = paintedTexture.filterMode;
            cpuPaddedPreview.LoadRawTextureData(padded);
            cpuPaddedPreview.Apply(false, false);
            cpuPaddedDocument = document; cpuPaddedRevision = document.GpuRevision; cpuPaddedPairs = pairs;
            return cpuPaddedPreview;
        }

        private long CpuPaddedPreviewBytes()
        {
            return cpuPaddedPreview ? (long)cpuPaddedPreview.width * cpuPaddedPreview.height * 4 : 0;
        }

        // Puts the plain texture back on the model first if the padded one is shown.
        private void ReleaseCpuPaddedPreview()
        {
            if (!cpuPaddedPreview) { cpuPaddedPreview = null; cpuPaddedBound = false; return; }
            if (cpuPaddedBound && previewMaterial && document != null && paintedTexture && previewMaterial.HasProperty(document.Property))
                BindDisplayTexture(previewMaterial, document.Property, paintedTexture);
            Object.Destroy(cpuPaddedPreview);
            cpuPaddedPreview = null; cpuPaddedDocument = null; cpuPaddedPairs = null; cpuPaddedRevision = -1; cpuPaddedBound = false;
        }
    }
}
