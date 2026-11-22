using System;
using System.Collections.Generic;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.89): selections across multiple meshes, phase 3. Face selection on every
    // checked mesh (each mesh keeps its own faces; Undo restores all of them, also for meshes
    // that share a texture), Grow / Shrink / Fill holes and Fill on every checked texture, and
    // the Path tool's Make selection on every checked mesh. Each action is one Undo step.
    internal sealed partial class TexturePaintingPanel
    {
        // Each checked mesh is limited to its selected faces while it has some.
        private void SyncMultiRestrictions()
        {
            SyncFaceRestriction();
            foreach (var item in multiTargets) if (item.Surface != null) item.Surface.Restrict = item.Surface.SelectedFaces.Count > 0;
        }

        private int MultiSelectedFaceCount(out int meshes)
        {
            int faces = 0; meshes = 0;
            var seen = new HashSet<TexturePaintSurface>();
            foreach (var item in multiTargets)
                if (item.Surface != null && seen.Add(item.Surface) && item.Surface.SelectedFaces.Count > 0) { faces += item.Surface.SelectedFaces.Count; meshes++; }
            return faces;
        }

        // One Undo step over every checked texture: marks first, change, then record.
        private void MultiSelectionAction(Action change, string done)
        {
            if (Busy || gesture) return;
            FlushSelectionRecord();
            var groups = new Dictionary<TexturePaintDocument, List<HashSet<int>>>();
            var order = new List<TexturePaintDocument>();
            foreach (var item in multiTargets)
            {
                if (item.Document == null || item.Surface == null) continue;
                List<HashSet<int>> sets;
                if (!groups.TryGetValue(item.Document, out sets)) { groups[item.Document] = sets = new List<HashSet<int>>(); order.Add(item.Document); }
                if (!sets.Contains(item.Surface.SelectedFaces)) sets.Add(item.Surface.SelectedFaces);
            }
            var marks = new Dictionary<TexturePaintDocument, TexturePaintDocument.SelectionMark>();
            foreach (var doc in order) marks[doc] = doc.MarkSelections(groups[doc]);
            change();
            var installs = new List<Action>();
            foreach (var doc in order) { var d = doc; var mark = marks[doc]; installs.Add(delegate { d.RecordSelection(mark, null); }); }
            multiHistory.ApplyPreparedResizes(order, installs, HistoryDocument);
            SyncMultiRestrictions();
            colorDisplayDirty = true; colorDisplayRefreshAt = 0;
            colorSourcePixels = colorPreviousMask = null; colorSelectionPending = false;
            if (done != null) Message(done);
        }

        // ---- Face selection ----

        private void BeginMultiFaceSelection(Vector2 mouse, bool add, bool remove)
        {
            CaptureSurface(); CaptureMultiSurfaces();
            selectionStart = selectionEnd = mouse; selectionAdd = add; selectionRemove = remove;
            selectionSurface = surface; selectionBoxActive = true;
        }

        private bool MultiPointHitsFace(Camera camera, Vector2 point, TexturePaintSurface s, int face)
        {
            TexturePaintSurface.Hit hit;
            return !PointerOverPaintUi(point) && PickMultiSelectionFace(camera, point, out hit) && multiHitSurface == s && hit.Face == face;
        }

        private bool PickMultiSelectionFace(Camera camera, Vector2 point, out TexturePaintSurface.Hit hit)
        {
            if (!SelectingUvIslands) return PaintRaycast(camera, point, out hit);
            // Keep the existing box visibility sampling. Island boxes have
            // always sampled the face actually under each of their test points.
            CollectMultiBlockers(camera);
            return MultiRaycast(ScreenRay(camera, point), out hit);
        }

        private void CompleteMultiFaceSelection(Camera camera, Vector2 mouse)
        {
            if (!selectionBoxActive) return;
            // By Claude (0.43.90): called while the release is handled, when the drag still counts
            // as running; the selection action below waits for no drag and was skipped.
            gesture = false;
            selectionEnd = mouse;
            bool box = (selectionEnd - selectionStart).sqrMagnitude >= 25, add = selectionAdd, remove = selectionRemove;
            Rect rect = SelectionRectangle();
            MultiSelectionAction(delegate
            {
                var surfaces = new List<TexturePaintSurface>();
                foreach (var item in multiTargets) if (item.Visible && item.Surface != null && item.Surface.Positions != null && !item.Surface.MissingHairGlossUvs && !surfaces.Contains(item.Surface)) surfaces.Add(item.Surface);
                var hits = new List<long>();
                if (!box)
                {
                    TexturePaintSurface.Hit hit;
                    if (!PointerOverPaintUi(mouse))
                    {
                        if (faceXray) // Every face under the point, on every checked mesh.
                        {
                            for (int mesh = 0; mesh < surfaces.Count; mesh++)
                                foreach (int face in FacesUnderPoint(camera, surfaces[mesh], mouse))
                                    hits.Add(((long)mesh << 32) | (uint)face);
                        }
                        else if (PickVisibleSelectionPoint(camera, mouse, out hit))
                        {
                            int mesh = surfaces.IndexOf(multiHitSurface);
                            if (mesh >= 0) hits.Add(((long)mesh << 32) | (uint)hit.Face);
                        }
                    }
                }
                else
                {
                    for (int mesh = 0; mesh < surfaces.Count; mesh++)
                    {
                        var s = surfaces[mesh];
                        for (int face = 0; face < s.Triangles.Length / 3; face++)
                        {
                            int t = face * 3;
                            Vector3 a = camera.WorldToScreenPoint(s.Positions[s.Triangles[t]]), b = camera.WorldToScreenPoint(s.Positions[s.Triangles[t + 1]]), c = camera.WorldToScreenPoint(s.Positions[s.Triangles[t + 2]]);
                            if (a.z <= 0 || b.z <= 0 || c.z <= 0) continue;
                            if (!TexturePaintSelectionGeometry.ClipTriangle(rect, new Vector2(a.x, Screen.height - a.y), new Vector2(b.x, Screen.height - b.y), new Vector2(c.x, Screen.height - c.y), clippedFace, clipScratch)) continue;
                            Vector2 center = Vector2.zero; foreach (Vector2 p in clippedFace) center += p; center /= clippedFace.Count;
                            bool visible = faceXray || MultiPointHitsFace(camera, center, s, face);
                            // A partially covered face can still have a visible corner.
                            for (int i = 0; !visible && i < clippedFace.Count; i++) visible = MultiPointHitsFace(camera, Vector2.Lerp(clippedFace[i], center, .08f), s, face);
                            if (visible) hits.Add(((long)mesh << 32) | (uint)face);
                        }
                    }
                }
                AppendMirroredFaceSelectionHits(surfaces, hits);
                ApplyFaceSelectionHits(surfaces, hits, !add && !remove, remove);
            }, null);
            CancelFaceSelection();
            int meshes, faces = MultiSelectedFaceCount(out meshes);
            Message(faces == 0 ? "No faces are selected on the checked meshes." : faces.ToString("N0") + " faces selected on " + meshes + (meshes == 1 ? " mesh." : " meshes."));
        }

        private void DrawMultiFaceOptions(UiTheme theme)
        {
            GUILayout.Label(SelectingUvIslands
                ? "Click a face on any checked mesh to select its whole UV island. Drag a box to select the islands it touches. Ctrl adds. Shift removes."
                : "Click a face on any checked mesh, or drag a box and release to select faces on all of them. Ctrl adds; Shift removes. Painting, Fill and the bakes stay on the selected faces of each mesh.", theme.MeshDetail);
            DrawFaceXrayOption(); // By Claude (0.47.2)
            int meshes, faces = MultiSelectedFaceCount(out meshes);
            GUILayout.Label(faces == 0 ? "No faces selected." : faces.ToString("N0") + " faces selected on " + meshes + (meshes == 1 ? " mesh" : " meshes") + ".", theme.MeshDetail);
            bool before = GUI.enabled;
            GUILayout.BeginHorizontal();
            GUI.enabled = before && !Busy && !gesture;
            if (GUILayout.Button(new GUIContent("Select all faces", "Select every face of every checked mesh. One Undo removes it.")))
                Attempt(delegate
                {
                    CaptureSurface(); CaptureMultiSurfaces();
                    MultiSelectionAction(delegate { foreach (var item in multiTargets) if (item.Surface != null && item.Surface.Triangles != null) for (int f = 0; f < item.Surface.Triangles.Length / 3; f++) item.Surface.SelectedFaces.Add(f); }, "Selected every face of the checked meshes.");
                });
            GUI.enabled = before && faces > 0 && !Busy && !gesture;
            if (GUILayout.Button(new GUIContent("Select no faces", "Remove the face selection from every checked mesh. One Undo brings it back."), theme.DangerWrappedButton))
                Attempt(delegate { MultiSelectionAction(delegate { foreach (var item in multiTargets) if (item.Surface != null) item.Surface.SelectedFaces.Clear(); }, "Removed the face selection from the checked meshes."); });
            GUI.enabled = before;
            GUILayout.EndHorizontal();
        }

        // ---- Grow / Shrink / Fill holes ----

        private void DrawMultiSelectionCleanup(UiTheme theme)
        {
            int textures, limited = MultiSelectionCount(out textures);
            if (limited == 0) return;
            bool before = GUI.enabled;
            GUI.enabled = before && !Busy && !gesture;
            GUILayout.BeginHorizontal();
            int n = Mathf.RoundToInt(selectionCleanupPixels);
            if (GUILayout.Button(new GUIContent("Grow", "Make the selected area " + n + " px bigger all around, on every checked texture that has one. One Undo.")))
                Attempt(delegate { ApplyMultiSelectionCleanup(0); });
            if (GUILayout.Button(new GUIContent("Shrink", "Make the selected area " + n + " px smaller all around, on every checked texture that has one. One Undo.")))
                Attempt(delegate { ApplyMultiSelectionCleanup(1); });
            if (GUILayout.Button(new GUIContent("Fill holes", "Select every gap that a selected area completely surrounds, on every checked texture. One Undo.")))
                Attempt(delegate { ApplyMultiSelectionCleanup(2); });
            GUILayout.EndHorizontal();
            GUI.enabled = before;
            selectionCleanupPixels = Mathf.Round(PaintSlider("Grow / Shrink by", selectionCleanupPixels, 1, 32, " px", "How many texture pixels Grow and Shrink add or remove around the selected areas.", theme, false));
        }

        private void ApplyMultiSelectionCleanup(int operation)
        {
            int n = Mathf.RoundToInt(selectionCleanupPixels), before = 0, after = 0;
            MultiSelectionAction(delegate
            {
                var done = new HashSet<TexturePaintDocument>();
                foreach (var item in multiTargets)
                {
                    var doc = item.Document;
                    if (doc == null || doc.ColorSelectionMask == null || !done.Add(doc)) continue;
                    EnsureWorkspaceGrowth((long)doc.Width * doc.Height * (operation == 2 ? 6 : 3));
                    byte[] old = doc.ColorSelectionMask;
                    byte[] next = operation == 0 ? SelectionCleanup.Grow(old, doc.Width, doc.Height, n) : operation == 1 ? SelectionCleanup.Shrink(old, doc.Width, doc.Height, n) : SelectionCleanup.FillHoles(old, doc.Width, doc.Height);
                    bool byBrush = doc.SelectionByBrush, byColor = doc.SelectionByColor;
                    before += doc.ColorSelectionCount;
                    doc.SetColorSelection(next);
                    doc.SelectionByBrush = byBrush; doc.SelectionByColor = byColor;
                    after += doc.ColorSelectionCount;
                }
            }, null);
            Message((operation == 0 ? "Grew" : operation == 1 ? "Shrank" : "Filled holes in") + " the selected areas: " + before.ToString("N0") + " → " + after.ToString("N0") + " texture pixels.");
        }

        // ---- Fill ----

        private void DrawMultiFill(UiTheme theme)
        {
            DrawPaintColorChoice(theme);
            opacity = PaintSlider("Fill opacity", opacity * 100, 0, 100, "%", "How strongly the current color fills the selected areas. This uses the same opacity value as painting.", theme, false) / 100;
            if (mode == 0 && !mainTransparency)
                fillPreserveDetail = PaintSlider("Preserve texture detail", fillPreserveDetail * 100, 0, 100, "%", "Keep the texture's light and dark variations when filling with a new color. Zero is a flat fill.", theme, false) / 100;
            int textures, limited = MultiSelectionCount(out textures), meshes;
            int faces = MultiSelectedFaceCount(out meshes);
            bool before = GUI.enabled;
            GUI.enabled = before && (limited > 0 || faces > 0) && !Busy && !gesture;
            if (GUILayout.Button(new GUIContent("Fill selected areas", "Fill, on the active layer of every checked texture, what is selected there: the selected area, the selected faces, or where both overlap. Textures with nothing selected are left alone. One Undo."),
                GUI.enabled ? theme.PendingWrappedButton : theme.WrappedButton))
                Attempt(BeginMultiFill);
            GUI.enabled = before;
            if (limited == 0 && faces == 0) GUILayout.Label("Select an area or faces first.", theme.MeshDetail);
        }

        private void BeginMultiFill()
        {
            NotePaintForPathUndo();
            if (Busy || gesture || multiHistory.IsOpen) return;
            CaptureSurface(); CaptureMultiSurfaces(); SyncMultiRestrictions();
            var fill = new List<MultiPaintTarget>(); var docs = new List<TexturePaintDocument>();
            foreach (var item in multiTargets)
            {
                var doc = item.Document;
                if (!item.Visible || doc == null || item.Surface == null || doc.IsNormalMap) continue;
                if (!doc.HasColorRestriction && !item.Surface.Restrict) continue; // nothing selected on this one
                if (doc.Active.Locked || !doc.Active.Visible) throw new InvalidOperationException("Choose an unlocked, visible layer on each checked texture.");
                fill.Add(item); if (!docs.Contains(doc)) docs.Add(doc);
            }
            if (fill.Count == 0) { Message("Nothing is selected on the checked meshes."); return; }
            float detail = FillDetailStrength;
            if (detail > 0) foreach (var doc in docs) doc.RecomposeRegion(0, 0, doc.Width, doc.Height);
            multiHistory.BeginNamedStroke(docs, HistoryDocument, "Fill selected areas");
            gpuStroke = false; finishStroke = true;
            jobs.Enqueue(MultiFillJob(fill, WorldBrushColor, MultiPaintsMainColor ? 7 : ChannelBits, opacity, detail).GetEnumerator());
            Message("Filling the selected areas on " + docs.Count + (docs.Count == 1 ? " texture." : " textures."));
        }

        private IEnumerable<int> MultiFillJob(List<MultiPaintTarget> fill, Color color, int bits, float strength, float detail)
        {
            foreach (var item in fill)
                foreach (int work in item.Surface.Fill(item.Document, color, bits, strength, detail)) yield return work;
        }

        // ---- Path tool: Make selection ----

        private void MakeMultiPathSelection(Camera camera, List<Vector2> polygon, bool remove)
        {
            bool savedErase = brushSelectionEraseMode;
            brushSelectionEraseMode = remove;
            bool started;
            try { started = BeginMultiBrushSelection(false); }
            finally { brushSelectionEraseMode = savedErase; }
            if (!started) return;
            if (pathSelectMode == 0)
                foreach (var edit in multiBrushEdits)
                {
                    edit.Document.SetColorSelection(new byte[edit.Document.Width * edit.Document.Height]);
                    edit.Document.SelectionByColor = false; edit.Document.SelectionByBrush = true;
                }
            var view = TexturePaintSurface.PathView.Of(camera);
            var editing = new HashSet<TexturePaintDocument>();
            foreach (var edit in multiBrushEdits) editing.Add(edit.Document);
            TexturePaintSurface.PathSelectionMirror mirror = null;
            var mirrorSources = new HashSet<TexturePaintSurface>();
            if (showMirror && character)
            {
                CollectMultiBlockers(camera);
                var receivers = new List<TexturePaintSurface.PathSelectionReceiver>();
                foreach (var item in multiViewTargets)
                {
                    if (item.Surface == null || item.Surface.Surface == null) continue;
                    mirrorSources.Add(item.Surface);
                    if (item.Document != null && item.Document.ColorSelectionMask != null && editing.Contains(item.Document))
                        receivers.Add(new TexturePaintSurface.PathSelectionReceiver(item.Surface, item.Document));
                }
                if (receivers.Count > 0) mirror = new TexturePaintSurface.PathSelectionMirror(MirrorOrigin, MirrorNormal, receivers);
            }
            foreach (var item in multiTargets)
            {
                if (!item.Visible || item.Surface == null) continue;
                var doc = item.Document != null && item.Document.ColorSelectionMask != null && editing.Contains(item.Document) ? item.Document : null;
                var itemMirror = mirrorSources.Contains(item.Surface) ? mirror : null;
                // Remove still needs the original geometry if only the receiver
                // has a selection mask.
                if (doc == null && itemMirror == null) continue;
                jobs.Enqueue(PathSelectionJob(item.Surface.SelectInsidePath(doc, view, polygon, remove, null, itemMirror)).GetEnumerator());
            }
        }

    }
}
