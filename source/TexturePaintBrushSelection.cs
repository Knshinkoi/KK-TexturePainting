using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    // By Claude (0.43.18): Brush selection paints or erases a hard-edged area
    // in the same pixel selection Select by color uses. Painting, filling and
    // "Only inside the selection" stay inside it; selected faces apply too.
    internal sealed partial class TexturePaintingPanel
    {
        private bool brushSelectionEraseMode, brushSelecting, brushSelectionErasing;
        private bool brushSelectionDragMode, brushSelectionXRay;
        private bool UsingFreehandBrushXray { get { return tool == 2 && selectionMethod == 0 && brushSelectionXRay && !brushSelectionDragMode; } }
        private bool SelectingBrushBox { get { return tool == 2 && selectionMethod == 0 && brushSelectionDragMode; } }
        private static readonly GUIContent[] BrushSelectionModes = {
            new GUIContent("Paint selection", "Drag the brush to add pixels. Hold Shift when you start to erase instead."),
            new GUIContent("Erase selection", "Drag the brush to remove pixels. Hold Shift when you start to add instead."),
            new GUIContent("Drag selection", "Drag a box to select pixels on the model or in the 2D texture. Ctrl adds to the selection. Shift removes from it.")
        };
        private TexturePaintDocument brushSelectionDocument;
        private Vector2 brushSelectionLast;
        private struct SelectionDab { internal TexturePaintSurface.Hit Hit; internal float Radius; internal Vector3 View, Right, Up; internal bool Mirrored; } // By Claude (0.48.0): Right/Up for the GPU dab
        // By Claude (0.43.38): texels ruled out by view-only checks during the current
        // selection stroke (4 bytes per texel, at most 2048 x 2048; freed when it ends).
        private TexturePaintSurface.SelectionRejects brushSelectionRejects;
        // By Claude (0.47.2): one table reused (cleared) for every stroke instead of 16 MB new each
        // stroke, which made the game stop for a garbage collection when a stroke began.
        private TexturePaintSurface.SelectionRejects reusableSelectionRejects;

        // Erasing while dragging is fixed at mouse-down; otherwise Shift flips the buttons' choice.
        private bool BrushSelectionErases(bool shift) { return brushSelecting ? brushSelectionErasing : brushSelectionEraseMode != shift; }

        private bool BeginBrushSelection(bool shift, bool onModel = false)
        {
            NotePaintForPathUndo(); // By Claude (0.43.65)
            if (document == null) return false;
            if (document.InStroke) throw new InvalidOperationException("Let the current paint operation finish before changing the selection.");
            bool erase = brushSelectionEraseMode != shift;
            byte[] old = document.ColorSelectionMask;
            if (old == null && erase) { Message("There is no selected area to erase yet."); return false; }
            BeginSelectionRecord(); // By Claude (0.43.34)
            // By Claude (0.48.1): on the model with the GPU, the GPU holds and shows the area during the
            // stroke and the document gets one new array when it ends: no 4 MB copy when a stroke starts.
            ResetGpuSelectionStroke(old);
            bool deferred = false;
            if (onModel) { gpuSelectionTried = true; deferred = TryStartGpuSelection() && EnsureGpuSelectionLook(gpuMain); }
            // Work on a copy: undo history may still hold the previous selection.
            EnsureWorkspaceGrowth((long)document.Width * document.Height * (deferred ? 1 : 2));
            byte[] working = deferred && old != null ? old : old == null ? new byte[document.Width * document.Height] : (byte[])old.Clone();
            bool byColor = document.SelectionByColor, byBrush = document.SelectionByBrush;
            if (old == null) document.ColorSelectionEnabled = true;
            if (!ReferenceEquals(working, old)) document.SetColorSelection(working);
            document.SelectionByColor = byColor; document.SelectionByBrush = byBrush || !erase;
            colorSourcePixels = colorPreviousMask = null; colorSelectionPending = false;
            linkedSelectionSource = null; linkedSelectionDocument = null;
            brushSelecting = true; brushSelectionErasing = erase; brushSelectionDocument = document;
            brushSelectionRejects = null;
            gpuSelectionDeferred = deferred;
            if (deferred && old == null) gpuSelectionOwnArray = working; // By Claude (0.48.2)
            if (!gpuSelecting && (long)document.Width * document.Height <= 2048L * 2048L) // By Claude (0.48.1): the GPU needs no reject table
            {
                var reuse = reusableSelectionRejects;
                if (reuse != null && reuse.Width == document.Width && reuse.Height == document.Height) Array.Clear(reuse.Rejected, 0, reuse.Rejected.Length);
                else { reuse = null; reusableSelectionRejects = null; EnsureWorkspaceGrowth((long)document.Width * document.Height * 4); reuse = reusableSelectionRejects = new TexturePaintSurface.SelectionRejects(document.Width, document.Height); }
                brushSelectionRejects = reuse;
            }
            colorDisplayDirty = true;
            return true;
        }

        // From Tick, once the drag and its queued work are done.
        private void TickBrushSelection()
        {
            if (!brushSelecting || gesture || Busy) return;
            if (multiBrushEdits != null) { FinishMultiBrushSelection(); return; } // By Claude (0.43.88)
            brushSelecting = false;
            brushSelectionRejects = null;
            MaterializeGpuSelection(false); // By Claude (0.48.1): one new array with the GPU's area
            var owner = brushSelectionDocument; brushSelectionDocument = null;
            if (owner == null || owner.ColorSelectionMask == null || owner.InStroke) return;
            if (owner.ColorSelectionCount == 0) owner.SetColorSelection(null);
            else if (!gpuSelectionFresh) // By Claude (0.48.1): already a fresh array
            {
                // A fresh array tells every cache (GPU paint, linked overtex1,
                // image placement) that the selection changed.
                bool byBrush = owner.SelectionByBrush, byColor = owner.SelectionByColor;
                owner.SetColorSelection((byte[])owner.ColorSelectionMask.Clone());
                owner.SelectionByBrush = byBrush; owner.SelectionByColor = byColor;
            }
            FinishGpuSelectionStroke(owner); // By Claude (0.48.0): the GPU keeps this area for the next stroke
            colorDisplayDirty = true; colorDisplayRefreshAt = 0;
            if (owner == document) Message(owner.ColorSelectionMask == null ? "The selected area is now empty." :
                "Selected area: " + owner.ColorSelectionCount.ToString("N0") + " texture pixels.");
        }

        // 3D: the brush follows the pointer on the model; queued like paint dabs.
        private void QueueBrushSelection(Camera camera, Vector2 from, Vector2 to)
        {
            if (!brushSelecting || surface == null || document != brushSelectionDocument) return;
            var dabs = new List<SelectionDab>();
            Vector3 right = camera.transform.right, up = camera.transform.up; // By Claude (0.48.0)
            float distance = Vector2.Distance(from, to);
            int count = distance <= 0 ? 0 : Mathf.Clamp(Mathf.CeilToInt(distance / Mathf.Max(1, radius * .3f)), 1, 256);
            for (int i = count == 0 ? 0 : 1; i <= count; i++)
            {
                Vector2 point = count == 0 ? to : Vector2.Lerp(from, to, i / (float)count);
                TexturePaintSurface.Hit hit;
                if (!PaintRaycast(camera, point, out hit)) continue;
                float worldRadius = WorldRadius(camera, hit.Point) * PenPressure.SizeScale(PenPressure.Current); // By Claude (0.43.22): pen pressure
                dabs.Add(new SelectionDab { Hit = hit, Radius = worldRadius, View = camera.transform.position, Right = right, Up = up });
                // By Claude (0.43.23): the 3D mirror also selects the other side.
                TexturePaintSurface.Hit mirror;
                if (showMirror && !PaintAcrossCheckedMeshes && surface.MirrorBrushHit(hit, MirrorOrigin, MirrorNormal, worldRadius, out mirror, surface) && (mirror.Point - hit.Point).sqrMagnitude > 1e-10f)
                    dabs.Add(new SelectionDab { Hit = mirror, Radius = worldRadius, View = TexturePaintSurface.ReflectPoint(camera.transform.position, MirrorOrigin, MirrorNormal), Mirrored = true,
                        Right = TexturePaintSurface.ReflectDirection(right, MirrorNormal), Up = TexturePaintSurface.ReflectDirection(up, MirrorNormal) });
            }
            if (dabs.Count == 0 || document.ColorSelectionMask == null) return;
            // By Claude (0.48.0): on the graphics card when it can (TexturePaintGpuSelection.cs).
            if (!gpuSelectionTried) { gpuSelectionTried = true; TryStartGpuSelection(); }
            if (gpuSelecting) { gpuSelectionQueued++; jobs.Enqueue(GpuSelectionJob(new GpuSelectionWork { Dabs = dabs }).GetEnumerator()); return; }
            jobs.Enqueue(WaitSelectionBatch(SubmitCpuSelection(dabs)).GetEnumerator());
        }

        // By Claude (0.43.40): Unity-side preparation here, the per-texel work on the
        // background selection thread; the queued job only waits for its batch.
        private TexturePaintSelectionWorker.Batch SubmitCpuSelection(List<SelectionDab> dabs)
        {
            var batch = new TexturePaintSelectionWorker.Batch { Owner = document, Mask = document.ColorSelectionMask, Mesh = surface,
                Erase = brushSelectionErasing, Rejects = brushSelectionRejects };
            foreach (SelectionDab dab in dabs)
            {
                batch.Hits.Add(dab.Hit); batch.Views.Add(dab.View); batch.Radii.Add(dab.Radius); batch.Mirrored.Add(dab.Mirrored);
                batch.Blockers.Add(SingleTexelBlocker(new PaintSample { Hit = dab.Hit, View = dab.View, Radius = dab.Radius }, null)); // By Claude (0.43.36)
            }
            selectionWorker.Submit(batch);
            return batch;
        }

        private readonly TexturePaintSelectionWorker selectionWorker = new TexturePaintSelectionWorker();
        private IEnumerable<int> WaitSelectionBatch(TexturePaintSelectionWorker.Batch batch)
        {
            try
            {
                while (!batch.Done) { colorDisplayDirty = true; yield return 0; } // 0: waiting, give the frame back
            }
            finally { if (!batch.Done) TexturePaintSelectionWorker.CancelAndWait(batch); }
            colorDisplayDirty = true;
            if (batch.Error != null) throw new InvalidOperationException(batch.Error.Message, batch.Error);
        }


        // 2D: a round brush in texture pixels, swept from the last point.
        // Texture rows start at the bottom of the 2D image.
        // By Claude (0.43.23): the 2D mirror lines also apply to Brush selection.
        private void StampCanvasSelection(Rect image, Vector2 from, Vector2 to)
        {
            StampCanvasSelectionOnce(image, from, to);
            var owner = document;
            if (owner == null || PaintAcrossCheckedMeshes) return;
            for (int mask = 1; mask < 4; mask++)
            {
                if ((mask & 1) != 0 && !owner.MirrorX || (mask & 2) != 0 && !owner.MirrorY) continue;
                Vector2 a = from, b = to;
                if ((mask & 1) != 0) { float line = 2 * image.x + 2 * owner.MirrorU * image.width; a.x = line - a.x; b.x = line - b.x; }
                if ((mask & 2) != 0) { float line = 2 * image.yMax - 2 * owner.MirrorV * image.height; a.y = line - a.y; b.y = line - b.y; }
                StampCanvasSelectionOnce(image, a, b);
            }
        }

        private void StampCanvasSelectionOnce(Rect image, Vector2 from, Vector2 to)
        {
            var owner = document;
            if (!brushSelecting || owner == null || owner != brushSelectionDocument || owner.ColorSelectionMask == null || image.width <= 0 || image.height <= 0) return;
            int w = owner.Width, h = owner.Height;
            float sx = w / image.width, sy = h / image.height;
            float pen = PenPressure.SizeScale(PenPressure.Current); // By Claude (0.43.22)
            float rx = Mathf.Max(.5f, radius * pen * sx), ry = Mathf.Max(.5f, radius * pen * sy);
            Vector2 a = new Vector2((from.x - image.x) * sx, (image.yMax - from.y) * sy);
            Vector2 b = new Vector2((to.x - image.x) * sx, (image.yMax - to.y) * sy);
            int x0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.x, b.x) - rx)), x1 = Mathf.Min(w - 1, Mathf.CeilToInt(Mathf.Max(a.x, b.x) + rx));
            int y0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.y, b.y) - ry)), y1 = Mathf.Min(h - 1, Mathf.CeilToInt(Mathf.Max(a.y, b.y) + ry));
            // In this space the brush is a circle of radius 1.
            Vector2 an = new Vector2(a.x / rx, a.y / ry), d = new Vector2(b.x / rx, b.y / ry) - an;
            float length = d.sqrMagnitude;
            bool erase = brushSelectionErasing;
            if (gpuSelectionDeferred) MaterializeGpuSelection(true); // By Claude (0.48.1): never write into Undo's "before" array
            byte[] mask = owner.ColorSelectionMask;
            gpuSelectionCpuEdits = true; // By Claude (0.48.0): the GPU copy no longer matches after this stroke
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    int pixel = y * w + x;
                    if ((mask[pixel] != 0) != erase) continue;
                    Vector2 p = new Vector2((x + .5f) / rx, (y + .5f) / ry);
                    float t = length > 0 ? Mathf.Clamp01(Vector2.Dot(p - an, d) / length) : 0;
                    if ((p - an - d * t).sqrMagnitude > 1) continue;
                    owner.MarkColorSelection(pixel, !erase);
                }
            colorDisplayDirty = true;
        }

        // By Claude (0.43.18): selected faces always limit painting and Fill.
        // This replaces the old "Paint only selected faces" checkbox.
        private bool restrict { get { return surface != null && surface.SelectedFaces.Count > 0; } }
        private void SyncFaceRestriction()
        {
            // Tick also syncs the focused surface during queued painting. Keep
            // its group restriction until the multi-mesh operation finishes.
            if (surface != null && !(multiHistory != null && multiHistory.IsOpen && PaintAcrossCheckedMeshes))
                surface.Restrict = restrict;
        }

        private bool AnySelectionLimitsPainting
        {
            get
            {
                if (restrict || (document != null && document.HasColorRestriction)) return true;
                // By Claude (0.50.113): across meshes, a selection on any checked mesh lights Select area too.
                return PaintAcrossCheckedMeshes && HasCheckedPaintSelection();
            }
        }
        private GUIContent SelectAreaToolContent()
        {
            bool limited = AnySelectionLimitsPainting;
            return new GUIContent((limited ? "✓  " : "") + "Select area   S", "Limit painting and filling by brushing an area, selecting faces or UV islands, or selecting by color." +
                (limited ? " ✓ means a selection is limiting painting right now." : " Nothing is selected now, so painting can reach the whole texture."));
        }

        private void DrawBrushSelectionModes(UiTheme theme, bool multi)
        {
            int next = GUILayout.Toolbar(brushSelectionDragMode ? 2 : brushSelectionEraseMode ? 1 : 0, BrushSelectionModes);
            if (!brushSelecting && !gesture && !canvasStroke && !Busy)
            {
                brushSelectionEraseMode = next == 1;
                brushSelectionDragMode = next == 2;
            }
            bool xray = GUILayout.Toggle(brushSelectionXRay, new GUIContent("X-ray: select through the mesh",
                "In 3D, the brush and drag box reach every checked surface under the pointer, including the far side. In 2D, selection works directly on the texture."));
            if (!brushSelecting && !gesture && !canvasStroke && !Busy) brushSelectionXRay = xray;
            string hint = brushSelectionDragMode
                ? (multi ? "Drag a box over the checked meshes, or over the texture shown in 2D." : "Drag a box over the mesh, or over the texture in 2D.") + " A new box replaces the pixel selection. Ctrl adds. Shift removes."
                : multi ? "The brush marks every checked mesh under it, each in its own texture. Hold Shift to switch between painting and erasing."
                : "Paint an area with hard edges. Painting and Fill stay inside it. Hold Shift to switch between painting and erasing.";
            GUILayout.Label(hint, theme.MeshDetail);
        }

        private void DrawBrushSelectionControls(UiTheme theme)
        {
            DrawBrushSelectionModes(theme, false);
            bool any = document != null && document.ColorSelectionMask != null;
            GUILayout.Label((any ? BrushSelectionCountShown() : 0).ToString("N0") + " texture pixels selected", theme.MeshDetail); // By Claude (0.48.1): live count from the GPU
            if (any && document.SelectionByColor)
                GUILayout.Label("This area is shared with Select by color, so erasing here also removes color-selected pixels.", theme.MeshDetail);
            DrawSelectionActionRow(theme, false); // By Claude (0.50.115): the same row in every selection method
            DrawSelectionDisplayOptions(theme);
        }
    }
}
