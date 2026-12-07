using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    // By Claude (0.50.113): which selection methods hold a selection (lit green in How to select),
    // Invert selection for every method, and Clear all selections under the tool row.
    // Brush selection and Select by color share one pixel area; Face selection and UV island
    // selection share one set of faces. Each pair is inverted and cleared together.
    internal sealed partial class TexturePaintSurface
    {
        // Which face method added the selected faces (both can be true). Ignored while no face is selected.
        internal bool FacesByFace, FacesByIsland;
    }

    internal sealed partial class TexturePaintingPanel
    {
        private const string HeldMethodHint = " Green with ✓ means this method holds part of the selection now.";

        private void SelectionMethodsHeld(out bool brush, out bool faces, out bool islands, out bool colors)
        {
            brush = faces = islands = colors = false;
            if (PaintAcrossCheckedMeshes)
                foreach (var item in multiTargets) AddHeldMethods(item.Document, item.Surface, ref brush, ref faces, ref islands, ref colors);
            else AddHeldMethods(document, surface, ref brush, ref faces, ref islands, ref colors);
        }

        private static void AddHeldMethods(TexturePaintDocument doc, TexturePaintSurface s, ref bool brush, ref bool faces, ref bool islands, ref bool colors)
        {
            if (doc != null && doc.ColorSelectionMask != null)
            {
                if (doc.SelectionByBrush) brush = true;
                if (doc.SelectionByColor) colors = true;
                if (!doc.SelectionByBrush && !doc.SelectionByColor) brush = true; // an area of unknown origin is a brushed area
            }
            if (s != null && s.SelectedFaces.Count > 0)
            {
                if (s.FacesByIsland) islands = true;
                if (s.FacesByFace || !s.FacesByIsland) faces = true;
            }
        }

        // Records which face method changed each mesh that a click or box reached.
        private void NoteFaceSelectionMethod(List<TexturePaintSurface> meshes, List<long> hits, bool replace, bool remove)
        {
            var touched = new HashSet<int>();
            foreach (long hit in hits) touched.Add((int)(hit >> 32));
            for (int i = 0; i < meshes.Count; i++)
            {
                var mesh = meshes[i];
                if (mesh == null) continue;
                if (replace || mesh.SelectedFaces.Count == 0) mesh.FacesByFace = mesh.FacesByIsland = false;
                if (remove || !touched.Contains(i)) continue;
                NoteOpenFaceMethod(mesh);
            }
        }

        private void NoteOpenFaceMethod(TexturePaintSurface s)
        {
            if (s == null) return;
            if (SelectingUvIslands) s.FacesByIsland = true; else s.FacesByFace = true;
        }

        // ---- Invert ----

        // The shared pixel area of Brush selection and Select by color. A method that held no part of it
        // before is marked as the one that made the inverted area.
        private void InvertPixelArea(TexturePaintDocument doc, bool fromBrush)
        {
            EnsureWorkspaceGrowth((long)doc.Width * doc.Height);
            byte[] old = doc.ColorSelectionMask, mask = new byte[doc.Width * doc.Height];
            for (int i = 0; i < mask.Length; i++) mask[i] = old == null || old[i] == 0 ? (byte)255 : (byte)0;
            bool byBrush = doc.SelectionByBrush, byColor = doc.SelectionByColor, had = old != null && (byBrush || byColor);
            doc.SetColorSelection(mask);
            doc.SelectionByBrush = had ? byBrush : fromBrush;
            doc.SelectionByColor = had ? byColor : !fromBrush;
        }

        private void InvertPixelSelection(bool fromBrush)
        {
            if (document == null || Busy || gesture || brushSelecting) return;
            BeginSelectionRecord();
            InvertPixelArea(document, fromBrush);
            linkedSelectionSource = null; linkedSelectionDocument = null;
            colorSourcePixels = colorPreviousMask = null; colorSelectionPending = false;
            colorDisplayDirty = true; colorDisplayRefreshAt = 0;
        }

        private void InvertBrushSelection() { InvertPixelSelection(true); }

        // Every face that was not selected becomes selected, and the other way round.
        // The same set is kept, so Undo and the displays follow it.
        private void InvertFaces(TexturePaintSurface s)
        {
            if (s == null || s.Triangles == null) return;
            int count = s.Triangles.Length / 3;
            bool had = s.SelectedFaces.Count > 0 && (s.FacesByFace || s.FacesByIsland);
            var next = new List<int>(Math.Max(0, count - s.SelectedFaces.Count));
            for (int f = 0; f < count; f++) if (!s.SelectedFaces.Contains(f)) next.Add(f);
            s.SelectedFaces.Clear();
            foreach (int f in next) s.SelectedFaces.Add(f);
            if (!had) { s.FacesByFace = s.FacesByIsland = false; NoteOpenFaceMethod(s); }
        }

        private void InvertFaceSelection()
        {
            if (surface == null || Busy || gesture) return;
            BeginSelectionRecord();
            InvertFaces(surface);
            SyncFaceRestriction();
        }

        private void InvertMultiFaces()
        {
            MultiSelectionAction(delegate
            {
                var done = new HashSet<TexturePaintSurface>();
                foreach (var item in multiTargets) if (item.Document != null && item.Surface != null && done.Add(item.Surface)) InvertFaces(item.Surface);
            }, "Inverted the face selection on the checked meshes. One Undo brings the old one back.");
        }

        private void InvertMultiAreas(bool fromBrush)
        {
            MultiSelectionAction(delegate
            {
                var done = new HashSet<TexturePaintDocument>();
                foreach (var item in multiTargets) if (item.Document != null && item.Surface != null && done.Add(item.Document)) InvertPixelArea(item.Document, fromBrush);
            }, "Inverted the selected areas on the checked textures. One Undo brings the old ones back.");
        }

        private void DrawMultiAreaInvert(UiTheme theme)
        {
            bool before = GUI.enabled;
            GUI.enabled = before && !Busy && !gesture && !brushSelecting && !selectingColors;
            if (GUILayout.Button(new GUIContent("Invert selection", "Select every pixel that is not selected and deselect the selected ones, on every checked texture. Brush selection and Select by color share this area, so both invert it. A texture with nothing selected becomes fully selected. One Undo.")))
            {
                bool fromBrush = selectionMethod == 0;
                Attempt(delegate { InvertMultiAreas(fromBrush); });
            }
            GUI.enabled = before;
        }

        // ---- Clear all selections ----

        private bool AnySelectionToClear
        {
            get
            {
                if (colorSelectionPending) return true;
                if (PaintAcrossCheckedMeshes)
                {
                    foreach (var item in multiTargets)
                        if ((item.Document != null && item.Document.ColorSelectionMask != null) || (item.Surface != null && item.Surface.SelectedFaces.Count > 0)) return true;
                    return false;
                }
                return (document != null && document.ColorSelectionMask != null) || (surface != null && surface.SelectedFaces.Count > 0);
            }
        }

        private void ClearAllSelections()
        {
            if (Busy || gesture || brushSelecting || selectingColors) return;
            if (PaintAcrossCheckedMeshes)
            {
                ClearMultiSelections();
                Message("Cleared all selections on the checked meshes. One Undo brings them back.");
                return;
            }
            BeginSelectionRecord();
            if (document != null && document.ColorSelectionMask != null) document.SetColorSelection(null);
            if (surface != null) surface.SelectedFaces.Clear();
            colorSourcePixels = colorPreviousMask = null; colorSelectionPending = false;
            linkedSelectionSource = null; linkedSelectionDocument = null;
            DisposeColorSelectionDisplay();
            SyncFaceRestriction();
            Message("Cleared all selections. One Undo brings them back.");
        }

        // Under the tool row in every tool: red while something can be cleared, dim otherwise.
        private void DrawClearAllSelections(UiTheme theme)
        {
            if (document == null) return;
            bool available = AnySelectionToClear, ready = available && !Busy && !gesture && !brushSelecting && !selectingColors;
            string tip = !available ? "Nothing is selected, so painting can reach everywhere. This button turns red when there is a selection to clear."
                : !ready ? "Finish the stroke or wait for the current work to end, then clear the selections."
                : "Remove every selection at once: the area chosen with Brush selection or Select by color, and the selected faces and UV islands" +
                  (PaintAcrossCheckedMeshes ? ", on every checked mesh" : "") + ". Saved selections and the Path tool's path are kept. One Undo brings it all back.";
            if (GUILayout.Button(new GUIContent("Clear all selections", tip), ready ? theme.DangerWrappedButton : theme.ClearAllDim) && ready)
                Attempt(ClearAllSelections);
        }

        // ---- The method row ----

        // The native toolbar handles input and draws the open method in pink.
        // A held method is green, or gets a green underline if it is also open.
        private void DrawCategoryToolbarColors(GUIContent[] methods, int shown, UiTheme theme, bool[] held = null, int[] order = null)
        {
            if (theme == null || Event.current.type != EventType.Repaint) return;
            Rect row = GUILayout.GetLastRect();
            int n = methods.Length;
            if (n == 0 || row.width <= 0) return;
            GUIStyle style = GUI.skin.button;
            GUIStyle first = GUI.skin.FindStyle(style.name + "left") ?? style, mid = GUI.skin.FindStyle(style.name + "mid") ?? style;
            float spacing = Mathf.Max(first.margin.right, mid.margin.left);
            float width = (row.width - spacing * (n - 1)) / n;
            Vector2 mouse = Event.current.mousePosition;
            for (int i = 0; i < n; i++)
            {
                Rect r = new Rect(row.x + i * (width + spacing), row.y, width, row.height);
                bool isHeld = held != null && i < held.Length && held[i];
                if (i == shown)
                {
                    if (!isHeld) continue;
                    Color before = GUI.color;
                    GUI.color = UiTheme.SelectHeldGreen;
                    GUI.DrawTexture(new Rect(r.x + 2, r.yMax - 4, r.width - 4, 3), Texture2D.whiteTexture);
                    GUI.color = before;
                }
                else
                {
                    // By Claude (0.50.211): with an order, the color belongs to the method (Brush and Select
                    // by color yellow, Face and UV island purple); other rows keep their place colors.
                    GUIStyle button = isHeld ? theme.SelectionHeldButton
                        : order != null && i < order.Length ? theme.SelectionMethodButton(order[i]) : theme.SelectionCategoryButton(i);
                    bool hover = r.Contains(mouse);
                    button.Draw(r, methods[i], hover, hover && GUIUtility.hotControl != 0 && Input.GetMouseButton(0), false, false);
                }
            }
        }
    }
}
