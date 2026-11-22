namespace ClothingFitPreview
{
    // By Claude (0.43.34): puts selection changes in the Undo list. A selection
    // action marks the selection when it starts; once its drag and any queued work
    // are done, Tick adds one Undo step to the texture's history.
    internal sealed partial class TexturePaintingPanel
    {
        private TexturePaintDocument.SelectionMark pendingSelectionMark;
        private TexturePaintDocument pendingSelectionDocument;
        private object pendingSelectionCoalesce, colorClickToken;

        private void BeginSelectionRecord(object coalesce = null)
        {
            if (document == null) return;
            // The earliest mark of an unfinished action is kept.
            if (pendingSelectionMark != null && pendingSelectionDocument == document) return;
            pendingSelectionDocument = document; pendingSelectionCoalesce = coalesce;
            pendingSelectionMark = document.MarkSelection(surface != null ? surface.SelectedFaces : null);
        }

        private void TickSelectionRecord()
        {
            if (pendingSelectionMark == null || gesture || Busy || brushSelecting || selectingColors) return;
            var owner = pendingSelectionDocument; var mark = pendingSelectionMark; object token = pendingSelectionCoalesce;
            pendingSelectionMark = null; pendingSelectionDocument = null; pendingSelectionCoalesce = null;
            if (owner == null || owner != document || owner.InStroke) return;
            if (mark.FaceSet != null && (surface == null || surface.SelectedFaces != mark.FaceSet)) mark.FaceSet = null;
            owner.RecordSelection(mark, token);
        }

        // Before Undo/Redo: finish a waiting record, then refresh what shows a
        // selection if Undo/Redo changed one.
        private void FlushSelectionRecord()
        {
            TickSelectionRecord();
            pendingSelectionMark = null; pendingSelectionDocument = null; pendingSelectionCoalesce = null;
        }

        private void AfterSelectionHistory()
        {
            colorSourcePixels = colorPreviousMask = null; colorSelectionPending = false;
            linkedSelectionSource = null; linkedSelectionDocument = null;
            colorDisplayDirty = true; colorDisplayRefreshAt = 0;
            SyncFaceRestriction();
        }
    }
}
