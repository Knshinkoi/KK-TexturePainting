using System;
using KKAPI.Maker;
using KKAPI.Studio;

namespace ClothingFitPreview
{
    // The panel belongs to a loaded editor, not the BepInEx process lifetime.
    // A missing Studio character selection is deliberately not an exit: the
    // rescuer can operate on other selected Studio items.
    internal sealed class EditorContext : IDisposable
    {
        private enum ContextKind { None, Maker, Studio }
        private readonly Action onExit;
        private ContextKind current;
        private bool disposed, makerExitPending, makerSeenUnloaded, exitNotified;

        internal EditorContext(Action onExit)
        {
            if (onExit == null) throw new ArgumentNullException("onExit");
            this.onExit = onExit;
            MakerAPI.MakerExiting += MakerExited;
            MakerAPI.MakerFinishedLoading += MakerReady;
        }

        internal bool Refresh()
        {
            if (disposed) return false;
            bool makerLoaded = MakerAPI.InsideAndLoaded;
            // MakerExiting can arrive before KKAPI clears InsideAndLoaded.
            // Do not allow that last frame's hotkey/OnGUI to reopen the panel.
            if (makerExitPending)
            {
                if (!makerLoaded) makerSeenUnloaded = true;
                else if (makerSeenUnloaded) { makerExitPending = false; makerSeenUnloaded = false; }
            }
            ContextKind next = StudioAPI.InsideStudio
                ? (StudioAPI.StudioLoaded ? ContextKind.Studio : ContextKind.None)
                : (makerLoaded && !makerExitPending ? ContextKind.Maker : ContextKind.None);
            if (next != current)
            {
                ContextKind previous = current;
                current = next;
                if (previous != ContextKind.None) NotifyExit();
                if (next != ContextKind.None) exitNotified = false;
            }
            return next != ContextKind.None;
        }

        private void MakerExited(object sender, EventArgs args)
        {
            if (disposed || StudioAPI.InsideStudio) return;
            makerExitPending = true; makerSeenUnloaded = !MakerAPI.InsideAndLoaded;
            current = ContextKind.None;
            NotifyExit();
        }

        private void MakerReady(object sender, EventArgs args)
        {
            if (disposed) return;
            makerExitPending = false; makerSeenUnloaded = false;
        }

        private void NotifyExit()
        {
            if (exitNotified) return;
            exitNotified = true;
            onExit();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            MakerAPI.MakerExiting -= MakerExited;
            MakerAPI.MakerFinishedLoading -= MakerReady;
            current = ContextKind.None;
        }
    }
}
