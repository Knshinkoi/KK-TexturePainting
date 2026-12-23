using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.279): clicks that used to do nothing under an ordinary brush icon. Each one gets the
    // blocked icon and a reason; paint that lands where it can't be seen gets a warning sign instead.
    internal sealed partial class TexturePaintingPanel
    {
        private struct StrokeCheck { internal float At; internal Vector2 Pointer; internal int Key; internal PaintBlock Result; }
        private StrokeCheck modelCheck, canvasCheck;
        private readonly PaintTouch.Sample[] touchGrid = new PaintTouch.Sample[PaintTouch.Grid * PaintTouch.Grid];
        private byte[] limitMask; private TexturePaintDocument limitMaskDocument; private TexturePaintSurface limitMaskSurface;
        private CanvasPaintLimit limitMaskKind; private int limitMaskRevision;

        // Read by the icon on every repaint, so it is worked out again at most ten times per second.
        private PaintBlock QuietRefusal(bool canvas, Vector2 pointer, Rect image, bool surfaceHit, Event e)
        {
            float now = Time.realtimeSinceStartup;
            int key = unchecked(((tool * 397 + mode) * 397 + (int)drawMode) * 16 + 1 + (surfaceHit ? 2 : 0) + (e.shift ? 4 : 0) + (e.control ? 8 : 0));
            StrokeCheck last = canvas ? canvasCheck : modelCheck;
            bool moved = (pointer - last.Pointer).sqrMagnitude > 1f;
            if (last.Key == key && now >= last.At && now - last.At < (moved ? .1f : .25f)) return last.Result;
            var check = new StrokeCheck { At = now, Pointer = pointer, Key = key };
            // Geometry or a material can disappear between frames; the next check sees the new state.
            try { check.Result = FindQuietRefusal(canvas, pointer, image, surfaceHit, e); } catch (Exception) { }
            if (canvas) canvasCheck = check; else modelCheck = check;
            return check.Result;
        }

        private PaintBlock FindQuietRefusal(bool canvas, Vector2 pointer, Rect image, bool surfaceHit, Event e)
        {
            bool multi = PaintAcrossCheckedMeshes && !canvas;
            if (tool == 2) return SelectionRefusal(multi, e);
            if (tool == PathTool) return PathRefusal(canvas, pointer, image, surfaceHit);
            if (tool == NormalsTool) return canvas || !surfaceHit ? default(PaintBlock) : NormalsRefusal();
            if (!StrokeTool || SettingCloneSource(e)) return default(PaintBlock);
            PaintBlock block = StrokeRefusal(multi, canvas);
            if (block.Found) return block;
            if (canvas) block = CanvasAreaRefusal(pointer, image);
            else if (surfaceHit) block = ModelAreaRefusal(pointer, multi);
            if (block.Found) return block;
            return canvas || surfaceHit ? UnseenPaint(canvas, multi, pointer) : default(PaintBlock);
        }

        private string OpacityName
        {
            get
            {
                return tool == 4 ? "Smear strength" : tool == 5 ? "Blur strength" : !SolidDrawing ? "Stroke opacity" :
                    tool == 1 ? "Erase opacity" : StretchDrawing ? "Stamp opacity" : "Fill opacity";
            }
        }

        // The same wherever the pointer is on the model or the texture.
        private PaintBlock StrokeRefusal(bool multi, bool canvas)
        {
            if (!StrokeTool || document == null) return default(PaintBlock);
            if (tool == CloneTool && document.ActiveIsMask) return PaintBlock.CloneOnMask;
            if (multi)
            {
                if (!MultiModeSupported(mode)) return PaintBlock.NotAcrossMeshes(Modes[mode]);
                if (mode != multiMode) return PaintBlock.PreparingChecked;
                foreach (var part in multiTargets)
                    if (part.Visible && part.Document != null && part.Document.ActiveIsMask != document.ActiveIsMask)
                        return PaintBlock.MixedMasks(BlockMeshName(part.Renderer, part.Slot), document.ActiveIsMask);
            }
            else
            {
                if (document.HasColorRestriction && document.ColorSelectionCount == 0) return PaintBlock.EmptyColorSelection;
            }
            if (DrawingMode)
            {
                if (drawMode == DrawMode.Bucket && BucketUnavailable) return PaintBlock.BucketRelief;
                if (!preferGpu || gpuFailed) return PaintBlock.NeedsGpu;
            }
            if (opacity <= 0f) return PaintBlock.ZeroStrength(OpacityName);
            if (!canvas && tool == CloneTool && clonePinOnModel && CloneSourceOffScreen()) return PaintBlock.CloneOffScreen;
            return multi ? default(PaintBlock) : NothingToChange(document, null);
        }

        private bool CloneSourceOffScreen()
        {
            Vector2 source;
            return !ClonePinScreen(Camera.main, out source) || source.x < 0 || source.y < 0 || source.x > Screen.width || source.y > Screen.height;
        }

        // The layer has nothing this tool can change. mesh: named while several meshes are checked.
        private PaintBlock NothingToChange(TexturePaintDocument doc, string mesh)
        {
            TexturePaintLayer layer = doc.Active;
            bool erases = StrokeErases, needsPaint = erases || tool == 4 || tool == 5;
            if (layer.LockTransparency && erases) return PaintBlock.LockedShape(layer.Name, mesh);
            if (!needsPaint && !layer.LockTransparency) return default(PaintBlock);
            // The Base texture layer is a full copy of the image, so only erasing can find nothing there.
            if (layer.IsOriginal && !erases) return default(PaintBlock);
            if (doc.LayerHasContent(doc.ActiveLayer)) return default(PaintBlock);
            if (layer.IsOriginal) return PaintBlock.BaseUntouched(mesh);
            return needsPaint ? PaintBlock.NothingThere(erases ? 0 : tool == 4 ? 1 : 2, layer.Name, mesh, doc.ActiveIsMask) : PaintBlock.LockedEmpty(layer.Name, mesh);
        }

        private PaintBlock SelectionRefusal(bool multi, Event e)
        {
            if (selectionMethod != 0 || SelectingBrushBox || brushSelecting || !BrushSelectionErases(e.shift)) return default(PaintBlock);
            if (!multi) return document.ColorSelectionMask == null ? PaintBlock.NothingSelected : default(PaintBlock);
            foreach (var part in multiTargets)
                if (part.Document != null && part.Document.ColorSelectionMask != null) return default(PaintBlock);
            return PaintBlock.NothingSelected;
        }

        private PaintBlock PathRefusal(bool canvas, Vector2 pointer, Rect image, bool surfaceHit)
        {
            if (paintPath.Points.Count == 0 || pathDragKind != 0) return default(PaintBlock);
            int index;
            if (canvas) return paintPath.Flat && paintPath.Closed && FlatPathHandleAt(image, pointer, out index) == 0 ? PaintBlock.PathClosed : default(PaintBlock);
            Camera camera = Camera.main;
            // A click on the model while a 2D path is chosen starts a new path.
            if (paintPath.Flat || !camera || PathHandleAt(camera, pointer, out index) != 0) return default(PaintBlock);
            if (paintPath.Closed) return PaintBlock.PathClosed;
            return surfaceHit && !CanExtendPathTo(PaintAcrossCheckedMeshes ? multiHitSurface : surface, hover) ? PaintBlock.PathTooFar : default(PaintBlock);
        }

        // The Normals brush changes mesh points, so it is asked about the points it may move.
        private PaintBlock NormalsRefusal()
        {
            if (normalsPickArmed || normalsStroke || normalsGizmoDrag || showMirror) return default(PaintBlock);
            bool limited = false;
            var reach = new Bounds(hover.Point, Vector3.one * hoverRadius * 2f);
            float near = hoverRadius * hoverRadius;
            foreach (var pair in NormalSurfaces())
            {
                var positions = pair.Value.Positions;
                if (positions == null || !pair.Value.Bounds.Intersects(reach)) continue;
                if (!NormalSelectionRestricted(pair.Key, pair.Value)) return default(PaintBlock);
                bool[] allowed = NormalAllowedMask(pair.Key, pair.Value);
                if (allowed == null || allowed.Length != positions.Length) return default(PaintBlock);
                limited = true;
                for (int v = 0; v < positions.Length; v++)
                    if (allowed[v] && (positions[v] - hover.Point).sqrMagnitude < near) return default(PaintBlock);
            }
            return limited ? PaintBlock.OutsideSelection : default(PaintBlock);
        }

        // Shapes and straight lines may start outside and end inside, and a mirrored stroke may land on the other side.
        private bool AreaCheckApplies(bool canvas)
        {
            if (DrawingMode || StraightStroke || UsingBrushBox) return false;
            return canvas ? !document.MirrorX && !document.MirrorY : !showMirror;
        }
        private float TouchRadius { get { return radius * (brushShape != null ? 1.415f : 1f) * (Spraying ? 1.5f : 1f); } }

        private PaintBlock ModelAreaRefusal(Vector2 pointer, bool multi)
        {
            if (!AreaCheckApplies(false)) return default(PaintBlock);
            bool limited = multi ? HasCheckedPaintSelection() : restrict || document.HasColorRestriction;
            // One texture without a selection was already answered by its layer.
            bool layers = multi && (StrokeErases || tool == 4 || tool == 5 || multiTargets.Exists(part => part.Document != null && part.Document.Active.LockTransparency));
            Camera camera = Camera.main;
            if ((!limited && !layers) || !camera) return default(PaintBlock);
            if (multi) CollectMultiBlockers(camera);
            int count = multi ? multiViewTargets.Count : 1;
            float reach = TouchRadius;
            SampleBrush(camera, pointer, reach, multi, count);
            if (limited)
            {
                bool touched = false;
                for (int i = 0; i < count && !touched; i++)
                {
                    TexturePaintSurface s = multi ? multiViewTargets[i].Surface : surface;
                    TexturePaintDocument doc = multi ? multiViewTargets[i].Document : document;
                    if (s == null || doc == null || (multi && !CheckedTargetAcceptsPaint(multiViewTargets[i], true))) continue;
                    HashSet<int> faces = (multi ? s.SelectedFaces.Count > 0 : restrict) ? s.SelectedFaces : null;
                    byte[] mask = doc.HasColorRestriction ? doc.ColorSelectionMask : null;
                    if (mask != null) PaintTouch.Gaps(touchGrid, doc.Width, doc.Height);
                    for (int k = 0; k < touchGrid.Length && !touched; k++)
                        touched = touchGrid[k].Part == i && (faces == null || faces.Contains(touchGrid[k].Face)) &&
                            PaintTouch.Around(mask, doc.Width, doc.Height, touchGrid[k]);
                    // Small faces can fall between the points of the grid.
                    if (!touched && faces != null && mask == null)
                        touched = PaintTouch.Faces(faces, s.Triangles, s.Positions, hover.Point, hoverRadius * reach / Mathf.Max(1f, radius));
                }
                if (!touched)
                {
                    MultiPaintTarget under = multi ? multiViewTargets.Find(part => part.Surface == multiHitSurface) : null;
                    return under != null && !CheckedTargetAcceptsPaint(under, true) ?
                        PaintBlock.NoAreaOn(BlockMeshName(under.Renderer, under.Slot)) : PaintBlock.OutsideSelection;
                }
            }
            if (!layers) return default(PaintBlock);
            // Every texture under the brush has to be out of reach for this tool; one that isn't still takes the stroke.
            PaintBlock first = default(PaintBlock);
            for (int i = 0; i < count; i++)
            {
                MultiPaintTarget part = multiViewTargets[i];
                bool under = false;
                for (int k = 0; k < touchGrid.Length && !under; k++) under = touchGrid[k].Part == i;
                if (!under) continue;
                PaintBlock nothing = NothingToChange(part.Document, BlockMeshName(part.Renderer, part.Slot));
                if (!nothing.Found) return default(PaintBlock);
                if (!first.Found || part.Surface == multiHitSurface) first = nothing;
            }
            if (first.Found) first.AtPointer = true;
            return first;
        }

        // Where a grid of points across the brush lands: which part, which face and which pixel.
        private void SampleBrush(Camera camera, Vector2 pointer, float reach, bool multi, int count)
        {
            for (int y = 0; y < PaintTouch.Grid; y++) for (int x = 0; x < PaintTouch.Grid; x++)
            {
                int at = y * PaintTouch.Grid + x;
                touchGrid[at] = new PaintTouch.Sample { Part = -1 };
                Vector2 offset = new Vector2(x * 2f / (PaintTouch.Grid - 1) - 1f, y * 2f / (PaintTouch.Grid - 1) - 1f);
                if (offset.sqrMagnitude > 1.001f) continue;
                Ray ray = ScreenRay(camera, pointer + offset * reach);
                float best = float.PositiveInfinity;
                for (int i = 0; i < count; i++)
                {
                    TexturePaintSurface s = multi ? multiViewTargets[i].Surface : surface;
                    TexturePaintDocument doc = multi ? multiViewTargets[i].Document : document;
                    TexturePaintSurface.Hit hit;
                    if (s == null || doc == null || s.Surface == null || (multi && !s.Bounds.IntersectRay(ray)) || !s.Raycast(ray, out hit)) continue;
                    float distance = Vector3.Dot(hit.Point - ray.origin, ray.direction);
                    if (distance >= best) continue;
                    best = distance;
                    Vector2 uv = s.Transform(hit.UV);
                    touchGrid[at].Part = i; touchGrid[at].Face = hit.Face;
                    touchGrid[at].Texel = new Vector2(uv.x * doc.Width, uv.y * doc.Height);
                }
            }
        }

        private PaintBlock CanvasAreaRefusal(Vector2 pointer, Rect image)
        {
            if (!AreaCheckApplies(true) || image.height < 1f) return default(PaintBlock);
            int width = document.Width, height = document.Height;
            Vector2 uv = InspectionUv(pointer, image), texel = new Vector2(uv.x * width, uv.y * height);
            float reach = TouchRadius / image.height, pixels = reach * height;
            if (document.HasColorRestriction && !PaintTouch.Circle(document.ColorSelectionMask, width, height, texel, pixels)) return PaintBlock.OutsideSelection;
            if (restrict && surface != null && !CanvasReachesFaces(uv, reach)) return PaintBlock.OutsideSelection;
            byte[] limit = CurrentLimitMask();
            return limit != null && !PaintTouch.Circle(limit, width, height, texel, pixels) ?
                PaintBlock.OutsideLimit(canvasPaintLimit == CanvasPaintLimit.Inside) : default(PaintBlock);
        }

        private bool CanvasReachesFaces(Vector2 uv, float reach)
        {
            float aspect = (float)document.Width / document.Height;
            Vector2 at = new Vector2(uv.x * aspect, uv.y);
            foreach (int face in surface.SelectedFaces)
            {
                int i = face * 3;
                if (i < 0 || i + 2 >= surface.Triangles.Length) continue;
                Vector2 a = surface.Transform(surface.UV[surface.Triangles[i]]), b = surface.Transform(surface.UV[surface.Triangles[i + 1]]),
                    c = surface.Transform(surface.UV[surface.Triangles[i + 2]]);
                if (surface.Repeat)
                {
                    Vector2 low = Vector2.Min(a, Vector2.Min(b, c)), high = Vector2.Max(a, Vector2.Max(b, c)), tile = new Vector2(Mathf.Floor(low.x), Mathf.Floor(low.y));
                    if (high.x - tile.x > 1.0001f || high.y - tile.y > 1.0001f) return true; // crosses the image edge: don't guess
                    a -= tile; b -= tile; c -= tile;
                }
                a.x *= aspect; b.x *= aspect; c.x *= aspect;
                if (PaintTouch.Triangle(at, reach, a, b, c)) return true;
            }
            return false;
        }

        // The same mask the next stroke in the 2D view uses. Made once after the limit, texture or selection changes.
        private byte[] CurrentLimitMask()
        {
            if (canvasPaintLimit == CanvasPaintLimit.Everywhere) { limitMask = null; limitMaskDocument = null; limitMaskSurface = null; return null; }
            if (limitMaskDocument != document || limitMaskSurface != surface || limitMaskKind != canvasPaintLimit || limitMaskRevision != document.SelectionRevision)
            {
                limitMaskDocument = document; limitMaskSurface = surface; limitMaskKind = canvasPaintLimit; limitMaskRevision = document.SelectionRevision;
                limitMask = null;
                try { limitMask = GetCanvasPaintMask(); } catch (Exception) { }
            }
            return limitMask != null && limitMask.Length == document.Width * document.Height ? limitMask : null;
        }

        // Paint that lands but can't be seen.
        private PaintBlock UnseenPaint(bool canvas, bool multi, Vector2 pointer)
        {
            if (!canvas && !previewEnabled) return PaintBlock.PreviewOff;
            MultiPaintTarget part = multi ? multiTargets.Find(item => item.Surface == multiHitSurface) : null;
            if (multi && (part == null || part.Document == null)) return default(PaintBlock);
            PaintBlock layer = UnseenLayer(multi ? part.Document : document, multi ? BlockMeshName(part.Renderer, part.Slot) : null);
            return layer.Found || canvas ? layer : InvisiblePart(pointer, multi, part); // By Claude (0.50.282)
        }

        internal static PaintBlock UnseenLayer(TexturePaintDocument doc, string mesh)
        {
            int index = doc.OwnerIndex(doc.ActiveLayer);
            TexturePaintLayer layer = doc.Layers[index];
            if (!layer.Visible) return PaintBlock.Unseen(0, layer.Name, mesh);
            if (layer.Opacity <= 0f) return PaintBlock.Unseen(1, layer.Name, mesh);
            TexturePaintLayer mask = !layer.IsOriginal && index + 1 < doc.Layers.Count && doc.Layers[index + 1].IsMask ? doc.Layers[index + 1] : null;
            if (!doc.ActiveIsMask && mask != null && mask.Visible && mask.MaskInverted && !doc.LayerHasContent(index + 1)) return PaintBlock.Unseen(2, layer.Name, mesh);
            if (!layer.ClipToBelow || layer.IsOriginal) return default(PaintBlock);
            int below = index - 1;
            while (below >= 0 && (doc.Layers[below].IsMask || (doc.Layers[below].ClipToBelow && !doc.Layers[below].IsOriginal))) below--;
            bool shows = below >= 0 && doc.Layers[below].Visible && doc.Layers[below].Opacity > 0f && (doc.Layers[below].IsOriginal || doc.LayerHasContent(below));
            return shows ? default(PaintBlock) : PaintBlock.Unseen(3, layer.Name, mesh);
        }
    }
}
