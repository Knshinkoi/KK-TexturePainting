using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.167): Place for a projected image. The 3D Drag paint visibility test
    // (front surfaces from the projector, other meshes blocking, transparency cutouts, the
    // lining and the 3D mirror) decides which texels the projector reaches; each reached
    // texel takes the image at its own point on the model, faded on steep sides. Every
    // reached texture gets one new layer, all in one Undo step. Before anything changes,
    // texture space shared with parts the image does not reach is reported (Warn, then apply).
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class ProjectedTexture
        {
            internal TexturePaintDocument Document;
            internal int Width, Height, Columns;
            internal byte[] Coverage, Pixels, Composite;
            internal readonly Dictionary<int, byte[]> Tiles = new Dictionary<int, byte[]>();
        }

        private sealed class ImageProjectionRun
        {
            internal ImagePlacement Placement;
            internal int Revision;
            internal ImageProjector.Frame Frame;
            internal int SettingsKey;
            internal ulong SelectionKey;
            internal int Bits;
            internal bool Single, Normal, OverAlpha, InSelection, Grouped;
            internal ModelBrushBox Box;
            internal readonly Dictionary<TexturePaintDocument, ProjectedTexture> Textures = new Dictionary<TexturePaintDocument, ProjectedTexture>();
            internal readonly Dictionary<BoxTarget, HashSet<int>> Reached = new Dictionary<BoxTarget, HashSet<int>>();
            internal readonly Dictionary<BoxTarget, HashSet<int>> AllowedFaces = new Dictionary<BoxTarget, HashSet<int>>();
            internal readonly HashSet<BoxTarget> Excluded = new HashSet<BoxTarget>();
            internal readonly Dictionary<BrushSurface, Vector3[]> Normals = new Dictionary<BrushSurface, Vector3[]>();
            internal Action<long> Reserve;
            internal long Tiles, BaseBytes;
            // By Claude (0.50.169): with the 3D mirror, only the image on this side of the mirror plane is
            // used; the mirror pass copies it to the other side (no overlapping second copy).
            internal bool MirrorSplit;
            internal ImageProjectionReach Reach; // By Claude (0.50.171)
            internal Vector3 MirrorOrigin, MirrorNormal;
            internal float MirrorSide = 1f;

            internal bool FaceAllowed(BoxTarget t, int face)
            {
                if (Excluded.Contains(t)) return false;
                HashSet<int> faces;
                if (!AllowedFaces.TryGetValue(t, out faces) || faces == null) return true;
                var s = t.Geometry;
                return faces.Contains(s.SourceFaces == null ? face : s.SourceFaces[face]);
            }

            private void MarkReached(BoxTarget t, int face)
            {
                HashSet<int> faces;
                if (!Reached.TryGetValue(t, out faces)) Reached.Add(t, faces = new HashSet<int>());
                faces.Add(face);
            }

            internal Vector3 NormalAt(BrushSurface tree, int face, Vector3 point)
            {
                Vector3 a, b, c;
                tree.GetWorldTriangle(face, out a, out b, out c);
                Vector3 flat = Vector3.Cross(b - a, c - a);
                Vector3[] normals;
                if (!Normals.TryGetValue(tree, out normals) || normals == null) return flat;
                int ia, ib, ic;
                tree.GetFaceIndices(face, out ia, out ib, out ic);
                if (ia >= normals.Length || ib >= normals.Length || ic >= normals.Length) return flat;
                Vector3 w = ImageProjector.Barycentric(point, a, b, c);
                Vector3 n = normals[ia] * w.x + normals[ib] * w.y + normals[ic] * w.z;
                return n.sqrMagnitude > 1e-12f ? n : flat;
            }

            internal void Mark(BoxTarget t, int face, int x, int y, Vector3 point, BrushSurface visibleTree, int visibleFace, bool reflected,
                Vector3 va, Vector3 vb, Vector3 vc, Vector2 ua, Vector2 ub, Vector2 uc)
            {
                ProjectedTexture texture;
                if (!Textures.TryGetValue(t.Doc, out texture)) return;
                int index = y * texture.Width + x;
                if (texture.Pixels != null && texture.Pixels[index] == 0) return;
                if (MirrorSplit && Vector3.Dot(point - MirrorOrigin, MirrorNormal) * MirrorSide < 0f) return; // By Claude (0.50.169)
                Vector2 image = Frame.Image(point);
                if (image.x < 0f || image.y < 0f || image.x > 1f || image.y > 1f) return;
                var p = Placement;
                float red, green, blue, alpha;
                if (!p.Sample(image.x * p.Width - .5f, image.y * p.Height - .5f, out red, out green, out blue, out alpha)) return;
                float fade = Frame.Fade(NormalAt(visibleTree, visibleFace, point));
                byte coverage = (byte)Mathf.Clamp(Mathf.RoundToInt(alpha * fade * 255f), 0, 255);
                if (coverage == 0) return;
                MarkReached(t, face);
                if (texture.Coverage[index] >= coverage) return;
                int size = TexturePaintDocument.TileSize, key = (y / size) * texture.Columns + x / size;
                byte[] tile;
                if (!texture.Tiles.TryGetValue(key, out tile))
                {
                    if ((Tiles++ & 63) == 0 && Reserve != null) Reserve(BaseBytes + (Tiles + 64) * TexturePaintDocument.TileBytes);
                    tile = new byte[TexturePaintDocument.TileBytes];
                    texture.Tiles.Add(key, tile);
                }
                texture.Coverage[index] = coverage;
                int at = ((y % size) * size + x % size) * 8;
                if (Normal)
                {
                    // Turn the image's directions with the way this texture triangle sits under the image.
                    float cos, sin; bool mirrored;
                    ImageProjector.TextureAxes(Frame, va, vb, vc, ua, ua + ub, ua + uc, out cos, out sin, out mirrored);
                    NormalLayerImage.Store(tile, at, red, green, coverage, cos, sin, false, mirrored, false);
                    return;
                }
                if (Single)
                {
                    int channel = Bits == 1 ? 0 : Bits == 2 ? 1 : Bits == 4 ? 2 : 3;
                    tile[at + channel] = (byte)Mathf.Clamp(Mathf.RoundToInt(red * .2126f + green * .7152f + blue * .0722f), 0, 255);
                    tile[at + 4 + channel] = coverage;
                    return;
                }
                tile[at] = (byte)Mathf.Clamp(Mathf.RoundToInt(red), 0, 255);
                tile[at + 1] = (byte)Mathf.Clamp(Mathf.RoundToInt(green), 0, 255);
                tile[at + 2] = (byte)Mathf.Clamp(Mathf.RoundToInt(blue), 0, 255);
                byte colorCoverage = coverage;
                if (OverAlpha && texture.Composite != null)
                {
                    // "Over" compositing, as Image file does: the image keeps its own colors
                    // even where the texture below is partly transparent.
                    float a = coverage / 255f, below = texture.Composite[index * 4 + 3] / 255f;
                    float result = a + below * (1 - a);
                    colorCoverage = (byte)Mathf.Clamp(Mathf.RoundToInt(result <= 0 ? 0 : a / result * 255), 0, 255);
                    tile[at + 3] = 255; tile[at + 7] = coverage;
                }
                if ((Bits & 1) != 0) tile[at + 4] = colorCoverage;
                if ((Bits & 2) != 0) tile[at + 5] = colorCoverage;
                if ((Bits & 4) != 0) tile[at + 6] = colorCoverage;
            }
        }

        // ---- Shared texture space found before applying ----

        private sealed class ProjectionShare
        {
            internal TexturePaintSurface Surface;
            internal Renderer Renderer;
            internal string Name;
            internal int Pixels;
            internal readonly List<int> Faces = new List<int>();
        }

        private sealed class ProjectionReview
        {
            internal ImageProjectionRun Run;
            internal readonly List<ProjectionShare> Shares = new List<ProjectionShare>();
            internal int Pixels;
        }

        private ImageProjectionRun projectionRun;
        private ProjectionReview projectionReview;
        private int projectionReviewRevision;
        internal const int ProjectionShareMinimum = 32;
        internal const float ProjectionLiningReach = .006f;

        // By Claude (0.50.168): the finished projection waits here for the next Tick. Committing from inside
        // its own job failed: that job still counted as a running paint operation (Busy), so Place never added layers.
        private ImageProjectionRun projectionCommit;

        private bool ProjectionComputing { get { return projectionRun != null || projectionCommit != null; } }

        // From TickImagePlacement: true when it placed (or dropped) a finished projection this frame.
        private bool TickProjectionCommit()
        {
            var run = projectionCommit;
            if (run == null) return false;
            if (placement != run.Placement || placement.Projector == null) { projectionCommit = null; return false; }
            if (placement.Projector.Revision != run.Revision || run.SettingsKey != ProjectionSettingsKey() || !ProjectionSelectionCurrent(run))
            {
                projectionCommit = null;
                Message("The image or its settings changed. Nothing was placed. Press Place again.");
                return false;
            }
            if (Busy || gesture || finishStroke || multiHistory.IsOpen) return false; // wait for the job queue to empty
            projectionCommit = null;
            try { CommitProjection(run); }
            catch (InvalidOperationException ex) { Message("Project image: " + ex.Message); }
            return true;
        }

        private void StartProjectionApply()
        {
            var p = placement;
            if (p == null || p.Projector == null || projectionRun != null) return;
            if (Busy || gesture || finishStroke || multiHistory.IsOpen) throw new InvalidOperationException("Let the current paint operation finish before projecting the image.");
            if (placementInSelection && !ProjectionSelectionReady)
                throw new InvalidOperationException("The selection is empty. Select faces, brush an area or select colors, or turn off Only inside the selection.");
            if (ProjectionReviewCurrent)
            { CommitProjection(projectionReview.Run); return; }
            projectionReview = null;
            Camera camera = Camera.main;
            if (!camera) throw new InvalidOperationException("There is no game camera to project from.");
            var frame = p.Projector.MakeFrame(p);
            var view = ImageProjector.View(frame);
            bool grouped = PaintAcrossCheckedMeshes;
            // By Claude (0.50.171): a wrap already reaches every surface in its band, linings included.
            bool only = ProjectionLiningApplies && LiningPreferences.Only;
            if (only && p.Projector.Reach != ImageProjectionReach.Visible)
                throw new InvalidOperationException("Lining only needs What the projector sees. Check the preview and press Place again.");
            float lining = ProjectionLiningApplies && LiningPreferences.Enabled && p.Projector.Reach != ImageProjectionReach.Wrap ? LiningPreferences.Millimeters * .001f : 0f;
            var b = new ModelBrushBox { Project = activeProject, Renderer = target, Material = SourceMaterial(), Slot = slot, Viewed = document, Camera = camera,
                View = view, Footprint = view.Box, Grouped = grouped, Mirror = showMirror && PaintRoot,
                Paint = new DragPaintSettings { LiningMaximum = lining, LiningOnly = only } };
            if (b.Mirror)
            {
                b.MirrorOrigin = MirrorOrigin; b.MirrorNormal = MirrorNormal;
                b.MirrorRadiusAtUnitDepth = .02f * p.Projector.WorldScale;
            }
            if (grouped)
            {
                CaptureMultiSurfaces();
                CollectMultiBlockers(camera);
                foreach (var item in multiViewTargets) AddBoxTarget(b, item.Surface, item.Document, item);
                b.Blockers = new List<MultiBlocker>(multiBlockers);
            }
            else
            {
                CaptureSurface();
                CollectSingleBlockers(camera, true);
                AddBoxTarget(b, surface, document, null);
                b.Blockers = new List<MultiBlocker>(singleBlockers);
            }
            if (b.Targets.Count == 0) throw new InvalidOperationException("No visible painting target can take the image.");
            if (!PrepareBoxLining(b)) return;
            int bits = ChannelBits;
            var run = new ImageProjectionRun { Placement = p, Revision = p.Projector.Revision, Frame = frame, Bits = bits, Box = b, Grouped = grouped,
                Single = SingleChannelBits(bits) && !p.NormalImage, Normal = p.NormalImage, OverAlpha = (bits & 8) != 0 && !SingleChannelBits(bits),
                InSelection = placementInSelection, SettingsKey = ProjectionSettingsKey(),
                SelectionKey = placementInSelection ? ProjectionSelectionKey(ProjectionSurfaces()) : 0 };
            b.Projection = run;
            run.Reach = p.Projector.Reach; // By Claude (0.50.171)
            if (b.Mirror)
            {
                var split = ProjectionMirrorNow(frame);
                run.MirrorSplit = true; run.MirrorOrigin = split.Origin; run.MirrorNormal = split.Normal; run.MirrorSide = split.Side;
            }
            long bytes = 0;
            foreach (var t in b.Targets)
            {
                var doc = t.Doc;
                // Keep all geometry for depth, lining and shared-UV checks, but don't
                // allocate paint buffers or require spare layers on excluded textures.
                if (run.InSelection && !HasProjectionSelection(t.Geometry, doc))
                {
                    run.Excluded.Add(t);
                    continue;
                }
                if (doc.Layers.Count >= TexturePaintDocument.MaxLayers)
                    throw new InvalidOperationException(LinkedTargetName(doc) + " already has 16 layers. Free a layer or uncheck it first.");
                if (doc.InStroke) throw new InvalidOperationException("Finish the current stroke first.");
                if (doc.HasDirty) doc.RecomposeDirty();
                ProjectedTexture texture;
                if (!run.Textures.TryGetValue(doc, out texture))
                {
                    texture = new ProjectedTexture { Document = doc, Width = doc.Width, Height = doc.Height,
                        Columns = (doc.Width + TexturePaintDocument.TileSize - 1) / TexturePaintDocument.TileSize };
                    run.Textures.Add(doc, texture);
                    bytes += (long)doc.Width * doc.Height * (run.InSelection ? 2 : 1);
                    if (run.InSelection) texture.Pixels = ProjectionPixels(doc);
                }
                if (!run.Normals.ContainsKey(t.Geometry.Surface))
                {
                    run.Normals.Add(t.Geometry.Surface, BakeMore.PointNormals(t.Geometry.Positions, null, t.Geometry.Triangles));
                    bytes += t.Geometry.Positions.LongLength * 12;
                }
                if (run.InSelection && t.Geometry.SelectedFaces.Count > 0)
                    run.AllowedFaces[t] = new HashSet<int>(t.Geometry.SelectedFaces);
            }
            if (run.Textures.Count == 0) throw new InvalidOperationException("None of the checked painting targets has a selection.");
            EnsureWorkspaceGrowth(bytes);
            foreach (var texture in run.Textures.Values)
            {
                texture.Coverage = new byte[checked(texture.Width * texture.Height)];
                if (run.OverAlpha) texture.Composite = texture.Document.Composite;
            }
            b.Depth = new BrushBoxDepth(view);
            run.BaseBytes = bytes;
            run.Reserve = total => EnsureWorkspaceGrowth(total);
            projectionRun = run;
            jobs.Enqueue(RunImageProjection(run).GetEnumerator());
            Message("Projecting " + p.Name + " onto " + run.Textures.Count + (run.Textures.Count == 1 ? " texture…" : " textures…"));
        }

        private bool ProjectionRunCurrent(ImageProjectionRun run)
        {
            return projectionRun == run && placement == run.Placement && placement.Projector != null &&
                placement.Projector.Revision == run.Revision && run.SettingsKey == ProjectionSettingsKey() && active && enabled;
        }

        private IEnumerable<int> RunImageProjection(ImageProjectionRun run)
        {
            var b = run.Box;
            bool finished = false;
            try
            {
                // By Claude (0.50.171): Reach decides what can hide the image. What the projector sees: everything;
                // Through folds: only meshes that are not painting targets; Through to the back and Wrap: nothing.
                bool targetsBlock = run.Reach == ImageProjectionReach.Visible;
                bool othersBlock = targetsBlock || run.Reach == ImageProjectionReach.ThroughFolds;
                if (targetsBlock)
                    foreach (var t in b.Targets)
                        foreach (int step in IndexBoxTree(b, t.Geometry.Surface, 0f)) { if (!ProjectionRunCurrent(run)) yield break; yield return step; }
                if (othersBlock)
                foreach (var blocker in b.Blockers)
                {
                    if (!blocker.Renderer || !blocker.Renderer.enabled || !blocker.Renderer.gameObject.activeInHierarchy ||
                        !BoxIntersectsBounds(b.View, blocker.Bounds)) continue;
                    blocker.Capture();
                    if (blocker.Unreadable) b.Closed.Add(blocker.Bounds);
                    else foreach (int step in IndexBoxTree(b, blocker.Tree,
                        blocker.Tree.UncheckedBodyContact ? BrushSurface.BodyContactDistance : BrushSurface.MeshContactDistance))
                        { if (!ProjectionRunCurrent(run)) yield break; yield return step; }
                    yield return 1;
                }
                var passes = new List<KeyValuePair<bool, bool>>();
                if (!b.LiningOnly)
                {
                    passes.Add(new KeyValuePair<bool, bool>(false, false));
                    if (b.Mirror) passes.Add(new KeyValuePair<bool, bool>(true, false));
                }
                if (b.Paint.LiningMaximum > 0f)
                {
                    passes.Add(new KeyValuePair<bool, bool>(false, true));
                    if (b.Mirror) passes.Add(new KeyValuePair<bool, bool>(true, true));
                }
                bool wrap = run.Reach == ImageProjectionReach.Wrap;
                foreach (var pass in passes)
                    foreach (var t in b.Targets)
                    {
                        if (run.Excluded.Contains(t) || (wrap && pass.Value)) continue;
                        IEnumerator<int> work;
                        try { work = (wrap ? RasterWrapTarget(run, t, pass.Key) : RasterBoxTarget(b, t, pass.Key, null, pass.Value)).GetEnumerator(); }
                        catch (Exception ex) { Message("Could not project the image: " + ex.Message); yield break; }
                        using (work)
                            while (true)
                            {
                                bool more;
                                try { more = work.MoveNext(); }
                                catch (Exception ex) { Message("Could not project the image: " + ex.Message); yield break; }
                                if (!more) break;
                                if (!ProjectionRunCurrent(run)) yield break;
                                yield return work.Current;
                            }
                    }
                b.Depth = null;
                if (!ProjectionRunCurrent(run) || !ProjectionSelectionCurrent(run)) yield break;
                ProjectionReview review = null;
                try { review = FindProjectionShares(run); }
                catch (Exception ex) { Message("Could not check shared texture space: " + ex.Message); }
                finished = true;
                projectionRun = null;
                if (review != null && review.Pixels >= ProjectionShareMinimum)
                {
                    projectionReview = review;
                    projectionReviewRevision = ProjectionSettingsKey();
                    Message("Some parts share texture space with the image. Review them above the 2D view, then apply or go back.");
                }
                else projectionCommit = run; // By Claude (0.50.168): placed by TickProjectionCommit once this job has left the queue
            }
            finally
            {
                if (!finished && projectionRun == run) { projectionRun = null; if (placement != null && placement == run.Placement) Message("The projection was stopped. Nothing was changed."); }
            }
        }

        // By Claude (0.50.171): Wrap around. Every texel of the target's faces is mapped around the wrap
        // axis; nothing hides it and Steep sides does not apply. With the 3D mirror, a second pass reads
        // the image at each texel's mirrored point, so the kept part is copied to the other side.
        private IEnumerable<int> RasterWrapTarget(ImageProjectionRun run, BoxTarget t, bool reflected)
        {
            var s = t.Geometry;
            var tree = s.Surface;
            var box = run.Box;
            Vector2 size = new Vector2(t.Width, t.Height);
            int faces = s.Triangles.Length / 3, steps = 0;
            long samples = 0;
            for (int face = 0; face < faces; face++)
            {
                if ((face & 63) == 0) yield return 1;
                if (!run.FaceAllowed(t, face)) continue;
                int ia, ib, ic; tree.GetFaceIndices(face, out ia, out ib, out ic);
                Vector3 va = s.Positions[ia], vb = s.Positions[ib], vc = s.Positions[ic];
                if (reflected)
                {
                    va = TexturePaintSurface.ReflectPoint(va, box.MirrorOrigin, box.MirrorNormal);
                    vb = TexturePaintSurface.ReflectPoint(vb, box.MirrorOrigin, box.MirrorNormal);
                    vc = TexturePaintSurface.ReflectPoint(vc, box.MirrorOrigin, box.MirrorNormal);
                }
                Vector2 ua = Vector2.Scale(s.Transform(s.UV[ia]), size), ub = Vector2.Scale(s.Transform(s.UV[ib]), size) - ua,
                    uc = Vector2.Scale(s.Transform(s.UV[ic]), size) - ua;
                float det = BoxCross(ub, uc);
                if (Mathf.Abs(det) < 1e-9f) continue;
                float x0 = Mathf.Min(0f, Mathf.Min(ub.x, uc.x)) + ua.x, x1 = Mathf.Max(0f, Mathf.Max(ub.x, uc.x)) + ua.x;
                float y0 = Mathf.Min(0f, Mathf.Min(ub.y, uc.y)) + ua.y, y1 = Mathf.Max(0f, Mathf.Max(ub.y, uc.y)) + ua.y;
                if (!s.Repeat) { x0 = Mathf.Max(0f, x0); y0 = Mathf.Max(0f, y0); x1 = Mathf.Min(t.Width, x1); y1 = Mathf.Min(t.Height, y1); }
                int firstX = Mathf.CeilToInt(x0 - .5f), lastX = Mathf.FloorToInt(x1 - .5f), firstY = Mathf.CeilToInt(y0 - .5f), lastY = Mathf.FloorToInt(y1 - .5f);
                if (lastX < firstX || lastY < firstY) continue;
                samples += ((long)lastX - firstX + 1) * ((long)lastY - firstY + 1);
                if (samples > 64000000L) throw new InvalidOperationException("Reduce repeated texture tiling before wrapping this image.");
                for (int row = firstY; row <= lastY; row++)
                {
                    if ((++steps & 63) == 0) yield return 1;
                    for (int col = firstX; col <= lastX; col++)
                    {
                        Vector2 delta = new Vector2(col + .5f, row + .5f) - ua;
                        float v = BoxCross(delta, uc) / det, w = BoxCross(ub, delta) / det;
                        if (v < 0f || w < 0f || v + w > 1f) continue;
                        Vector3 point = va + v * (vb - va) + w * (vc - va);
                        run.Mark(t, face, BoxTexel(col, t.Width, s.Repeat), BoxTexel(row, t.Height, s.Repeat), point, tree, face, reflected, va, vb, vc, ua, ub, uc);
                    }
                }
            }
        }

        // The texels the image reaches that are also used by faces it does not reach. Faces
        // just behind a reached face (a lining) are skipped: painting the outside should show there.
        private ProjectionReview FindProjectionShares(ImageProjectionRun run)
        {
            var review = new ProjectionReview { Run = run };
            foreach (var t in run.Box.Targets)
            {
                ProjectedTexture texture;
                if (!run.Textures.TryGetValue(t.Doc, out texture) || texture.Tiles.Count == 0) continue;
                HashSet<int> reached;
                run.Reached.TryGetValue(t, out reached);
                var s = t.Geometry;
                var tree = s.Surface;
                var near = new List<int>();
                ProjectionShare share = null;
                int faceCount = s.Triangles.Length / 3;
                for (int face = 0; face < faceCount; face++)
                {
                    if (reached != null && reached.Contains(face)) continue;
                    int count = CountWrittenInFace(texture, s, face);
                    if (count == 0) continue;
                    if (reached != null && reached.Count > 0 && tree != null)
                    {
                        Vector3 a, b, c; tree.GetWorldTriangle(face, out a, out b, out c);
                        near.Clear();
                        tree.QuerySphere((a + b + c) / 3f, ProjectionLiningReach * run.Placement.Projector.WorldScale, near);
                        bool lining = false;
                        foreach (int other in near) if (reached.Contains(other)) { lining = true; break; }
                        if (lining) continue;
                    }
                    if (share == null)
                    {
                        share = new ProjectionShare { Surface = s, Renderer = t.Renderer, Name = t.Renderer ? t.Renderer.name : "a mesh" };
                        review.Shares.Add(share);
                    }
                    share.Faces.Add(face);
                    share.Pixels += count;
                    review.Pixels += count;
                }
            }
            return review;
        }

        private static int CountWrittenInFace(ProjectedTexture texture, TexturePaintSurface s, int face)
        {
            int w = texture.Width, h = texture.Height, t = face * 3;
            Vector2 a = s.Transform(s.UV[s.Triangles[t]]), b = s.Transform(s.UV[s.Triangles[t + 1]]), c = s.Transform(s.UV[s.Triangles[t + 2]]);
            float det = (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
            if (Mathf.Abs(det) < 1e-12f || float.IsNaN(det) || float.IsInfinity(det)) return 0;
            int x0 = Mathf.FloorToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x)) * w), x1 = Mathf.CeilToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x)) * w);
            int y0 = Mathf.FloorToInt(Mathf.Min(a.y, Mathf.Min(b.y, c.y)) * h), y1 = Mathf.CeilToInt(Mathf.Max(a.y, Mathf.Max(b.y, c.y)) * h);
            if (((long)x1 - x0 + 1) * ((long)y1 - y0 + 1) > 4000000) return 0;
            int count = 0;
            for (int y = y0; y <= y1; y++)
                for (int x = x0; x <= x1; x++)
                {
                    if (!s.Repeat && (x < 0 || y < 0 || x >= w || y >= h)) continue;
                    float px = (x + .5f) / w, py = (y + .5f) / h;
                    float v = ((px - a.x) * (c.y - a.y) - (py - a.y) * (c.x - a.x)) / det;
                    float u = ((b.x - a.x) * (py - a.y) - (b.y - a.y) * (px - a.x)) / det;
                    if (v < 0 || u < 0 || v + u > 1) continue;
                    int mx = x % w; if (mx < 0) mx += w;
                    int my = y % h; if (my < 0) my += h;
                    if (texture.Coverage[my * w + mx] != 0) count++;
                }
            return count;
        }

        // ---- Commit: one new layer per reached texture, one Undo ----

        private void CommitProjection(ImageProjectionRun run)
        {
            var p = run.Placement;
            if (placement != p || p.Projector == null) return;
            if (Busy || gesture || finishStroke || multiHistory.IsOpen) throw new InvalidOperationException("Let the current paint operation finish before placing the image.");
            var docs = new List<TexturePaintDocument>();
            var installs = new List<Action>();
            var targetsWithLayers = new List<ProjectedTexture>();
            foreach (var texture in run.Textures.Values)
            {
                RemoveEmptyProjectionTiles(texture.Tiles);
                if (texture.Tiles.Count == 0) continue;
                if (texture.Document.Width != texture.Width || texture.Document.Height != texture.Height)
                    throw new InvalidOperationException("A texture changed size while the image was projected. Project again.");
                targetsWithLayers.Add(texture);
            }
            if (targetsWithLayers.Count == 0)
            {
                projectionReview = null;
                if (run.Box.LiningOnly)
                {
                    if (run.Box.Paint.LiningBlocked) NoteSharedLining();
                    else NoteLiningMiss();
                    return;
                }
                throw new InvalidOperationException(run.InSelection
                    ? "The image does not reach any selected part of the checked targets. Move it over the selection first."
                    : "The image does not reach any visible part of the painting targets. Move it onto the model first.");
            }
            string linkId = null; int number = 0;
            if (targetsWithLayers.Count >= 2 && LinkingCheckedLayers && activeProject != null)
            {
                number = activeProject.NextLinkGroupNumber();
                linkId = Guid.NewGuid().ToString("N");
            }
            long bytes = 0;
            foreach (var texture in targetsWithLayers)
            {
                long added;
                try { installs.Add(texture.Document.PrepareProjectedLayer(p.Name, texture.Tiles, linkId, number, out added)); }
                catch (InvalidOperationException ex) { throw new InvalidOperationException(LinkedTargetName(texture.Document) + " — " + ex.Message, ex); }
                bytes += added;
                docs.Add(texture.Document);
            }
            EnsureWorkspaceGrowth(bytes);
            FlushSelectionRecord();
            if (run.Grouped) multiHistory.ApplyPreparedResizes(docs, installs, HistoryDocument);
            else foreach (var install in installs) install();
            if (linkId != null) activeProject.LastLinkGroupNumber = number;
            nextUpload = 0;
            InvalidateWorkGarments();
            string name = p.Name;
            projectionReview = null;
            EndImagePlacement();
            Message("Projected " + name + (docs.Count == 1 ? " onto a new layer." : " onto " + docs.Count + " textures, one new layer each" + (linkId != null ? " (Linked #" + number + ")" : "") + ".") + " Undo removes " + (docs.Count == 1 ? "it." : "them all."));
        }

        private static void RemoveEmptyProjectionTiles(Dictionary<int, byte[]> tiles)
        {
            var empty = new List<int>();
            foreach (var pair in tiles)
            {
                bool any = false; byte[] tile = pair.Value;
                for (int i = 0; i < tile.Length && !any; i += 8) any = tile[i + 4] != 0 || tile[i + 5] != 0 || tile[i + 6] != 0 || tile[i + 7] != 0;
                if (!any) empty.Add(pair.Key);
            }
            foreach (int key in empty) tiles.Remove(key);
        }
    }

    internal sealed partial class TexturePaintDocument
    {
        // By Claude (0.50.167): one projected image layer on top, prepared before any texture
        // of the projection changes so all of them install together as one Undo step.
        internal Action PrepareProjectedLayer(string name, Dictionary<int, byte[]> tiles, string linkId, int linkNumber, out long added)
        {
            if (tiles == null || tiles.Count == 0) throw new InvalidOperationException("the image does not reach this texture");
            if (InStroke || HasPendingOpacity || (Companion != null && (Companion.InStroke || Companion.HasPendingOpacity)))
                throw new InvalidOperationException("finish the current stroke or layer adjustment first");
            if (Layers.Count >= MaxLayers || (Companion != null && Companion.Layers.Count >= MaxLayers))
                throw new InvalidOperationException("this texture already has 16 layers");
            added = (long)tiles.Count * TileBytes;
            var layer = new TexturePaintLayer(name) { Imported = true, LinkGroupId = linkId, LinkGroupNumber = linkId == null ? 0 : linkNumber };
            foreach (var pair in tiles) layer.Tiles.Add(pair.Key, pair.Value);
            layer.ContentPixels = -1;
            var change = MakeBakeLayerChange(null, layer);
            change.ActionName = "Project " + name;
            if (Companion != null) change.Linked = Companion.MakeBakeLayerChange(null, layer.EmptyCompanion());
            if (MemoryAllowance != null && !MemoryAllowance(added)) throw new InvalidOperationException("the painting memory limit is reached");
            Action install = PrepareResizeInstallation(change);
            var node = new LinkedListNode<Change>(change);
            return delegate { install(); Push(change, node); };
        }
    }
}
