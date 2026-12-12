using System;
using System.Collections.Generic;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.62): the Path tool (tool 6) on the model. Click points on the
    // garment to draw straight lines between them, drag the small diamond in the middle
    // of a line to bend it into a curve, then paint along the path with the current
    // brush (Stroke path) or select the area inside it (Make selection).
    internal sealed partial class TexturePaintingPanel
    {
        private const int PathTool = 6;
        private readonly PaintPath paintPath = new PaintPath();
        private int pathStrokeTool;          // 0 Paint, 1 Eraser, 5 Blur
        private bool pathSmooth;
        private int pathSelectMode;          // 0 replace, 1 add, 2 remove
        private int pathDragKind;            // 0 none, 1 point, 2 bend handle
        private int pathDragIndex;
        private Vector2 pathDragStart;
        private bool pathDragMoved;
        // By Claude (0.43.64): the path's display colors are chosen by the user (kept between sessions).
        private const string PathLineColorId = "texture-paint-path-line", PathPointColorId = "texture-paint-path-points", PathHandleColorId = "texture-paint-path-diamonds";
        private static readonly Color DefaultPathLineColor = new Color(1f, .62f, .18f, 1f), DefaultPathPointColor = Color.white, DefaultPathHandleColor = new Color(.25f, .9f, 1f, 1f);
        private Color pathLineColor = DefaultPathLineColor, pathPointColor = DefaultPathPointColor, pathHandleColor = DefaultPathHandleColor;
        private bool pathColorsLoaded;
        private void LoadPathColors()
        {
            if (pathColorsLoaded) return;
            pathColorsLoaded = true;
            pathLineColor = ColorPreferences.Get(PathLineColorId, DefaultPathLineColor);
            pathPointColor = ColorPreferences.Get(PathPointColorId, DefaultPathPointColor);
            pathHandleColor = ColorPreferences.Get(PathHandleColorId, DefaultPathHandleColor);
        }
        private static readonly Color PathCloseColor = new Color(.3f, .95f, .45f, 1f);
        private static readonly Color PathOutline = new Color(.03f, .04f, .06f, 1f);

        private bool PathToolAvailable { get { return !IsNormalTarget; } }

        // Points that no longer sit on a painted mesh (another garment, a changed
        // checklist) end the path.
        private bool ValidatePath()
        {
            if (paintPath.Points.Count == 0) return true;
            if (paintPath.Flat) return ValidateFlatPath(); // By Claude (0.50.238)
            var all = new List<PaintPathPoint>(paintPath.Points);
            foreach (var segment in paintPath.Segments) all.AddRange(segment.Bends); // By Claude (0.43.65): diamonds are surface points too
            foreach (var point in all)
            {
                bool owned = point.Valid;
                if (owned)
                {
                    if (!PaintAcrossCheckedMeshes) owned = point.Surface == surface;
                    else
                    {
                        owned = false;
                        foreach (var t in multiTargets) if (t.Surface == point.Surface) { owned = true; break; }
                    }
                }
                if (!owned) { paintPath.Clear(); EndPathDrag(); ClearPathHistory(); Message("The path was cleared because its mesh is no longer being painted."); return false; }
            }
            return true;
        }

        private static Vector2 GuiPoint(Camera camera, Vector3 world, out bool front)
        {
            Vector3 s = camera.WorldToScreenPoint(world);
            front = s.z > 0;
            return new Vector2(s.x, Screen.height - s.y);
        }

        private const float PathPickRadiusSquared = 10f * 10f;

        private bool TryVisiblePathHandle(Camera camera, PaintPathPoint marker, out Vector2 position, Vector2? pointer = null)
        {
            position = Vector2.zero;
            if (marker == null || marker.Flat || !marker.Valid || marker.Surface.Surface == null) return false;
            Vector3 world = marker.World;
            Vector3 screen = camera.WorldToScreenPoint(world);
            position = new Vector2(screen.x, Screen.height - screen.y);
            if (screen.z < camera.nearClipPlane || screen.z > camera.farClipPlane ||
                !camera.pixelRect.Contains(new Vector2(screen.x, screen.y)) ||
                (pointer.HasValue && (position - pointer.Value).sqrMagnitude >= PathPickRadiusSquared)) return false;
            var cutout = marker.Surface.Surface.Cutout;
            if (cutout != null && !cutout.IsVisible(marker.A, marker.B, marker.C, marker.Bary.y, marker.Bary.z)) return false;

            // End just before the point's own face. Starting at the near plane also
            // gives each handle its correct ray with an orthographic camera.
            Ray ray = camera.ScreenPointToRay(screen);
            float distance = Vector3.Dot(world - ray.origin, ray.direction);
            // By Claude (0.50.241): user video "flickering and can end up disappearing points in 3D". Seen almost
            // edge-on (the side of a curved garment), the ray to a handle grazes its own face and the neighbouring
            // ones, and rounding made one of them count as in front, so the handle blinked as the camera moved and
            // could stay hidden. Anything closer to the handle than half the size of its face now counts as touching it.
            float limit = distance - Mathf.Max(Mathf.Max(.000015f, distance * .000001f), PaintPathCurve.HandleAllowance(
                marker.Surface.Positions[marker.A], marker.Surface.Positions[marker.B], marker.Surface.Positions[marker.C], distance));
            BrushSurface.Hit obstruction;
            if (PaintAcrossCheckedMeshes)
            {
                CollectMultiBlockers(camera);
                bool ownerVisible = false;
                foreach (var member in multiViewTargets)
                {
                    if (!member.Visible || member.Surface.Surface == null) continue;
                    if (member.Surface == marker.Surface) ownerVisible = true;
                    if (member.Surface.Surface.Raycast(ray, limit, out obstruction)) return false;
                }
                return ownerVisible && FindUnselectedBlocker(ray, limit, true) == null;
            }
            if (marker.Surface != surface || !target || !target.enabled ||
                !target.gameObject.activeInHierarchy || (camera.cullingMask & (1 << target.gameObject.layer)) == 0 ||
                !PaintSurfaceVisibility.DrawsPaintSurface(target.shadowCastingMode, null) ||
                surface.Surface.Raycast(ray, limit, out obstruction)) return false;
            CollectSingleBlockers(camera, true);
            return !BehindOtherMesh(ray, limit, true);
        }

        // Nearest visible point (kind 1) or bend handle (kind 2) within reach of the pointer.
        private int PathHandleAt(Camera camera, Vector2 mouse, out int index)
        {
            index = -1; int kind = 0; float best = PathPickRadiusSquared;
            if (paintPath.Flat) return 0; // By Claude (0.50.238): a 2D path's handles are in the 2D view
            for (int i = 0; i < paintPath.Points.Count; i++)
            {
                Vector2 p;
                if (!TryVisiblePathHandle(camera, paintPath.Points[i], out p, mouse)) continue;
                float d = (p - mouse).sqrMagnitude;
                if (d < best) { best = d; index = i; kind = 1; }
            }
            if (kind == 1) return kind;
            PreviewSurfacePath();
            for (int i = 0; i < paintPath.SegmentCount; i++)
            {
                PaintPathPoint diamond; Vector2 p;
                if (!TryPathDiamondPoint(i, out diamond) || !TryVisiblePathHandle(camera, diamond, out p, mouse)) continue;
                float d = (p - mouse).sqrMagnitude;
                if (d < best) { best = d; index = i; kind = 2; }
            }
            return kind;
        }

        private bool PathCanClose
        {
            get { return !paintPath.Closed && paintPath.Points.Count >= 3 && (paintPath.Flat ||
                CanExtendPathTo(paintPath.Points[0].Surface, AnchorDab(paintPath.Points[0]).Hit)); }
        }

        // From HandleInput while the Path tool is active over the model.
        private void HandlePathInput(Event e, Camera camera, int control)
        {
            ValidatePath();
            if (e.type == EventType.MouseDown && e.button == 0)
            {
                if (Busy || multiHistory.IsOpen) { Message("Let the current stroke finish before changing the path."); e.Use(); return; }
                if (!PaintAcrossCheckedMeshes && surface == null) { e.Use(); return; }
                int index; int kind = PathHandleAt(camera, e.mousePosition, out index);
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
                    paintHotControl = control; GUIUtility.hotControl = control;
                    e.Use(); return;
                }
                bool replacing = paintPath.Flat; // By Claude (0.50.238): a click on the model replaces a path drawn in the 2D view
                if (paintPath.Closed && !replacing) { Message("This path is closed. Use Clear path to start a new one, or drag its points and diamonds to change it."); e.Use(); return; }
                // The model's current pose, as when a paint stroke starts.
                if (!PaintAcrossCheckedMeshes) { bool captured = false; Attempt(delegate { CaptureSurface(); captured = true; }); if (!captured) { e.Use(); return; } }
                TexturePaintSurface.Hit hit;
                if (!PickVisibleSelectionPoint(camera, e.mousePosition, out hit)) { e.Use(); return; }
                var owner = PaintAcrossCheckedMeshes ? multiHitSurface : surface;
                if (!replacing && !CanExtendPathTo(owner, hit))
                {
                    Message("Place the next point on the same local surface. Add intermediate points to follow it around a corner.");
                    e.Use(); return;
                }
                var point = PaintPathPoint.FromHit(owner, hit);
                if (point != null)
                {
                    RecordPathEdit();
                    if (replacing) { paintPath.Clear(); Message("The path in the 2D view was replaced by a new path on the model. " + PaintUndoShortcut.Label + " brings it back."); }
                    paintPath.Add(point);
                }
                e.Use(); return;
            }
            if (e.type == EventType.MouseDrag && e.button == 0 && pathDragKind != 0)
            {
                if (!pathDragMoved && (e.mousePosition - pathDragStart).sqrMagnitude > 9f) pathDragMoved = true;
                if (pathDragMoved) DragPath(camera, e.mousePosition);
                e.Use();
            }
        }

        private bool pathDragRecorded;

        private void DragPath(Camera camera, Vector2 mouse)
        {
            bool anchor = pathDragKind == 1;
            PaintPathPoint old;
            if (anchor) old = paintPath.Points[pathDragIndex];
            else
            {
                PreviewSurfacePath();
                if (!TryPathDiamondPoint(pathDragIndex, out old)) return;
            }
            TexturePaintSurface.Hit hit;
            if (!PickVisibleSelectionPoint(camera, mouse, out hit)) return;
            var owner = PaintAcrossCheckedMeshes ? multiHitSurface : surface;
            if (owner == old.Surface)
            {
                if (!PathFaceReachable(old, hit)) return;
            }
            else if (!PaintAcrossCheckedMeshes || !PrepareMultiWrapGeometry().PathFacesMeet(
                old.Surface, AnchorDab(old).Hit, owner, hit, pathInputPatch)) return;
            var moved = PaintPathPoint.FromHit(owner, hit);
            if (moved == null || (moved.World - old.World).sqrMagnitude < 1e-14f) return;
            if (!pathDragRecorded) { RecordPathEdit(); pathDragRecorded = true; }
            if (anchor) paintPath.Points[pathDragIndex] = moved;
            else
            {
                var bends = paintPath.Segments[pathDragIndex].Bends;
                if (bends.Count == 0) bends.Add(moved); else bends[0] = moved;
            }
        }

        // Mouse released (anywhere) or input taken away.
        private void EndPathDrag()
        {
            if (pathDragKind == 1 && !pathDragMoved && pathDragIndex == 0 && PathCanClose) { RecordPathEdit(); paintPath.Closed = true; }
            pathDragKind = 0;
            if (paintHotControl != 0 && GUIUtility.hotControl == paintHotControl) GUIUtility.hotControl = 0;
            paintHotControl = 0;
        }

        // By Claude (0.43.65): Undo/Redo for path changes (points, diamonds, closing,
        // deleting, Clear path). Each paint stroke or selection made after some path changes
        // is a barrier: Ctrl+Z undoes that stroke first (the normal Undo), then the path
        // changes made before it.
        private readonly List<PaintPath.State> pathUndo = new List<PaintPath.State>(), pathRedo = new List<PaintPath.State>();
        private readonly List<int> pathBarriers = new List<int>();
        private bool lastUndoWasPath;
        private const int PathUndoLimit = 200;

        private void RecordPathEdit()
        {
            pathUndo.Add(paintPath.Save());
            pathRedo.Clear(); lastUndoWasPath = false;
            if (pathUndo.Count > PathUndoLimit)
            {
                pathUndo.RemoveAt(0);
                for (int i = 0; i < pathBarriers.Count; i++) pathBarriers[i] = Math.Max(0, pathBarriers[i] - 1);
            }
        }

        private void ClearPathHistory() { pathUndo.Clear(); pathRedo.Clear(); pathBarriers.Clear(); lastUndoWasPath = false; }

        // Called when a paint stroke, fill or selection starts.
        private void NotePaintForPathUndo() { pathBarriers.Add(pathUndo.Count); lastUndoWasPath = false; }

        private bool PathUndoReady { get { return tool == PathTool && pathDragKind == 0 && pathUndo.Count > (pathBarriers.Count > 0 ? pathBarriers[pathBarriers.Count - 1] : 0); } }
        private bool PathRedoReady { get { return tool == PathTool && pathDragKind == 0 && lastUndoWasPath && pathRedo.Count > 0; } }

        private void UndoPathEdit()
        {
            pathRedo.Add(paintPath.Save());
            paintPath.Restore(pathUndo[pathUndo.Count - 1]); pathUndo.RemoveAt(pathUndo.Count - 1);
            lastUndoWasPath = true;
            ValidatePath();
        }

        private void RedoPathEdit()
        {
            pathUndo.Add(paintPath.Save());
            paintPath.Restore(pathRedo[pathRedo.Count - 1]); pathRedo.RemoveAt(pathRedo.Count - 1);
            lastUndoWasPath = true;
            ValidatePath();
        }

        // The normal Undo/Redo ran: the newest barrier goes with the undone stroke, and
        // comes back with a redone one.
        private void AfterPaintUndo() { if (pathBarriers.Count > 0) pathBarriers.RemoveAt(pathBarriers.Count - 1); lastUndoWasPath = false; }
        private void AfterPaintRedo() { pathBarriers.Add(pathUndo.Count); lastUndoWasPath = false; }

        private void RemoveLastPathPoint()
        {
            if (paintPath.Points.Count == 0) return;
            RecordPathEdit();
            if (paintPath.Closed) { paintPath.Closed = false; return; }
            paintPath.RemoveAt(paintPath.Points.Count - 1);
        }

        // Drawn over the scene with the other brush outlines.
        private void DrawPathOverlay(Camera camera, Vector2 mouse, bool overModel)
        {
            if (paintPath.Points.Count == 0 || paintPath.Flat) return; // By Claude (0.50.238): a 2D path is drawn in the 2D view
            DrawSurfacePathLine(camera); // By Claude (0.43.63): the path as it lies on the mesh
            if (paintPath.Points.Count == 0) return;
            int hoverIndex = pathDragIndex, hoverKind = pathDragKind;
            if (hoverKind == 0) hoverKind = overModel ? PathHandleAt(camera, mouse, out hoverIndex) : 0;
            // Where the next click would add a point.
            if (!paintPath.Closed && pathDragKind == 0 && hoverKind == 0 && overModel && hasHover &&
                CanExtendPathTo(PaintAcrossCheckedMeshes ? multiHitSurface : surface, hover))
            {
                Vector2 last;
                if (TryVisiblePathHandle(camera, paintPath.Points[paintPath.Points.Count - 1], out last))
                    Line(last, mouse, pathLineColor, 1);
            }
            for (int i = 0; i < paintPath.SegmentCount; i++)
            {
                PaintPathPoint diamond; Vector2 p;
                if (!TryPathDiamondPoint(i, out diamond) || !TryVisiblePathHandle(camera, diamond, out p)) continue;
                bool hot = hoverKind == 2 && hoverIndex == i;
                DrawPathDot(p, hot ? 11f : 8f, pathHandleColor, true);
            }
            for (int i = 0; i < paintPath.Points.Count; i++)
            {
                Vector2 p;
                if (!TryVisiblePathHandle(camera, paintPath.Points[i], out p)) continue;
                bool hot = hoverKind == 1 && hoverIndex == i;
                Color color = i == 0 && PathCanClose && hot ? PathCloseColor : pathPointColor;
                DrawPathDot(p, hot ? 12f : i == 0 ? 11f : 9f, color, false); // the first point is drawn a little larger
            }
        }

        private void DrawPathDot(Vector2 center, float size, Color color, bool diamond)
        {
            if (inputWindow.Contains(center) || ToolbarContains(center) || checklistBounds.Contains(center)) return;
            Matrix4x4 old = GUI.matrix; Color oldColor = GUI.color;
            try
            {
                if (diamond) GUIUtility.RotateAroundPivot(45f, center);
                GUI.color = PathOutline;
                GUI.DrawTexture(new Rect(center.x - size * .5f - 1.5f, center.y - size * .5f - 1.5f, size + 3f, size + 3f), Texture2D.whiteTexture);
                GUI.color = color;
                GUI.DrawTexture(new Rect(center.x - size * .5f, center.y - size * .5f, size, size), Texture2D.whiteTexture);
            }
            finally { GUI.matrix = old; GUI.color = oldColor; }
        }

        // Paint, erase or blur along the path with the current brush, as one stroke (one Undo step).
        private void StrokePath()
        {
            if (paintPath.Flat) { StrokeFlatPath(); return; } // By Claude (0.50.238)
            Camera camera = Camera.main; if (!camera) return;
            if (Busy || gesture || multiHistory.IsOpen) { Message("Let the current stroke finish first."); return; }
            if (paintPath.Points.Count < 2) { Message("Add at least two points to the path first."); return; }
            bool repeating = pathStrokeTool == 0 && IsPathLayerBrush;
            if (repeating && !PathColorTarget) { Message("Choose a color texture to repeat this artwork."); return; }
            if (!PaintAcrossCheckedMeshes)
            {
                if (TiledPaintTarget) { Message("This texture repeats across the model, so painting on the model is turned off. Paint it in the 2D view."); return; }
                if (document.HasColorRestriction && document.ColorSelectionCount == 0) { Message("The color selection is empty. Choose a color or clear the color selection before painting."); return; }
                if (!repeating && (document.Active.Locked || !document.Active.Visible)) { Message("Choose an unlocked, visible painting layer."); return; }
                bool captured = false;
                Attempt(delegate { CaptureSurface(); captured = true; });
                if (!captured) return;
            }
            // By Claude (0.43.63): marks are placed on the path as it lies on the mesh, not
            // through the screen, so the view only sets the brush size and parts out of view
            // are painted too.
            int saved = tool;
            tool = pathStrokeTool == 1 || pathStrokeTool == 5 ? pathStrokeTool : 0;
            DrawMode savedGuide = drawMode;
            drawMode = DrawMode.Freehand; // A 3D path supplies its own guide, even after using Bucket.
            try
            {
                Attempt(delegate
                {
                    if (LiningTool && LiningPreferences.Enabled && PaintAcrossCheckedMeshes) CollectMultiBlockers(camera);
                    bool only = LiningTool && LiningPreferences.Only;
                    if (LiningTool && LiningPreferences.Enabled && !PrepareLining(PaintAcrossCheckedMeshes) && only) return;
                    float worldRadius = PathWorldRadius(camera);
                    float spacing = brushShape != null ? worldRadius * 2f * (repeating ? pathRepeatSpacing : Mathf.Max(1.5f, imageSpacing)) : Mathf.Max(worldRadius * brushSpacing, worldRadius * .02f);
                    var dabs = new List<PathDab>();
                    if (!BuildSurfacePath(Mathf.Min(spacing / 3f, PathPreviewStep), dabs) || dabs.Count < 2) { Message("The path could not be placed on the mesh."); return; }
                    if (paintPath.Closed && dabs.Count > 2 && (dabs[dabs.Count - 1].Hit.Point - dabs[0].Hit.Point).sqrMagnitude < 1e-12f) dabs.RemoveAt(dabs.Count - 1); // a closed path ends on its first point
                    var samples = SurfacePathSamples(camera, dabs, worldRadius, spacing);
                    if (samples.Count == 0) { Message("The path could not be placed on the mesh."); return; }
                    bool linked = !PaintAcrossCheckedMeshes && PrepareCompanion();
                    if (repeating)
                    {
                        if (PaintAcrossCheckedMeshes)
                        {
                            if (!textureGeometryReady || mode != multiMode) throw new InvalidOperationException("Wait for the checked textures to be ready.");
                            AdoptCopiedMultiMaterials();
                            foreach (var item in multiTargets)
                                if (item.Visible && !MultiTargetCurrent(item)) throw new InvalidOperationException("A checked material changed. Refresh the painting targets.");
                        }
                        EnsurePathRepeatLayers();
                    }
                    string action = repeating ? "Repeat layer along path" : "Stroke path";
                    if (PaintAcrossCheckedMeshes) BeginMultiStroke(action);
                    else BeginModelPaintStroke(action);
                    if (only) ApplyLiningProtection(PaintAcrossCheckedMeshes);
                    finishStroke = false;
                    EnqueuePathSamples(samples, linked);
                    finishStroke = true;
                });
            }
            finally { tool = saved; drawMode = savedGuide; }
        }

        // Select (or add to / remove from the selection) what is seen inside the path.
        private void MakePathSelection()
        {
            if (paintPath.Flat) { MakeFlatPathSelection(); return; } // By Claude (0.50.238)
            Camera camera = Camera.main; if (!camera) return;
            if (Busy || gesture || brushSelecting) { Message("Let the current work finish first."); return; }
            if (paintPath.Points.Count < 3) { Message("A selection needs at least three points."); return; }
            if (surface == null || document == null) return;
            bool captured = false; Attempt(delegate { CaptureSurface(); if (PaintAcrossCheckedMeshes) CaptureMultiSurfaces(); captured = true; }); if (!captured) return;
            var polygon = new List<Vector2>();
            if (!PathScreenPolyline(camera, polygon) || polygon.Count < 3) { Message("Turn the view so the whole path is in front of the camera, then try again."); return; }
            if (!paintPath.Closed) polygon.Add(polygon[0]);
            if (polygon.Count > 1 && (polygon[polygon.Count - 1] - polygon[0]).sqrMagnitude < 1e-6f) polygon.RemoveAt(polygon.Count - 1);
            bool remove = pathSelectMode == 2;
            // By Claude (0.43.89): across the checked meshes too.
            if (PaintAcrossCheckedMeshes) { Attempt(delegate { MakeMultiPathSelection(camera, polygon, remove); }); return; }
            if (remove && document.ColorSelectionMask == null) { Message("There is no selected area to remove from yet."); return; }
            Attempt(delegate
            {
                bool savedErase = brushSelectionEraseMode;
                brushSelectionEraseMode = remove;
                bool started;
                try { started = BeginBrushSelection(false); }
                finally { brushSelectionEraseMode = savedErase; }
                if (!started) return;
                brushSelectionRejects = null;
                if (pathSelectMode == 0)
                {
                    document.SetColorSelection(new byte[document.Width * document.Height]);
                    document.SelectionByColor = false; document.SelectionByBrush = true;
                }
                var view = TexturePaintSurface.PathView.Of(camera);
                var owner = document;
                TexturePaintSurface.PathSelectionMirror mirror = null;
                if (showMirror && PaintRoot && WorkMeshVisible(target) && (camera.cullingMask & (1 << target.gameObject.layer)) != 0 &&
                    !surface.MissingHairGlossUvs)
                    mirror = new TexturePaintSurface.PathSelectionMirror(MirrorOrigin, MirrorNormal,
                        new[] { new TexturePaintSurface.PathSelectionReceiver(surface, owner) });
                jobs.Enqueue(PathSelectionJob(surface.SelectInsidePath(owner, view, polygon, remove, null, mirror)).GetEnumerator());
            });
        }

        private IEnumerable<int> PathSelectionJob(IEnumerable<int> work)
        {
            foreach (int step in work) { colorDisplayDirty = true; yield return step; }
            colorDisplayDirty = true;
        }

        // The settings of the brush Stroke path uses, drawn as for that tool.
        private void DrawPathBrushSettings(UiTheme theme)
        {
            int saved = tool;
            DrawMode savedGuide = drawMode;
            drawMode = DrawMode.Freehand;
            tool = pathStrokeTool == 1 || pathStrokeTool == 5 ? pathStrokeTool : 0;
            try
            {
                DrawPaintColorChoice(theme);
                DrawBrushSizeSlider(theme, "Brush size");
                DrawOpacitySlider(theme, tool == 5 ? "Blur strength" : "Stroke opacity");
                if (tool == 5) DrawBlurAmountSlider(theme); else DrawFlowSlider(theme, "Flow");
                DrawSoftnessSlider(theme, "Softness", false);
                DrawBrushSettings(theme, pathStrokeTool == 0 && IsPathLayerBrush);
                DrawWrapOptions(theme);
                if (!paintPath.Flat && LiningTool)
                {
                    DrawLiningChip(theme, ToolAccent(tool));
                    DrawLining(theme, false);
                }
                if (PaintAcrossCheckedMeshes) { DrawMultiContactOptions(theme); DrawGpuOptions(theme); DrawMultiStatus(theme); }
                else { DrawColorSelectionRestriction(theme); DrawMultiContactOptions(theme); DrawGpuOptions(theme); }
            }
            finally { drawMode = savedGuide; if (tool == (pathStrokeTool == 1 || pathStrokeTool == 5 ? pathStrokeTool : 0)) tool = saved; }
        }

        private void DrawPathToolButton(UiTheme theme)
        {
            if (!PathToolAvailable) { if (tool == PathTool) tool = 0; return; }
            bool on = GUILayout.Toggle(tool == PathTool, new GUIContent("Path tool   Z",
                "Click points on the model or in the 2D view to draw straight lines between them, and drag the small diamond in the middle of a line to bend it into a curve. Then paint along the path or select the area inside it. There is one path at a time: starting one in the other place replaces it."), GUI.skin.button);
            if (on && tool != PathTool) tool = PathTool;
            else if (!on && tool == PathTool) tool = 0;
        }

        private void DrawPathPanel(UiTheme theme)
        {
            string state = paintPath.Points.Count == 0 ? "No points yet" : paintPath.Points.Count + (paintPath.Points.Count == 1 ? " point" : " points") + (paintPath.Closed ? " · closed" : " · open") + (paintPath.Flat ? " · in the 2D view" : " · on the model"); // By Claude (0.50.238)
            GUILayout.Label("Path: " + state, theme.MeshDetail);
            if (scrollToPathSettings && Event.current.type == EventType.Repaint)
            { GUI.ScrollTo(GUILayoutUtility.GetLastRect()); scrollToPathSettings = false; }
            GUILayout.Label("Click the model or the 2D view to add points (one path at a time: starting in the other place replaces it, and " + PaintUndoShortcut.Label + " brings the old one back). On the model the line shows the path on the fabric (dim where it runs around the far side); in the 2D view it lies on the texture, follows any texture of this material, and paints only the texture shown in 2D. Drag a point or a diamond along the model to move it or bend its line. Click the first point to close the path. Shift+click a point to delete it, or a diamond to straighten its line. Backspace removes the last point. " + PaintUndoShortcut.Label + " / Ctrl+Y undo and redo path changes (after a Stroke path, " + PaintUndoShortcut.Label + " first undoes the stroke).", theme.MeshDetail);
            int[] ids = { 0, 1, 5 };
            int chosen = Math.Max(0, Array.IndexOf(ids, pathStrokeTool));
            chosen = GUILayout.Toolbar(chosen, new[] {
                new GUIContent("Stroke with Paint", "Stroke path paints along the path with the current brush, color, size, opacity, flow and softness."),
                new GUIContent("Stroke with Eraser", "Stroke path erases along the path with the current brush size and softness. The base texture is protected."),
                new GUIContent("Stroke with Blur", "Stroke path softens existing paint along the path, using Blur strength and Blur amount.") });
            pathStrokeTool = ids[chosen];
            if (pathStrokeTool == 0)
            {
                bool wasEnabled = GUI.enabled;
                GUI.enabled = wasEnabled && CanUseLayerPathStamp;
                if (GUILayout.Button(new GUIContent("Use active layer as path stamp", "Capture this layer's artwork and transparency. Repeats go on a separate layer on each visible target."), theme.WrappedButton))
                    Attempt(UseLayerPathStamp);
                GUI.enabled = wasEnabled;
                if (IsPathLayerBrush) GUILayout.Label("Repeating “" + brushShapeName + "” on a separate layer.", theme.MeshDetail);
            }
            pathSmooth = GUILayout.Toggle(pathSmooth, new GUIContent("Smooth corners",
                "Round every corner: the path becomes one flowing curve through all of its points and diamonds. Turn off for sharp corners at the points."));
            pathBrushFollows = GUILayout.Toggle(pathBrushFollows, new GUIContent("Turn brush along the path",
                "Image brushes and stretched brushes turn to follow the path's direction, like stitches along a seam. Brush rotation is added on top. Turn off to keep the brush turned as it looks from the current view.")); // By Claude (0.43.63)
            bool before = GUI.enabled;
            GUILayout.BeginHorizontal();
            bool repeat = pathStrokeTool == 0 && IsPathLayerBrush;
            GUI.enabled = before && paintPath.Points.Count >= 2 && !Busy && !gesture && (!repeat || PathColorTarget);
            if (GUILayout.Button(new GUIContent(repeat ? "Repeat along path" : "Stroke path", repeat ? "Repeat the captured artwork on a separate layer. Reuse the result layer while it is selected. Undo removes all impressions from this pass." : "Paint along the whole path in one go with the brush settings below (one Undo step). The path lies on the fabric, so the view does not change where it paints, and parts out of view (around the side or back) are painted too. The brush size is taken from how it looks at the middle of the path now. Across meshes it paints the checked pieces. A path in the 2D view paints only the texture shown in 2D, with the brush size as the 2D brush ring shows it."),
                GUI.enabled ? theme.PendingWrappedButton : theme.WrappedButton)) StrokePath();
            GUI.enabled = before && paintPath.Points.Count >= 3 && !Busy && !gesture; // By Claude (0.43.90): also across meshes
            if (GUILayout.Button(new GUIContent("Make selection", PaintAcrossCheckedMeshes ?
                "Select what you see inside the path on the checked meshes. With the 3D mirror on, matching checked surfaces across the plane are included. An open path closes with a straight line. Both sides use one Undo. A path in the 2D view selects the pixels inside it on the texture shown in 2D." :
                "Select what you see inside the path. With the 3D mirror on, the matching area across the plane is included. An open path closes with a straight line. Both sides use one Undo. A path in the 2D view selects every texture pixel inside it (with the 2D mirror, the mirrored shape too)."),
                GUI.enabled ? theme.PendingWrappedButton : theme.WrappedButton)) MakePathSelection();
            GUI.enabled = before && paintPath.Points.Count > 0 && pathDragKind == 0;
            if (GUILayout.Button(new GUIContent("Clear path", "Remove the path's points. Paint and selections already made are kept."), theme.DangerWrappedButton)) { RecordPathEdit(); paintPath.Clear(); } // By Claude (0.43.65): Ctrl+Z brings it back
            GUI.enabled = before;
            GUILayout.EndHorizontal();
            pathSelectMode = GUILayout.Toolbar(pathSelectMode, new[] { // By Claude (0.43.90): across meshes too
                    new GUIContent("Replace selection", "Replace the selected area with the area inside the path. With the 3D mirror on, this includes the matching area across the plane."),
                    new GUIContent("Add to selection", "Keep the current selection and add the area inside the path. With the 3D mirror on, add the matching area across the plane too."),
                    new GUIContent("Remove from selection", "Remove the area inside the path from the current selection. With the 3D mirror on, remove the matching area across the plane too.") });
            // By Claude (0.43.64): colors for the path display, so it stays visible on any texture.
            LoadPathColors();
            pathLineColor = picker.Draw(PathLineColorId, "Path line color", pathLineColor, theme, "Display color");
            pathPointColor = picker.Draw(PathPointColorId, "Path point color", pathPointColor, theme, "Display color");
            pathHandleColor = picker.Draw(PathHandleColorId, "Path diamond color", pathHandleColor, theme, "Display color");
        }
    }
}
