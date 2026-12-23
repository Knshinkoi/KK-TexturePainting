using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private ModelBrushBox pendingModelBrushBox;
        private bool ModelBrushBoxPending { get { return pendingModelBrushBox != null; } }
        private void CancelModelBrushBox() { pendingModelBrushBox = null; }

        private sealed class BoxTarget
        {
            internal TexturePaintSurface Geometry;
            internal TexturePaintDocument Doc;
            internal MultiPaintTarget Checked;
            internal int Width, Height, SelectionRevision, PoseRevision;
            internal Vector2[] UV;
            internal Mesh Mesh;
            internal Bounds MirrorBounds, Bounds;
            internal Transform Garment;
            internal bool[] ProtectedPixels;
            internal Renderer Renderer;
        }

        private sealed class ModelBrushBox
        {
            internal DragPaintSettings Paint;
            internal bool LiningOnly { get { return Paint != null && Paint.LiningOnly; } }
            internal BrushXrayStroke Stroke;
            internal bool XRay;
            internal Rect Footprint;
            internal TextureProject Project;
            internal Renderer Renderer;
            internal Material Material;
            internal int Slot;
            internal TexturePaintDocument Viewed;
            internal Camera Camera;
            internal BrushBoxProjection View;
            internal BrushBoxDepth Depth;
            internal bool Grouped, Add, Remove, Mirror;
            internal Vector3 MirrorOrigin, MirrorNormal;
            internal float MirrorRadiusAtUnitDepth;
            internal BoxTarget LastMirrorTarget;
            internal int LastMirrorFace;
            internal readonly List<BoxTarget> Targets = new List<BoxTarget>();
            internal readonly Dictionary<TexturePaintDocument, byte[]> Masks = new Dictionary<TexturePaintDocument, byte[]>();
            internal List<MultiBlocker> Blockers;
            internal readonly List<Bounds> Closed = new List<Bounds>();
            internal MultiPaintTarget[] Checklist;
            internal bool[] Visible;
            internal byte[] Ui;
            internal int UiLeft, UiTop, UiWidth, UiHeight;
            internal long MaskBytes, CheckedDepthBytes;
            internal string Engine = "CPU";
            internal string CpuReason;
            internal ImageProjectionRun Projection; // By Claude (0.50.167): an image projection instead of a flat box
        }

        private void AddBoxTarget(ModelBrushBox b, TexturePaintSurface s, TexturePaintDocument doc, MultiPaintTarget item)
        {
            if (s == null || s.Surface == null || s.MissingHairGlossUvs || doc == null) return;
            Bounds mirrorBounds = s.Bounds; mirrorBounds.Expand(.0121f);
            Renderer owner = item == null ? b.Renderer : item.Renderer;
            b.Targets.Add(new BoxTarget { Geometry = s, Doc = doc, Checked = item, Width = doc.Width, Height = doc.Height,
                SelectionRevision = doc.SelectionRevision, PoseRevision = s.Surface.Revision, UV = s.UV,
                MirrorBounds = mirrorBounds, Bounds = s.Bounds, Renderer = owner,
                Garment = b.Paint != null && b.Paint.LiningMaximum > 0 ? PaddingGarmentRoot(owner) : null,
                Mesh = ClothingUvController.MeshForRenderer(item == null ? b.Renderer : item.Renderer) });
            if (!b.Masks.ContainsKey(doc)) b.Masks.Add(doc, null);
        }

        private static byte DragPaintWeight(Rect rect, Vector2 gui, float softness)
        {
            float edge = Mathf.Min(Mathf.Min(gui.x - rect.xMin, rect.xMax - gui.x), Mathf.Min(gui.y - rect.yMin, rect.yMax - gui.y));
            if (edge < 0f) return 0;
            if (softness <= 0f) return 255;
            float width = Mathf.Min(rect.width, rect.height) * Mathf.Min(softness, 1f);
            float d = Mathf.Clamp01(2f * edge / Mathf.Max(.000001f, width));
            float smooth = BrushFalloff.Custom ? BrushFalloff.Weight(1f - d) : d * d * (3f - 2f * d); // By Claude (0.50.277)
            return (byte)Mathf.FloorToInt(255f * (softness <= 1f ? smooth : Mathf.Pow(smooth, softness)) + .5f);
        }

        private void CompleteModelBrushBox(Camera camera, Rect box, bool add, bool remove)
        {
            StartModelBrushBox(camera, box, add, remove, null);
        }

        private void CompleteModelDragPaint(Camera camera, Rect box, DragPaintSettings settings)
        {
            if (DragPaintSettingsCurrent(settings)) StartModelBrushBox(camera, box, false, false, settings);
        }

        // Boxes and projectors need fresh geometry before checking the reverse surface.
        // Never replay an inside-only request on the exterior after automatic fallback.
        private bool PrepareBoxLining(ModelBrushBox b)
        {
            if (b.Paint == null || b.Paint.LiningMaximum <= 0f) return !b.LiningOnly;
            if (!PrepareLining(b.Grouped))
            {
                if (b.LiningOnly) return false;
                b.Paint.LiningMaximum = 0f;
            }
            if (b.LiningOnly)
            {
                var parts = new Dictionary<TexturePaintDocument, List<TexturePaintSurface>>();
                foreach (var t in b.Targets)
                {
                    List<TexturePaintSurface> meshes;
                    if (!parts.TryGetValue(t.Doc, out meshes)) parts.Add(t.Doc, meshes = new List<TexturePaintSurface>());
                    if (!meshes.Contains(t.Geometry)) meshes.Add(t.Geometry);
                }
                var masks = new Dictionary<TexturePaintDocument, bool[]>();
                foreach (var pair in parts) masks.Add(pair.Key, LiningProtectedPixels(pair.Key, pair.Value));
                foreach (var t in b.Targets) t.ProtectedPixels = masks[t.Doc];
            }
            return true;
        }

        private void StartModelBrushBox(Camera camera, Rect box, bool add, bool remove, DragPaintSettings paint, BrushXrayStroke stroke = null)
        {
            if (!camera || !target || document == null || Busy) return;
            bool grouped = PaintAcrossCheckedMeshes;
            if (!grouped && ((stroke == null && TiledPaintTarget) || !target.enabled || !target.gameObject.activeInHierarchy ||
                (camera.cullingMask & (1 << target.gameObject.layer)) == 0 ||
                !PaintSurfaceVisibility.DrawsPaintSurface(target.shadowCastingMode, null))) return;
            CaptureSurface();
            // A horizontal or vertical drag covers one screen-pixel row or column.
            // Keep the original box for click detection and centre-point picking.
            Rect footprint = Rect.MinMaxRect(box.width == 0 ? box.xMin - .5f : box.xMin, box.height == 0 ? box.yMin - .5f : box.yMin,
                box.width == 0 ? box.xMax + .5f : box.xMax, box.height == 0 ? box.yMax + .5f : box.yMax);
            var b = new ModelBrushBox { Project = activeProject, Renderer = target, Material = SourceMaterial(), Slot = slot, Viewed = document, Camera = camera,
                Paint = paint, Stroke = stroke, XRay = paint == null && brushSelectionXRay, Footprint = footprint,
                View = new BrushBoxProjection(camera, footprint), Grouped = grouped, Add = add, Remove = remove, Mirror = showMirror && PaintRoot };
            if (b.Mirror)
            {
                b.MirrorOrigin = MirrorOrigin; b.MirrorNormal = MirrorNormal;
                b.MirrorRadiusAtUnitDepth = WorldRadius(camera, b.View.Eye + b.View.Forward);
            }
            if (grouped)
            {
                CaptureMultiSurfaces();
                if (paint != null) SyncMultiRestrictions();
                b.Checklist = multiTargets.ToArray();
                b.Visible = new bool[b.Checklist.Length];
                for (int i = 0; i < b.Checklist.Length; i++) b.Visible[i] = b.Checklist[i].Visible;
                if (b.XRay)
                {
                    foreach (var item in b.Checklist)
                        if (IsMultiViewTarget(item, camera.cullingMask, false)) AddBoxTarget(b, item.Surface, item.Document, item);
                }
                else
                {
                    CollectMultiBlockers(camera);
                    foreach (var item in multiViewTargets) AddBoxTarget(b, item.Surface, item.Document, item);
                    b.Blockers = new List<MultiBlocker>(multiBlockers);
                }
            }
            else
            {
                if (!b.XRay)
                {
                    CollectSingleBlockers(camera, true);
                    b.Blockers = new List<MultiBlocker>(singleBlockers);
                }
                if (paint != null) SyncFaceRestriction();
                AddBoxTarget(b, surface, document, null);
                if (paint != null && paint.CompanionSurface != null)
                    AddBoxTarget(b, paint.CompanionSurface, paint.Companion, null);
            }
            if (b.Targets.Count == 0 || !PrepareBoxLining(b)) return;
            if (!b.XRay && stroke == null && box.width * box.width + box.height * box.height < 25)
            {
                TexturePaintSurface.Hit picked;
                Vector2 gui = box.center;
                if (!PointerOverPaintUi(gui) && PickVisibleSelectionPoint(camera, gui, out picked))
                {
                    var s = grouped ? multiHitSurface : surface;
                    foreach (var t in b.Targets)
                    {
                        if (t.Geometry != s || (!b.LiningOnly && !BoxFaceAllowed(b, t, picked.Face))) continue;
                        MarkPickedBoxPoint(b, t, picked);
                        if (paint != null && !grouped && paint.CompanionSurface != null)
                        {
                            var companion = b.Targets.Find(x => x.Geometry == paint.CompanionSurface);
                            TexturePaintSurface.Hit hit;
                            float distance;
                            if (companion != null && companion.Geometry.Raycast(b.View.VisibleRay(picked.Point, out distance), out hit)
                                && (b.LiningOnly || BoxFaceAllowed(b, companion, hit.Face))) MarkPickedBoxPoint(b, companion, hit);
                        }
                        break;
                    }
                }
                b.Engine = "CPU · single pixel";
                CommitModelBrushBox(b);
                return;
            }
            if (b.View.Box.width <= 0 || b.View.Box.height <= 0) return;
            b.UiLeft = Mathf.FloorToInt(b.View.Box.xMin); b.UiTop = Mathf.FloorToInt(b.View.Box.yMin);
            b.UiWidth = Mathf.CeilToInt(b.View.Box.xMax) - b.UiLeft + 1;
            b.UiHeight = Mathf.CeilToInt(b.View.Box.yMax) - b.UiTop + 1;
            EnsureWorkspaceGrowth((long)b.UiWidth * b.UiHeight * 2);
            b.Ui = new byte[checked(b.UiWidth * b.UiHeight)];
            b.Depth = new BrushBoxDepth(b.View);
            pendingModelBrushBox = b;
            jobs.Enqueue(FinishBrushBox(b).GetEnumerator());
            Message(paint != null ? "Painting the dragged area…" : b.XRay ? "Selecting through the model…" : "Selecting visible texture pixels…");
        }

        private bool BoxScopeCurrent(ModelBrushBox b)
        {
            bool correctTool = b.Paint != null ? DragPainting && DragPaintSettingsCurrent(b.Paint)
                : b.Stroke != null ? UsingFreehandBrushXray : SelectingBrushBox;
            if (!active || !enabled || !correctTool || !b.Camera || b.Project != activeProject || b.Renderer != target || slot != b.Slot ||
                document != b.Viewed || b.Grouped != PaintAcrossCheckedMeshes || !b.Renderer) return false;
            if (b.Grouped)
            {
                if (multiTargets.Count != b.Checklist.Length) return false;
                for (int i = 0; i < b.Checklist.Length; i++)
                    if (multiTargets[i] != b.Checklist[i] || multiTargets[i].Visible != b.Visible[i] ||
                        b.Visible[i] && !MultiTargetCurrent(multiTargets[i])) return false;
            }
            else if (!b.Renderer.enabled || !b.Renderer.gameObject.activeInHierarchy ||
                LookupOriginalMaskMaterial(b.Renderer, b.Slot) != b.Material) return false;
            foreach (var t in b.Targets)
            {
                if (t.Doc.Width != t.Width || t.Doc.Height != t.Height || t.Doc.SelectionRevision != t.SelectionRevision ||
                    t.Geometry.UV != t.UV || t.Geometry.Surface == null || t.Geometry.Surface.Revision != t.PoseRevision ||
                    t.Mesh != ClothingUvController.MeshForRenderer(t.Checked == null ? b.Renderer : t.Checked.Renderer) ||
                    (t.Checked == null ? surface != t.Geometry && (b.Paint == null || b.Paint.CompanionSurface != t.Geometry) : t.Checked.Surface != t.Geometry || t.Checked.Document != t.Doc)) return false;
            }
            return true;
        }

        private IEnumerable<int> FinishBrushBox(ModelBrushBox b)
        {
            try
            {
                using (var work = CalculateBrushBox(b).GetEnumerator())
                {
                    while (pendingModelBrushBox == b)
                    {
                        bool more;
                        try { more = work.MoveNext(); }
                        catch (Exception ex) { Message((b.Paint == null ? "Could not select the box: " : "Could not paint the box: ") + ex.Message); yield break; }
                        if (!more) break;
                        yield return work.Current;
                    }
                }
                if (pendingModelBrushBox != b) yield break;
                if (!BoxScopeCurrent(b)) { Message("Box cancelled because the painting target changed."); yield break; }
                // Release the geometry index before reserving undo memory.
                b.Depth = null; b.Ui = null;
                Attempt(delegate { CommitModelBrushBox(b); });
            }
            finally { if (pendingModelBrushBox == b) pendingModelBrushBox = null; }
        }

        private string lastDragPaintEngine;

        private void CommitModelBrushBox(ModelBrushBox b)
        {
            if (b.Paint != null)
            {
                ApplyDragPaintCoverage(b.Masks, b.Paint, MultiMeshPainting, true);
                lastDragPaintEngine = b.Engine;
            }
            else
            {
                ApplyBrushBoxMasks(b.Masks, b.Add, b.Remove, MultiMeshPainting);
                lastBrushBoxEngine = b.Engine;
            }
        }

        private static bool BoxFaceAllowed(ModelBrushBox box, BoxTarget t, int face)
        {
            if (box.Projection != null) return box.Projection.FaceAllowed(t, face); // By Claude (0.50.167)
            var s = t.Geometry;
            return box.Paint == null || !s.Restrict || s.SelectedFaces.Contains(s.SourceFaces == null ? face : s.SourceFaces[face]);
        }

        private void CheckBoxDepthMemory(ModelBrushBox b)
        {
            long bytes = b.Depth.EstimatedBytes;
            if (bytes - b.CheckedDepthBytes < 1024 * 1024) return;
            EnsureWorkspaceGrowth(b.MaskBytes + (b.Ui == null ? 0L : b.Ui.LongLength) + bytes); // By Claude (0.50.167): projections have no UI mask
            b.CheckedDepthBytes = bytes;
        }

        private IEnumerable<int> IndexBrushBoxDepth(ModelBrushBox b)
        {
            // Contact allowances for unchecked geometry still apply below. On checked
            // paint targets the front shell must hide even a sub-millimetre lining.
            float checkedContact = b.Paint == null ? BrushSurface.MeshContactDistance : 0f;
            foreach (var t in b.Targets)
                foreach (int step in IndexBoxTree(b, t.Geometry.Surface, checkedContact)) yield return step;
            foreach (var blocker in b.Blockers)
            {
                if (!blocker.Renderer || !blocker.Renderer.enabled || !blocker.Renderer.gameObject.activeInHierarchy ||
                    !BoxIntersectsBounds(b.View, blocker.Bounds)) continue;
                blocker.Capture();
                if (blocker.Unreadable) b.Closed.Add(blocker.Bounds);
                else foreach (int step in IndexBoxTree(b, blocker.Tree,
                    blocker.Tree.UncheckedBodyContact ? BrushSurface.BodyContactDistance : BrushSurface.MeshContactDistance)) yield return step;
                yield return 1;
            }
        }

        private IEnumerable<int> CalculateBrushBox(ModelBrushBox b)
        {
            foreach (int step in BuildBoxUiSnapshot(b)) yield return step;
            if (b.Stroke != null) ConstrainBrushXrayFootprint(b);
            // Both projection engines use this index. Empty bins let X-ray reach
            // the back while retaining receiver cutouts and the exact screen footprint.
            if (!b.XRay)
                foreach (int step in IndexBrushBoxDepth(b)) yield return step;
            IntPtr device;
            string reason = "";
            if (!b.LiningOnly && b.Closed.Count == 0 && TryBrushBoxDevice(out device, out reason))
            {
                // Stage the entire result so failed work can safely be replayed on CPU.
                using (var work = CalculateGpuBrushBox(b, device).GetEnumerator())
                    while (true)
                    {
                        bool next;
                        try { next = work.MoveNext(); }
                        catch (Exception failure) { reason = failure.Message; break; }
                        if (!next) break;
                        yield return work.Current;
                    }
            }
            else if (b.Closed.Count != 0) reason = "unreadable occluder";
            if (!BoxScopeCurrent(b)) yield break;
            if (!b.LiningOnly && b.Engine == "CPU")
            {
                if (string.IsNullOrEmpty(reason)) reason = b.CpuReason;
                if (!string.IsNullOrEmpty(reason)) b.Engine = "CPU · " + reason;
                foreach (var t in b.Targets)
                    foreach (int step in RasterBoxTarget(b, t, false, null)) yield return step;
            }
            if (b.Mirror && !b.LiningOnly)
                foreach (var t in b.Targets)
                    foreach (int step in RasterBoxTarget(b, t, true, null)) yield return step;
            if (b.Paint != null && b.Paint.LiningMaximum > 0f)
            {
                foreach (var t in b.Targets)
                {
                    foreach (int step in RasterBoxTarget(b, t, false, null, true)) yield return step;
                    if (b.Mirror) foreach (int step in RasterBoxTarget(b, t, true, null, true)) yield return step;
                }
                if (b.Engine.StartsWith("GPU")) b.Engine += " + CPU lining";
            }
        }

        private static bool BoxIntersectsBounds(BrushBoxProjection view, Bounds bounds)
        {
            Vector3 low = bounds.min, high = bounds.max;
            float left = float.PositiveInfinity, top = left, right = float.NegativeInfinity, bottom = right;
            for (int i = 0; i < 8; i++)
            {
                Vector4 p = view.Project(new Vector3((i & 1) == 0 ? low.x : high.x, (i & 2) == 0 ? low.y : high.y,
                    (i & 4) == 0 ? low.z : high.z));
                if (p.w <= .00001f || p.z <= 0f) return true;
                float x = p.x / p.w, y = p.y / p.w;
                left = Mathf.Min(left, x); right = Mathf.Max(right, x); top = Mathf.Min(top, y); bottom = Mathf.Max(bottom, y);
            }
            return right >= view.Box.xMin && bottom >= view.Box.yMin && left <= view.Box.xMax && top <= view.Box.yMax;
        }

        private IEnumerable<int> IndexBoxTree(ModelBrushBox b, BrushSurface tree, float contact)
        {
            for (int i = 0; i < tree.FaceCount; i++)
            {
                b.Depth.Add(tree, i, contact);
                if ((i & 63) == 0) { CheckBoxDepthMemory(b); yield return 1; }
            }
        }

        private static int BoxTexel(int value, int size, bool repeat)
        {
            if (!repeat) return Mathf.Clamp(value, 0, size - 1);
            int result = value % size; return result < 0 ? result + size : result;
        }

        private void MarkBoxPixel(ModelBrushBox b, BoxTarget t, int x, int y, byte weight = 255)
        {
            if (weight == 0) return;
            if (t.ProtectedPixels != null && t.ProtectedPixels[y * t.Width + x]) { b.Paint.LiningBlocked = true; return; }
            var mask = b.Masks[t.Doc];
            if (mask == null)
            {
                b.MaskBytes += (long)t.Width * t.Height;
                EnsureWorkspaceGrowth(b.MaskBytes + (b.Depth == null ? 0 : b.Depth.EstimatedBytes) + (b.Ui == null ? 0 : b.Ui.LongLength));
                mask = b.Masks[t.Doc] = new byte[checked(t.Width * t.Height)];
            }
            int at = y * t.Width + x;
            if (mask[at] < weight) mask[at] = weight;
        }

        private void MarkBoxUv(ModelBrushBox b, BoxTarget t, Vector2 uv)
        {
            Vector2 mapped = t.Geometry.Transform(uv);
            MarkBoxPixel(b, t, BoxTexel(Mathf.FloorToInt(mapped.x * t.Width), t.Width, t.Geometry.Repeat),
                BoxTexel(Mathf.FloorToInt(mapped.y * t.Height), t.Height, t.Geometry.Repeat));
        }

        private void MarkPickedBoxPoint(ModelBrushBox b, BoxTarget t, TexturePaintSurface.Hit hit)
        {
            MarkPointAndLining(b, t, hit);
            if (!b.Mirror) return;
            TexturePaintSurface.Hit mirrored; BoxTarget owner;
            if (FindBoxMirror(b, hit, out mirrored, out owner, b.Grouped ? null : t) && (b.LiningOnly || BoxFaceAllowed(b, owner, mirrored.Face)))
                MarkPointAndLining(b, owner, mirrored);
        }

        private void MarkPointAndLining(ModelBrushBox b, BoxTarget shell, TexturePaintSurface.Hit hit)
        {
            if (!b.LiningOnly) MarkBoxUv(b, shell, hit.UV);
            if (b.Paint == null || b.Paint.LiningMaximum <= 0) return;
            BoxTarget lining; TexturePaintSurface.Hit paired;
            Vector3 winding = PaintLining.Winding(shell.Geometry, hit.Face);
            if (BoxPairedPoint(b, shell, hit.Face, hit.Point, -hit.Normal, winding, out lining, out paired))
                MarkBoxUv(b, lining, paired.UV);
        }

        // Conservative screen-space expansion for the normal-length segment from each
        // lining texel to its shell. The final test uses the shell's actual projected point.
        private static float BoxLiningMargin(Vector4 a, Vector4 b, Vector4 c, Vector4 offset)
        {
            float minW = Mathf.Min(a.w, Mathf.Min(b.w, c.w));
            if (minW <= .00001f || minW + offset.w <= .00001f) return 1e7f;
            return (Mathf.Max(BoxLiningShift(a, offset), Mathf.Max(BoxLiningShift(b, offset), BoxLiningShift(c, offset)))
                / (minW + offset.w)) + .01f;
        }

        private static float BoxLiningShift(Vector4 clip, Vector4 delta)
        {
            return Mathf.Max(Mathf.Abs(delta.x - clip.x / clip.w * delta.w), Mathf.Abs(delta.y - clip.y / clip.w * delta.w));
        }

        private static bool BoxPairedPoint(ModelBrushBox box, BoxTarget from, int face, Vector3 point, Vector3 direction,
            Vector3 winding, out BoxTarget owner, out TexturePaintSurface.Hit paired, bool shellProbe = false)
        {
            owner = null; paired = default(TexturePaintSurface.Hit);
            float reach = box.Paint.LiningMaximum;
            Ray ray = new Ray(point + direction * PaintLining.RayBias, direction);
            foreach (BoxTarget candidate in box.Targets)
            {
                // The companion is a second set of UVs for these same faces.
                if (!box.Grouped && candidate != from) continue;
                float entry;
                if (!candidate.Bounds.Contains(ray.origin) && (!candidate.Bounds.IntersectRay(ray, out entry) || entry > reach)) continue;
                TexturePaintSurface.Hit hit;
                if (!candidate.Geometry.RaycastWithin(ray, reach, out hit)) continue;
                float distance = Vector3.Dot(hit.Point - ray.origin, direction);
                if (candidate == from && hit.Face == face || distance < 0) continue;
                owner = candidate; paired = hit; reach = distance;
            }
            if (owner == null || (owner.Renderer != from.Renderer && (!from.Garment || owner.Garment != from.Garment)) ||
                (!shellProbe && !BoxFaceAllowed(box, owner, paired.Face)) || Vector3.Dot(winding, PaintLining.Winding(owner.Geometry, paired.Face)) >= -PaintLining.Facing)
                return false;
            foreach (var blocker in box.Blockers)
            {
                if (!blocker.Renderer || !blocker.Renderer.enabled || !blocker.Renderer.gameObject.activeInHierarchy) continue;
                float entry, limit = reach - PaintLining.RayBias;
                if (limit > 0 && (blocker.Bounds.Contains(ray.origin) || blocker.Bounds.IntersectRay(ray, out entry) && entry < limit) &&
                    blocker.BlocksRay(ray, limit, true)) return false;
            }
            return true;
        }

        private static bool FindBoxMirror(ModelBrushBox b, TexturePaintSurface.Hit hit, out TexturePaintSurface.Hit mirror, out BoxTarget owner, BoxTarget required = null)
        {
            Vector3 expected = TexturePaintSurface.ReflectPoint(hit.Point, b.MirrorOrigin, b.MirrorNormal);
            mirror = new TexturePaintSurface.Hit(); owner = null;
            float radius = b.MirrorRadiusAtUnitDepth * (b.View.Orthographic ? 1f : Mathf.Abs(Vector3.Dot(expected - b.View.Eye, b.View.Forward)));
            float best = float.PositiveInfinity;
            foreach (var t in b.Targets)
            {
                if ((required != null && required != t) || !t.MirrorBounds.Contains(expected)) continue;
                TexturePaintSurface.Hit candidate;
                if (!t.Geometry.MirrorHit(hit, b.MirrorOrigin, b.MirrorNormal, radius, out candidate) ||
                    (candidate.Point - hit.Point).sqrMagnitude <= 1e-10f) continue;
                float distance = (expected - candidate.Point).sqrMagnitude;
                if (distance < best) { best = distance; mirror = candidate; owner = t; }
            }
            if (owner != null) { b.LastMirrorTarget = owner; b.LastMirrorFace = mirror.Face; }
            return owner != null;
        }

        // A run of neighbouring texels usually lies on the same matching face.
        // Reuse it only for an exact surface match; otherwise use the normal brush's mirror probe.
        private static bool OnLastMirrorFace(ModelBrushBox b, Vector3 expected, Vector3 expectedNormal)
        {
            if (b.LastMirrorTarget == null) return false;
            var tree = b.LastMirrorTarget.Geometry.Surface;
            Vector3 a, endB, endC; tree.GetWorldTriangle(b.LastMirrorFace, out a, out endB, out endC);
            Vector3 ab = endB - a, ac = endC - a, p = expected - a;
            Vector3 n = Vector3.Cross(ab, ac);
            float area = n.sqrMagnitude;
            if (area < 1e-20f) return false;
            float elevation = Vector3.Dot(p, n), facing = Vector3.Dot(expectedNormal, n);
            if (elevation * elevation > 1e-12f * area || facing * facing < .25f * area) return false;
            float v = Vector3.Dot(Vector3.Cross(p, ac), n) / area, w = Vector3.Dot(Vector3.Cross(ab, p), n) / area;
            if (v < 0 || w < 0 || v + w > 1) return false;
            if (tree.Cutout == null) return true;
            int ia, ib, ic; tree.GetFaceIndices(b.LastMirrorFace, out ia, out ib, out ic);
            return tree.Cutout.IsVisible(ia, ib, ic, v, w);
        }

        private static bool BoxOverUi(ModelBrushBox b, Vector2 gui)
        {
            if (b.Ui == null) return false; // By Claude (0.50.167): the projector is not the screen
            int x = Mathf.FloorToInt(gui.x) - b.UiLeft, y = Mathf.FloorToInt(gui.y) - b.UiTop;
            if (x < 0 || y < 0 || x >= b.UiWidth || y >= b.UiHeight) return true;
            return b.Ui[y * b.UiWidth + x] == 2;
        }

        private static float BoxCross(Vector2 a, Vector2 b) { return a.x * b.y - a.y * b.x; }

        private static bool BoxFaceMayHaveLining(ModelBrushBox box, BoxTarget from, Vector3 a, Vector3 ab,
            Vector3 ac, Vector3 direction, Vector3 winding, float uvError)
        {
            float reach = box.Paint.LiningMaximum + PaintLining.RayBias;
            Vector3 min = Vector3.Min(a, Vector3.Min(a+ab,a+ac)), max = Vector3.Max(a,Vector3.Max(a+ab,a+ac));
            // Include the picking tolerance, world-coordinate rounding and the
            // uncertainty of converting UV samples on skinny islands back to world space.
            float tolerance = .00001f + .000001f * (a.magnitude + ab.magnitude + ac.magnitude) + uvError;
            if (float.IsInfinity(tolerance) || float.IsNaN(tolerance)) return true;
            Vector3 offset = direction * reach, pad = Vector3.one * tolerance;
            min += Vector3.Min(Vector3.zero,offset) - pad;
            max += Vector3.Max(Vector3.zero,offset) + pad;
            foreach (var target in box.Targets)
            {
                if (!box.Grouped && target != from) continue;
                if (target.Renderer != from.Renderer && (!from.Garment || from.Garment != target.Garment)) continue;
                if (target.Geometry.Surface.MayHaveLining(min,max,a,direction,winding,reach,tolerance)) return true;
            }
            return false;
        }

        private IEnumerable<int> RasterBoxTarget(ModelBrushBox box, BoxTarget t, bool reflected, BrushBoxGpuPacket gpu, bool lining = false)
        {
            var geom = t.Geometry;
            var pixelPolygon = new Vector2[12];
            int steps = 0;
            for (int face = 0; face < geom.Triangles.Length / 3; face++)
            {
                if ((face & 63) == 0) yield return 1;
                if (!BoxFaceAllowed(box, t, face)) continue;
                int ia, ib, ic; geom.Surface.GetFaceIndices(face, out ia, out ib, out ic);
                Vector3 a = geom.Positions[ia], ab = geom.Positions[ib] - a, ac = geom.Positions[ic] - a;
                Vector3 va = a, vb = geom.Positions[ib], vc = geom.Positions[ic];
                if (reflected)
                {
                    va = TexturePaintSurface.ReflectPoint(va, box.MirrorOrigin, box.MirrorNormal);
                    vb = TexturePaintSurface.ReflectPoint(vb, box.MirrorOrigin, box.MirrorNormal);
                    vc = TexturePaintSurface.ReflectPoint(vc, box.MirrorOrigin, box.MirrorNormal);
                }
                Vector4 sa = box.View.Project(va), sb = box.View.Project(vb), sc = box.View.Project(vc);
                Vector3 normal = reflected || lining ? TexturePaintGeometryNormals.Unit(Vector3.Cross(ab, ac)) : Vector3.zero;
                Vector3 outward = normal;
                float margin = 0f;
                if (lining)
                {
                    Vector3 facing = box.View.Orthographic ? -box.View.Forward : box.View.Eye - va;
                    Vector3 projectedNormal = reflected ? TexturePaintSurface.ReflectDirection(normal, box.MirrorNormal) : normal;
                    if (Vector3.Dot(projectedNormal, facing) < 0f) { outward = -outward; projectedNormal = -projectedNormal; }
                    Vector4 displacement = box.View.Project(va + projectedNormal * box.Paint.LiningMaximum) - sa;
                    margin = BoxLiningMargin(sa, sb, sc, displacement);
                }
                if (!box.View.Clip(sa, sb, sc, margin)) continue;
                Vector4 sab = sb - sa, sac = sc - sa;
                Vector2 size = new Vector2(t.Width, t.Height);
                Vector2 ua = Vector2.Scale(geom.Transform(geom.UV[ia]), size);
                Vector2 ub = Vector2.Scale(geom.Transform(geom.UV[ib]), size) - ua;
                Vector2 uc = Vector2.Scale(geom.Transform(geom.UV[ic]), size) - ua;
                float det = BoxCross(ub, uc);
                if (Mathf.Abs(det) < 1e-9f) continue;
                if (lining)
                {
                    float pixelRoundoff = .000001f * (1f + ua.magnitude + ub.magnitude + uc.magnitude);
                    float uvError = pixelRoundoff * (ab.magnitude * uc.magnitude + ac.magnitude * ub.magnitude) / Mathf.Abs(det);
                    if (!BoxFaceMayHaveLining(box,t,a,ab,ac,outward,normal,uvError)) continue;
                }
                int n = box.View.Count;
                float y0 = float.PositiveInfinity, y1 = float.NegativeInfinity;
                for (int i = 0; i < n; i++)
                {
                    Vector2 bary = box.View.Polygon[i].Bary;
                    Vector2 pixel = pixelPolygon[i] = ua + bary.x * ub + bary.y * uc;
                    y0 = Mathf.Min(y0, pixel.y); y1 = Mathf.Max(y1, pixel.y);
                }
                if (!geom.Repeat) { y0 = Mathf.Max(0, y0); y1 = Mathf.Min(t.Height, y1); }
                if (y1 <= y0) continue;
                if (y1 - y0 > 32000000f) throw new InvalidOperationException("Reduce repeated texture tiling before selecting this area.");
                int receiver = -1;
                int firstRow = Mathf.FloorToInt(y0), lastRow = Mathf.CeilToInt(y1) - 1;
                long samples = 0;
                for (int row = firstRow; row <= lastRow; row++)
                {
                    if ((++steps & 255) == 0) yield return 1;
                    // Prefer texel centres. For a sub-texel strip, sample the inside of the strip.
                    float py = row + .5f;
                    if (py < y0 || py > y1)
                    {
                        if (Mathf.CeilToInt(y0 - .5f) <= Mathf.FloorToInt(y1 - .5f)) continue;
                        py = (y0 + y1) * .5f;
                        if (Mathf.FloorToInt(py) != row) continue;
                    }
                    float x0 = float.PositiveInfinity, x1 = float.NegativeInfinity;
                    for (int i = 0, j = n - 1; i < n; j = i++)
                    {
                        Vector2 p = pixelPolygon[j], q = pixelPolygon[i];
                        if (py < Mathf.Min(p.y, q.y) || py > Mathf.Max(p.y, q.y)) continue;
                        if (p.y == q.y) { x0 = Mathf.Min(x0, Mathf.Min(p.x, q.x)); x1 = Mathf.Max(x1, Mathf.Max(p.x, q.x)); continue; }
                        float x = p.x + (q.x - p.x) * (py - p.y) / (q.y - p.y);
                        x0 = Mathf.Min(x0, x); x1 = Mathf.Max(x1, x);
                    }
                    if (!geom.Repeat) { x0 = Mathf.Max(0, x0); x1 = Mathf.Min(t.Width, x1); }
                    if (x0 >= x1) continue;
                    if (x1 - x0 > 32000000f) throw new InvalidOperationException("Reduce repeated texture tiling before selecting this area.");
                    int first = Mathf.CeilToInt(x0 - .5f), last = Mathf.FloorToInt(x1 - .5f);
                    bool narrow = first > last;
                    if (narrow) first = last = Mathf.FloorToInt((x0 + x1) * .5f);
                    samples += (long)last - first + 1;
                    if (samples > 32000000L) throw new InvalidOperationException("Reduce repeated texture tiling before selecting this area.");
                    if (gpu != null)
                    {
                        if (receiver < 0) receiver = gpu.AddReceiver(geom.Surface, face, ia, ib, ic, t.Doc,
                            geom.Repeat, sa, sab, sac, a - box.View.Eye, ab, ac, ua, ub, uc);
                        gpu.AddSpan(receiver, first, last, row, narrow ? (x0 + x1) * .5f : first + .5f, py);
                        continue;
                    }
                    for (int col = first; col <= last; col++)
                    {
                        if ((++steps & 255) == 0) yield return 1;
                        Vector2 delta = new Vector2(narrow ? (x0 + x1) * .5f : col + .5f, py) - ua;
                        float v = BoxCross(delta, uc) / det, w = BoxCross(ub, delta) / det;
                        var cutout = geom.Surface.Cutout;
                        // By Claude (0.50.169): a projection also fills the garment's own see-through texels, so the
                        // texture blended at the edge of a cutout shows the image instead of a fringe of the old color.
                        if (cutout != null && box.Projection == null && !cutout.IsVisible(ia, ib, ic, v, w)) continue;
                        Vector4 sp = sa + v * sab + w * sac;
                        Vector2 gui = new Vector2(sp.x / sp.w, sp.y / sp.w);
                        Vector3 point = a + v * ab + w * ac;
                        BrushSurface visibleTree = geom.Surface;
                        int visibleFace = face;
                        if (lining)
                        {
                            BoxTarget shell;
                            TexturePaintSurface.Hit hit;
                            // The shell only supplies the brush position for inside-only strokes.
                            if (!BoxPairedPoint(box, t, face, point, outward, normal, out shell, out hit, box.LiningOnly)) continue;
                            if (reflected)
                            {
                                BoxTarget owner; TexturePaintSurface.Hit match;
                                if (!FindBoxMirror(box, hit, out match, out owner) || (!box.LiningOnly && !BoxFaceAllowed(box, owner, match.Face))) continue;
                                shell = owner; hit = match;
                            }
                            // The falloff follows the visible shell, including at an oblique viewing angle.
                            point = hit.Point; visibleTree = shell.Geometry.Surface; visibleFace = hit.Face;
                            sp = box.View.Project(point);
                            if (sp.w <= 0 || !box.View.InDepth(sp.z)) continue;
                            gui = new Vector2(sp.x / sp.w, sp.y / sp.w);
                            if (!box.View.Box.Contains(gui)) continue;
                        }
                        else if (reflected)
                        {
                            // Walk the destination's texel grid. Forward-only stamping
                            // would leave gaps on a higher-resolution mirrored texture.
                            Vector3 expected = TexturePaintSurface.ReflectPoint(point, box.MirrorOrigin, box.MirrorNormal);
                            if ((point - expected).sqrMagnitude <= 1e-10f) continue;
                            Vector3 reflectedNormal = TexturePaintSurface.ReflectDirection(normal, box.MirrorNormal);
                            Vector3 towards = box.View.Orthographic ? -box.View.Forward : box.View.Eye - expected;
                            if (Vector3.Dot(reflectedNormal, towards) < 0) reflectedNormal = -reflectedNormal;
                            if (OnLastMirrorFace(box, expected, reflectedNormal) && BoxFaceAllowed(box, box.LastMirrorTarget, box.LastMirrorFace))
                            {
                                point = expected; visibleTree = box.LastMirrorTarget.Geometry.Surface; visibleFace = box.LastMirrorFace;
                            }
                            else
                            {
                                TexturePaintSurface.Hit match; BoxTarget owner;
                                var probe = new TexturePaintSurface.Hit { Face = face, Point = point,
                                    Normal = TexturePaintSurface.ReflectDirection(reflectedNormal, box.MirrorNormal) };
                                if (!FindBoxMirror(box, probe, out match, out owner) || !BoxFaceAllowed(box, owner, match.Face)) continue;
                                point = match.Point; visibleTree = owner.Geometry.Surface; visibleFace = match.Face;
                                sp = box.View.Project(point);
                                if (sp.w <= 0) continue;
                                gui = new Vector2(sp.x / sp.w, sp.y / sp.w);
                                if (!box.View.Box.Contains(gui)) continue;
                            }
                        }
                        float cosine = box.View.Orthographic ? 1f : sp.z / Mathf.Max(1e-7f, (point - box.View.Eye).magnitude);
                        if (box.Depth.Hidden(visibleTree, visibleFace, gui, sp.z, cosine) || BoxOverUi(box, gui)) continue;
                        if (box.Closed.Count != 0)
                        {
                            float distance;
                            Ray ray = box.View.VisibleRay(point, out distance);
                            bool blocked = false;
                            foreach (var bounds in box.Closed)
                            {
                                float entry;
                                if (bounds.IntersectRay(ray, out entry) && entry < distance) { blocked = true; break; }
                            }
                            if (blocked) continue;
                        }
                        // By Claude (0.50.167): a projection samples its image at the visible point instead.
                        if (box.Projection != null)
                        {
                            int x = BoxTexel(col, t.Width, geom.Repeat), y = BoxTexel(row, t.Height, geom.Repeat);
                            if (t.ProtectedPixels != null && t.ProtectedPixels[y * t.Width + x]) { box.Paint.LiningBlocked = true; continue; }
                            box.Projection.Mark(t, face, x, y,
                                point, visibleTree, visibleFace, reflected, va, vb, vc, ua, ub, uc);
                            continue;
                        }
                        byte weight = box.Paint == null ? (byte)255 : DragPaintWeight(box.Footprint, gui, box.Paint.Softness);
                        MarkBoxPixel(box, t, BoxTexel(col, t.Width, geom.Repeat), BoxTexel(row, t.Height, geom.Repeat), weight);
                    }
                }
            }
        }
    }
}
