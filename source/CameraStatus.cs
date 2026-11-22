namespace ClothingFitPreview
{
    // Status only: never acquires a camera gate or changes a shortcut.
    internal static class CameraStatus
    {
        internal static bool IsLocked(int ownerCount, bool windowOwner, bool modal)
        {
            // Window hover/drag still captures input, but is not an editing mode.
            return modal || ownerCount > (windowOwner ? 1 : 0);
        }
        internal static string Text(bool locked)
        { return locked ? "Camera locked · Hold Left Alt" : "Camera movement enabled"; }
    }
}
