using System;
using System.Globalization;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private float autosaveDue = -1f;
        private string autosaveStatus = "", autosaveError;

        private string ProjectAutosaveStatus { get { return autosaveStatus; } }

        private void SetProjectAutosave(bool enabled, int minutes)
        {
            if (!ProjectOpen) return;
            TextureProjectStore.SetAutosavePreferences(activeProject, enabled, minutes);
            ScheduleNextAutosave();
        }

        private void ScheduleNextAutosave()
        {
            autosaveDue = ProjectOpen && activeProject.AutosaveEnabled
                ? Time.realtimeSinceStartup + 60f * activeProject.AutosaveMinutes : -1f;
        }

        private void ClearAutosaveStatus()
        {
            if (autosaveError != null && browserNote == autosaveError) browserNote = "";
            autosaveError = null;
            autosaveStatus = "";
        }

        private bool CanAutosaveNow()
        {
            // The common guard covers GPU/CPU jobs, normal strokes, linked Undo groups
            // and live image placement. Wait for tools that stage changes outside it too.
            if (!PaintRoot || characterReloadPending || uniformHeld || HasPendingConfirmation ||
                ChangingCheckedTargetsBlocked || finishStroke || canvasStroke || brushSelecting ||
                selectingColors || uvMouseId != 0 || pathDragKind != 0 || Input.GetMouseButton(0))
                return false;
            if (placementRequest != 0 || normalBrushImport != null || pendingTransfer != null ||
                pendingMaterialEditorSend != null || uvCopyRequested || uvCopyReopen ||
                uvRoomReview != null || uvRoomReviewRequested || uvRoomApplyRequested || UvSpreadActive)
                return false;
            // The preview already appears in the layer stack. Wait for Keep or Discard
            // before writing the stack to the project.
            return bakeJob == null && !BakeDecisionPending;
        }

        private void TickProjectAutosave()
        {
            if (!ProjectOpen || !activeProject.AutosaveEnabled) return;
            float now = Time.realtimeSinceStartup;
            if (autosaveDue < 0f) ScheduleNextAutosave();
            if (now < autosaveDue) return;
            if (!CanAutosaveNow())
            {
                autosaveDue = now + .5f;
                return;
            }
            try
            {
                if (!ProjectDirty) return;
                WriteNamedProject(false);
                ClearAutosaveStatus();
                lastProjectSaveTime = Time.realtimeSinceStartup;
                autosaveStatus = "Autosaved at " + DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture);
                // Refreshing the browser would discard pending target choices for another
                // project being inspected. Entering Projects from Work refreshes it anyway.
                if (InProjectWork || inspected == null || SameProject(inspected, activeProject))
                    savedProjects = null;
            }
            catch (Exception ex)
            {
                autosaveStatus = "Autosave failed";
                browserNote = autosaveError = "Autosave failed. " + ex.Message;
                Message(browserNote);
            }
            finally { ScheduleNextAutosave(); }
        }
    }
}
