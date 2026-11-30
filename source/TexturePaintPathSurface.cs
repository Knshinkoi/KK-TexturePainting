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
        }

        private bool pathBrushFollows = true;
        private readonly List<PathDab> pathSurface = new List<PathDab>();
        private readonly List<Vector3> pathSurfaceKey = new List<Vector3>();
        private readonly List<Vector3> pathSurfaceKeyNow = new List<Vector3>();
        private readonly List<int> pathScratch = new List<int>();
        private readonly List<Vector3> pathDense = new List<Vector3>();
        private const int PathMaximumSamples = 20000;

        // Everything that shapes the path; the cached surface path is reused while it is unchanged.
        private void PathShapeKey(List<Vector3> key)
        {
            key.Clear();
            key.Add(new Vector3(pathSmooth ? 1 : 0, paintPath.Closed ? 1 : 0, paintPath.Points.Count));
            foreach (var point in paintPath.Points) { key.Add(point.World); key.Add(point.Outward); }
            foreach (var segment in paintPath.Segments) { key.Add(new Vector3(segment.Bends.Count, 0, 0)); foreach (var bend in segment.Bends) { key.Add(bend.World); key.Add(bend.Outward); } }
        }

        // Length of the path's straight lines and handles: the scale for its sample spacing.
        private float PathRoughLength()
        {
            float length = 0;
            for (int i = 0; i < paintPath.SegmentCount; i++)
            {
                Vector3 a = paintPath.Points[i].World, b = paintPath.Points[(i + 1) % paintPath.Points.Count].World;
                Vector3 h = paintPath.Handle(i);
                length += (h - a).magnitude + (b - h).magnitude;
            }
            return length;
        }

        private float PathPreviewStep { get { return Mathf.Max(PathRoughLength() / 300f, 1e-5f); } }

        // The path's curve placed on the mesh, one point about every 'step' (world units).
        private bool BuildSurfacePath(float step, List<PathDab> output)
        {
            output.Clear();
            if (!ValidatePath() || paintPath.Points.Count == 0) return false;
            float rough = PathRoughLength();
            step = Mathf.Max(step, rough / PathMaximumSamples, 1e-6f);
            var anchors = new List<Vector3>(); var outwards = new List<Vector3>(); var surfaces = new List<TexturePaintSurface>();
            foreach (var point in paintPath.Points)
            {
                anchors.Add(point.World); outwards.Add(point.Outward);
                if (!surfaces.Contains(point.Surface)) surfaces.Add(point.Surface);
            }
            float bend = 0;
            for (int i = 0; i < paintPath.SegmentCount; i++)
                foreach (var handle in paintPath.Segments[i].Bends)
                {
                    bend = Mathf.Max(bend, (handle.World - paintPath.Midpoint(i)).magnitude);
                    // A diamond on another checked mesh also counts (multi-mesh).
                    if (!surfaces.Contains(handle.Surface)) surfaces.Add(handle.Surface);
                    anchors.Add(handle.World); outwards.Add(handle.Outward);
                }
            float spacing = step;
            Func<Vector3, Vector3, int> steps = delegate(Vector3 a, Vector3 b) { return Mathf.Clamp(Mathf.CeilToInt((b - a).magnitude / spacing), 1, 4096); };
            paintPath.Flatten(pathSmooth, steps, pathWorld);
            PaintPathCurve.Densify(pathWorld, step, pathDense); // By Claude (0.43.64): straight lines too
            Vector3 previous = anchors[0];
            foreach (Vector3 world in pathDense)
            {
                // Outside direction here: the clicked points' outside directions, nearer ones counting more.
                Vector3 outward = Vector3.zero; float nearest = float.MaxValue;
                for (int i = 0; i < anchors.Count; i++)
                {
                    float d2 = (anchors[i] - world).sqrMagnitude;
                    nearest = Mathf.Min(nearest, d2);
                    outward += outwards[i] / (d2 + step * step);
                }
                if (outward.sqrMagnitude < 1e-20f) outward = outwards[0];
                TexturePaintSurface owner; TexturePaintSurface.Hit hit;
                if (TexturePaintSurface.PlacePathPoint(surfaces, world, outward, Mathf.Sqrt(nearest), bend + step * 4f, previous, pathScratch, out owner, out hit))
                { output.Add(new PathDab { Surface = owner, Hit = hit }); previous = hit.Point; }
            }
            return output.Count > 0;
        }

        // The cached path for drawing and Make selection.
        private List<PathDab> PreviewSurfacePath()
        {
            if (!ValidatePath() || paintPath.Points.Count == 0) { pathSurface.Clear(); pathSurfaceKey.Clear(); return pathSurface; }
            PathShapeKey(pathSurfaceKeyNow);
            bool same = pathSurfaceKeyNow.Count == pathSurfaceKey.Count;
            for (int i = 0; same && i < pathSurfaceKey.Count; i++) if (pathSurfaceKey[i] != pathSurfaceKeyNow[i]) same = false;
            if (!same)
            {
                BuildSurfacePath(PathPreviewStep, pathSurface);
                BuildDiamondPositions();
                pathSurfaceKey.Clear(); pathSurfaceKey.AddRange(pathSurfaceKeyNow);
            }
            return pathSurface;
        }

        // By Claude (0.43.65): where each segment's diamond is drawn. A bent segment's
        // diamond is its handle (on the fabric). An unbent one sits on the fabric under the
        // middle of its line, not on the straight line through the mesh.
        private readonly List<Vector3> pathDiamonds = new List<Vector3>();
        private void BuildDiamondPositions()
        {
            pathDiamonds.Clear();
            var surfaces = new List<TexturePaintSurface>();
            foreach (var point in paintPath.Points) if (!surfaces.Contains(point.Surface)) surfaces.Add(point.Surface);
            for (int i = 0; i < paintPath.SegmentCount; i++)
            {
                if (paintPath.Segments[i].Bends.Count > 0) { pathDiamonds.Add(paintPath.Segments[i].Bends[0].World); continue; }
                PaintPathPoint a = paintPath.Points[i], b = paintPath.Points[(i + 1) % paintPath.Points.Count];
                Vector3 middle = paintPath.Midpoint(i);
                float half = (b.World - a.World).magnitude * .5f;
                TexturePaintSurface owner; TexturePaintSurface.Hit hit;
                if (TexturePaintSurface.PlacePathPoint(surfaces, middle, a.Outward + b.Outward, half, Mathf.Max(half * .1f, 1e-5f), middle, pathScratch, out owner, out hit))
                    pathDiamonds.Add(hit.Point);
                else pathDiamonds.Add(middle);
            }
        }

        private Vector3 DiamondPosition(int segment)
        {
            PreviewSurfacePath();
            return segment < pathDiamonds.Count ? pathDiamonds[segment] : paintPath.Handle(segment);
        }

        // The path on the mesh as screen points; false when part of it is behind the camera.
        private bool PathScreenPolyline(Camera camera, List<Vector2> output)
        {
            output.Clear();
            foreach (var dab in PreviewSurfacePath())
            {
                bool front; Vector2 p = GuiPoint(camera, dab.Hit.Point, out front);
                if (!front) { output.Clear(); return false; }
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
                    if ((b - a).magnitude > jump) continue;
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
                var sample = new PaintSample { Hit = hit, OwnerSurface = owner, View = view, Radius = thin.Radius, Fade = thin.Fade, StableRound = thin.StableRound, LiningMaximum = thin.LiningMaximum, Right = right, Up = up, Delta = delta };
                ApplyPen(ref sample, 1f); samples.Add(sample);
                previous = hit.Point; hasPrevious = true;
                if (showMirror) // By Claude (0.50.2): also across several meshes
                {
                    TexturePaintSurface.Hit mirror; TexturePaintSurface mirrorOwner;
                    if (MirrorDabHit(hit, worldRadius, out mirror, out mirrorOwner))
                    {
                        var mirrored = new PaintSample { Hit = mirror, OwnerSurface = PaintAcrossCheckedMeshes ? mirrorOwner : null, View = TexturePaintSurface.ReflectPoint(view, MirrorOrigin, MirrorNormal), Radius = thin.Radius, Fade = thin.Fade, StableRound = thin.StableRound, LiningMaximum = thin.LiningMaximum,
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
