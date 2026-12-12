using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.238): the Path tool in the 2D view (user request: "all the path tool features
    // that work in 3D should work in 2D too"). There is only ever one path: starting one in the 2D
    // view replaces a path on the model and the other way round (one Clear path button; Ctrl+Z
    // brings the old path back). A 2D path lies on the texture (0-1 UV), so it follows any texture
    // of the material shown in 2D and is cleared when another mesh or material is shown. Points,
    // diamonds, closing, Shift+click, Backspace, Undo/Redo, Smooth corners and the path colors work
    // as on the model. Stroke path paints the texture shown in 2D like a 2D brush stroke (2D brush
    // size, face and color selections, 2D mirror, linked overtex1); Make selection selects the texture
    // pixels inside the path.
    internal sealed partial class TexturePaintingPanel
    {
        private bool pathDragOnCanvas;
        private Renderer flatPathRenderer;
        private int flatPathSlot = -1;
        private Material flatPathMaterial;
        private Rect lastCanvasImage;               // the texture's rectangle in the 2D view, as last drawn
        // By Claude (0.50.239): handles are picked within this many screen pixels in the 2D view, nearest first.
        private const float FlatPathPickRadius = 14f;
        // By Claude (0.50.239): user video "2D path test": Stroke path painted the whole texture. The 2D view
        // also runs during Unity's layout pass, where its rectangle is a 1-pixel placeholder, and the brush
        // size (screen pixels / image height) took that. Only a drawn or clicked view counts now.
        private void NoteCanvasImage(Rect image, Event e)
        {
            if (e.type != EventType.Repaint && e.type != EventType.MouseDown) return;
            if (image.width >= 16f && image.height >= 16f) lastCanvasImage = image;
        }
        private readonly List<Vector3> flatPathLine = new List<Vector3>();

        private bool FlatPathOwnedHere
        {
            get { return target && target == flatPathRenderer && slot == flatPathSlot && LookupOriginalMaskMaterial(target, slot) == flatPathMaterial; }
        }

        private void NoteFlatPathOwner()
        {
            flatPathRenderer = target; flatPathSlot = slot; flatPathMaterial = LookupOriginalMaskMaterial(target, slot);
        }

        // From ValidatePath for a 2D path.
        private bool ValidateFlatPath()
        {
            if (document == null || !target || FlatPathOwnedHere) return true; // between targets: decided once one is shown
            paintPath.Clear(); pathDragOnCanvas = false; EndPathDrag(); ClearPathHistory();
            Message("The 2D path was cleared because another mesh or material is shown in 2D now.");
            return false;
        }

        private static Vector2 FlatPathGui(Vector2 uv, Rect image)
        {
            return new Vector2(image.x + uv.x * image.width, image.yMax - uv.y * image.height);
        }

        private static Vector2 FlatPathGui(Vector3 canvasPoint, float aspect, Rect image)
        {
            return FlatPathGui(new Vector2(canvasPoint.x / aspect, canvasPoint.y), image);
        }

        // Nearest point (kind 1) or diamond (kind 2) within reach of the pointer. By Claude (0.50.239): the
        // nearest handle wins, so a diamond close to a point (a short line, or zoomed out) can be grabbed too.
        private int FlatPathHandleAt(Rect image, Vector2 mouse, out int index)
        {
            index = -1;
            if (!paintPath.Flat) return 0;
            var points = new List<Vector2>(paintPath.Points.Count);
            foreach (var point in paintPath.Points) points.Add(FlatPathGui(point.Uv, image));
            var diamonds = new List<Vector2>(paintPath.SegmentCount);
            for (int i = 0; i < paintPath.SegmentCount; i++) { Vector3 h = paintPath.Handle(i); diamonds.Add(FlatPathGui(new Vector2(h.x, h.y), image)); }
            return FlatPathMath.Nearest(points, diamonds, mouse, FlatPathPickRadius, out index);
        }

        // From HandleCanvasInput while the Path tool is chosen.
        private void HandleCanvasPathInput(Rect viewport, Rect image, Event e, int control)
        {
            NoteCanvasImage(image, e); // By Claude (0.50.239)
            if (pathDragKind != 0 && pathDragOnCanvas)
            {
                bool drag = e.rawType == EventType.MouseDrag && e.button == 0;
                bool release = (e.rawType == EventType.MouseUp && e.button == 0) ||
                    (e.type == EventType.Repaint && !Input.GetMouseButton(0)) || !enabled || !CanEditTarget;
                if (drag && !release)
                {
                    if (!pathDragMoved && (e.mousePosition - pathDragStart).sqrMagnitude > 9f) pathDragMoved = true;
                    if (pathDragMoved) DragFlatPath(image, e.mousePosition);
                    e.Use();
                }
                else if (release)
                {
                    pathDragOnCanvas = false; EndPathDrag();
                    if (e.type == EventType.MouseUp) e.Use();
                }
                return;
            }
            if (!GUI.enabled || !active || !enabled || !CanEditTarget || TargetHidden || makerFraming || picker.IsOpen || document == null ||
                e.type != EventType.MouseDown || e.button != 0 || e.alt || GUIUtility.hotControl != 0 || !viewport.Contains(e.mousePosition))
                return;
            if (Busy || gesture || finishStroke || multiHistory.IsOpen) { Message("Let the current stroke finish before changing the path."); e.Use(); return; }
            GUIUtility.keyboardControl = 0;
            ValidatePath();
            int index;
            int kind = FlatPathHandleAt(image, e.mousePosition, out index);
            if (kind != 0 && e.shift)
            {
                RecordPathEdit();
                if (kind == 1) paintPath.RemoveAt(index);
                else paintPath.Segments[index].Bends.Clear();
                e.Use(); return;
            }
            if (kind != 0)
            {
                pathDragRecorded = false;
                pathDragKind = kind; pathDragIndex = index; pathDragStart = e.mousePosition; pathDragMoved = false;
                pathDragOnCanvas = true;
                paintHotControl = control; GUIUtility.hotControl = control;
                e.Use(); return;
            }
            if (!image.Contains(e.mousePosition)) return;
            if (paintPath.Flat && paintPath.Closed) { Message("This path is closed. Use Clear path to start a new one, or drag its points and diamonds to change it."); e.Use(); return; }
            bool replacing = paintPath.Points.Count > 0 && !paintPath.Flat;
            RecordPathEdit();
            if (replacing) { paintPath.Clear(); Message("The path on the model was replaced by a new path in the 2D view. " + PaintUndoShortcut.Label + " brings it back."); }
            if (paintPath.Points.Count == 0) NoteFlatPathOwner();
            paintPath.Add(PaintPathPoint.FromUv(CanvasPreviewGeometry.ToUv(e.mousePosition, image)));
            e.Use();
        }

        private void DragFlatPath(Rect image, Vector2 mouse)
        {
            bool anchor = pathDragKind == 1;
            if (anchor ? pathDragIndex < 0 || pathDragIndex >= paintPath.Points.Count : pathDragIndex < 0 || pathDragIndex >= paintPath.SegmentCount) return;
            var moved = PaintPathPoint.FromUv(CanvasPreviewGeometry.ToUv(mouse, image));
            if (!pathDragRecorded) { RecordPathEdit(); pathDragRecorded = true; }
            // Points are replaced, never changed in place, so Undo states keep their copies.
            if (anchor) paintPath.Points[pathDragIndex] = moved;
            else
            {
                var bends = paintPath.Segments[pathDragIndex].Bends;
                if (bends.Count == 0) bends.Add(moved); else bends[0] = moved;
            }
        }

        private bool FlatPathPolyline(float aspect, float step, List<Vector3> output)
        {
            return FlatPathMath.Polyline(paintPath, aspect, step, pathSmooth, output);
        }

        // Drawn over the 2D view (Repaint), with the user's path colors.
        private void DrawFlatPathOverlay(Rect viewport, Rect image, Vector2 pointer)
        {
            NoteCanvasImage(image, Event.current); // By Claude (0.50.239)
            if (!paintPath.Flat || document == null || image.width <= 0 || image.height <= 0 || !ValidatePath()) return;
            Rect visible = Rect.MinMaxRect(Mathf.Max(viewport.xMin, image.xMin), Mathf.Max(viewport.yMin, image.yMin),
                Mathf.Min(viewport.xMax, image.xMax), Mathf.Min(viewport.yMax, image.yMax));
            if (visible.width <= 0 || visible.height <= 0) return;
            LoadPathColors();
            float aspect = (float)document.Width / document.Height;
            // About one line piece every 6 screen pixels.
            if (FlatPathPolyline(aspect, 6f / image.height, flatPathLine))
            {
                for (int pass = 0; pass < 2; pass++)
                    for (int i = 1; i < flatPathLine.Count; i++)
                    {
                        Vector2 a = FlatPathGui(flatPathLine[i - 1], aspect, image), b = FlatPathGui(flatPathLine[i], aspect, image);
                        if (!CanvasPreviewGeometry.ClipLine(visible, ref a, ref b)) continue;
                        RawLine(a, b, pass == 0 ? PathOutline : pathLineColor, pass == 0 ? 4f : 2f);
                    }
            }
            bool over = viewport.Contains(pointer) && !Busy;
            int hoverIndex = pathDragIndex, hoverKind = pathDragOnCanvas ? pathDragKind : 0;
            if (hoverKind == 0 && over) hoverKind = FlatPathHandleAt(image, pointer, out hoverIndex);
            // Where the next click would add a point.
            if (!paintPath.Closed && pathDragKind == 0 && hoverKind == 0 && over && image.Contains(pointer))
            {
                Vector2 a = FlatPathGui(paintPath.Points[paintPath.Points.Count - 1].Uv, image), b = pointer;
                if (CanvasPreviewGeometry.ClipLine(visible, ref a, ref b)) RawLine(a, b, pathLineColor, 1f);
            }
            for (int i = 0; i < paintPath.SegmentCount; i++)
            {
                Vector3 h = paintPath.Handle(i);
                bool hot = hoverKind == 2 && hoverIndex == i;
                DrawCanvasPathDot(visible, FlatPathGui(new Vector2(h.x, h.y), image), hot ? 13f : 10f, pathHandleColor, true); // By Claude (0.50.239): a little larger in 2D
            }
            for (int i = 0; i < paintPath.Points.Count; i++)
            {
                bool hot = hoverKind == 1 && hoverIndex == i;
                Color color = i == 0 && PathCanClose && hot ? PathCloseColor : pathPointColor;
                DrawCanvasPathDot(visible, FlatPathGui(paintPath.Points[i].Uv, image), hot ? 12f : i == 0 ? 11f : 9f, color, false);
            }
        }

        private static void DrawCanvasPathDot(Rect visible, Vector2 center, float size, Color color, bool diamond)
        {
            if (!visible.Contains(center)) return;
            Matrix4x4 old = GUI.matrix; Color oldColor = GUI.color;
            try
            {
                // By Claude (0.50.240): user video "Ui diamonds handle dont match visuals": in a scaled window (102%) Unity 5.6's
                // RotateAroundPivot put the diamond off the line (and off where it is grabbed). This rotate is scale-safe.
                if (diamond) PreviewGuiGeometry.Rotate(45f, center);
                GUI.color = PathOutline;
                GUI.DrawTexture(new Rect(center.x - size * .5f - 1.5f, center.y - size * .5f - 1.5f, size + 3f, size + 3f), Texture2D.whiteTexture);
                GUI.color = color;
                GUI.DrawTexture(new Rect(center.x - size * .5f, center.y - size * .5f, size, size), Texture2D.whiteTexture);
            }
            finally { GUI.matrix = old; GUI.color = oldColor; }
        }

        // Stroke path for a 2D path: one 2D stroke (one Undo step) on the texture shown in 2D.
        private void StrokeFlatPath()
        {
            if (Busy || gesture || finishStroke || multiHistory.IsOpen) { Message("Let the current stroke finish first."); return; }
            if (paintPath.Points.Count < 2) { Message("Add at least two points to the path first."); return; }
            if (!ValidatePath()) return;
            if (document == null || surface == null) { Message("Show the texture in the 2D view first."); return; }
            if (lastCanvasImage.height < 16f) { Message("Open the 2D view so the brush size can be read from it, then try again."); return; }
            bool repeating = pathStrokeTool == 0 && IsPathLayerBrush;
            if (repeating && !PathColorTarget) { Message("Choose a color texture to repeat this artwork."); return; }
            if (!repeating && (document.Active.Locked || !document.Active.Visible)) { Message("Choose an unlocked, visible painting layer."); return; }
            if (document.HasColorRestriction && document.ColorSelectionCount == 0) { Message("The color selection is empty. Choose a color or clear the color selection before painting."); return; }
            int saved = tool;
            tool = pathStrokeTool == 1 || pathStrokeTool == 5 ? pathStrokeTool : 0;
            try
            {
                Attempt(delegate
                {
                    if (NeedsCanvasSurfaceCapture(false)) CaptureSurface();
                    SyncFaceRestriction();
                    float aspect = (float)document.Width / document.Height;
                    if (canvasPage == null || canvasPageAspect != aspect) { canvasPage = TexturePaintSurface.CanvasPage(aspect); canvasPageAspect = aspect; }
                    bool linked = canvasPaintLimit != CanvasPaintLimit.Outside && !PaintAcrossCheckedMeshes && PrepareCompanion();
                    if (surface.Restrict && surface.MissingHairGlossUvs) throw new InvalidOperationException(MissingHairGlossUvsMessage);
                    var footprint = surface.Restrict ? primaryCanvasLayout.Get(surface, surface, aspect) : null;
                    if (surface.Restrict && footprint == null) throw new InvalidOperationException("This material has no selectable UV face area.");
                    var mesh = surface.Restrict ? footprint : canvasPage;
                    var companion = linked ? linkedCanvasLayout.Get(surface, companionSurface, aspect) : null;
                    if (surface.Restrict)
                    {
                        mesh.Restrict = true; mesh.SelectedFaces.UnionWith(surface.SelectedFaces);
                        if (companion != null) { companion.Restrict = true; companion.SelectedFaces.UnionWith(surface.SelectedFaces); }
                    }
                    // The brush size as the 2D brush ring shows it.
                    float size = radius / lastCanvasImage.height;
                    float spacing = brushShape != null ? size * 2f * (repeating ? pathRepeatSpacing : Mathf.Max(1.5f, imageSpacing)) :
                        Mathf.Max(size * brushSpacing, size * .02f);
                    spacing = Mathf.Max(spacing, .25f / document.Height);
                    var line = new List<Vector3>();
                    if (!FlatPathPolyline(aspect, Mathf.Min(spacing / 3f, 2f / document.Height), line) || line.Count < 2)
                    { Message("The path could not be placed on the texture."); return; }
                    var samples = FlatPathSamples(line, spacing, size);
                    if (samples.Count == 0) { Message("The path could not be placed on the texture."); return; }
                    if (repeating) EnsurePathRepeatLayers(true);
                    BeginCanvasPaintStroke(repeating ? "Repeat layer along path" : "Stroke path");
                    finishStroke = false;
                    jobs.Enqueue(CanvasDabs(samples, mesh, companion, paintColor, ChannelBits, tool == 4 || tool == 5 ? 1 : flow, opacity,
                        brushShape == null && Mathf.Abs(brushAspect - 1f) > .001f ? 0 : softness, StrokeErases, tool == 4, StrokeShape(),
                        UsesOriginalBrushColors, tool == 5 ? BlurRadius : 0).GetEnumerator());
                    finishStroke = true;
                });
            }
            finally { tool = saved; }
        }

        // Marks every 'spacing' along the polyline, turned along the path when asked.
        private List<PaintSample> FlatPathSamples(List<Vector3> line, float spacing, float size)
        {
            var samples = new List<PaintSample>();
            var points = new List<Vector3>();
            var angles = new List<float>();
            FlatPathMath.Marks(line, spacing, paintPath.Closed, points, angles);
            float radians = brushRotation * Mathf.Deg2Rad;
            Vector3 prior = points.Count > 0 ? points[0] : Vector3.zero;
            for (int i = 0; i < points.Count; i++)
            {
                Vector3 p = points[i];
                float angle = radians + (pathBrushFollows ? angles[i] : 0);
                Vector3 right = new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0), up = new Vector3(-right.y, right.x, 0);
                var sample = new PaintSample
                {
                    Hit = new TexturePaintSurface.Hit { Point = p, Normal = Vector3.forward }, Radius = size,
                    View = new Vector3(0, 0, 5), Right = right, Up = up, Delta = p - prior
                };
                if (document != null && document.Height > 0) ApplyThinBrush(ref sample, 1f / document.Height);
                samples.Add(sample);
                AppendImageMirrors(samples, sample);
                prior = p;
            }
            return samples;
        }

        // Make selection for a 2D path: the texture pixels inside it (and inside its 2D mirror images).
        private void MakeFlatPathSelection()
        {
            if (Busy || gesture || brushSelecting || selectingColors) { Message("Let the current work finish first."); return; }
            if (paintPath.Points.Count < 3) { Message("A selection needs at least three points."); return; }
            if (!ValidatePath()) return;
            if (document == null) { Message("Show the texture in the 2D view first."); return; }
            bool remove = pathSelectMode == 2;
            if (remove && document.ColorSelectionMask == null) { Message("There is no selected area to remove from yet."); return; }
            Attempt(delegate
            {
                var doc = document;
                if (doc.InStroke) throw new InvalidOperationException("Finish the current stroke first.");
                int width = doc.Width, height = doc.Height;
                EnsureWorkspaceGrowth(2L * width * height);
                float aspect = (float)width / height;
                var line = new List<Vector3>();
                if (!FlatPathPolyline(aspect, 1f / height, line) || line.Count < 3) { Message("The path could not be placed on the texture."); return; }
                // Pixel units: x and y are both texture heights in 2D-stroke units.
                var shape = new List<Vector2>(line.Count);
                foreach (var p in line) shape.Add(new Vector2(p.x * height, p.y * height));
                var inside = new byte[width * height];
                FlatPathMath.Fill(shape, inside, width, height);
                for (int mask = 1; mask < 4; mask++)
                {
                    if ((mask & 1) != 0 && !doc.MirrorX || (mask & 2) != 0 && !doc.MirrorY) continue;
                    var mirrored = new List<Vector2>(shape.Count);
                    foreach (var p in shape)
                        mirrored.Add(new Vector2((mask & 1) != 0 ? 2 * doc.MirrorU * width - p.x : p.x, (mask & 2) != 0 ? 2 * doc.MirrorV * height - p.y : p.y));
                    FlatPathMath.Fill(mirrored, inside, width, height);
                }
                byte[] old = doc.ColorSelectionMask, next = new byte[width * height];
                int count = 0;
                for (int i = 0; i < next.Length; i++)
                {
                    bool had = old != null && old[i] != 0, hit = inside[i] != 0;
                    bool on = pathSelectMode == 0 ? hit : pathSelectMode == 1 ? had || hit : had && !hit;
                    if (on) { next[i] = 255; count++; }
                }
                NotePaintForPathUndo();
                BeginSelectionRecord();
                bool byColor = doc.SelectionByColor;
                doc.SetColorSelection(count == 0 ? null : next);
                if (count != 0)
                {
                    doc.ColorSelectionEnabled = true;
                    doc.SelectionByBrush = true;
                    doc.SelectionByColor = pathSelectMode != 0 && byColor;
                }
                FlushSelectionRecord();
                AfterSelectionHistory();
                Message(count == 0 ? "Nothing is selected now. " + PaintUndoShortcut.Label + " undoes it." :
                    (pathSelectMode == 0 ? "Selected the area inside the 2D path. " : pathSelectMode == 1 ? "Added the area inside the 2D path. " : "Removed the area inside the 2D path. ") +
                    PaintUndoShortcut.Label + " undoes it.");
            });
        }
    }

    // By Claude (0.50.238): the 2D path's maths, kept free of panel state so it can be checked outside the game.
    internal static class FlatPathMath
    {
        // By Claude (0.50.239): the nearest point (kind 1) or diamond (kind 2) within 'radius' pixels; a
        // point wins only when it is at least as near as the nearest diamond.
        internal static int Nearest(List<Vector2> points, List<Vector2> diamonds, Vector2 mouse, float radius, out int index)
        {
            index = -1; int kind = 0; float best = radius * radius;
            for (int i = 0; i < points.Count; i++)
            {
                float d = (points[i] - mouse).sqrMagnitude;
                if (d <= best) { best = d; index = i; kind = 1; }
            }
            for (int i = 0; i < diamonds.Count; i++)
            {
                float d = (diamonds[i] - mouse).sqrMagnitude;
                if (d < best) { best = d; index = i; kind = 2; }
            }
            return kind;
        }

        // The 2D path as a polyline in 2D-stroke units (x = u * width / height, y = v), no two
        // neighbours more than 'step' apart. A closed path ends on its first point again.
        internal static bool Polyline(PaintPath path, float aspect, float step, bool smooth, List<Vector3> output)
        {
            output.Clear();
            if (path == null || !path.Flat || path.Points.Count == 0) return false;
            int segments = path.SegmentCount;
            var anchors = new List<Vector3>(path.Points.Count);
            var bends = new List<List<Vector3>>(path.Points.Count);
            for (int i = 0; i < path.Points.Count; i++)
            {
                Vector2 uv = path.Points[i].Uv;
                anchors.Add(new Vector3(uv.x * aspect, uv.y, 0));
                var list = new List<Vector3>();
                if (i < segments)
                    foreach (var bend in path.Segments[i].Bends) list.Add(new Vector3(bend.Uv.x * aspect, bend.Uv.y, 0));
                bends.Add(list);
            }
            step = Mathf.Max(step, 1e-5f);
            var rough = new List<Vector3>();
            PaintPathCurve.Flatten(anchors, bends, path.Closed, smooth,
                delegate (Vector3 a, Vector3 b) { return Mathf.Clamp(Mathf.CeilToInt((b - a).magnitude / step), 1, 512); }, rough);
            PaintPathCurve.Densify(rough, step, output);
            return output.Count > 0;
        }

        // Places every 'spacing' along the polyline, with the direction (radians) of the line there.
        // A closed path does not end on its first place again; an open one also marks its end.
        internal static void Marks(List<Vector3> line, float spacing, bool closed, List<Vector3> points, List<float> angles)
        {
            points.Clear(); angles.Clear();
            if (line.Count < 2 || !(spacing > 0)) return;
            float total = 0;
            for (int i = 1; i < line.Count; i++) total += (line[i] - line[i - 1]).magnitude;
            if (total <= 0) return;
            var places = new List<float>();
            int count = Mathf.Min(65536, Mathf.FloorToInt(total / spacing));
            for (int k = 0; k <= count; k++) places.Add(k * spacing);
            if (closed && places.Count > 1 && total - places[places.Count - 1] < spacing * .5f) places.RemoveAt(places.Count - 1);
            if (!closed && total - places[places.Count - 1] > spacing * .25f) places.Add(total);
            int segment = 1;
            float before = 0, length = (line[1] - line[0]).magnitude;
            foreach (float at in places)
            {
                while (segment < line.Count - 1 && at > before + length) { before += length; segment++; length = (line[segment] - line[segment - 1]).magnitude; }
                Vector3 a = line[segment - 1], b = line[segment];
                float t = length > 0 ? Mathf.Clamp01((at - before) / length) : 0;
                points.Add(Vector3.Lerp(a, b, t));
                angles.Add((b - a).sqrMagnitude > 0 ? Mathf.Atan2(b.y - a.y, b.x - a.x) : 0);
            }
        }

        // Even-odd fill of one closed polygon (texture pixels, y up from the bottom row) by pixel centres.
        internal static void Fill(List<Vector2> shape, byte[] inside, int width, int height)
        {
            int n = shape.Count;
            if (n < 3) return;
            float minY = float.MaxValue, maxY = float.MinValue;
            foreach (var p in shape) { minY = Mathf.Min(minY, p.y); maxY = Mathf.Max(maxY, p.y); }
            int first = Mathf.Max(0, Mathf.CeilToInt(minY - .5f)), last = Mathf.Min(height - 1, Mathf.FloorToInt(maxY - .5f));
            var crossings = new List<float>();
            for (int y = first; y <= last; y++)
            {
                float cy = y + .5f;
                crossings.Clear();
                for (int i = 0; i < n; i++)
                {
                    Vector2 a = shape[i], b = shape[(i + 1) % n];
                    if ((a.y <= cy) == (b.y <= cy)) continue;
                    crossings.Add(a.x + (cy - a.y) / (b.y - a.y) * (b.x - a.x));
                }
                crossings.Sort();
                int row = y * width;
                for (int k = 0; k + 1 < crossings.Count; k += 2)
                {
                    int x0 = Mathf.Max(0, Mathf.CeilToInt(crossings[k] - .5f)), x1 = Mathf.Min(width - 1, Mathf.FloorToInt(crossings[k + 1] - .5f));
                    for (int x = x0; x <= x1; x++) inside[row + x] = 255;
                }
            }
        }
    }
}
