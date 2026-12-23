using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.63): the path lies on the mesh itself. Its curve is placed on the
    // fabric without the camera (each curve point is looked at from outside the fabric,
    // using the clicked points' outside directions), so turning the view no longer
    // changes where Stroke path paints, and parts of the path out of view are painted too.
    internal sealed partial class TexturePaintingPanel
    {
        private struct PathDab
        {
            internal TexturePaintSurface Surface;
            internal TexturePaintSurface.Hit Hit;
            internal bool BreakBefore;
        }

        private bool pathBrushFollows = true;
        private readonly List<PathDab> pathSurface = new List<PathDab>();
        private readonly List<Vector3> pathSurfaceKey = new List<Vector3>();
        private readonly List<Vector3> pathSurfaceKeyNow = new List<Vector3>();
        private readonly List<int> pathScratch = new List<int>();
        private const int PathMaximumSamples = 20000;

        // Everything that shapes the path; the cached surface path is reused while it is unchanged.
        private void PathShapeKey(List<Vector3> key)
        {
            key.Clear();
            key.Add(new Vector3(pathSmooth ? 1 : 0, paintPath.Closed ? 1 : 0, paintPath.Points.Count));
            foreach (var point in paintPath.Points) AddPathPointKey(key, point);
            foreach (var segment in paintPath.Segments) { key.Add(new Vector3(segment.Bends.Count, 0, 0)); foreach (var bend in segment.Bends) AddPathPointKey(key, bend); }
        }

        private static void AddPathPointKey(List<Vector3> key, PaintPathPoint point)
        {
            int id = point.Surface.GetHashCode();
            key.Add(new Vector3(id & 65535, (int)((uint)id >> 16), point.Face));
            key.Add(new Vector3(point.Surface.Surface.Revision, 0, 0));
            key.Add(point.World); key.Add(point.Outward);
        }

        // Length of the path's straight lines and handles: the scale for its sample spacing.
        private float PathRoughLength() { return PathRoughLength(paintPath); }
        private static float PathRoughLength(PaintPath path)
        {
            float length = 0;
            for (int i = 0; i < path.SegmentCount; i++)
            {
                Vector3 a = path.Points[i].World, b = path.Points[(i + 1) % path.Points.Count].World;
                Vector3 h = path.Handle(i);
                length += (h - a).magnitude + (b - h).magnitude;
            }
            return length;
        }

        private float PathPreviewStep { get { return Mathf.Max(PathRoughLength() / 300f, 1e-5f); } }

        private readonly List<PaintPathPoint> pathDiamonds = new List<PaintPathPoint>();
        private readonly TexturePaintPathPatch pathInputPatch = new TexturePaintPathPatch();
        private PaintPathPoint pathInputAnchor;
        private int pathInputFace, pathInputRevision;
        private Vector3 pathInputStart, pathInputEnd;
        private bool pathInputReachable;

        private static PathDab AnchorDab(PaintPathPoint p)
        {
            var uv = p.Surface.UV;
            return new PathDab { Surface = p.Surface, Hit = new TexturePaintSurface.Hit { Point = p.World,
                Normal = p.Outward, Face = p.Face, UV = uv[p.A] * p.Bary.x + uv[p.B] * p.Bary.y + uv[p.C] * p.Bary.z } };
        }

        // A click on a second checked material can deliberately start a cross-material span.
        // On the same material, nearby islands of geometry must actually meet locally.
        private bool CanExtendPathTo(TexturePaintSurface owner, TexturePaintSurface.Hit hit)
        {
            if (owner == null) return false;
            if (paintPath.Points.Count == 0) return true;
            PaintPathPoint last = paintPath.Points[paintPath.Points.Count - 1];
            return last.Surface != owner || PathFaceReachable(last, hit);
        }

        private bool PathFaceReachable(PaintPathPoint anchor, TexturePaintSurface.Hit hit)
        {
            if (anchor.Face == hit.Face) return true;
            Vector3 start = anchor.World;
            int revision = anchor.Surface.Surface.Revision;
            if (pathInputAnchor != anchor || pathInputFace != hit.Face || pathInputRevision != revision ||
                (pathInputStart - start).sqrMagnitude > 1e-14f || (pathInputEnd - hit.Point).sqrMagnitude > 1e-14f)
            {
                pathInputPatch.Collect(anchor.Surface, anchor.Face, start, hit.Point, hit.Face);
                pathInputReachable = pathInputPatch.Contains(hit.Face);
                pathInputAnchor = anchor; pathInputFace = hit.Face; pathInputRevision = revision;
                pathInputStart = start; pathInputEnd = hit.Point;
            }
            return pathInputReachable;
        }

        private bool BuildSurfacePath(float step, List<PathDab> output)
        {
            return BuildAttachedPath(step, output, null);
        }

        private bool BuildAttachedPath(float step, List<PathDab> output, List<PaintPathPoint> diamonds)
        {
            output.Clear();
            if (diamonds != null) diamonds.Clear();
            if (!ValidatePath() || paintPath.Points.Count == 0 || paintPath.Flat) return false; // By Claude (0.50.238): a 2D path has no place on the mesh
            return BuildPathOnMesh(paintPath, pathSmooth, step, output, diamonds);
        }

        // By Claude (0.50.284): also for the paths that are only shown.
        private bool BuildPathOnMesh(PaintPath path, bool smooth, float step, List<PathDab> output, List<PaintPathPoint> diamonds)
        {
            output.Clear();
            if (diamonds != null) diamonds.Clear();
            step = Mathf.Max(step, PathRoughLength(path) / PathMaximumSamples, 1e-6f);
            var firstPatch = new TexturePaintPathPatch();
            var lastPatch = new TexturePaintPathPatch();
            var travel = new TexturePaintPathPatch();
            var knots = new List<PaintPathPoint>();
            var segments = new List<int>();
            for (int i = 0; i < path.Points.Count; i++)
            {
                knots.Add(path.Points[i]); segments.Add(i);
                if (i < path.SegmentCount)
                    foreach (var bend in path.Segments[i].Bends) { knots.Add(bend); segments.Add(i); }
            }
            output.Add(AnchorDab(knots[0]));
            int count = knots.Count;
            int spanCount = path.Closed ? count : count - 1;
            for (int span = 0; span < spanCount; span++)
            {
                int segment = segments[span];
                PaintPathPoint a = knots[span], b = knots[(span + 1) % count];
                Vector3 start = a.World, end = b.World;
                var bends = path.Segments[segment].Bends;
                bool first = a == path.Points[segment];
                if (first && diamonds != null) diamonds.Add(bends.Count > 0 ? bends[0] : null);
                firstPatch.Collect(a.Surface, a.Face, start, end);
                bool cross = a.Surface != b.Surface;
                if (cross) lastPatch.Collect(b.Surface, b.Face, end, start);
                bool attached = cross || firstPatch.Contains(b.Face);

                Vector3 before = (span > 0 || path.Closed) ? knots[(span - 1 + count) % count].World : 2 * start - end;
                Vector3 after = (span + 2 < count || path.Closed) ? knots[(span + 2) % count].World : 2 * end - start;
                if (!smooth && bends.Count > 1)
                {
                    if (first) before = 2 * start - end;
                    if (b == path.Points[(segment + 1) % path.Points.Count]) after = 2 * end - start;
                }
                // Sample the old line/Bezier/spline over each pinned span. An even sample count
                // gives the movable diamond an actual triangle halfway along an unbent segment.
                float length = Vector3.Distance(start, end);
                int samples = 2 * Mathf.Clamp(Mathf.CeilToInt(length / (2 * step)), 1, 10000);
                Vector3 outwardA = a.Outward, outwardB = b.Outward;
                for (int j = 1; attached && j < samples; j++)
                {
                    float t = j / (float)samples;
                    Vector3 world;
                    if (smooth || bends.Count > 1) world = PaintPathCurve.CatmullRom(before, start, end, after, t);
                    else if (bends.Count == 1) world = PaintPathCurve.ThroughHandle(path.Points[segment].World,
                        bends[0].World, path.Points[(segment + 1) % path.Points.Count].World, (first ? t : t + 1f) * .5f);
                    else world = Vector3.Lerp(start, end, t);
                    Vector3 outward = Vector3.Lerp(outwardA, outwardB, t).normalized;
                    if (outward.sqrMagnitude < .5f) outward = output[output.Count - 1].Hit.Normal;
                    PathDab previous = output[output.Count - 1];
                    float reach = Vector3.Distance(world, previous.Hit.Point) + Mathf.Max(step * 2f, .00001f);
                    float best = float.MaxValue; bool under = false;
                    TexturePaintSurface owner = null;
                    var hit = new TexturePaintSurface.Hit();
                    a.Surface.FindPathSample(firstPatch, world, outward, previous.Surface, previous.Hit, travel, reach, pathScratch, ref best, ref under, ref owner, ref hit);
                    if (cross) b.Surface.FindPathSample(lastPatch, world, outward, previous.Surface, previous.Hit, travel, reach, pathScratch, ref best, ref under, ref owner, ref hit);
                    if (owner == null) { attached = false; break; }
                    output.Add(new PathDab { Surface = owner, Hit = hit });
                    if (diamonds != null && bends.Count == 0 && j == samples / 2)
                        diamonds[segment] = PaintPathPoint.FromHit(owner, hit);
                }
                PathDab last = output[output.Count - 1], pinned = AnchorDab(b);
                if (attached && last.Surface == b.Surface) attached = travel.CanReach(b.Surface, last.Hit, pinned.Hit);
                if (!attached)
                {
                    if (diamonds == null) { output.Clear(); return false; }
                    pinned.BreakBefore = true;
                }
                output.Add(pinned);
            }
            return true;
        }

        private List<PathDab> PreviewSurfacePath()
        {
            if (!ValidatePath() || paintPath.Points.Count == 0 || paintPath.Flat) // By Claude (0.50.238)
            { pathSurface.Clear(); pathSurfaceKey.Clear(); pathDiamonds.Clear(); return pathSurface; }
            PathShapeKey(pathSurfaceKeyNow);
            bool same = pathSurfaceKeyNow.Count == pathSurfaceKey.Count;
            for (int i = 0; same && i < pathSurfaceKey.Count; i++) if (pathSurfaceKey[i] != pathSurfaceKeyNow[i]) same = false;
            if (!same)
            {
                BuildAttachedPath(PathPreviewStep, pathSurface, pathDiamonds);
                pathSurfaceKey.Clear(); pathSurfaceKey.AddRange(pathSurfaceKeyNow);
            }
            return pathSurface;
        }

        private bool TryPathDiamondPoint(int segment, out PaintPathPoint point)
        {
            point = segment >= 0 && segment < pathDiamonds.Count ? pathDiamonds[segment] : null;
            return point != null && point.Valid;
        }

        // The path on the mesh as screen points; false when part of it is behind the camera.
        private bool PathScreenPolyline(Camera camera, List<Vector2> output)
        {
            output.Clear();
            foreach (var dab in PreviewSurfacePath())
            {
                bool front; Vector2 p = GuiPoint(camera, dab.Hit.Point, out front);
                if (!front || dab.BreakBefore) { output.Clear(); return false; }
                output.Add(p);
            }
            return output.Count > 0;
        }

        // The path on the mesh; parts on the far side of the fabric are drawn thin and dim.
        private void DrawSurfacePathLine(Camera camera)
        {
            LoadPathColors();
            var dabs = PreviewSurfacePath();
            Vector3 eye = camera.transform.position;
            float jump = PathPreviewStep * 8f;
            for (int pass = 0; pass < 2; pass++)
                for (int i = 1; i < dabs.Count; i++)
                {
                    Vector3 a = dabs[i - 1].Hit.Point, b = dabs[i].Hit.Point;
                    if (dabs[i].BreakBefore || (b - a).magnitude > jump) continue;
                    bool fa, fb; Vector2 sa = GuiPoint(camera, a, out fa), sb = GuiPoint(camera, b, out fb);
                    if (!fa || !fb) continue;
                    bool facing = Vector3.Dot(dabs[i].Hit.Normal, eye - b) > 0;
                    if (facing) Line(sa, sb, pass == 0 ? PathOutline : pathLineColor, pass == 0 ? 4 : 2);
                    else if (pass == 1) Line(sa, sb, Color.Lerp(pathLineColor, new Color(.4f, .4f, .4f, 1f), .55f), 1);
                }
        }

        // Choose the nearest on-surface sample at each requested distance. Keeping
        // the next distance in arc length avoids cumulative drift on curved paths.
        internal static List<int> LayerStampDabIndices(IList<float> distances, bool closed, float closingLength, float requestedSpacing)
        {
            var result = new List<int>();
            if (distances.Count == 0 || !(requestedSpacing > 0)) return result;
            result.Add(0);
            double last = distances[distances.Count - 1], total = last + (closed ? Math.Max(0, closingLength) : 0);
            if (total <= 0) return result;
            double intervals = total / requestedSpacing;
            int count = closed ? (int)Math.Min(distances.Count, Math.Max(1, Math.Round(intervals, MidpointRounding.AwayFromZero))) :
                (int)Math.Min(distances.Count, 1 + Math.Floor(intervals + 1e-6));
            double step = closed ? total / count : requestedSpacing;
            int cursor = 0;
            for (int n = 1; n < count; ++n)
            {
                double wanted = n * step;
                while (cursor + 1 < distances.Count && distances[cursor + 1] <= wanted) ++cursor;
                int nearest = cursor;
                if (nearest + 1 < distances.Count && distances[nearest + 1] - wanted < wanted - distances[nearest])
                    ++nearest;
                if (closed && total - distances[nearest] < step * .5) nearest = cursor;
                if (nearest != result[result.Count - 1]) result.Add(nearest);
            }
            return result;
        }

        // Brush marks along the path on the mesh, evenly spaced along the fabric.
        private List<PaintSample> SurfacePathSamples(Camera camera, List<PathDab> dabs, float worldRadius, float spacing)
        {
            var samples = new List<PaintSample>();
            Vector3 eye = camera.transform.position;
            float carry = spacing;
            Vector3 previous = Vector3.zero; bool hasPrevious = false;
            List<int> repeatMarks = null;
            int nextMark = 0;
            if (tool == 0 && IsPathLayerBrush && dabs.Count > 0)
            {
                var distances = new float[dabs.Count];
                for (int i = 1; i < dabs.Count; ++i)
                    distances[i] = distances[i - 1] + (dabs[i].Hit.Point - dabs[i - 1].Hit.Point).magnitude;
                float closing = (dabs[0].Hit.Point - dabs[dabs.Count - 1].Hit.Point).magnitude;
                repeatMarks = LayerStampDabIndices(distances, paintPath.Closed, closing, spacing);
            }
            for (int i = 0; i < dabs.Count; i++)
            {
                if (repeatMarks != null)
                {
                    if (nextMark == repeatMarks.Count) break;
                    if (repeatMarks[nextMark] != i) continue;
                    ++nextMark;
                }
                else
                {
                    if (i > 0) carry += (dabs[i].Hit.Point - dabs[i - 1].Hit.Point).magnitude;
                    if (carry < spacing) continue;
                    carry = 0;
                }
                var dab = dabs[i];
                TexturePaintSurface.Hit hit = dab.Hit;
                Vector3 normal = hit.Normal.sqrMagnitude > 1e-12f ? hit.Normal.normalized : -camera.transform.forward;
                Vector3 facingDirection = -normal;
                // Brush orientation: along the path, or the camera's orientation laid onto the fabric.
                bool loop = repeatMarks != null && paintPath.Closed;
                int next = i + 1 < dabs.Count ? i + 1 : loop ? 0 : i;
                int prior = i > 0 ? i - 1 : loop ? dabs.Count - 1 : i;
                Vector3 along = dabs[next].Hit.Point - dabs[prior].Hit.Point;
                Vector3 right = pathBrushFollows ? Vector3.ProjectOnPlane(along, normal) : Vector3.zero;
                if (right.sqrMagnitude < 1e-14f) right = Vector3.ProjectOnPlane(camera.transform.right, normal);
                if (right.sqrMagnitude < 1e-14f) right = Vector3.ProjectOnPlane(camera.transform.up, normal);
                right.Normalize();
                Vector3 up = Vector3.Cross(facingDirection, right);
                Quaternion turn = Quaternion.AngleAxis(brushRotation, facingDirection);
                right = turn * right; up = turn * up;
                // Seen from the camera: painted as usual from there. Out of view: painted as
                // if seen straight on, from the same distance.
                Vector3 view = hit.Point + normal * Mathf.Max(.0001f, Vector3.Distance(eye, hit.Point));
                bool front; Vector2 screen = GuiPoint(camera, hit.Point, out front);
                TexturePaintSurface.Hit seen;
                if (front && Vector3.Dot(normal, eye - hit.Point) > 0 && PaintRaycast(camera, screen, out seen) && (seen.Point - hit.Point).magnitude < worldRadius * .25f + 1e-5f &&
                    (!PaintAcrossCheckedMeshes || multiHitSurface == dab.Surface)) view = eye;
                TexturePaintSurface owner = PaintAcrossCheckedMeshes ? dab.Surface : surface;
                TexturePaintDocument ownerDoc = document;
                if (PaintAcrossCheckedMeshes) { ownerDoc = null; foreach (var t in multiTargets) if (t.Surface == owner) { ownerDoc = t.Document; break; } }
                var thin = WorldPaintDab(worldRadius, owner, hit.Face, ownerDoc);
                Vector3 delta = hasPrevious ? hit.Point - previous : Vector3.zero;
                if (delta.magnitude > worldRadius * 2) delta = Vector3.zero;
                var sample = new PaintSample { Hit = hit, OwnerSurface = owner, View = view, Radius = thin.Radius, Fade = thin.Fade, StableRound = thin.StableRound, LiningOnly = thin.LiningOnly, LiningMaximum = thin.LiningMaximum, Right = right, Up = up, Delta = delta };
                ApplyPen(ref sample, 1f); samples.Add(sample);
                previous = hit.Point; hasPrevious = true;
                if (showMirror) // By Claude (0.50.2): also across several meshes
                {
                    TexturePaintSurface.Hit mirror; TexturePaintSurface mirrorOwner;
                    if (MirrorDabHit(hit, worldRadius, out mirror, out mirrorOwner, brushSource:owner))
                    {
                        var mirrored = new PaintSample { Hit = mirror, OwnerSurface = PaintAcrossCheckedMeshes ? mirrorOwner : null, View = TexturePaintSurface.ReflectPoint(view, MirrorOrigin, MirrorNormal), Radius = thin.Radius, Fade = thin.Fade, StableRound = thin.StableRound, LiningOnly = thin.LiningOnly, LiningMaximum = thin.LiningMaximum,
                            Right = TexturePaintSurface.ReflectDirection(right, MirrorNormal), Up = TexturePaintSurface.ReflectDirection(up, MirrorNormal), Delta = TexturePaintSurface.ReflectDirection(delta, MirrorNormal) };
                        ApplyPen(ref mirrored, 1f); samples.Add(mirrored);
                    }
                }
            }
            return samples;
        }

        // The same queued work as a dragged stroke (see QueueLine).
        private void EnqueuePathSamples(List<PaintSample> samples, bool linked)
        {
            if (samples.Count == 0) return;
            float feather = brushShape == null && Mathf.Abs(brushAspect - 1f) > .001f ? 0 : softness;
            if (PaintAcrossCheckedMeshes) jobs.Enqueue(RunMultiSamples(samples, WorldBrushColor, MultiPaintsMainColor && !PaintingMask ? 7 : ChannelBits, tool == 5 ? 1 : flow, opacity, feather, StrokeErases, StrokeShape(true),
                MultiPaintsMainColor ? GroupBrushHasColors : UsesOriginalBrushColors, wrapSurface, EffectiveWrapMaximumBend, tool == 5 ? BlurRadius : 0).GetEnumerator());
            else jobs.Enqueue(RunSamples(samples, paintColor, ChannelBits, tool == 4 || tool == 5 ? 1 : flow, opacity, feather, StrokeErases, tool == 4, StrokeShape(), linked, wrapSurface, EffectiveWrapMaximumBend, UsesOriginalBrushColors, tool == 5 ? BlurRadius : 0).GetEnumerator());
        }

        // One brush size in world units for the whole path: the brush size as it looks at the
        // middle of the path from the current view, so the line has an even width everywhere.
        private float PathWorldRadius(Camera camera)
        {
            Vector3 middle = Vector3.zero;
            foreach (var point in paintPath.Points) middle += point.World;
            middle /= Mathf.Max(1, paintPath.Points.Count);
            if (camera.WorldToScreenPoint(middle).z <= 0) middle = camera.transform.position + camera.transform.forward * Mathf.Max(.01f, Vector3.Distance(camera.transform.position, middle));
            return WorldRadius(camera, middle);
        }
    }
}
