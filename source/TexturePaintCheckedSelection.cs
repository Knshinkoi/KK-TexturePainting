namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        // Pixel selections live on the texture, face/UV selections on the surface.
        // A missing selection means "everywhere" only when the whole group is clear.
        private bool HasCheckedPaintSelection()
        {
            foreach (var item in multiTargets)
                if ((item.Document != null && item.Document.HasColorRestriction) ||
                    (item.Surface != null && item.Surface.SelectedFaces.Count > 0)) return true;
            return false;
        }

        private static bool CheckedTargetAcceptsPaint(MultiPaintTarget item, bool any)
        {
            if (item.Document == null || item.Surface == null) return false;
            if (!any) return true;
            return item.Document.HasColorRestriction ? item.Document.ColorSelectionCount > 0 :
                item.Surface.SelectedFaces.Count > 0;
        }
    }
}
