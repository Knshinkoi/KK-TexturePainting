namespace ClothingFitPreview
{
    // By Claude (0.50.228): while the plugin's window is closed (not minimized) and nothing needs it, the
    // painting part goes idle: no per-frame tick, the camera hooks return at once and the GPU pump only
    // finishes releases already queued. Opening the window starts everything again, including noticing a
    // character selected in the meantime (user request). With a project open it never idles, so autosave
    // and the Studio project protection keep working.
    internal sealed partial class TexturePaintingPanel
    {
        private bool paintIdle;
        internal bool Idle { get { return paintIdle; } }

        // No project open, nothing running and nothing waiting for an answer.
        internal bool ReadyToIdle
        {
            get
            {
                return !disposed && !ProjectOpen && !Busy && !gesture && !HasPendingConfirmation &&
                    !characterLostHeld && !uniformHeld && placement == null;
            }
        }

        internal void EnterIdle()
        {
            if (paintIdle) return;
            paintIdle = true;
            // Leave nothing drawn on the model.
            ReleaseModelTexturePreviews();
            ReleasePlacementGrid3D();
        }

        internal void LeaveIdle() { paintIdle = false; }
    }
}
