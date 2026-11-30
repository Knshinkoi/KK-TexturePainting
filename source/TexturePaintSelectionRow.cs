using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    // By Claude (0.50.115): every selection method has the same row in the same place:
    // Select all · Invert selection · Select none. Brush selection and Select by color act on their
    // shared selected area; Face selection and UV island selection act on their shared faces. The
    // other kind is always kept. Clear all selections (under the tool row) is the only button that
    // removes both kinds, so the other clear buttons are gone.
    internal sealed partial class TexturePaintingPanel
    {
        private void DrawSelectionActionRow(UiTheme theme, bool faces)
        {
            bool multi = PaintAcrossCheckedMeshes;
            bool idle = !Busy && !gesture && !brushSelecting && !selectingColors;
            bool fromBrush = selectionMethod == 0;
            int count;
            bool canUse = multi ? multiTargets.Count > 0 : faces ? surface != null && surface.Triangles != null : document != null;
            bool has = faces ? (multi ? MultiSelectedFaceCount(out count) > 0 : surface != null && surface.SelectedFaces.Count > 0)
                : (multi ? MultiSelectionCount(out count) > 0 : document != null && (document.ColorSelectionMask != null || colorSelectionPending));
            string where = multi ? (faces ? " on every checked mesh" : " on every checked texture") : "";
            string shared = faces ? " Face selection and UV island selection share these faces." : " Brush selection and Select by color share this area.";
            string kept = faces ? " The selected area is kept." : " Selected faces and UV islands are kept.";
            bool before = GUI.enabled;
            GUILayout.BeginHorizontal();
            GUI.enabled = before && idle && canUse;
            if (GUILayout.Button(new GUIContent("Select all", (faces ? "Select every face" + where + "." : "Select the whole texture" + where + ", then erase or invert parts of it.") + shared + kept + " One Undo.")))
                Attempt(delegate { SelectAllOfKind(faces, fromBrush); });
            if (GUILayout.Button(new GUIContent("Invert selection", (faces ? "Select every face that is not selected and deselect the selected ones" : "Select every pixel that is not selected and deselect the selected ones") +
                where + ". With nothing selected, everything becomes selected." + shared + kept + " One Undo.")))
                Attempt(delegate { InvertOfKind(faces, fromBrush); });
            GUI.enabled = before && idle && has;
            if (GUILayout.Button(new GUIContent("Select none", (faces ? "Remove the selected faces" : "Remove the selected area") + where + "." + shared + kept +
                " Clear all selections, at the top, removes both kinds. One Undo brings it back."), theme.DangerWrappedButton))
                Attempt(delegate { SelectNoneOfKind(faces); });
            GUI.enabled = before;
            GUILayout.EndHorizontal();
        }

        private void SelectAllOfKind(bool faces, bool fromBrush)
        {
            if (Busy || gesture) return;
            if (faces)
            {
                if (PaintAcrossCheckedMeshes)
                {
                    CaptureSurface(); CaptureMultiSurfaces();
                    MultiSelectionAction(delegate
                    {
                        foreach (var item in multiTargets)
                            if (item.Surface != null && item.Surface.Triangles != null)
                            {
                                for (int f = 0; f < item.Surface.Triangles.Length / 3; f++) item.Surface.SelectedFaces.Add(f);
                                NoteOpenFaceMethod(item.Surface);
                            }
                    }, "Selected every face of the checked meshes. One Undo removes it.");
                    return;
                }
                if (surface == null || surface.Triangles == null) return;
                BeginSelectionRecord();
                for (int f = 0; f < surface.Triangles.Length / 3; f++) surface.SelectedFaces.Add(f);
                NoteOpenFaceMethod(surface);
                SyncFaceRestriction();
                return;
            }
            if (PaintAcrossCheckedMeshes)
            {
                MultiSelectionAction(delegate
                {
                    var done = new HashSet<TexturePaintDocument>();
                    foreach (var item in multiTargets) if (item.Document != null && item.Surface != null && done.Add(item.Document)) SelectWholeArea(item.Document, fromBrush);
                }, "Selected the whole area of every checked texture. One Undo removes it.");
                return;
            }
            if (document == null) return;
            BeginSelectionRecord();
            SelectWholeArea(document, fromBrush);
            linkedSelectionSource = null; linkedSelectionDocument = null;
            colorSourcePixels = colorPreviousMask = null; colorSelectionPending = false;
            colorDisplayDirty = true; colorDisplayRefreshAt = 0;
        }

        // The whole texture becomes the selected area, made by the method that is open.
        private void SelectWholeArea(TexturePaintDocument doc, bool fromBrush)
        {
            EnsureWorkspaceGrowth((long)doc.Width * doc.Height);
            var mask = new byte[doc.Width * doc.Height];
            for (int i = 0; i < mask.Length; i++) mask[i] = 255;
            doc.SetColorSelection(mask);
            doc.ColorSelectionEnabled = true;
            doc.SelectionByBrush = fromBrush; doc.SelectionByColor = !fromBrush;
        }

        private void InvertOfKind(bool faces, bool fromBrush)
        {
            if (faces)
            {
                if (PaintAcrossCheckedMeshes) { CaptureSurface(); CaptureMultiSurfaces(); InvertMultiFaces(); }
                else InvertFaceSelection();
                return;
            }
            if (PaintAcrossCheckedMeshes) InvertMultiAreas(fromBrush); else InvertPixelSelection(fromBrush);
        }

        private void SelectNoneOfKind(bool faces)
        {
            if (Busy || gesture) return;
            if (faces)
            {
                if (PaintAcrossCheckedMeshes)
                {
                    MultiSelectionAction(delegate { foreach (var item in multiTargets) if (item.Surface != null) item.Surface.SelectedFaces.Clear(); },
                        "Removed the selected faces from the checked meshes. One Undo brings them back.");
                    return;
                }
                if (surface == null) return;
                BeginSelectionRecord();
                surface.SelectedFaces.Clear();
                SyncFaceRestriction();
                return;
            }
            if (PaintAcrossCheckedMeshes)
            {
                MultiSelectionAction(delegate
                {
                    foreach (var item in multiTargets) if (item.Document != null && item.Document.ColorSelectionMask != null) item.Document.SetColorSelection(null);
                }, "Removed the selected areas from the checked textures. One Undo brings them back.");
                DisposeColorSelectionDisplay();
                return;
            }
            ClearColorSelection();
        }
    }
}
