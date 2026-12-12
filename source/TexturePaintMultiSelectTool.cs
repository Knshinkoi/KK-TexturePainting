using System;
using System.Collections.Generic;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.88): the Select area tool while painting across multiple meshes
    // (phase 2). Brush selection marks every checked mesh under the brush, each in its own
    // texture's selection. Select by color picks a color on the clicked mesh and selects it
    // in that texture, or in every checked texture. Each action is one Undo step for all the
    // textures it changed. Face selection stays a normal-painting tool.
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class MultiSelectEdit { internal TexturePaintDocument Document; internal TexturePaintDocument.SelectionMark Mark; internal bool ByBrush, ByColor; }
        private List<MultiSelectEdit> multiBrushEdits;
        private bool multiColorAll = true;

        private TexturePaintDocument MultiDocumentFor(TexturePaintSurface s)
        {
            foreach (var item in multiTargets) if (item.Surface == s) return item.Document;
            return null;
        }

        // The checked, visible textures (each once).
        // By Claude (0.50.13): normal maps too (Brush selection and saved selections limit relief);
        // Select by color stays off for them (their colors are directions).
        private List<TexturePaintDocument> MultiSelectDocuments()
        {
            var list = new List<TexturePaintDocument>();
            foreach (var item in multiTargets)
                if (item.Visible && item.Document != null && !list.Contains(item.Document)) list.Add(item.Document);
            return list;
        }

        // ---- Brush selection ----

        private bool BeginMultiBrushSelection(bool shift)
        {
            NotePaintForPathUndo();
            CaptureSurface(); CaptureMultiSurfaces(); // the current pose of every checked mesh
            bool erase = brushSelectionEraseMode != shift;
            var docs = MultiSelectDocuments();
            if (docs.Count == 0) return false;
            bool anyMask = false;
            foreach (var doc in docs)
            {
                if (doc.InStroke) throw new InvalidOperationException("Let the current paint operation finish before changing the selection.");
                if (doc.ColorSelectionMask != null) anyMask = true;
            }
            if (erase && !anyMask) { Message("There is no selected area to erase yet."); return false; }
            FlushSelectionRecord();
            var edits = new List<MultiSelectEdit>();
            var workingMasks = new List<byte[]>();
            long required = 0;
            foreach (var doc in docs)
                if (!erase || doc.ColorSelectionMask != null) required += (long)doc.Width * doc.Height * 2;
            EnsureWorkspaceGrowth(required);
            foreach (var doc in docs)
            {
                byte[] old = doc.ColorSelectionMask;
                if (old == null && erase) continue; // nothing to erase on this texture
                edits.Add(new MultiSelectEdit { Document = doc, Mark = doc.MarkSelection(null), ByBrush = doc.SelectionByBrush, ByColor = doc.SelectionByColor });
                // Work on a copy: Undo history may still hold the previous selection.
                workingMasks.Add(old == null ? new byte[doc.Width * doc.Height] : (byte[])old.Clone());
            }
            for (int i = 0; i < edits.Count; i++)
            {
                var edit = edits[i]; var doc = edit.Document;
                if (doc.ColorSelectionMask == null) doc.ColorSelectionEnabled = true;
                doc.SetColorSelection(workingMasks[i]);
                doc.SelectionByColor = edit.ByColor; doc.SelectionByBrush = edit.ByBrush || !erase;
            }
            EndMultiSelectionGpu();
            multiBrushEdits = edits;
            colorSourcePixels = colorPreviousMask = null; colorSelectionPending = false;
            linkedSelectionSource = null; linkedSelectionDocument = null;
            brushSelecting = true; brushSelectionErasing = erase; brushSelectionDocument = null; brushSelectionRejects = null;
            colorDisplayDirty = true;
            return true;
        }

        // Each brush dab marks every checked mesh within its reach (like painting across meshes).
        private void QueueMultiBrushSelection(Camera camera, Vector2 from, Vector2 to)
        {
            if (!brushSelecting || multiBrushEdits == null) return;
            float distance = Vector2.Distance(from, to);
            int count = distance <= 0 ? 0 : Mathf.Clamp(Mathf.CeilToInt(distance / Mathf.Max(1, radius * .3f)), 1, 256);
            var samples = new List<PaintSample>();
            for (int i = count == 0 ? 0 : 1; i <= count; i++)
            {
                Vector2 point = count == 0 ? to : Vector2.Lerp(from, to, i / (float)count);
                TexturePaintSurface.Hit hit;
                if (!PaintRaycast(camera, point, out hit)) continue;
                var ownerSurface = multiHitSurface;
                float worldRadius = WorldRadius(camera, hit.Point) * PenPressure.SizeScale(PenPressure.Current);
                var sample = new PaintSample { Hit = hit, OwnerSurface = ownerSurface, View = camera.transform.position, Radius = worldRadius };
                samples.Add(sample);
                // By Claude (0.50.2): the 3D mirror selects the other side too (on whichever checked mesh is there).
                TexturePaintSurface.Hit mirror; TexturePaintSurface mirrorOwner;
                if (showMirror && MirrorDabHit(hit, worldRadius, out mirror, out mirrorOwner, brushSource:ownerSurface))
                    samples.Add(new PaintSample { Hit = mirror, OwnerSurface = mirrorOwner, View = TexturePaintSurface.ReflectPoint(camera.transform.position, MirrorOrigin, MirrorNormal), Radius = worldRadius });
            }
            QueueMultiSelectionDabs(samples);
        }

        private IEnumerable<int> RasterMultiSelection(List<PaintSample> samples)
        {
            foreach (var sample in samples)
            {
                foreach (var item in multiTargets)
                {
                    var s = item.Surface; var doc = item.Document;
                    if (!item.Visible || s == null || s.Surface == null || doc == null || doc.ColorSelectionMask == null) continue;
                    bool editing = false;
                    foreach (var edit in multiBrushEdits) if (edit.Document == doc) editing = true;
                    if (!editing || s.Bounds.SqrDistance(sample.Hit.Point) > sample.Radius * sample.Radius) continue;
                    TexturePaintSurface.TexelBlocked blocks = new DabOcclusion(this, s, sample, sample.Radius, null, 0).Blocks;
                    foreach (int step in s.StampSelection(doc, sample.Hit, sample.View, sample.Radius, brushSelectionErasing, blocks, null)) yield return step;
                }
            }
            colorDisplayDirty = true;
        }

        // From TickBrushSelection once the drag and its queued work are done: tidy each texture's
        // selection and record one Undo step for all of them.
        private void FinishMultiBrushSelection()
        {
            EndMultiSelectionGpu();
            var edits = multiBrushEdits; multiBrushEdits = null;
            brushSelecting = false; brushSelectionRejects = null;
            if (edits == null || edits.Count == 0) return;
            var docs = new List<TexturePaintDocument>(); var installs = new List<Action>();
            int total = 0;
            foreach (var edit in edits)
            {
                var doc = edit.Document;
                if (doc.ColorSelectionMask == null || doc.InStroke) continue;
                if (doc.ColorSelectionCount == 0) doc.SetColorSelection(null);
                else
                {
                    // A fresh array tells every cache (GPU paint, displays) that the selection changed.
                    bool byBrush = doc.SelectionByBrush, byColor = doc.SelectionByColor;
                    doc.SetColorSelection((byte[])doc.ColorSelectionMask.Clone());
                    doc.SelectionByBrush = byBrush; doc.SelectionByColor = byColor;
                    total += doc.ColorSelectionCount;
                }
                docs.Add(doc);
                var mark = edit.Mark;
                installs.Add(delegate { doc.RecordSelection(mark, null); });
            }
            if (docs.Count > 0) multiHistory.ApplyPreparedResizes(docs, installs, HistoryDocument);
            colorDisplayDirty = true; colorDisplayRefreshAt = 0;
            Message("Selected area on the checked textures: " + total.ToString("N0") + " texture pixels.");
        }

        // ---- Select by color ----

        private void PickMultiSelectionColor(TexturePaintSurface.Hit hit, bool add, bool subtract)
        {
            if (Busy || gesture) return;
            if (IsNormalTarget) { Message("Select by color is not used on normal maps: their colors are directions. Use Brush selection or Face selection."); return; } // By Claude (0.50.13)
            var s = multiHitSurface;
            if (s == null) return;
            Vector2 uv = Vector2.Scale(hit.UV, s.Scale) + s.Offset;
            int bits = HasPaintChannelChoice(multiMode) ? ChannelBits : 15;
            foreach (var member in multiTargets)
            {
                if (member.Surface != s || member.Document == null) continue;
                PickCheckedSelectionColor(member, uv, s.Repeat, add, subtract, bits);
                return;
            }
        }

        private void PickCheckedSelectionColor(MultiPaintTarget member, Vector2 uv, bool repeat, bool add, bool subtract, int bits)
        {
            if (customColorMode >= 0)
            {
                PickMultiCustomColor(member, uv, repeat, add, subtract, bits);
                return;
            }
            var clicked = member.Document;
            int x = ColorUvPixel(uv.x, clicked.Width, repeat), y = ColorUvPixel(uv.y, clicked.Height, repeat);
            FlushSelectionRecord();
            byte[] before = clicked.ColorSelectionMask;
            bool alreadySelected = before != null && before[y * clicked.Width + x] != 0;
            int operation = (alreadySelected || subtract) ? 2 : add ? 1 : 0;
            var requests = new List<KeyValuePair<TexturePaintDocument, TextureColorSelection>>();
            clicked.EndStroke(); clicked.RecomposeDirty();
            EnsureWorkspaceGrowth((long)clicked.Width * clicked.Height * 6);
            var first = new TextureColorSelection((byte[])clicked.Composite.Clone(), clicked.Width, clicked.Height, x, y, bits, connectedColors, operation, before);
            requests.Add(new KeyValuePair<TexturePaintDocument, TextureColorSelection>(clicked, first));
            if (multiColorAll)
            {
                byte[] color = first.ReferenceColor;
                foreach (var doc in MultiSelectDocuments())
                {
                    if (doc == clicked) continue;
                    doc.EndStroke(); doc.RecomposeDirty();
                    EnsureWorkspaceGrowth((long)doc.Width * doc.Height * 6);
                    requests.Add(new KeyValuePair<TexturePaintDocument, TextureColorSelection>(doc,
                        new TextureColorSelection((byte[])doc.Composite.Clone(), doc.Width, doc.Height, color, bits, operation, doc.ColorSelectionMask)));
                }
            }
            jobs.Enqueue(ApplyMultiColorSelection(requests, colorTolerance, operation).GetEnumerator());
        }

        private IEnumerable<int> ApplyMultiColorSelection(List<KeyValuePair<TexturePaintDocument, TextureColorSelection>> requests, float tolerance, int operation)
        {
            selectingColors = true;
            try
            {
                var results = new Dictionary<TexturePaintDocument, byte[]>();
                foreach (var pair in requests)
                {
                    foreach (int work in pair.Value.Build(tolerance)) yield return work;
                    results.Add(pair.Key, pair.Value.Result);
                }
                InstallMultiColorResults(results, operation, "");
            }
            finally { selectingColors = false; }
        }

        private void InstallMultiColorResults(Dictionary<TexturePaintDocument, byte[]> results, int operation, string details)
        {
            var docs = new List<TexturePaintDocument>(); var installs = new List<Action>();
            int total = 0;
            foreach (var pair in results)
            {
                var doc = pair.Key; byte[] result = pair.Value;
                if (doc.InStroke || result == null) continue;
                int count = 0; foreach (byte b in result) if (b != 0) count++;
                if (count == 0 && doc.ColorSelectionMask == null) continue; // nothing selected before or now
                bool byBrush = doc.SelectionByBrush && operation != 0;
                docs.Add(doc);
                installs.Add(delegate
                {
                    var mark = doc.MarkSelection(null);
                    doc.SetColorSelection(count == 0 ? null : result);
                    if (count > 0) doc.ColorSelectionEnabled = true;
                    doc.SelectionByColor = count > 0; doc.SelectionByBrush = count > 0 && byBrush;
                    doc.RecordSelection(mark, null);
                });
                total += count;
            }
            if (docs.Count > 0) multiHistory.ApplyPreparedResizes(docs, installs, HistoryDocument);
            colorDisplayDirty = true; colorDisplayRefreshAt = 0;
            Message((docs.Count == 0 ? "No matching color was found." :
                "Color selection updated on " + docs.Count + (docs.Count == 1 ? " texture: " : " textures: ") + total.ToString("N0") + " pixels.") + details);
        }

        // ---- Panel (Select area while painting across meshes) ----

        private void DrawMultiSelectOptions(UiTheme theme, Color accent)
        {
            // By Claude (0.50.113): lit green (with ✓) while a method holds a selection on any checked mesh.
            bool byBrush, byFaces, byIslands, byColor;
            SelectionMethodsHeld(out byBrush, out byFaces, out byIslands, out byColor);
            // By Claude (0.50.211): Brush, Select by color, Face, UV island; normal maps have no Select by color.
            var methods = new List<GUIContent> {
                SelectionMethodButton("Brush selection", "Brush", "Brush a pixel selection or drag a box across the checked meshes. Each texture keeps its own selected area." + HeldMethodHint, byBrush) };
            var held = new List<bool> { byBrush };
            if (!IsNormalTarget) { methods.Add(SelectionMethodButton("Select by color", "By color", "Click in the 2D texture or on a visible checked mesh to select a color. Turn on All checked textures to match that color on the other checked textures too." + HeldMethodHint, byColor)); held.Add(byColor); }
            methods.Add(SelectionMethodButton("Face selection", "Faces", "Click directly on a visible face or drag a box on the checked meshes. Turn on X-ray to include faces behind other surfaces. Painting stays on the selected faces of each mesh." + HeldMethodHint, byFaces));
            methods.Add(UvIslandSelectionButton(byIslands));
            held.Add(byFaces); held.Add(byIslands);
            DrawSelectionMethods(methods.ToArray(), theme, held.ToArray(), IsNormalTarget ? SelectionMethodOrderNoColor : SelectionMethodOrder);
            if (IsNormalTarget) GUILayout.Label("Normal maps: Select by color is not offered, because their colors are directions, not paint.", theme.MeshDetail);
            if (SelectingFacesOrIslands) { DrawMultiFaceOptions(theme); DrawMultiSelectionStatus(theme, accent); DrawSelectionCapture(theme); return; }
            if (selectionMethod == 0)
            {
                DrawBrushSelectionModes(theme, true);
            }
            else
            {
                DrawColorSelectionSource(theme);
                int area = GUILayout.Toolbar(connectedColors ? 0 : 1, new[] {
                    new GUIContent("Connected area", "On the clicked texture, select matching pixels touching the clicked pixel. Other checked textures (if included) always use All matching colors."),
                    new GUIContent("All matching colors", "Select matching colors everywhere in the texture, including separate patches.") });
                connectedColors = area == 0;
                colorTolerance = PaintSlider("Tolerance", colorTolerance * 100, 0, 100, "%", "Allow more color differences from the clicked pixel. Zero matches the exact value; higher values include more shades. Set it before clicking.", theme, false) / 100f;
                multiColorAll = Chip(multiColorAll, "All checked textures", "Also select the clicked color in every other checked texture (everywhere it appears there). Off: only the texture you click.", theme, accent);
                GUILayout.Label("Click to select · Ctrl-click to add · Click selected to remove. Set Tolerance before clicking.", theme.MeshDetail);
            }
            DrawSelectionActionRow(theme, false); // By Claude (0.50.115): the same row in every selection method
            int textures, limited = MultiSelectionCount(out textures);
            if (limited == 0) GUILayout.Label("No checked texture has a selected area yet.", theme.MeshDetail);
            DrawMultiSelectionStatus(theme, accent);
            if (limited == 0) DrawSelectionDisplayOptions(theme); // By Claude (0.43.91): the status (with these) shows only once something is selected
            DrawMultiSelectionCleanup(theme); // By Claude (0.43.89)
            DrawSelectionCapture(theme);
        }
    }
}
