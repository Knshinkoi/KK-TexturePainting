namespace ClothingFitPreview
{
    // By Claude (0.50.121): the UV editor in multi-mesh painting. The editor works on one mesh and its
    // "Copy texture to moved UVs" visits every texture of that material, so Paint across multiple
    // meshes pauses while it is open (the same as turning it off by hand) and turns back on when the
    // editor closes, with the checklist and the Link layer choice as they were.
    internal sealed partial class TexturePaintingPanel
    {
        private bool uvResumeMulti, uvResumeLink;

        private void PauseMultiForUvEditing()
        {
            if (!MultiMeshPainting) return;
            bool link = linkMultiLayers;
            RememberUvGroup(); // By Claude (0.50.122)
            uvResumeMulti = true; uvResumeLink = link;
            try { SetMultiPaint(false); }
            catch { uvResumeMulti = false; ForgetUvGroup(); throw; }
        }

        // Waits until the editor is really closed (a copy closes and reopens it).
        private void TickUvMultiResume()
        {
            if (!uvResumeMulti || uvEditActive || uvCopyReopen || uvCopyRequested || Busy || gesture || HasPendingConfirmation) return;
            if (!InProjectWork) { uvResumeMulti = false; ForgetUvGroup(); return; }
            uvResumeMulti = false;
            ForgetUvGroup(); // By Claude (0.50.122)
            bool link = uvResumeLink;
            if (!MultiMeshPainting)
                Attempt(delegate { SetMultiPaint(true); Message("Paint across multiple meshes is back on."); });
            linkMultiLayers = link;
        }
    }
}
