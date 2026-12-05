using System;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.35): single-mesh painting looked for the painted mesh only,
    // so a pointer over the body (for example in the neckline) found the inside
    // of the garment's back through the body and painted it. Like multi-mesh
    // painting, every other visible mesh now blocks the brush's ray. Tight
    // clothing still paints: the body uses the same contact allowance as
    // multi-mesh painting, and holes in other meshes' alpha let the ray through.
    internal sealed partial class TexturePaintingPanel
    {
        private readonly System.Collections.Generic.List<MultiBlocker> singleBlockers = new System.Collections.Generic.List<MultiBlocker>();
        private Renderer singleBlockerTarget;
        private BrushSurface singleBlockerSurface;
        private bool singleBlockersForSelection;
        private int singleBlockerSlot = -1, singleBlockerLayers, singleBlockerRevision = -1;
        private readonly System.Collections.Generic.HashSet<long> singleBlockerKept = new System.Collections.Generic.HashSet<long>(); // By Claude (0.43.43)

        private void InvalidateSingleBlockers() { singleBlockerSurface = null; singleBlockers.Clear(); }

        private void CollectSingleBlockers(Camera camera, bool forSelection = false)
        {
            BrushSurface own = surface == null ? null : surface.Surface;
            if (own != null && own == singleBlockerSurface && own.Revision == singleBlockerRevision && singleBlockerTarget == target &&
                singleBlockerSlot == slot && singleBlockerLayers == camera.cullingMask && singleBlockersForSelection == forSelection) return;
            // By Claude (0.43.43): a mesh once found near this target stays a blocker until
            // the target changes. Hair or clothing swinging across the edge of the range
            // (physics runs while the camera is moved) changed the set and forced a full
            // GPU scene rebuild on the next stroke.
            if (singleBlockerTarget != target || singleBlockerSlot != slot) singleBlockerKept.Clear();
            singleBlockerSurface = own; singleBlockerRevision = own == null ? -1 : own.Revision;
            singleBlockerTarget = target; singleBlockerSlot = slot; singleBlockerLayers = camera.cullingMask;
            singleBlockersForSelection = forSelection;
            singleBlockers.Clear();
            // By Claude (0.43.41): only meshes near the painted one can come between it and
            // the camera in practice (arms, hair, clothing layered over it). Far accessories
            // and the rest of the outfit no longer have to be baked and sent to the GPU.
            Bounds near = surface != null ? surface.Bounds : new Bounds();
            // A selection ray can be blocked by a distant accessory too.
            bool limit = !forSelection && surface != null && near.size.sqrMagnitude > 0;
            if (limit) near.Expand(Mathf.Max(near.size.x, Mathf.Max(near.size.y, near.size.z)) + .1f);
            foreach (var entry in targets)
            {
                var renderer = entry.Renderer;
                if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy ||
                    (camera.cullingMask & (1 << renderer.gameObject.layer)) == 0) continue;
                long rendererKey = (long)renderer.GetInstanceID() << 32;
                if (limit && !near.Intersects(renderer.bounds) && !singleBlockerKept.Contains(rendererKey)) continue;
                if (!forSelection) singleBlockerKept.Add(rendererKey);
                var skin = renderer as SkinnedMeshRenderer;
                var filter = skin ? null : renderer.GetComponent<MeshFilter>();
                var mesh = skin ? skin.sharedMesh : filter ? filter.sharedMesh : null;
                if (!mesh) continue;
                var materials = renderer.sharedMaterials;
                int paintedSubmesh = renderer == target ? PaintingMeshIdentity.SubmeshForMaterial(mesh, slot) : -1;
                for (int i = 0; i < materials.Length; i++)
                {
                    int submesh = PaintingMeshIdentity.SubmeshForMaterial(mesh, i);
                    if (submesh < 0 || submesh == paintedSubmesh) continue;
                    if (!PaintSurfaceVisibility.DrawsPaintSurface(renderer, materials[i]) || mesh.GetTopology(submesh) != MeshTopology.Triangles) continue;
                    long key = ((long)renderer.GetInstanceID() << 32) | (uint)i;
                    MultiBlocker blocker;
                    if (!multiBlockerCache.TryGetValue(key, out blocker) || blocker.Mesh != mesh || blocker.Renderer != renderer)
                        multiBlockerCache[key] = blocker = new MultiBlocker { Painter = this, Renderer = renderer, Mesh = mesh, Slot = i };
                    blocker.Material = materials[i];
                    blocker.Bounds = renderer.bounds;
                    blocker.Captured = false; // re-baked once in the current pose when first needed
                    singleBlockers.Add(blocker);
                }
            }
        }

        // True when another visible mesh is in front of the painted surface along this ray.
        private bool BehindOtherMesh(Ray ray, float limit, bool precise = false)
        {
            foreach (var blocker in singleBlockers)
            {
                float enter;
                if (!blocker.Renderer || !blocker.Renderer.enabled || !blocker.Renderer.gameObject.activeInHierarchy ||
                    !blocker.Bounds.IntersectRay(ray, out enter) || enter > limit) continue;
                if (blocker.BlocksRay(ray, limit, precise)) return true;
            }
            return false;
        }

        // ---- By Claude (0.43.36): per-texel blocking inside a single-mesh dab ----
        // Multi-mesh painting rejects each texel hidden behind another mesh; single-
        // mesh painting checked only the painted mesh itself. Both CPU and GPU single-
        // mesh strokes now use the same rule and the same contact allowances.

        private sealed class SingleDabOcclusion
        {
            private readonly System.Collections.Generic.List<BrushSurface> trees = new System.Collections.Generic.List<BrushSurface>();
            private readonly System.Collections.Generic.List<Bounds> closed = new System.Collections.Generic.List<Bounds>();
            private readonly Vector3 eye;
            internal bool Empty { get { return trees.Count == 0 && closed.Count == 0; } }
            internal SingleDabOcclusion(TexturePaintingPanel panel, PaintSample sample, float reach)
            {
                eye = sample.View;
                Vector3 delta = sample.Hit.Point - eye;
                float end = delta.magnitude;
                Vector3 axis = delta / Mathf.Max(.000001f, end);
                foreach (var blocker in panel.singleBlockers)
                {
                    if (!blocker.Renderer || !blocker.Renderer.enabled || !blocker.Renderer.gameObject.activeInHierarchy ||
                        !InDabCone(blocker.Bounds, eye, axis, end, reach)) continue;
                    blocker.Capture();
                    if (blocker.Unreadable) closed.Add(blocker.Bounds);
                    else trees.Add(blocker.Tree);
                }
            }
            internal bool Blocks(Vector3 point, ref BrushSurface.TexelFootprint footprint)
            {
                Vector3 delta = point - eye; float distance = delta.magnitude;
                if (distance <= 0f) return true;
                Ray ray = new Ray(eye, delta / distance);
                float limit = distance - .000015f;
                foreach (var tree in trees) if (tree.BlocksUncheckedPaint(ray, limit)) return true;
                foreach (var box in closed) { float enter; if (RayEntersBox(box, ray, out enter) && enter < limit) return true; }
                return false;
            }
            // By Claude (0.43.40): plain-math ray/box test (same result as
            // Bounds.IntersectRay), safe on the background selection thread.
            private static bool RayEntersBox(Bounds box, Ray ray, out float enter)
            {
                Vector3 lo = box.min, hi = box.max, o = ray.origin, d = ray.direction;
                float near = float.NegativeInfinity, far = float.PositiveInfinity; enter = 0;
                for (int axis = 0; axis < 3; axis++)
                {
                    float origin = o[axis], dir = d[axis], min = lo[axis], max = hi[axis];
                    if (Math.Abs(dir) < 1e-12f) { if (origin < min || origin > max) return false; continue; }
                    float t0 = (min - origin) / dir, t1 = (max - origin) / dir;
                    if (t0 > t1) { float s = t0; t0 = t1; t1 = s; }
                    if (t0 > near) near = t0; if (t1 < far) far = t1;
                    if (near > far || far < 0) return false;
                }
                enter = near < 0 ? 0 : near; // starting inside the box counts as blocked, as before
                return true;
            }
        }

        // The CPU single-mesh dab's texel test; null when nothing can block it.
        private TexturePaintSurface.TexelBlocked SingleTexelBlocker(PaintSample sample, TextureBrushShape shape)
        {
            if (PaintAcrossCheckedMeshes || singleBlockers.Count == 0) return null;
            var occlusion = new SingleDabOcclusion(this, sample, sample.Radius * (shape == null ? 1f : 1.414214f) * 2f);
            return occlusion.Empty ? null : (TexturePaintSurface.TexelBlocked)occlusion.Blocks;
        }

        // GPU: the painted mesh's own scene with the other meshes appended as
        // blocker-only faces (helper 2026-11-14c, flag 131072). Rebuilt only when a
        // mesh, the pose or a contact allowance changes.
        // By Claude (0.43.41): one cache per painted mesh (the main texture and the
        // linked overtex1 used to evict each other and rebuild on every stroke), and a
        // fast refresh when only the pose moved: same meshes and alpha masks keep the
        // alpha analysis and only copy positions into one of two reused buffers.
        private sealed class SingleSceneCache
        {
            internal TexturePaintGpuNative.SurfaceTriangle[] Own, Triangles, Spare;
            internal PaintGpuScene Scene;
            internal readonly System.Collections.Generic.List<BrushSurface> Trees = new System.Collections.Generic.List<BrushSurface>();
            internal readonly System.Collections.Generic.List<int> Revisions = new System.Collections.Generic.List<int>();
            internal readonly System.Collections.Generic.List<PaintCutout> Cutouts = new System.Collections.Generic.List<PaintCutout>();
            internal readonly System.Collections.Generic.List<Bounds> Closed = new System.Collections.Generic.List<Bounds>();
            internal PaintCutout OwnCutout; internal BrushSurface OwnSurface;
            internal float Body = -1, Mesh = -1;
            internal int Version; // By Claude (0.43.42): increases with every full (layout) rebuild
        }
        // By Claude (0.43.42): the layout of the scene SingleGpuScene just returned (null:
        // the plain own-surface scene). Read by PrepareGpuTarget to choose refit or upload.
        private object singleSceneLayout; private int singleSceneVersion;
        private readonly System.Collections.Generic.Dictionary<TexturePaintSurface, SingleSceneCache> singleScenes = new System.Collections.Generic.Dictionary<TexturePaintSurface, SingleSceneCache>();
        // By Claude (0.43.44): diagnostic. Names the first differences that forced a full
        // blocker-scene rebuild and appends one line to
        // BepInEx\ClothingFitProfiler\scene-rebuilds.txt (kept under ~256 KB).
        // By Claude (0.43.45): blocker names in the diagnostic lines.
        private static string BlockerName(System.Collections.Generic.List<MultiBlocker> used, int i)
        {
            if (used == null || i < 0 || i >= used.Count || !used[i].Renderer) return "#" + i;
            return "#" + i + " " + used[i].Renderer.name + " slot " + used[i].Slot;
        }
        private static string SingleMaskChanges(SingleSceneCache cache, TexturePaintSurface geometry,
            System.Collections.Generic.List<BrushSurface> trees, System.Collections.Generic.List<MultiBlocker> used)
        {
            var parts = new System.Collections.Generic.List<string>();
            if (cache.OwnCutout != geometry.Surface.Cutout) parts.Add("own mesh");
            for (int i = 0; i < trees.Count && parts.Count < 6; i++) if (cache.Cutouts[i] != trees[i].Cutout) parts.Add(BlockerName(used, i));
            return "alpha masks moved (" + String.Join(", ", parts.ToArray()) + ")";
        }
        private string SingleSceneRebuildReason(SingleSceneCache cache, TexturePaintSurface geometry, TexturePaintGpuNative.SurfaceTriangle[] ownTriangles,
            System.Collections.Generic.List<BrushSurface> trees, System.Collections.Generic.List<Bounds> closed, System.Collections.Generic.List<MultiBlocker> used)
        {
            var parts = new System.Collections.Generic.List<string>();
            if (cache.Triangles == null) parts.Add("no previous scene");
            if (cache.OwnSurface != geometry.Surface) parts.Add("own picking surface replaced");
            if (cache.OwnCutout != geometry.Surface.Cutout) parts.Add("own alpha mask replaced");
            if (cache.Own != null && cache.Own.Length != ownTriangles.Length) parts.Add("own face count " + cache.Own.Length + "->" + ownTriangles.Length);
            if (cache.Body != BrushSurface.BodyContactDistance || cache.Mesh != BrushSurface.MeshContactDistance) parts.Add("contact allowance changed");
            if (cache.Closed.Count != closed.Count) parts.Add("unreadable meshes " + cache.Closed.Count + "->" + closed.Count);
            if (cache.Trees.Count != trees.Count) parts.Add("blocker count " + cache.Trees.Count + "->" + trees.Count);
            int n = Math.Min(cache.Trees.Count, trees.Count), shown = 0;
            for (int i = 0; i < n && shown < 4; i++)
            {
                if (cache.Trees[i] != trees[i]) { parts.Add("blocker " + BlockerName(used, i) + " replaced"); shown++; }
                else if (cache.Cutouts[i] != trees[i].Cutout) { parts.Add("blocker " + BlockerName(used, i) + " alpha mask replaced"); shown++; }
            }
            return parts.Count == 0 ? "unknown" : String.Join("; ", parts.ToArray());
        }
        private static void LogSceneRebuild(string reason, bool full)
        {
            try
            {
                string folder = System.IO.Path.Combine(BepInEx.Paths.BepInExRootPath, "ClothingFitProfiler");
                System.IO.Directory.CreateDirectory(folder);
                string path = System.IO.Path.Combine(folder, "scene-rebuilds.txt");
                if (System.IO.File.Exists(path) && new System.IO.FileInfo(path).Length > 256 * 1024) System.IO.File.WriteAllText(path, "");
                System.IO.File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", System.Globalization.CultureInfo.InvariantCulture) +
                    "  frame " + Time.frameCount + (full ? "  full blocker-scene rebuild: " : "  quick refit, no rebuild: ") + reason + "\r\n");
            }
            catch (System.IO.IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        private static readonly int[] SingleBoxFaces = {
            0,2,6, 0,6,4, 1,5,7, 1,7,3, 0,4,5, 0,5,1,
            2,3,7, 2,7,6, 0,1,3, 0,3,2, 4,6,7, 4,7,5 };

        private PaintGpuScene SingleGpuScene(TexturePaintSurface geometry, out bool blocking)
        {
            blocking = false; singleSceneLayout = null;
            PaintGpuScene own = geometry.PrepareGpuScene();
            if (PaintAcrossCheckedMeshes || !TexturePaintGpuNative.SupportsForeignBlockers || (geometry != surface && geometry != companionSurface)) return own;
            var camera = Camera.main;
            if (!camera) return own;
            CollectSingleBlockers(camera);
            var trees = new System.Collections.Generic.List<BrushSurface>(); var closed = new System.Collections.Generic.List<Bounds>();
            var blockersUsed = new System.Collections.Generic.List<MultiBlocker>(); // By Claude (0.43.45): names for the diagnostic file
            foreach (var blocker in singleBlockers)
            {
                if (!blocker.Renderer || !blocker.Renderer.enabled || !blocker.Renderer.gameObject.activeInHierarchy) continue;
                blocker.Capture();
                if (blocker.Unreadable) closed.Add(blocker.Bounds); else { trees.Add(blocker.Tree); blockersUsed.Add(blocker); }
            }
            if (trees.Count == 0 && closed.Count == 0) return own;
            blocking = true;
            SingleSceneCache cache;
            string reason = null; // By Claude (0.43.44): why a full rebuild happens (diagnostic file)
            if (!singleScenes.TryGetValue(geometry, out cache))
            {
                // Only the current main and linked meshes are kept.
                var stale = new System.Collections.Generic.List<TexturePaintSurface>();
                foreach (var key in singleScenes.Keys) if (key != surface && key != companionSurface) stale.Add(key);
                foreach (var key in stale) singleScenes.Remove(key);
                singleScenes[geometry] = cache = new SingleSceneCache();
                reason = "new surface object for " + (target ? target.name : "?") + " (" + stale.Count + " older cache entries dropped)";
            }
            // Same faces in the same order: same meshes, unreadable boxes and allowances.
            bool sameFaces = cache.Triangles != null && cache.OwnSurface == geometry.Surface &&
                cache.Own != null && cache.Own.Length == own.Triangles.Length && cache.Trees.Count == trees.Count && cache.Closed.Count == closed.Count &&
                cache.Body == BrushSurface.BodyContactDistance && cache.Mesh == BrushSurface.MeshContactDistance;
            for (int i = 0; sameFaces && i < trees.Count; i++) sameFaces = cache.Trees[i] == trees[i];
            bool layout = sameFaces && cache.OwnCutout == geometry.Surface.Cutout;
            for (int i = 0; layout && i < trees.Count; i++) layout = cache.Cutouts[i] == trees[i].Cutout;
            // By Claude (0.43.45): only alpha masks changed. After every camera turn two
            // blockers got a new alpha mask object (0.43.44 diagnostic: "blocker alpha mask
            // replaced"; most likely the eyes, which follow the camera by moving their
            // texture offset). Their faces are the same, so the helper refits and swaps
            // alpha data instead of a full rebuild of the GPU search tree.
            System.Collections.Generic.List<BrushSurface> maskSurfaces = null;
            if (sameFaces && !layout && TexturePaintGpuNative.SupportsAlphaRefit && cache.Scene.HasAlpha)
            {
                maskSurfaces = new System.Collections.Generic.List<BrushSurface>(trees.Count + 1);
                maskSurfaces.Add(geometry.Surface); maskSurfaces.AddRange(trees);
                if (!PaintGpuScene.AnyCutout(maskSurfaces)) maskSurfaces = null;
            }
            // By Claude (0.43.43): unreadable meshes' boxes move with the pose; that is a
            // position change (refreshed below), not a different layout.
            if (layout || maskSurfaces != null)
            {
                singleSceneLayout = cache; singleSceneVersion = cache.Version;
                bool moved = cache.Own != own.Triangles;
                for (int i = 0; !moved && i < trees.Count; i++) moved = cache.Revisions[i] != trees[i].Revision;
                for (int i = 0; !moved && i < closed.Count; i++) moved = !cache.Closed[i].center.Equals(closed[i].center) || !cache.Closed[i].extents.Equals(closed[i].extents);
                if (!moved && maskSurfaces == null) return cache.Scene;
                if (moved) RefreshSingleScenePositions(cache, own, trees, closed);
                if (maskSurfaces == null) { cache.Scene = cache.Scene.WithTriangles(cache.Triangles); return cache.Scene; }
                var before = new System.Collections.Generic.List<PaintCutout>(maskSurfaces.Count);
                before.Add(cache.OwnCutout); before.AddRange(cache.Cutouts);
                LogSceneRebuild(SingleMaskChanges(cache, geometry, trees, blockersUsed), false);
                cache.Scene = new PaintGpuScene(cache.Triangles, maskSurfaces, cache.Scene, before);
                cache.OwnCutout = geometry.Surface.Cutout;
                cache.Cutouts.Clear(); foreach (var tree in trees) cache.Cutouts.Add(tree.Cutout);
                return cache.Scene;
            }
            if (reason == null) reason = SingleSceneRebuildReason(cache, geometry, own.Triangles, trees, closed, blockersUsed);
            LogSceneRebuild(reason, true);
            return SingleSceneRebuild(cache, geometry, own, trees, closed);
        }

        // Fast refresh: new positions in the other buffer (a new reference makes the GPU re-upload it).
        private static void RefreshSingleScenePositions(SingleSceneCache cache, PaintGpuScene own,
            System.Collections.Generic.List<BrushSurface> trees, System.Collections.Generic.List<Bounds> closed)
        {
            {
                var next = cache.Spare != null && cache.Spare.Length == cache.Triangles.Length ? cache.Spare : new TexturePaintGpuNative.SurfaceTriangle[cache.Triangles.Length];
                Array.Copy(own.Triangles, next, own.Triangles.Length);
                int at = own.Triangles.Length;
                var mark = new Vector2(-1e30f, 0);
                foreach (var tree in trees)
                {
                    bool isBody = tree.UncheckedBodyContact;
                    tree.CopyWorldTriangles(next, at, new Vector2(isBody ? -1 : 0, isBody ? BrushSurface.BodyContactDistance : BrushSurface.MeshContactDistance), mark);
                    at += tree.FaceCount;
                }
                var boxCorners = new Vector3[8];
                foreach (var bounds in closed)
                {
                    Vector3 lo = bounds.min, hi = bounds.max;
                    for (int j = 0; j < 8; j++) boxCorners[j] = new Vector3((j & 1) == 0 ? lo.x : hi.x, (j & 2) == 0 ? lo.y : hi.y, (j & 4) == 0 ? lo.z : hi.z);
                    for (int j = 0; j < SingleBoxFaces.Length; j += 3)
                    {
                        next[at].A = boxCorners[SingleBoxFaces[j]]; next[at].B = boxCorners[SingleBoxFaces[j + 1]]; next[at].C = boxCorners[SingleBoxFaces[j + 2]];
                        next[at].Ua = new Vector2(0, BrushSurface.MeshContactDistance); next[at].Ub = Vector2.zero; next[at].Uc = mark; next[at++].Selected = 0;
                    }
                }
                cache.Closed.Clear(); cache.Closed.AddRange(closed);
                cache.Spare = cache.Triangles; cache.Triangles = next; cache.Own = own.Triangles;
                for (int i = 0; i < trees.Count; i++) cache.Revisions[i] = trees[i].Revision;
            }
        }

        private PaintGpuScene SingleSceneRebuild(SingleSceneCache cache, TexturePaintSurface geometry, PaintGpuScene own,
            System.Collections.Generic.List<BrushSurface> trees, System.Collections.Generic.List<Bounds> closed)
        {
            int count = own.Triangles.Length;
            foreach (var tree in trees) count = checked(count + tree.FaceCount);
            count = checked(count + 12 * closed.Count);
            if (count > 2000000) return own; // the GPU scene limit; the painted mesh still checks itself
            // By Claude (0.43.42): reuse the spare buffer when the size fits; a fresh
            // multi-megabyte array here could set off a long garbage-collection pause.
            var scene = cache.Spare != null && cache.Spare.Length == count && cache.Spare != cache.Triangles ? cache.Spare : new TexturePaintGpuNative.SurfaceTriangle[count];
            Array.Copy(own.Triangles, scene, own.Triangles.Length);
            int cursor = own.Triangles.Length;
            var marker = new Vector2(-1e30f, 0);
            foreach (var tree in trees)
            {
                bool body = tree.UncheckedBodyContact;
                tree.CopyWorldTriangles(scene, cursor, new Vector2(body ? -1 : 0, body ? BrushSurface.BodyContactDistance : BrushSurface.MeshContactDistance), marker);
                cursor += tree.FaceCount;
            }
            var corners = new Vector3[8];
            foreach (var bounds in closed)
            {
                Vector3 lo = bounds.min, hi = bounds.max;
                for (int j = 0; j < 8; j++) corners[j] = new Vector3((j & 1) == 0 ? lo.x : hi.x, (j & 2) == 0 ? lo.y : hi.y, (j & 4) == 0 ? lo.z : hi.z);
                for (int j = 0; j < SingleBoxFaces.Length; j += 3)
                {
                    scene[cursor].A = corners[SingleBoxFaces[j]]; scene[cursor].B = corners[SingleBoxFaces[j + 1]]; scene[cursor].C = corners[SingleBoxFaces[j + 2]];
                    scene[cursor].Ua = new Vector2(0, BrushSurface.MeshContactDistance); scene[cursor].Ub = Vector2.zero; scene[cursor].Uc = marker; scene[cursor++].Selected = 0;
                }
            }
            var surfaces = new System.Collections.Generic.List<BrushSurface>(trees.Count + 1);
            surfaces.Add(geometry.Surface); surfaces.AddRange(trees);
            cache.Scene = new PaintGpuScene(scene, surfaces);
            cache.Spare = cache.Triangles != null && cache.Triangles.Length == count ? cache.Triangles : null;
            cache.Own = own.Triangles; cache.Triangles = scene;
            unchecked { cache.Version++; }
            singleSceneLayout = cache; singleSceneVersion = cache.Version;
            cache.OwnSurface = geometry.Surface; cache.OwnCutout = geometry.Surface.Cutout;
            cache.Trees.Clear(); cache.Trees.AddRange(trees);
            cache.Revisions.Clear(); foreach (var tree in trees) cache.Revisions.Add(tree.Revision);
            cache.Cutouts.Clear(); foreach (var tree in trees) cache.Cutouts.Add(tree.Cutout);
            cache.Closed.Clear(); cache.Closed.AddRange(closed);
            cache.Body = BrushSurface.BodyContactDistance; cache.Mesh = BrushSurface.MeshContactDistance;
            return cache.Scene;
        }
    }
}
