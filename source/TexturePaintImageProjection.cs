using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;
using UnityEngine.Rendering;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    // By Claude (0.50.167): Image file → "Project across checked garments" (or "Project onto
    // this garment"). The image is aimed from the current view and stays on the model while
    // the camera turns. It is moved, sized and turned with handles on the model and with the
    // Place image panel. The texture shown in 2D previews it exactly in its own UVs; the other
    // checked garments preview it drawn over the model. Place works through Drag paint's
    // visibility test (see TexturePaintImageProjectionApply.cs).
    internal sealed partial class TexturePaintingPanel
    {
        private bool projectionRequested, imageFileChoiceOpen;
        private TexturePaintDocument projectionRequestDocument;
        private int projectionDrag, projectionControl;
        private Vector3 projectionGrab, projectionStartCenter;
        private Vector2 projectionStartLocal;
        private float projectionStartX, projectionStartY, projectionStartAngle, projectionGrabAngle, projectionChangedAt;
        private string projectionState, projectionRenderKey;
        private int projectionVisibilityVersion;
        private bool projectionOverlayFailed;
        private readonly NumberBox projectW = new NumberBox(), projectH = new NumberBox(), projectAngle = new NumberBox(), projectSteep = new NumberBox();
        private bool projectionMirrorSwap; // By Claude (0.50.169): use the image on the other side of the mirror
        private readonly NumberBox projectFade = new NumberBox(); // By Claude (0.50.170): Fade width
        // By Claude (0.50.169): each reached texture other than the one shown in 2D gets its own preview
        // texture, bound through its material, so see-through parts, light and shade look as after Place.
        private readonly Dictionary<TexturePaintDocument, RenderTexture> projectionRts = new Dictionary<TexturePaintDocument, RenderTexture>();
        private readonly Dictionary<TexturePaintDocument, Texture> projectionBases = new Dictionary<TexturePaintDocument, Texture>();
        private readonly Dictionary<TexturePaintDocument, string> projectionRtKeys = new Dictionary<TexturePaintDocument, string>();

        private const float ProjectionVisibilityDelay = .25f, ProjectionRayBias = .0008f;
        private const int ProjectionRaysPerTick = 2500, ProjectionChunkVertices = 60000;

        private bool Projecting { get { return Placing && placement.Projector != null; } }

        // ---- Image file: choose flat or projected ----

        private bool CanProjectImage
        {
            get
            {
                if (!CanImportImage || !textureGeometryReady || !Camera.main || !PaintRoot) return false;
                if (PaintAcrossCheckedMeshes)
                {
                    foreach (var item in multiTargets)
                        if (item.Visible && item.Document != null && item.Surface != null && item.Surface.Surface != null &&
                            WorkChecklistChecked(item.Renderer, item.Slot) && MultiTargetCurrent(item)) return true;
                    return false;
                }
                return surface != null && surface.Surface != null && target && target.enabled && target.gameObject.activeInHierarchy && !TiledPaintTarget;
            }
        }

        private int CheckedProjectionTextures()
        {
            if (!PaintAcrossCheckedMeshes) return 1;
            var docs = new HashSet<TexturePaintDocument>();
            foreach (var item in multiTargets)
                if (item.Visible && item.Document != null && WorkChecklistChecked(item.Renderer, item.Slot)) docs.Add(item.Document);
            return docs.Count;
        }

        // The Image file button: with a model to project onto it first asks how to place the image.
        private void RequestImageFile()
        {
            if (CanProjectImage) { imageFileChoiceOpen = !imageFileChoiceOpen; return; }
            imageFileChoiceOpen = false; projectionRequested = false;
            placementRequest = RequestImport;
        }

        private void DrawImageFileChoice(UiTheme theme)
        {
            if (!imageFileChoiceOpen) return;
            if (placement != null || !CanProjectImage) { imageFileChoiceOpen = false; return; }
            bool several = CheckedProjectionTextures() > 1;
            bool before = GUI.enabled;
            GUI.enabled = before && CanImportImage;
            if (GUILayout.Button(new GUIContent("      Flat on the shown texture", theme.IconImport,
                    "Place the image on the texture shown in 2D view, as before: move, size, turn and tile it in 2D view. " +
                    "Good for images made for this texture, like a UV template."), theme.LayerGroupButton))
            {
                imageFileChoiceOpen = false; projectionRequested = false;
                placementRequest = RequestImport;
            }
            if (GUILayout.Button(new GUIContent(several ? "      Project across checked garments" : "      Project onto this garment", theme.IconImport,
                    (several
                        ? "Put the image on the model like a slide projector: every visible part of the checked garments under it takes its piece of the image, inside their own UVs. "
                        : "Put the image on the model like a slide projector: the visible part of this garment under it takes the image, across its UV seams. ") +
                    "Hidden parts (behind an arm, the back) are not touched. Move, size and turn it on the model, then Place: each texture gets a new layer, and one Undo removes them all."),
                    theme.LayerGroupButton))
            {
                imageFileChoiceOpen = false; projectionRequested = true; projectionRequestDocument = document;
                placementRequest = RequestImport;
            }
            GUI.enabled = before;
        }

        // From StartImagePlacement: give the new placement a projector when one was asked for.
        private void AttachRequestedProjector(ImagePlacement next)
        {
            bool wanted = projectionRequested && projectionRequestDocument == next.Document && next.TransformLayer == null;
            projectionRequested = false; projectionRequestDocument = null;
            if (!wanted) return;
            Camera camera = Camera.main;
            Transform root = PaintRoot;
            if (!camera || !root) { Message("There is no model view to project from, so the image is placed flat on the texture."); return; }
            var projector = new ImageProjector { Root = root };
            if (ProjectionLiningApplies && LiningPreferences.Only) projector.Reach = ImageProjectionReach.Visible;
            Vector3 center = ProjectionAimPoint(camera);
            projector.Aim(camera, center);
            SetProjectionWrapCenter(projector); // By Claude (0.50.171)
            float distance = Mathf.Max(.05f, Vector3.Dot(center - camera.transform.position, camera.transform.forward));
            float viewHeight = camera.orthographic ? camera.orthographicSize * 2f : 2f * distance * Mathf.Tan(camera.fieldOfView * .5f * Mathf.Deg2Rad);
            float aspect = (float)next.Height / Mathf.Max(1, next.Width);
            float width = .35f * viewHeight;
            if (width * aspect > .5f * viewHeight) width = .5f * viewHeight / aspect;
            projector.BaseWidth = Mathf.Max(.001f, width / projector.WorldScale);
            try { projector.Bordered = ImageProjector.MakeBordered(next.Pixels, next.Width, next.Height, SingleChannelBits(ChannelBits) && !next.NormalImage); }
            catch (Exception ex) { Message("The image could not be prepared for projecting (" + ex.Message + "), so it is placed flat on the texture."); return; }
            next.Projector = projector;
            next.Tile = next.CropToMeshUvs = false;
            next.ScaleX = next.ScaleY = 1f; next.Angle = 0f; next.FlipX = next.FlipY = false;
            projectionMirrorSwap = false;
            projectionState = projectionRenderKey = null;
            projectionChangedAt = Time.realtimeSinceStartup;
            projectionReview = null; projectionRun = null; projectionOverlayFailed = false;
            ReleaseProjectedSurfaces();
            Camera.onPreRender -= PrepareProjectionCamera;
            Camera.onPreRender += PrepareProjectionCamera;
        }

        // By Claude (0.50.171): Wrap around turns around the character's upright axis through the middle of the targets.
        private void SetProjectionWrapCenter(ImageProjector projector)
        {
            bool any = false; Bounds all = new Bounds();
            foreach (var t in ProjectionSurfaces())
            {
                if (!any) { all = t.Surface.Bounds; any = true; } else all.Encapsulate(t.Surface.Bounds);
            }
            if (!any) { projector.HasWrapCenter = false; return; }
            projector.WrapCenter = projector.Root ? projector.Root.InverseTransformPoint(all.center) : all.center;
            projector.HasWrapCenter = true;
        }

        // The middle of the view on the model, or the middle of the painting targets.
        private Vector3 ProjectionAimPoint(Camera camera)
        {
            TexturePaintSurface.Hit hit;
            if (PickVisibleSelectionPoint(camera, new Vector2(Screen.width * .5f, Screen.height * .5f), out hit)) return hit.Point;
            bool any = false; Bounds all = new Bounds();
            foreach (var s in ProjectionSurfaces())
            {
                if (!any) { all = s.Surface.Bounds; any = true; } else all.Encapsulate(s.Surface.Bounds);
            }
            return any ? all.center : camera.transform.position + camera.transform.forward;
        }

        private sealed class ProjectionTarget
        {
            internal TexturePaintSurface Surface;
            internal TexturePaintDocument Document;
            internal Renderer Renderer;
            internal Material Original;
        }

        private readonly List<ProjectionTarget> projectionTargets = new List<ProjectionTarget>();

        // The painting targets the projection reaches (visible checked meshes, or the target).
        private List<ProjectionTarget> ProjectionSurfaces()
        {
            projectionTargets.Clear();
            if (PaintAcrossCheckedMeshes)
            {
                foreach (var item in multiTargets)
                    if (item.Visible && item.Document != null && item.Surface != null && item.Surface.Surface != null &&
                        !item.Surface.MissingHairGlossUvs && WorkChecklistChecked(item.Renderer, item.Slot) && MultiTargetCurrent(item))
                        projectionTargets.Add(new ProjectionTarget { Surface = item.Surface, Document = item.Document, Renderer = item.Renderer, Original = item.Original });
            }
            else if (surface != null && surface.Surface != null && target)
                projectionTargets.Add(new ProjectionTarget { Surface = surface, Document = document, Renderer = target, Original = SourceMaterial() });
            return projectionTargets;
        }

        private bool ProjectionSelectionReady
        {
            get
            {
                foreach (var t in ProjectionSurfaces())
                    if (HasProjectionSelection(t.Surface, t.Document)) return true;
                return false;
            }
        }

        private bool ProjectionLiningApplies { get { return (mode == 0 || mode == 1) && !IsNormalTarget; } }

        private int ProjectionSettingsKey()
        {
            int key = (placementInSelection ? 1 : 0) | (showMirror ? 2 : 0) | (ProjectionLiningApplies ? (int)LiningPreferences.Mode << 2 : 0);
            key ^= Mathf.RoundToInt(LiningPreferences.Millimeters * 10f) << 4;
            if (document != null) key ^= document.SelectionRevision << 13;
            return key;
        }

        private bool ProjectionReviewCurrent
        {
            get
            {
                var r = projectionReview;
                return r != null && placement != null && r.Run.Placement == placement && placement.Projector != null &&
                    r.Run.Revision == placement.Projector.Revision && projectionReviewRevision == ProjectionSettingsKey() &&
                    ProjectionSelectionCurrent(r.Run);
            }
        }

        // ---- The projector's state; any change restarts the hidden-part check ----

        private string ProjectionStateKey(ImageProjector.Frame f)
        {
            var p = placement;
            var m = ProjectionMirrorNow(f);
            return f.Center.ToString("F5") + f.Forward.ToString("F5") + f.Up.ToString("F5") + "|" + f.HalfWidth.ToString("R", CultureInfo.InvariantCulture) + "|" +
                f.HalfHeight.ToString("R", CultureInfo.InvariantCulture) + "|" + p.FlipX + p.FlipY + "|" + f.CosLimit.ToString("R", CultureInfo.InvariantCulture) +
                "|" + f.CosFull.ToString("R", CultureInfo.InvariantCulture) + // By Claude (0.50.170): Fade width
                (m.On ? "|m" + m.Origin.ToString("F5") + m.Normal.ToString("F5") + m.Side : "") +
                "|r" + (int)placement.Projector.Reach + (f.Wrap ? f.AxisOrigin.ToString("F4") : ""); // By Claude (0.50.171)
        }

        // By Claude (0.50.169): the 3D mirror cuts the image at the mirror plane. The part on Side is kept
        // and mirrored onto the other side. Side follows the image's center; an image centered on the plane
        // keeps its left half as seen from where it was aimed. Use the other half swaps it.
        internal struct ProjectionMirror
        {
            internal bool On;
            internal Vector3 Origin, Normal;
            internal float Side;
            internal bool Mirrored(Vector3 point) { return On && Vector3.Dot(point - Origin, Normal) * Side < 0f; }
        }

        private ProjectionMirror ProjectionMirrorNow(ImageProjector.Frame f)
        {
            var m = new ProjectionMirror { Side = 1f };
            if (!showMirror || !PaintRoot || placement == null || placement.Projector == null) return m;
            m.On = true; m.Origin = MirrorOrigin; m.Normal = MirrorNormal;
            float d = Vector3.Dot(f.Center - m.Origin, m.Normal);
            if (Mathf.Abs(d) > .001f * placement.Projector.WorldScale) m.Side = Mathf.Sign(d);
            else
            {
                Vector3 forward, right, up;
                placement.Projector.BaseAxes(out forward, out right, out up);
                float left = Vector3.Dot(-right, m.Normal);
                m.Side = Mathf.Abs(left) > 1e-4f ? Mathf.Sign(left) : 1f;
            }
            if (projectionMirrorSwap) m.Side = -m.Side;
            return m;
        }

        // Whether the kept part is the image's left part, as seen from where it was aimed.
        private bool ProjectionKeepsLeft(ProjectionMirror m)
        {
            Vector3 forward, right, up;
            placement.Projector.BaseAxes(out forward, out right, out up);
            return Vector3.Dot(m.Normal * m.Side, right) < 0f;
        }

        private void NoteProjectionState(ImageProjector.Frame f)
        {
            string state = ProjectionStateKey(f);
            if (state == projectionState) return;
            projectionState = state;
            placement.Projector.Revision++;
            projectionChangedAt = Time.realtimeSinceStartup;
        }

        // ---- Per-vertex preview values: where each vertex lands in the image, and how strongly ----

        private sealed class ProjectedSurface
        {
            internal Vector3[] Source;
            internal int[] Triangles;
            internal Vector3[] Normals;
            internal Vector2[] Image;
            internal float[] Alpha, Theta; // Theta: angle around the wrap axis (By Claude, 0.50.171)
            internal byte[] Hidden;
            internal int HiddenRevision = -1, HiddenDone, ValuesRevision = -1, ValuesVisibility = -1, ChunkRevision = -1;
            internal readonly List<ProjectionChunk> Chunks = new List<ProjectionChunk>();
            internal Mesh Pink; internal int PinkReview = -1;
        }

        private sealed class ProjectionChunk
        {
            internal Mesh Mesh;
            internal int[] Source;
            internal Vector2[] Uv;
            internal Color32[] Colors;
        }

        private readonly Dictionary<TexturePaintSurface, ProjectedSurface> projectedSurfaces = new Dictionary<TexturePaintSurface, ProjectedSurface>();

        private ProjectedSurface ProjectedFor(TexturePaintSurface s)
        {
            ProjectedSurface ps;
            if (!projectedSurfaces.TryGetValue(s, out ps)) projectedSurfaces.Add(s, ps = new ProjectedSurface());
            if (ps.Source != s.Positions || ps.Triangles != s.Triangles)
            {
                ReleaseProjectionChunks(ps);
                ps.Source = s.Positions; ps.Triangles = s.Triangles;
                ps.Normals = BakeMore.PointNormals(s.Positions, null, s.Triangles);
                ps.Image = new Vector2[s.Positions.Length];
                ps.Alpha = new float[s.Positions.Length];
                ps.Theta = new float[s.Positions.Length];
                ps.Hidden = null; ps.HiddenRevision = ps.ValuesRevision = ps.ValuesVisibility = ps.ChunkRevision = -1;
            }
            return ps;
        }

        private void UpdateProjectedValues(ProjectedSurface ps, ImageProjector.Frame f, int revision, ProjectionMirror mirror)
        {
            if (ps.ValuesRevision == revision && ps.ValuesVisibility == projectionVisibilityVersion) return;
            bool known = ps.Hidden != null && ps.HiddenRevision == revision;
            for (int i = 0; i < ps.Source.Length; i++)
            {
                Vector3 point = ps.Source[i], n = ps.Normals[i];
                if (mirror.Mirrored(point)) // By Claude (0.50.169): this side shows the mirrored copy
                {
                    point = TexturePaintSurface.ReflectPoint(point, mirror.Origin, mirror.Normal);
                    n = TexturePaintSurface.ReflectDirection(n, mirror.Normal);
                }
                ps.Image[i] = f.Image(point);
                if (f.Wrap) { float height; ps.Theta[i] = f.Theta(point, out height); }
                float alpha = n.sqrMagnitude < 1e-12f ? 0f : f.Fade(n);
                if (known && i < ps.HiddenDone && ps.Hidden[i] != 0) alpha = 0f;
                ps.Alpha[i] = alpha;
            }
            ps.ValuesRevision = revision; ps.ValuesVisibility = projectionVisibilityVersion;
        }

        // A few thousand ray tests per frame once the image stops moving: vertices the projector
        // cannot see (behind an arm, another garment, the back) drop out of the preview.
        private void StepProjectionVisibility(ImageProjector.Frame f, List<ProjectionTarget> list, int revision, ProjectionMirror mirror)
        {
            if (projectionDrag != 0 || Time.realtimeSinceStartup - projectionChangedAt < ProjectionVisibilityDelay) return;
            // By Claude (0.50.171): with Through to the back and Wrap around nothing hides the image;
            // with Through folds only meshes that are not painting targets do.
            var reachNow = placement.Projector.Reach;
            if (reachNow == ImageProjectionReach.ThroughBack || reachNow == ImageProjectionReach.Wrap) return;
            bool targetsHide = reachNow == ImageProjectionReach.Visible;
            Camera camera = Camera.main;
            if (!camera) return;
            int budget = ProjectionRaysPerTick;
            bool progressed = false;
            float scale = placement.Projector.WorldScale, bias = ProjectionRayBias * scale;
            Vector3 toward = -f.Forward;
            List<MultiBlocker> blockers = null;
            foreach (var t in list)
            {
                var ps = ProjectedFor(t.Surface);
                if (ps.Hidden == null || ps.HiddenRevision != revision)
                {
                    if (ps.Hidden == null || ps.Hidden.Length != ps.Source.Length) ps.Hidden = new byte[ps.Source.Length];
                    ps.HiddenRevision = revision; ps.HiddenDone = 0;
                }
                if (ps.HiddenDone >= ps.Source.Length) continue;
                if (blockers == null)
                {
                    if (PaintAcrossCheckedMeshes) { CollectMultiBlockers(camera); blockers = multiBlockers; }
                    else { CollectSingleBlockers(camera, true); blockers = singleBlockers; }
                }
                while (ps.HiddenDone < ps.Source.Length && budget > 0)
                {
                    int i = ps.HiddenDone++;
                    if (ps.Normals[i].sqrMagnitude < 1e-12f) continue;
                    Vector3 point = ps.Source[i];
                    if (mirror.Mirrored(point)) point = TexturePaintSurface.ReflectPoint(point, mirror.Origin, mirror.Normal); // By Claude (0.50.169)
                    Vector2 image = f.Image(point);
                    if (image.x < -.05f || image.y < -.05f || image.x > 1.05f || image.y > 1.05f) continue;
                    budget--;
                    float limit = Vector3.Dot(point - f.Eye, f.Forward) - 2f * bias;
                    if (limit <= 0f) continue;
                    var ray = new Ray(point + toward * bias, toward);
                    bool hidden = false;
                    if (targetsHide)
                    foreach (var other in list)
                    {
                        float enter;
                        var bounds = other.Surface.Bounds;
                        if (!bounds.Contains(ray.origin) && (!bounds.IntersectRay(ray, out enter) || enter > limit)) continue;
                        TexturePaintSurface.Hit hit;
                        if (other.Surface.RaycastWithin(ray, limit, out hit)) { hidden = true; break; }
                    }
                    if (!hidden)
                        foreach (var blocker in blockers)
                        {
                            float enter;
                            if (!blocker.Renderer || !blocker.Renderer.enabled || !blocker.Renderer.gameObject.activeInHierarchy) continue;
                            if (!blocker.Bounds.Contains(ray.origin) && (!blocker.Bounds.IntersectRay(ray, out enter) || enter > limit)) continue;
                            if (blocker.BlocksRay(ray, limit, false)) { hidden = true; break; }
                        }
                    ps.Hidden[i] = (byte)(hidden ? 1 : 0);
                    progressed = true;
                }
                if (budget <= 0) break;
            }
            if (progressed) projectionVisibilityVersion++;
        }

        // ---- The texture shown in 2D: the image drawn into its own UVs ----

        private void RenderProjectionPlacement()
        {
            var p = placement;
            var projector = p.Projector;
            var frame = projector.MakeFrame(p);
            NoteProjectionState(frame);
            int revision = projector.Revision;
            var list = ProjectionSurfaces();
            PruneProjectedSurfaces(list);
            var mirror = ProjectionMirrorNow(frame);
            StepProjectionVisibility(frame, list, revision, mirror);
            foreach (var t in list) UpdateProjectedValues(ProjectedFor(t.Surface), frame, revision, mirror);
            projectionClipKey = placementInSelection ? ProjectionSelectionKey(list) : 0;
            RenderOtherProjectionTextures(list, revision);

            Texture source = PlacementBase();
            if (!source) return;
            int w = document.Width, h = document.Height;
            if (!placementRt || placementRt.width != w || placementRt.height != h)
            {
                ReleasePlacementTextures();
                placementRt = new RenderTexture(w, h, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default)
                { name = "Texture Painting image projection", hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Bilinear };
                if (!placementRt.Create()) throw new InvalidOperationException("The image preview could not be created.");
                projectionRenderKey = null;
            }
            else if (!placementRt.IsCreated()) { if (!placementRt.Create()) throw new InvalidOperationException("The image preview could not be created."); projectionRenderKey = null; }
            string key = revision + "|" + projectionVisibilityVersion + "|" + document.GpuRevision + "|" + projectionClipKey + "|" + placementPreview + "|" + list.Count +
                "|" + placementSeeThrough; // By Claude (0.50.170): See-through fades the model preview too
            if (key == projectionRenderKey) return;
            RenderProjectedDocument(list, document, source, placementRt, !p.NormalImage);
            projectionRenderKey = key;
            placementOverlayDirty = true;
            if (mode == ClothingMaskMode) DirtyClothingMaskPreview();
        }

        // A face selection limits geometry before the document's pixel stencil is applied.
        private static void DrawProjectedUvTriangles(TexturePaintSurface s, ProjectedSurface ps, ImagePlacement p, ImageProjector projector, bool selectedFacesOnly, float opacity)
        {
            var corners = new Vector2[3];
            var coords = new Vector2[3];
            var alpha = new float[3];
            for (int t = 0; t + 2 < s.Triangles.Length; t += 3)
            {
                if (selectedFacesOnly && !s.SelectedFaces.Contains(s.SourceFaces == null ? t / 3 : s.SourceFaces[t / 3])) continue;
                if (projector.Reach == ImageProjectionReach.Wrap) // By Claude (0.50.171): skip faces across the wrap's back seam
                {
                    float t0 = ps.Theta[s.Triangles[t]], t1 = ps.Theta[s.Triangles[t + 1]], t2 = ps.Theta[s.Triangles[t + 2]];
                    if (Mathf.Max(t0, Mathf.Max(t1, t2)) - Mathf.Min(t0, Mathf.Min(t1, t2)) > Mathf.PI) continue;
                }
                bool any = false;
                for (int k = 0; k < 3; k++)
                {
                    int i = s.Triangles[t + k];
                    alpha[k] = ps.Alpha[i] * opacity; // By Claude (0.50.170): See-through
                    coords[k] = projector.BorderedUv(ps.Image[i], p.Width, p.Height);
                    corners[k] = s.Transform(s.UV[i]);
                    if (alpha[k] > .002f) any = true;
                }
                if (!any) continue;
                bool outside = true;
                for (int k = 0; k < 3; k++)
                    if (coords[k].x > 0f && coords[k].x < 1f && coords[k].y > 0f && coords[k].y < 1f) { outside = false; break; }
                if (outside && !TriangleCoversImage(coords)) continue;
                float minX = Mathf.Min(corners[0].x, Mathf.Min(corners[1].x, corners[2].x)), minY = Mathf.Min(corners[0].y, Mathf.Min(corners[1].y, corners[2].y));
                float maxX = Mathf.Max(corners[0].x, Mathf.Max(corners[1].x, corners[2].x)), maxY = Mathf.Max(corners[0].y, Mathf.Max(corners[1].y, corners[2].y));
                int shiftX = 0, shiftY = 0, copiesX = 1, copiesY = 1;
                if (s.Repeat)
                {
                    shiftX = Mathf.FloorToInt(minX); shiftY = Mathf.FloorToInt(minY);
                    copiesX = maxX - shiftX > 1f ? 2 : 1; copiesY = maxY - shiftY > 1f ? 2 : 1;
                }
                for (int cy = 0; cy < copiesY; cy++)
                    for (int cx = 0; cx < copiesX; cx++)
                        for (int k = 0; k < 3; k++)
                        {
                            GL.Color(new Color(1f, 1f, 1f, alpha[k]));
                            GL.TexCoord2(coords[k].x, coords[k].y);
                            GL.Vertex3(corners[k].x - shiftX - cx, corners[k].y - shiftY - cy, 0f);
                        }
            }
        }

        // A large triangle can contain the whole image while none of its corners is inside it.
        private static bool TriangleCoversImage(Vector2[] c)
        {
            float minX = Mathf.Min(c[0].x, Mathf.Min(c[1].x, c[2].x)), maxX = Mathf.Max(c[0].x, Mathf.Max(c[1].x, c[2].x));
            float minY = Mathf.Min(c[0].y, Mathf.Min(c[1].y, c[2].y)), maxY = Mathf.Max(c[0].y, Mathf.Max(c[1].y, c[2].y));
            return maxX > 0f && minX < 1f && maxY > 0f && minY < 1f;
        }

        // ---- The other checked garments: the image drawn over the model ----

        private Camera projectionCamera;
        private CommandBuffer projectionDraws;
        private Material projectionOverlay, projectionPink;
        private MaterialPropertyBlock projectionProperties;

        private void PrepareProjectionCamera(Camera camera)
        {
            if (!camera || camera != Camera.main) return;
            if (!Projecting || disposed || !active || projectionOverlayFailed)
            {
                ReleaseProjectionOverlay();
                return;
            }
            try
            {
                if (!projectionOverlay)
                {
                    var shader = Shader.Find("UI/Default");
                    if (!shader || !shader.isSupported) throw new InvalidOperationException("The preview shader is unavailable.");
                    projectionOverlay = UvCheckerMaterial(shader, ColorWriteMask.All);
                    projectionPink = UvCheckerMaterial(shader, ColorWriteMask.All);
                    projectionPink.SetColor("_Color", new Color(1f, .36f, .78f, .62f));
                    projectionProperties = new MaterialPropertyBlock();
                }
                if (projectionCamera != camera)
                {
                    ReleaseProjectionCommands();
                    projectionCamera = camera;
                    projectionDraws = new CommandBuffer { name = "Texture Painting - image projection" };
                    camera.AddCommandBuffer(CameraEvent.AfterForwardAlpha, projectionDraws);
                }
                projectionDraws.Clear();
                projectionDraws.SetGlobalDepthBias(-2f, -.01f);
                var p = placement;
                int revision = p.Projector.Revision;
                foreach (var t in ProjectionSurfaces())
                {
                    var r = t.Renderer;
                    if (!r || !r.enabled || !r.gameObject.activeInHierarchy || (camera.cullingMask & (1 << r.gameObject.layer)) == 0) continue;
                    if (!PaintSurfaceVisibility.DrawsPaintSurface(r, t.Original)) continue;
                    var ps = ProjectedFor(t.Surface);
                    // By Claude (0.50.169): only normal maps are drawn over the model; the colors preview through each material.
                    if (placementPreview && p.NormalImage && ps.ValuesRevision == revision)
                    {
                        Texture picture = p.Projector.Bordered;
                        if (placementInSelection)
                        {
                            RenderTexture clipped;
                            if (!HasProjectionSelection(t.Surface, t.Document) ||
                                !projectionRtKeys.ContainsKey(t.Document) || !projectionRts.TryGetValue(t.Document, out clipped) ||
                                !clipped || !clipped.IsCreated()) continue;
                            picture = clipped;
                        }
                        ProjectionMask clip;
                        bool useSourceFade = !placementInSelection || !projectionMasks.TryGetValue(t.Document, out clip) || !clip.Texture;
                        UpdateProjectionChunks(ps, p, revision, placementInSelection ? t.Surface : null, useSourceFade);
                        projectionProperties.SetTexture("_MainTex", picture);
                        foreach (var chunk in ps.Chunks) projectionDraws.DrawMesh(chunk.Mesh, Matrix4x4.identity, projectionOverlay, 0, 0, projectionProperties);
                    }
                }
                if (ProjectionReviewCurrent)
                    foreach (var share in projectionReview.Shares)
                    {
                        var ps = ProjectedFor(share.Surface);
                        if (!ps.Pink || ps.PinkReview != projectionReview.GetHashCode()) BuildProjectionPink(ps, share);
                        if (!ps.Pink) continue;
                        projectionProperties.SetTexture("_MainTex", Texture2D.whiteTexture);
                        projectionDraws.DrawMesh(ps.Pink, Matrix4x4.identity, projectionPink, 0, 0, projectionProperties);
                    }
                projectionDraws.SetGlobalDepthBias(0f, 0f);
            }
            catch (Exception ex)
            {
                ReleaseProjectionOverlay(); projectionOverlayFailed = true;
                Message("Image projection preview: " + ex.Message);
            }
        }

        private void UpdateProjectionChunks(ProjectedSurface ps, ImagePlacement p, int revision, TexturePaintSurface clipped, bool useSourceFade)
        {
            if (ps.Chunks.Count == 0) BuildProjectionChunks(ps);
            int chunkKey = revision * 7919 + ps.ValuesVisibility * 31 + Mathf.RoundToInt(placementSeeThrough * 100f); // By Claude (0.50.170)
            if (clipped != null) chunkKey = ~chunkKey;
            if (!useSourceFade) chunkKey ^= 0x40000000;
            if (ps.ChunkRevision == chunkKey) return;
            foreach (var chunk in ps.Chunks)
            {
                for (int i = 0; i < chunk.Source.Length; i++)
                {
                    int s = chunk.Source[i];
                    // A straight RGBA copy still needs the original vertex fade.
                    chunk.Uv[i] = clipped != null ? clipped.Transform(clipped.UV[s]) :
                        p.Projector.BorderedUv(ps.Image[s], p.Width, p.Height);
                    float alpha = useSourceFade ? ps.Alpha[s] : 1f;
                    chunk.Colors[i] = new Color32(255, 255, 255, (byte)Mathf.Clamp(Mathf.RoundToInt(alpha * (1f - placementSeeThrough) * 255f), 0, 255));
                }
                chunk.Mesh.uv = chunk.Uv;
                chunk.Mesh.colors32 = chunk.Colors;
            }
            ps.ChunkRevision = chunkKey;
        }

        // World-space copies of the surface, split to stay within 16-bit mesh indices.
        private static void BuildProjectionChunks(ProjectedSurface ps)
        {
            var map = new Dictionary<int, int>();
            var source = new List<int>();
            var faces = new List<int>();
            for (int t = 0; t + 2 < ps.Triangles.Length; t += 3)
            {
                if (source.Count > ProjectionChunkVertices - 3) { AddProjectionChunk(ps, source, faces); map.Clear(); source.Clear(); faces.Clear(); }
                for (int k = 0; k < 3; k++)
                {
                    int index = ps.Triangles[t + k], local;
                    if (!map.TryGetValue(index, out local)) { local = source.Count; map.Add(index, local); source.Add(index); }
                    faces.Add(local);
                }
            }
            if (faces.Count > 0) AddProjectionChunk(ps, source, faces);
        }

        private static void AddProjectionChunk(ProjectedSurface ps, List<int> source, List<int> faces)
        {
            var vertices = new Vector3[source.Count];
            for (int i = 0; i < vertices.Length; i++) vertices[i] = ps.Source[source[i]];
            var mesh = new Mesh { name = "Texture Painting projection preview", hideFlags = HideFlags.HideAndDontSave };
            mesh.MarkDynamic();
            mesh.vertices = vertices;
            var chunk = new ProjectionChunk { Mesh = mesh, Source = source.ToArray(), Uv = new Vector2[source.Count], Colors = new Color32[source.Count] };
            mesh.uv = chunk.Uv; mesh.colors32 = chunk.Colors;
            mesh.triangles = faces.ToArray();
            mesh.RecalculateBounds();
            ps.Chunks.Add(chunk);
        }

        private void BuildProjectionPink(ProjectedSurface ps, ProjectionShare share)
        {
            if (ps.Pink) UnityEngine.Object.Destroy(ps.Pink);
            ps.Pink = null;
            var s = share.Surface;
            int count = Math.Min(share.Faces.Count, ProjectionChunkVertices / 3);
            if (count == 0) return;
            var vertices = new Vector3[count * 3];
            var indices = new int[count * 3];
            for (int f = 0; f < count; f++)
                for (int k = 0; k < 3; k++)
                {
                    vertices[f * 3 + k] = s.Positions[s.Triangles[share.Faces[f] * 3 + k]];
                    indices[f * 3 + k] = f * 3 + k;
                }
            ps.Pink = new Mesh { name = "Texture Painting shared texture space", hideFlags = HideFlags.HideAndDontSave, vertices = vertices };
            ps.Pink.triangles = indices;
            ps.Pink.RecalculateBounds();
            ps.PinkReview = projectionReview.GetHashCode();
        }

        private void ReleaseProjectionChunks(ProjectedSurface ps)
        {
            foreach (var chunk in ps.Chunks) if (chunk.Mesh) UnityEngine.Object.Destroy(chunk.Mesh);
            ps.Chunks.Clear();
            if (ps.Pink) UnityEngine.Object.Destroy(ps.Pink);
            ps.Pink = null;
        }

        // Surfaces captured again (a new pose or mesh) leave their old preview copies behind.
        private void PruneProjectedSurfaces(List<ProjectionTarget> list)
        {
            if (projectedSurfaces.Count <= list.Count) return;
            var stale = new List<TexturePaintSurface>();
            foreach (var s in projectedSurfaces.Keys)
            {
                bool used = list.Exists(t => t.Surface == s);
                if (!used && projectionReview != null) used = projectionReview.Shares.Exists(share => share.Surface == s);
                if (!used) stale.Add(s);
            }
            foreach (var s in stale) { ReleaseProjectionChunks(projectedSurfaces[s]); projectedSurfaces.Remove(s); }
        }

        private void ReleaseProjectedSurfaces()
        {
            foreach (var ps in projectedSurfaces.Values) ReleaseProjectionChunks(ps);
            projectedSurfaces.Clear();
        }

        private void ReleaseProjectionCommands()
        {
            if (projectionDraws != null)
            {
                if (projectionCamera) projectionCamera.RemoveCommandBuffer(CameraEvent.AfterForwardAlpha, projectionDraws);
                projectionDraws.Release(); projectionDraws = null;
            }
            projectionCamera = null;
        }

        private void ReleaseProjectionOverlay()
        {
            ReleaseProjectionCommands();
        }

        // ---- By Claude (0.50.169): preview textures of the other reached textures ----

        // From PlacementReferenceSource: what a checked garment's material shows while projecting.
        private Texture ProjectionReferenceSource(TexturePaintDocument doc, Texture image)
        {
            if (!placementPreview || placement.NormalImage || !image) return image;
            RenderTexture own;
            if (projectionRts.TryGetValue(doc, out own) && own == image)
            {
                Texture original;
                return !projectionRtKeys.ContainsKey(doc) && projectionBases.TryGetValue(doc, out original) ? original : image;
            }
            Texture known;
            if (!projectionBases.TryGetValue(doc, out known) || known != image) { projectionBases[doc] = image; projectionRtKeys.Remove(doc); }
            RenderTexture rt;
            return projectionRts.TryGetValue(doc, out rt) && rt && rt.IsCreated() && projectionRtKeys.ContainsKey(doc) ? (Texture)rt : image;
        }

        private void RenderOtherProjectionTextures(List<ProjectionTarget> list, int revision)
        {
            var p = placement;
            if (!placementPreview || (p.NormalImage && !placementInSelection)) return;
            var done = new HashSet<TexturePaintDocument>();
            foreach (var target in list)
            {
                var doc = target.Document;
                // The normal-map picture is a separate, transparent overlay, even on the
                // focused texture. Never put its RGB colors into the material's normal slot.
                if (!p.NormalImage && doc == p.Document) continue;
                if (placementInSelection && !HasProjectionSelection(target.Surface, doc)) continue;
                if (!done.Add(doc)) continue;
                Texture source = null;
                if (!p.NormalImage && (!projectionBases.TryGetValue(doc, out source) || !source)) continue;
                RenderTexture rt;
                if (!projectionRts.TryGetValue(doc, out rt) || !rt || rt.width != doc.Width || rt.height != doc.Height)
                {
                    if (rt) { rt.Release(); UnityEngine.Object.Destroy(rt); }
                    EnsureWorkspaceGrowth((long)doc.Width * doc.Height * 4);
                    rt = new RenderTexture(doc.Width, doc.Height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default)
                    { name = "Texture Painting image projection (checked garment)", hideFlags = HideFlags.HideAndDontSave,
                        wrapMode = p.NormalImage && !target.Surface.Repeat ? TextureWrapMode.Clamp : TextureWrapMode.Repeat,
                        filterMode = p.NormalImage ? FilterMode.Point : FilterMode.Bilinear };
                    if (!rt.Create()) { UnityEngine.Object.Destroy(rt); continue; }
                    projectionRts[doc] = rt; projectionRtKeys.Remove(doc);
                }
                else if (!rt.IsCreated()) { if (!rt.Create()) continue; projectionRtKeys.Remove(doc); }
                string key = revision + "|" + projectionVisibilityVersion + "|" + doc.GpuRevision + "|" +
                    (source ? source.GetInstanceID() : 0) + "|" + projectionClipKey + "|" + placementSeeThrough;
                string old;
                if (projectionRtKeys.TryGetValue(doc, out old) && old == key) continue;
                RenderProjectedDocument(list, doc, source, rt, true);
                projectionRtKeys[doc] = key;
            }
            // In particular, turning Selection only on after a full preview must
            // immediately return unaffected garments to their existing texture.
            foreach (var entry in projectionRts)
            {
                if (done.Contains(entry.Key) || !projectionRtKeys.Remove(entry.Key)) continue;
                // Some reference materials still have the old preview bound until
                // their next refresh. Restore their pixels on this frame as well.
                Texture original;
                if (entry.Value && entry.Value.IsCreated() && projectionBases.TryGetValue(entry.Key, out original) && original)
                    RenderProjectedDocument(list, entry.Key, original, entry.Value, false);
            }
        }

        // Put each checked garment's own image back before its preview texture goes away.
        private void ReleaseProjectionTextures()
        {
            if (projectionRts.Count != 0)
                foreach (var item in multiTargets)
                {
                    if (!item.Preview || item.BoundPreview == null) continue;
                    RenderTexture rt;
                    Texture source;
                    if (!projectionRts.TryGetValue(item.Document, out rt) || item.BoundPreview != rt) continue;
                    if (!projectionBases.TryGetValue(item.Document, out source)) source = null;
                    BindDisplayTexture(item.Preview, MultiDisplayProperty(item), source);
                    item.BoundPreview = source;
                }
            foreach (var rt in projectionRts.Values) if (rt) { rt.Release(); UnityEngine.Object.Destroy(rt); }
            projectionRts.Clear(); projectionBases.Clear(); projectionRtKeys.Clear();
            ReleaseProjectionMasks();
        }

        private void DisposeProjectionOverlay()
        {
            ReleaseProjectionTextures(); // By Claude (0.50.169)
            ReleaseProjectionCommands();
            ReleaseProjectedSurfaces();
            if (projectionOverlay) UnityEngine.Object.Destroy(projectionOverlay);
            if (projectionPink) UnityEngine.Object.Destroy(projectionPink);
            projectionOverlay = projectionPink = null; projectionProperties = null;
            Camera.onPreRender -= PrepareProjectionCamera;
        }

        // From EndImagePlacement.
        private void EndImageProjection()
        {
            if (projectionControl != 0 && GUIUtility.hotControl == projectionControl) GUIUtility.hotControl = 0;
            projectionDrag = projectionControl = 0;
            projectionRun = projectionCommit = null; projectionReview = null; // By Claude (0.50.168): projectionCommit
            projectionState = projectionRenderKey = null;
            ReleaseProjectionTextures(); // By Claude (0.50.169)
            ReleaseProjectionCommands();
            ReleaseProjectedSurfaces();
            Camera.onPreRender -= PrepareProjectionCamera;
        }

        // ---- Handles on the model ----

        private bool ProjectionHandlesActive
        {
            get
            {
                return Projecting && enabled && active && InProjectWork && CanEditTarget && !UvEditing && !picker.IsOpen &&
                    !HasPendingConfirmation && !Busy && !gesture && !pickingScreenColor && !makerFraming;
            }
        }

        private bool ProjectionCorners(Camera camera, ImageProjector.Frame f, Vector2[] corners)
        {
            for (int i = 0; i < 4; i++)
            {
                Vector3 world = f.Corner(i == 0 || i == 3 ? -1f : 1f, i < 2 ? -1f : 1f);
                Vector3 screen = camera.WorldToScreenPoint(world);
                if (screen.z <= 0f) return false;
                corners[i] = new Vector2(screen.x, Screen.height - screen.y);
            }
            return true;
        }

        private bool ProjectionScreen(Camera camera, Vector3 world, out Vector2 gui)
        {
            Vector3 screen = camera.WorldToScreenPoint(world);
            gui = new Vector2(screen.x, Screen.height - screen.y);
            return screen.z > 0f;
        }

        private Vector2 ProjectionRotateHandle(Vector2[] corners)
        {
            Vector2 top = (corners[2] + corners[3]) * .5f, center = (corners[0] + corners[1] + corners[2] + corners[3]) * .25f;
            Vector2 direction = top - center;
            if (direction.sqrMagnitude < 1e-4f) direction = new Vector2(0, -1); else direction.Normalize();
            return top + direction * 24f;
        }

        private static bool InsideQuad(Vector2[] q, Vector2 point)
        {
            bool positive = false, negative = false;
            for (int i = 0; i < 4; i++)
            {
                Vector2 a = q[i], b = q[(i + 1) % 4];
                float cross = (b.x - a.x) * (point.y - a.y) - (b.y - a.y) * (point.x - a.x);
                if (cross > 0) positive = true; else if (cross < 0) negative = true;
            }
            return !(positive && negative);
        }

        // 1 move, 2 resize, 3 rotate, 0 nothing. With the Select tool, only the handles and the
        // center act, so faces under the image can still be selected.
        private int ProjectionActionAt(Camera camera, ImageProjector.Frame f, Vector2 mouse)
        {
            var corners = new Vector2[4];
            if (!ProjectionCorners(camera, f, corners)) return 0;
            if ((mouse - ProjectionRotateHandle(corners)).sqrMagnitude <= 81f) return 3;
            for (int i = 0; i < 4; i++) if ((mouse - corners[i]).sqrMagnitude <= 64f) return 2;
            Vector2 center;
            if (ProjectionScreen(camera, f.Center, out center) && (mouse - center).sqrMagnitude <= 100f) return 1;
            if (tool == 2) return 0;
            return InsideQuad(corners, mouse) ? 1 : 0;
        }

        private bool ProjectionPlanePoint(Camera camera, ImageProjector.Frame f, Vector2 mouse, out Vector3 point)
        {
            point = Vector3.zero;
            Ray ray = ScreenRay(camera, mouse);
            float denominator = Vector3.Dot(ray.direction, f.Forward);
            if (Mathf.Abs(denominator) < .05f) return false;
            float distance = Vector3.Dot(f.Center - ray.origin, f.Forward) / denominator;
            if (distance <= 0f) return false;
            point = ray.GetPoint(distance);
            return true;
        }

        private bool HandleProjectionInput(Event e, int control)
        {
            if (!ProjectionHandlesActive || inputSuspended || AltKey.Held)
            {
                if (projectionDrag != 0) EndProjectionDrag();
                return false;
            }
            Camera camera = Camera.main;
            if (!camera) return false;
            var p = placement;
            if (projectionDrag != 0)
            {
                if (GUIUtility.hotControl != projectionControl || e.rawType == EventType.MouseUp || e.type == EventType.Ignore)
                {
                    EndProjectionDrag();
                    if (e.type == EventType.MouseUp) e.Use();
                    return true;
                }
                if (e.type == EventType.MouseDrag) { DragProjection(camera, e.mousePosition, e.shift); e.Use(); }
                return true;
            }
            if (e.type != EventType.MouseDown || e.button != 0 || e.alt || GUIUtility.hotControl != 0 || TextureTextFocused() || PointerOverPaintUi(e.mousePosition)) return false;
            var frame = p.Projector.MakeFrame(p);
            int action = ProjectionActionAt(camera, frame, e.mousePosition);
            if (action == 0) return false;
            Vector3 grab;
            if (!ProjectionPlanePoint(camera, frame, e.mousePosition, out grab))
            {
                Message("Turn the camera toward the image's front to drag it, or use Aim from this view.");
                e.Use(); return true;
            }
            GUIUtility.keyboardControl = 0;
            projectionDrag = action; projectionControl = control; GUIUtility.hotControl = control;
            projectionGrab = grab; projectionStartCenter = frame.Center;
            projectionStartX = p.ScaleX; projectionStartY = p.ScaleY; projectionStartAngle = p.Angle;
            Vector3 local = grab - frame.Center;
            projectionStartLocal = new Vector2(Vector3.Dot(local, frame.Right), Vector3.Dot(local, frame.Up));
            Vector3 forward, right0, up0;
            p.Projector.BaseAxes(out forward, out right0, out up0);
            projectionGrabAngle = Mathf.Atan2(Vector3.Dot(local, up0), Vector3.Dot(local, right0)) * Mathf.Rad2Deg;
            e.Use();
            return true;
        }

        private void DragProjection(Camera camera, Vector2 mouse, bool shift)
        {
            var p = placement;
            var projector = p.Projector;
            var frame = projector.MakeFrame(p);
            Vector3 point;
            if (!ProjectionPlanePoint(camera, frame, mouse, out point)) return;
            if (projectionDrag == 1)
            {
                Vector3 moved = projectionStartCenter + (point - projectionGrab);
                projector.Center = projector.Root ? projector.Root.InverseTransformPoint(moved) : moved;
            }
            else if (projectionDrag == 2)
            {
                Vector3 local = point - frame.Center;
                float x = Vector3.Dot(local, frame.Right), y = Vector3.Dot(local, frame.Up);
                float unit = projector.BaseWidth * projector.WorldScale;
                float aspect = (float)p.Height / Mathf.Max(1, p.Width);
                if (shift)
                {
                    float start = projectionStartLocal.magnitude;
                    float factor = start < 1e-6f ? 1f : new Vector2(x, y).magnitude / start;
                    p.ScaleX = ClampScale(projectionStartX * factor); p.ScaleY = ClampScale(projectionStartY * factor);
                }
                else
                {
                    p.ScaleX = ClampScale(2f * Mathf.Abs(x) / Mathf.Max(1e-6f, unit));
                    p.ScaleY = ClampScale(2f * Mathf.Abs(y) / Mathf.Max(1e-6f, unit * aspect));
                }
            }
            else if (projectionDrag == 3)
            {
                Vector3 forward, right0, up0;
                projector.BaseAxes(out forward, out right0, out up0);
                Vector3 local = point - frame.Center;
                float angle = Mathf.Atan2(Vector3.Dot(local, up0), Vector3.Dot(local, right0)) * Mathf.Rad2Deg;
                angle = projectionStartAngle + angle - projectionGrabAngle;
                if (shift) angle = Mathf.Round(angle / 15f) * 15f;
                p.Angle = NormalizeAngle(angle);
            }
        }

        private void EndProjectionDrag()
        {
            if (projectionControl != 0 && GUIUtility.hotControl == projectionControl) GUIUtility.hotControl = 0;
            projectionDrag = projectionControl = 0;
            projectionChangedAt = Time.realtimeSinceStartup;
        }

        // Drawn with the 3D cursor; true while the pointer would act on the image.
        private bool DrawProjectionHandles(Camera camera, Vector2 mouse)
        {
            if (!Projecting || !camera) return false;
            var p = placement;
            var frame = p.Projector.MakeFrame(p);
            var corners = new Vector2[4];
            if (!ProjectionCorners(camera, frame, corners)) return false;
            Color edge = new Color(1f, .67f, .26f, 1f), shade = new Color(0, 0, 0, .75f);
            for (int i = 0; i < 4; i++)
            {
                Line(corners[i] + Vector2.one, corners[(i + 1) % 4] + Vector2.one, shade, 1);
                Line(corners[i], corners[(i + 1) % 4], edge, 1);
            }
            Vector2 top = (corners[2] + corners[3]) * .5f, handle = ProjectionRotateHandle(corners);
            Line(top, handle, edge, 1);
            Circle(handle, 6, Color.black, 4);
            Circle(handle, 6, edge, 2);
            foreach (var corner in corners) DrawPlacementSquare(corner, edge);
            Vector2 center;
            if (ProjectionScreen(camera, frame.Center, out center))
            {
                Circle(center, 7, Color.black, 4);
                Circle(center, 7, edge, 2);
                Line(center + Vector2.left * 4, center + Vector2.right * 4, Color.white, 2);
                Line(center + Vector2.up * 4, center + Vector2.down * 4, Color.white, 2);
            }
            if (!ProjectionHandlesActive || PointerOverPaintUi(mouse) || AltKey.Held) return false;
            int action = projectionDrag != 0 && GUIUtility.hotControl == projectionControl ? projectionDrag : ProjectionActionAt(camera, frame, mouse);
            if (action == 0) return false;
            ToolCursorBadge.Draw(mouse, PointerSpace.ScreenBounds, action == 3 ? ToolCursorKind.Rotate : action == 2 ? ToolCursorKind.Scale : ToolCursorKind.Move);
            if (!inputSuspended && ProjectionLiningApplies && placement.Projector.Reach != ImageProjectionReach.Wrap)
                DrawSideLabel(mouse,false,false);
            return true;
        }

        // ---- Controls (the Place image panel for a projection) ----

        // By Claude (0.50.170, 0.50.171): layout B (user): a header with a texture count whose hover lists
        // the textures, two columns (Image | Where it lands), a View row, then Place / Reset / Cancel.
        // Labels have a fixed width and nothing stretches in height.
        private static readonly GUILayoutOption[] ProjectionRowLabel = { GUILayout.Width(58) };
        private static readonly GUILayoutOption[] ProjectionSlider = { GUILayout.MinWidth(50), GUILayout.ExpandWidth(true) };
        private static readonly GUILayoutOption[] ProjectionColumn = { GUILayout.MinWidth(230), GUILayout.MaxWidth(10000), GUILayout.ExpandWidth(true) };
        private bool projectionReachOpen;

        private static readonly string[] ReachNames = { "What the projector sees", "Through folds", "Through to the back", "Wrap around" };
        private static readonly GUIContent[] ProjectionSides = {
            new GUIContent("Outer only", "Use the chosen reach without adding a copy of the image behind the fabric. Shared with Paint and Eraser."),
            new GUIContent("Both sides", "Add the image to the nearby lining too. The maximum lining distance comes from Stroke behavior."),
            new GUIContent("Lining only", "Aim at the outside to place the image just inside. This uses What the projector sees so the image cannot pass through to the far side.")
        };
        private static readonly string[] ReachHints = {
            "Only the parts the projector can see from where it was aimed get the image. Anything in front hides what is behind it.",
            "The checked garments don't hide each other or themselves, so the insides of pleats and folds and layers under an open jacket get the image too. Other meshes (the body, arms) still block it, and surfaces facing away stay untouched.",
            "Nothing hides the image: it goes straight through and also lands on the back, mirrored as seen from behind, like a stencil.",
            "The image bends around the body like a label on a bottle, continuing around the sides and back without mirroring or streaks. It wraps around the character's upright axis; Steep sides and Fade width don't apply."
        };

        private void DrawProjectionPlacement(UiTheme theme, ImagePlacement p)
        {
            var projector = p.Projector;
            var names = new List<string>();
            var seen = new HashSet<TexturePaintDocument>();
            foreach (var t in ProjectionSurfaces())
                if ((!placementInSelection || HasProjectionSelection(t.Surface, t.Document)) && seen.Add(t.Document))
                    names.Add(LinkedTargetName(t.Document));
            int textures = names.Count;
            bool only = ProjectionLiningApplies && LiningPreferences.Only;
            if (only)
            {
                projector.Reach = ImageProjectionReach.Visible;
                projectionReachOpen = false;
            }
            bool wrap = projector.Reach == ImageProjectionReach.Wrap;
            theme.PrepareCardStyles();
            theme.PrepareBakeStyles();
            GUILayout.BeginVertical(theme.MeshPanel);
            GUILayout.BeginHorizontal();
            GUILayout.Label(new GUIContent(textures > 1 ? "Project image across garments" : "Project image", "The image is projected onto the model from the direction it was aimed, like a slide projector."), theme.Heading, GUILayout.ExpandWidth(false));
            GUILayout.Label(p.Name + " · " + p.Width + " × " + p.Height + " px", theme.CardNote);
            GUILayout.FlexibleSpace();
            GUILayout.Label(new GUIContent(textures == 1 ? "1 texture" : textures + " textures",
                textures == 0 ? (placementInSelection ? "Select an area on a visible checked garment first." : "Show or check a garment first.")
                    : "The image can reach " + string.Join(", ", names.ToArray()) + ". Each texture it touches gets a new layer." +
                      (textures > 1 && LinkingCheckedLayers ? " These layers will be linked." : "")),
                theme.CardButton, GUILayout.ExpandWidth(false));
            GUILayout.EndHorizontal();
            if (scrollToPlacement && Event.current.type == EventType.Repaint) { GUI.ScrollTo(GUILayoutUtility.GetLastRect()); scrollToPlacement = false; }

            GUILayout.BeginHorizontal(GUILayout.ExpandWidth(true));
            // ---- Left: the image ----
            GUILayout.BeginVertical(theme.UvCard, ProjectionColumn);
            GUILayout.Label(new GUIContent("Image", "Size, angle and flips of the image. Drag it on the model to move it."), theme.CardHeading);
            GUILayout.BeginHorizontal();
            GUILayout.Label(new GUIContent("Size %", "Width and height as a percentage of the starting size."), theme.CardAxis, ProjectionRowLabel);
            p.ScaleX = ClampScale(NumberField(projectW, p.ScaleX * 100, "F0", 50) / 100f);
            GUILayout.Label("×", theme.CardAxis, GUILayout.Width(12));
            p.ScaleY = ClampScale(NumberField(projectH, p.ScaleY * 100, "F0", 50) / 100f);
            if (GUILayout.Button(new GUIContent("100%", "Back to the size the image had when it appeared, with its own proportions."), theme.CardButton, GUILayout.Width(50)))
                p.ScaleX = p.ScaleY = 1f;
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            float uniform = Mathf.Sqrt(p.ScaleX * p.ScaleY);
            float slider = GUILayout.HorizontalSlider(Mathf.Log10(uniform), -2f, 2f, ProjectionSlider);
            if (Mathf.Abs(slider - Mathf.Log10(uniform)) > 1e-4f)
            {
                float factor = Mathf.Pow(10, slider) / uniform;
                p.ScaleX = ClampScale(p.ScaleX * factor); p.ScaleY = ClampScale(p.ScaleY * factor);
            }
            GUILayout.BeginHorizontal();
            GUILayout.Label(new GUIContent("Angle °", "Turn the image, counterclockwise as seen from where it was aimed."), theme.CardAxis, ProjectionRowLabel);
            float angle = GUILayout.HorizontalSlider(p.Angle, -180f, 180f, ProjectionSlider);
            if (angle != p.Angle) p.Angle = NormalizeAngle(angle);
            p.Angle = NormalizeAngle(NumberField(projectAngle, p.Angle, "F1", 50));
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent("0°", "Straighten the image."), theme.CardButton, GUILayout.Width(40))) p.Angle = 0;
            if (GUILayout.Button(new GUIContent("Flip ↔", "Mirror the image left to right around its own center. Click again to undo the flip."),
                p.FlipX ? theme.CardOn : theme.CardButton)) p.FlipX = !p.FlipX;
            if (GUILayout.Button(new GUIContent("Flip ↕", "Mirror the image top to bottom around its own center. Click again to undo the flip."),
                p.FlipY ? theme.CardOn : theme.CardButton)) p.FlipY = !p.FlipY;
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();

            // ---- Right: where it lands ----
            GUILayout.BeginVertical(theme.UvCard, ProjectionColumn);
            GUILayout.Label(new GUIContent("Where it lands", "Which parts of the checked garments the image reaches."), theme.CardHeading);
            GUILayout.BeginHorizontal();
            GUILayout.Label(new GUIContent("Reach", "Where the image may land. Point at each choice for what it does."), theme.CardAxis, ProjectionRowLabel);
            int reach = (int)projector.Reach;
            if (only)
                GUILayout.Label(new GUIContent(ReachNames[reach], "Choose Outer only or Both sides to use another reach."), theme.CardNote);
            else if (GUILayout.Button(new GUIContent(ReachNames[reach] + (projectionReachOpen ? "  ▲" : "  ▼"), ReachHints[reach]), theme.CardButton, GUILayout.ExpandWidth(true)))
                projectionReachOpen = !projectionReachOpen;
            GUILayout.EndHorizontal();
            if (projectionReachOpen)
                for (int i = 0; i < ReachNames.Length; i++)
                    if (GUILayout.Button(new GUIContent(ReachNames[i], ReachHints[i]), i == reach ? theme.CardOn : theme.CardButton))
                    {
                        projectionReachOpen = false;
                        if (i != reach)
                        {
                            projector.Reach = (ImageProjectionReach)i;
                            if (projector.Reach == ImageProjectionReach.Wrap) SetProjectionWrapCenter(projector);
                        }
                    }
            bool enabledBefore = GUI.enabled;
            GUI.enabled = enabledBefore && !wrap;
            string notForWrap = wrap ? " (Wrap around reaches every surface in its band, so this doesn't apply.)" : "";
            GUILayout.BeginHorizontal();
            GUILayout.Label(new GUIContent("Steep °", "Surfaces that turn away from the projector (the sides of a torso, the edge of a sleeve) stretch the image into streaks. " +
                "Past this angle the image is left off (90° keeps it everywhere the projector reaches)." + notForWrap), theme.CardAxis, ProjectionRowLabel);
            float steep = GUILayout.HorizontalSlider(projector.SteepLimit, ImageProjector.MinSteepLimit, ImageProjector.MaxSteepLimit, ProjectionSlider);
            if (Mathf.Abs(steep - projector.SteepLimit) > .01f) projector.SteepLimit = Mathf.Round(steep);
            projector.SteepLimit = Mathf.Clamp(NumberField(projectSteep, projector.SteepLimit, "F0", 40), ImageProjector.MinSteepLimit, ImageProjector.MaxSteepLimit);
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            GUILayout.Label(new GUIContent("Fade °", "How gradually the image fades out before the Steep angle. 0° gives a hard edge with no fade; with Steep at 90° as well, the image keeps full strength everywhere it reaches." + notForWrap), theme.CardAxis, ProjectionRowLabel);
            float width = GUILayout.HorizontalSlider(projector.FadeWidth, 0f, ImageProjector.MaxFadeWidth, ProjectionSlider);
            if (Mathf.Abs(width - projector.FadeWidth) > .01f) projector.FadeWidth = Mathf.Round(width);
            projector.FadeWidth = Mathf.Clamp(NumberField(projectFade, projector.FadeWidth, "F0", 40), 0f, ImageProjector.MaxFadeWidth);
            GUILayout.EndHorizontal();
            GUI.enabled = enabledBefore;

            bool selectionReady = ProjectionSelectionReady;
            GUILayout.BeginHorizontal();
            GUI.enabled = enabledBefore && (selectionReady || placementInSelection);
            bool inside = GUILayout.Toggle(placementInSelection, new GUIContent("Selection only", selectionReady
                ? "Only inside the selection: project only onto the selected parts (selected faces and/or the area from Brush selection or Select by color, their overlap where both exist). Checked targets with nothing selected are left out."
                : "Select faces, brush an area or select colors first. The image is then projected only inside that selection."), GUILayout.ExpandWidth(false));
            if (inside != placementInSelection) { placementInSelection = inside; placementMaskKey = null; placementOverlayDirty = true; }
            GUILayout.Space(6);
            GUI.enabled = enabledBefore && PaintRoot;
            bool mirror = GUILayout.Toggle(showMirror, new GUIContent("3D mirror",
                "Cut the image at the 3D mirror plane and mirror one part onto the other side of the body, like mirrored strokes: a symmetric result with no overlapping copies. Same Mirror setting as for painting."), GUILayout.ExpandWidth(false));
            if (mirror != showMirror) showMirror = mirror;
            GUI.enabled = enabledBefore;
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            if (ProjectionLiningApplies && !wrap)
            {
                GUI.enabled = enabledBefore && !ProjectionComputing && !Busy;
                int current = (int)LiningPreferences.Mode;
                int choice = LiningToolbar(theme, current, ProjectionSides);
                if (choice >= 0 && choice != current)
                {
                    LiningPreferences.Mode = (LiningMode)choice;
                    if (choice != 0) Attempt(delegate { PrepareLining(PaintAcrossCheckedMeshes); });
                    if (LiningPreferences.Only) projector.Reach = ImageProjectionReach.Visible;
                }
                GUI.enabled = enabledBefore;
                if (LiningPreferences.Only)
                    GUILayout.Label("The outside is a guide. Place applies the image to the lining only.", theme.MeshDetail);
            }
            if (showMirror && PaintRoot)
            {
                var split = ProjectionMirrorNow(projector.MakeFrame(p));
                GUILayout.BeginHorizontal();
                GUILayout.Label("Keeps the " + (ProjectionKeepsLeft(split) ? "left" : "right") + " part.", theme.CardNote);
                if (GUILayout.Button(new GUIContent("Other half", "Keep the part of the image on the other side of the mirror line instead, and mirror that one."), theme.CardButton, GUILayout.Width(84)))
                    projectionMirrorSwap = !projectionMirrorSwap;
                GUILayout.EndHorizontal();
            }
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();

            if (placementInSelection && !selectionReady)
                GUILayout.Label("The selection is empty, so nothing would be placed. Select faces, brush an area or select colors, or turn off Selection only.", theme.MeshDetail);
            if (SingleChannelBits(ChannelBits) && !p.NormalImage) GUILayout.Label("One-channel target: the image's brightness is used, its transparency sets the strength.", theme.CardNote);
            if (p.NormalImage) GUILayout.Label("Normal maps: the model shows the picture while you aim; the relief appears after Place.", theme.CardNote);

            // ---- View ----
            GUILayout.BeginVertical(theme.UvCard);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent("Aim from this view", "Project from the current camera direction instead. The image keeps its size and stays centered on the same point of the model."), theme.CardButton, GUILayout.Width(140)))
                AimProjectionFromView();
            GUILayout.Space(6);
            bool show = GUILayout.Toggle(placementPreview, new GUIContent("Preview on model", "Show the image on the character while you place it. Hidden parts drop out of the preview a moment after the image stops moving. Turn off to compare with the textures as they are now."), GUILayout.ExpandWidth(false));
            if (show != placementPreview)
            {
                placementPreview = show;
                foreach (var edit in overlayEdits.Values) if (edit.Document == document) edit.Revision = -1;
                placementOverlayDirty = true; projectionRenderKey = null; projectionRtKeys.Clear();
                if (previewEnabled) ApplyPreview();
            }
            GUILayout.Space(10);
            GUILayout.Label(new GUIContent("See-through %", "Fade the image on the model and in 2D view while you line it up, to see what is under it. Place is not faded: change the new layers' Opacity afterwards for that."), theme.CardAxis, GUILayout.ExpandWidth(false));
            float fade = GUILayout.HorizontalSlider(placementSeeThrough * 100f, 0f, 90f, ProjectionSlider);
            if (Mathf.Abs(fade - placementSeeThrough * 100f) > .01f) placementSeeThrough = Mathf.Clamp(fade, 0f, 90f) / 100f;
            placementSeeThrough = Mathf.Clamp(NumberField(placeSeeThrough, placementSeeThrough * 100f, "F0", 40), 0f, 90f) / 100f;
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();

            GUILayout.Label(new GUIContent("On the model: drag to move · corners resize (Shift keeps proportions) · round handle rotates (Shift: 15° steps) · Left Alt moves the camera.",
                "The pointer icon shows what dragging will do: four-way arrows move, diagonal arrows resize, and the curved arrow rotates."), theme.CardNote);
            if (!string.IsNullOrEmpty(placementStatus)) GUILayout.Label(placementStatus, theme.MeshDetail);

            bool review = ProjectionReviewCurrent;
            if (review) DrawProjectionReview(theme);

            // ---- Place, reset or close ----
            GUILayout.Space(2);
            GUILayout.BeginHorizontal();
            bool available = GUI.enabled;
            GUI.enabled = available && !Busy && !gesture && !finishStroke && textures > 0 && (!placementInSelection || selectionReady) && !ProjectionComputing;
            string placeText = ProjectionComputing ? "Projecting…" : review ? "Apply anyway   Enter" : textures > 1 ? "Place on new layers   Enter" : "Place on new layer   Enter";
            bool place = GUILayout.Button(new GUIContent(placeText, review
                ? "Place the image even though the parts marked in pink will show it too. Undo removes the new layers."
                : "Project the image onto the model as shown: each reached texture gets a new layer above the others. One Undo removes them all. Enter also places it."),
                GUI.enabled ? theme.CardPlace : theme.CardButton, GUILayout.ExpandWidth(true));
            GUI.enabled = available;
            bool reset = GUILayout.Button(new GUIContent("Reset", "Back to the starting size, straight and not flipped. The position and aim stay."), theme.CardButton, GUILayout.Width(80));
            bool cancel = GUILayout.Button(new GUIContent("Cancel   Backspace", "Close without placing the image. The textures are unchanged. Backspace also cancels."), theme.CardCancel, GUILayout.Width(150));
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();

            if (reset) { p.ScaleX = p.ScaleY = 1; p.Angle = 0; p.FlipX = p.FlipY = false; }
            if (place) placementRequest = RequestPlace;
            else if (cancel) placementRequest = RequestCancel;
        }

        private void DrawProjectionReview(UiTheme theme)
        {
            var r = projectionReview;
            GUILayout.BeginVertical(theme.UvCard);
            GUILayout.Label(new GUIContent("Shared texture space", "Some garments use one spot of their texture for two parts (for example both sleeves). A part that shares the spots the image lands on shows the image too."), theme.CardHeading);
            var names = new List<string>();
            foreach (var share in r.Shares) if (names.Count < 4 && !names.Contains(share.Name)) names.Add(share.Name);
            GUILayout.Label("The image also lands on texture space used by parts it doesn't reach (" + string.Join(", ", names.ToArray()) + (r.Shares.Count > names.Count ? ", …" : "") +
                "), about " + r.Pixels.ToString("N0") + " texture pixels. Those parts, marked in pink on the model, will show it too.", theme.MeshDetail);
            GUILayout.Label("To keep them apart, open the UV editor, select one of the parts in Islands mode and use Make room for selected island, then project again. Or apply anyway.", theme.CardNote);
            if (GUILayout.Button(new GUIContent("Back to placing", "Close this notice and keep adjusting the image. Nothing has changed."), theme.CardButton))
                projectionReview = null;
            GUILayout.EndVertical();
        }

        private void AimProjectionFromView()
        {
            var p = placement;
            Camera camera = Camera.main;
            if (p == null || p.Projector == null || !camera) return;
            Vector3 center = p.Projector.WorldCenter;
            p.Projector.Aim(camera, center);
            SetProjectionWrapCenter(p.Projector); // By Claude (0.50.171)
            projectionChangedAt = Time.realtimeSinceStartup;
            Message("The image is now projected from this view.");
        }
    }
}
