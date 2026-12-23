using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.62): the Path tool's data and math. Kept free of panel state so
    // it can be checked outside the game.
    //
    // A path is a list of points stuck to the model (a face and a position inside it),
    // joined by segments. Each segment has a list of bend handles: none = a straight
    // line, one = a curve that passes through that handle. The list allows more
    // handles later (the curve then passes through all of them in order).
    internal sealed class PaintPathPoint
    {
        internal TexturePaintSurface Surface;
        internal int Face;
        internal Vector3 Bary;
        // The face's three vertex numbers when the point was placed: if the surface now
        // holds a different mesh, the point no longer belongs to it.
        internal int A, B, C;
        // By Claude (0.43.63): which side of the face was clicked (+1 along the face's
        // winding normal, -1 against it): the outside of the fabric at this point.
        internal float Side = 1f;
        // By Claude (0.50.238): a point of a path drawn in the 2D view: a spot on the texture (0-1 UV),
        // not on the mesh. World is then (u, v, 0).
        internal bool Flat;
        internal Vector2 Uv;
        // By Claude (0.50.284): the mesh material it was placed on, to find it again on a later surface or in a reopened project.
        internal PaintPathHome Home;

        // The same point on another surface of its mesh; null when that surface has different faces.
        internal PaintPathPoint On(PaintPathGround ground)
        {
            var point = new PaintPathPoint { Surface = Flat ? null : ground.Surface, Face = Face, Bary = Bary, A = A, B = B, C = C, Side = Side, Flat = Flat, Uv = Uv, Home = ground.Home };
            return point.Valid ? point : null;
        }

        internal static PaintPathPoint FromUv(Vector2 uv)
        {
            return new PaintPathPoint { Flat = true, Uv = new Vector2(Mathf.Clamp01(uv.x), Mathf.Clamp01(uv.y)) };
        }

        internal static PaintPathPoint FromHit(TexturePaintSurface surface, TexturePaintSurface.Hit hit)
        {
            if (surface == null || surface.Triangles == null || surface.Positions == null || hit.Face < 0 || hit.Face * 3 + 2 >= surface.Triangles.Length) return null;
            var point = new PaintPathPoint { Surface = surface, Face = hit.Face };
            point.A = surface.Triangles[hit.Face * 3]; point.B = surface.Triangles[hit.Face * 3 + 1]; point.C = surface.Triangles[hit.Face * 3 + 2];
            if (point.A >= surface.Positions.Length || point.B >= surface.Positions.Length || point.C >= surface.Positions.Length) return null;
            point.Bary = PaintPathCurve.Barycentric(hit.Point, surface.Positions[point.A], surface.Positions[point.B], surface.Positions[point.C]);
            point.Side = Vector3.Dot(point.FaceNormal, hit.Normal) >= 0 ? 1f : -1f;
            return point;
        }

        internal bool Valid
        {
            get
            {
                if (Flat) return true;
                var s = Surface;
                if (s == null || s.Triangles == null || s.Positions == null || Face < 0 || Face * 3 + 2 >= s.Triangles.Length) return false;
                return s.Triangles[Face * 3] == A && s.Triangles[Face * 3 + 1] == B && s.Triangles[Face * 3 + 2] == C &&
                    A < s.Positions.Length && B < s.Positions.Length && C < s.Positions.Length;
            }
        }

        private Vector3 FaceNormal
        {
            get { var p = Surface.Positions; return TexturePaintGeometryNormals.Unit(Vector3.Cross(p[B] - p[A], p[C] - p[A])); }
        }

        // By Claude (0.43.63): the outside direction of the fabric at this point.
        internal Vector3 Outward { get { return FaceNormal * Side; } }

        // Where the point is now: it follows the cloth as the surface is updated.
        internal Vector3 World
        {
            get { if (Flat) return new Vector3(Uv.x, Uv.y, 0); var p = Surface.Positions; return p[A] * Bary.x + p[B] * Bary.y + p[C] * Bary.z; }
        }
    }

    internal sealed class PaintPathSegment
    {
        // By Claude (0.43.65): each bend handle (diamond) is a point on the fabric, like the
        // path's own points, so it can never sit inside the mesh and it follows the cloth.
        internal readonly List<PaintPathPoint> Bends = new List<PaintPathPoint>();
    }

    internal sealed class PaintPath
    {
        internal readonly List<PaintPathPoint> Points = new List<PaintPathPoint>();
        // Segments[i] joins Points[i] to Points[i + 1]; the last one (to Points[0]) is
        // only used when the path is closed. Always one segment per point.
        internal readonly List<PaintPathSegment> Segments = new List<PaintPathSegment>();
        internal bool Closed;
        // By Claude (0.50.238): drawn in the 2D view; one path is never on both.
        internal bool Flat { get { return Points.Count > 0 && Points[0].Flat; } }

        internal int SegmentCount { get { return Points.Count < 2 ? 0 : Closed ? Points.Count : Points.Count - 1; } }
        internal void Clear() { Points.Clear(); Segments.Clear(); Closed = false; }
        internal void Add(PaintPathPoint point) { Points.Add(point); Segments.Add(new PaintPathSegment()); }

        // Removing a point joins its neighbours with a straight segment.
        internal void RemoveAt(int index)
        {
            if (index < 0 || index >= Points.Count) return;
            Points.RemoveAt(index); Segments.RemoveAt(index);
            int before = index - 1;
            if (before < 0) before = Points.Count - 1;
            if (before >= 0 && before < Segments.Count) Segments[before].Bends.Clear();
            if (Points.Count < 3) Closed = false;
        }

        internal Vector3 Midpoint(int segment)
        {
            Vector3 a = Points[segment].World, b = Points[(segment + 1) % Points.Count].World;
            return (a + b) * .5f;
        }

        // The single bend handle (the first one) of a segment, in world space; the middle of
        // the straight line when the segment is not bent.
        internal Vector3 Handle(int segment)
        {
            var bends = Segments[segment].Bends;
            return bends.Count == 0 ? Midpoint(segment) : bends[0].World;
        }

        // By Claude (0.43.65): a copy of the path for Undo. Points are never changed in
        // place (moving one replaces it), so copying the lists is enough.
        internal sealed class State
        {
            internal readonly List<PaintPathPoint> Points = new List<PaintPathPoint>();
            internal readonly List<List<PaintPathPoint>> Bends = new List<List<PaintPathPoint>>();
            internal bool Closed;
        }

        internal State Save()
        {
            var state = new State { Closed = Closed };
            state.Points.AddRange(Points);
            foreach (var segment in Segments) state.Bends.Add(new List<PaintPathPoint>(segment.Bends));
            return state;
        }

        internal void Restore(State state)
        {
            Clear();
            for (int i = 0; i < state.Points.Count; i++)
            {
                Add(state.Points[i]);
                if (i < state.Bends.Count) Segments[i].Bends.AddRange(state.Bends[i]);
            }
            Closed = state.Closed && Points.Count >= 3;
        }

        internal void Flatten(bool smooth, Func<Vector3, Vector3, int> steps, List<Vector3> output)
        {
            var anchors = new List<Vector3>(Points.Count);
            var bends = new List<List<Vector3>>(Points.Count);
            for (int i = 0; i < Points.Count; i++)
            {
                anchors.Add(Points[i].World);
                var world = new List<Vector3>();
                if (i < SegmentCount)
                    foreach (var bend in Segments[i].Bends) world.Add(bend.World);
                bends.Add(world);
            }
            PaintPathCurve.Flatten(anchors, bends, Closed, smooth, steps, output);
        }
    }

    internal static class PaintPathCurve
    {
        // By Claude (0.50.241): how close in front of a path handle something may be and still count as touching
        // it (its own face and the neighbouring ones at grazing angles): half the face's average edge, at most 2%
        // of the distance to the camera, so a real layer over the handle still hides it.
        internal static float HandleAllowance(Vector3 a, Vector3 b, Vector3 c, float distance)
        {
            float edge = ((b - a).magnitude + (c - b).magnitude + (a - c).magnitude) / 3f;
            if (float.IsNaN(edge) || float.IsInfinity(edge) || !(distance > 0)) return 0;
            return Mathf.Min(edge * .5f, distance * .02f);
        }

        internal static Vector3 Barycentric(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 ab = b - a, ac = c - a, ap = p - a;
            float aa = Vector3.Dot(ab, ab), bb = Vector3.Dot(ab, ac), cc = Vector3.Dot(ac, ac);
            float det = aa * cc - bb * bb;
            if (Mathf.Abs(det) < 1e-18f) return new Vector3(1, 0, 0);
            float v = (cc * Vector3.Dot(ap, ab) - bb * Vector3.Dot(ap, ac)) / det;
            float w = (aa * Vector3.Dot(ap, ac) - bb * Vector3.Dot(ap, ab)) / det;
            return new Vector3(1 - v - w, v, w);
        }

        // A curve from a to b that passes through h halfway (quadratic Bezier whose
        // control point is placed so the curve meets the handle at t = 0.5).
        internal static Vector3 ThroughHandle(Vector3 a, Vector3 h, Vector3 b, float t)
        {
            Vector3 control = 2f * h - (a + b) * .5f;
            float u = 1 - t;
            return u * u * a + 2 * u * t * control + t * t * b;
        }

        // Centripetal Catmull-Rom between p1 and p2: it passes through every point,
        // and does not loop or overshoot at uneven point spacing.
        internal static Vector3 CatmullRom(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float t)
        {
            float t0 = 0, t1 = t0 + Knot(p0, p1), t2 = t1 + Knot(p1, p2), t3 = t2 + Knot(p2, p3);
            float u = Mathf.Lerp(t1, t2, t);
            Vector3 a1 = (t1 - u) / (t1 - t0) * p0 + (u - t0) / (t1 - t0) * p1;
            Vector3 a2 = (t2 - u) / (t2 - t1) * p1 + (u - t1) / (t2 - t1) * p2;
            Vector3 a3 = (t3 - u) / (t3 - t2) * p2 + (u - t2) / (t3 - t2) * p3;
            Vector3 b1 = (t2 - u) / (t2 - t0) * a1 + (u - t0) / (t2 - t0) * a2;
            Vector3 b2 = (t3 - u) / (t3 - t1) * a2 + (u - t1) / (t3 - t1) * a3;
            return (t2 - u) / (t2 - t1) * b1 + (u - t1) / (t2 - t1) * b2;
        }

        private static float Knot(Vector3 a, Vector3 b)
        {
            return Mathf.Max(Mathf.Sqrt((b - a).magnitude), 1e-4f);
        }

        // Points along a run through-points with Catmull-Rom; open runs get mirrored end
        // points, closed runs wrap around. The first point is written only when
        // includeFirst is set, so runs can be chained without repeats.
        private static void Spline(List<Vector3> through, bool closed, Func<Vector3, Vector3, int> steps, List<Vector3> output, bool includeFirst)
        {
            int n = through.Count;
            if (n == 0) return;
            if (includeFirst) output.Add(through[0]);
            int spans = closed ? n : n - 1;
            for (int i = 0; i < spans; i++)
            {
                Vector3 p1 = through[i], p2 = through[(i + 1) % n];
                Vector3 p0 = closed ? through[(i - 1 + n) % n] : i > 0 ? through[i - 1] : 2 * p1 - p2;
                Vector3 p3 = closed ? through[(i + 2) % n] : i + 2 < n ? through[i + 2] : 2 * p2 - p1;
                int count = Mathf.Clamp(steps(p1, p2), 1, 512);
                if ((p2 - p1).sqrMagnitude < 1e-16f) { output.Add(p2); continue; }
                for (int s = 1; s < count; s++) output.Add(CatmullRom(p0, p1, p2, p3, s / (float)count));
                output.Add(p2);
            }
        }

        // The whole path as a polyline (world space). bends[i] holds segment i's bend
        // handles in world space. A closed path ends with its first point again.
        internal static void Flatten(List<Vector3> anchors, List<List<Vector3>> bends, bool closed, bool smooth, Func<Vector3, Vector3, int> steps, List<Vector3> output)
        {
            output.Clear();
            int n = anchors.Count;
            if (n == 0) return;
            if (n == 1) { output.Add(anchors[0]); return; }
            if (n < 3) closed = false;
            int segments = closed ? n : n - 1;
            if (smooth)
            {
                // Smooth corners: one curve through every point and every bend handle.
                var through = new List<Vector3>();
                for (int i = 0; i < n; i++)
                {
                    through.Add(anchors[i]);
                    if (i < segments && i < bends.Count) through.AddRange(bends[i]);
                }
                Spline(through, closed, steps, output, true);
                return;
            }
            output.Add(anchors[0]);
            for (int i = 0; i < segments; i++)
            {
                Vector3 a = anchors[i], b = anchors[(i + 1) % n];
                List<Vector3> handles = i < bends.Count ? bends[i] : null;
                int handleCount = handles == null ? 0 : handles.Count;
                if (handleCount == 0) { output.Add(b); continue; }
                if (handleCount == 1)
                {
                    Vector3 h = handles[0];
                    int count = Mathf.Clamp(steps(a, h) + steps(h, b), 2, 1024);
                    for (int s = 1; s < count; s++) output.Add(ThroughHandle(a, h, b, s / (float)count));
                    output.Add(b);
                    continue;
                }
                // Several handles (for later): a curve through all of them, sharp at the points.
                var run = new List<Vector3>(handleCount + 2);
                run.Add(a); run.AddRange(handles); run.Add(b);
                Spline(run, false, steps, output, false);
            }
        }

        // By Claude (0.43.64): adds in-between points so no two neighbours are more than
        // 'step' apart. Straight lines come out of Flatten as just their two ends; without
        // this they were neither drawn on the fabric nor painted between the points.
        internal static void Densify(List<Vector3> input, float step, List<Vector3> output)
        {
            output.Clear();
            for (int i = 0; i < input.Count; i++)
            {
                if (i > 0 && step > 0)
                {
                    Vector3 a = input[i - 1], b = input[i];
                    int count = Mathf.Clamp(Mathf.CeilToInt((b - a).magnitude / step), 1, 4096);
                    for (int k = 1; k < count; k++) output.Add(Vector3.Lerp(a, b, k / (float)count));
                }
                output.Add(input[i]);
            }
        }

        // Even-odd fill of a polygon (screen points) on a grid of cells; inside[y * width + x]
        // is 1 for cells whose center is inside. Self-crossing paths alternate in and out.
        internal static void FillPolygon(List<Vector2> polygon, float originX, float originY, float cell, int width, int height, byte[] inside)
        {
            var crossings = new List<float>();
            int n = polygon.Count;
            for (int row = 0; row < height; row++)
            {
                float y = originY + (row + .5f) * cell;
                crossings.Clear();
                for (int i = 0; i < n; i++)
                {
                    Vector2 a = polygon[i], b = polygon[(i + 1) % n];
                    if ((a.y <= y && b.y > y) || (b.y <= y && a.y > y))
                        crossings.Add(a.x + (y - a.y) / (b.y - a.y) * (b.x - a.x));
                }
                if (crossings.Count < 2) continue;
                crossings.Sort();
                for (int k = 0; k + 1 < crossings.Count; k += 2)
                {
                    int x0 = Mathf.Max(0, Mathf.CeilToInt((crossings[k] - originX) / cell - .5f));
                    int x1 = Mathf.Min(width - 1, Mathf.FloorToInt((crossings[k + 1] - originX) / cell - .5f));
                    for (int x = x0; x <= x1; x++) inside[row * width + x] = 1;
                }
            }
        }
    }

    internal sealed partial class TexturePaintSurface
    {
        // By Claude (0.43.62): the camera at the moment Make selection was pressed.
        internal sealed class PathView
        {
            internal Matrix4x4 WorldToCamera, Projection;
            internal Rect Pixels;
            internal float ScreenHeight;
            internal bool Orthographic;
            internal Vector3 Eye, Forward;

            internal static PathView Of(Camera camera)
            {
                return new PathView { WorldToCamera = camera.worldToCameraMatrix, Projection = camera.projectionMatrix, Pixels = camera.pixelRect,
                    ScreenHeight = Screen.height, Orthographic = camera.orthographic, Eye = camera.transform.position,
                    Forward = camera.transform.forward };
            }

            internal PathView Reflected(Vector3 origin, Vector3 normal)
            {
                // Reflect world coordinates before the camera transform. Raster
                // samples can then use the same projection loop as the original.
                var reflection = Matrix4x4.identity;
                float planeOffset = 2f * Vector3.Dot(origin, normal);
                for (int row = 0; row < 3; row++)
                {
                    for (int column = 0; column < 3; column++)
                        reflection[row, column] -= 2f * normal[row] * normal[column];
                    reflection[row, 3] = planeOffset * normal[row];
                }
                var reflected = (PathView)MemberwiseClone();
                reflected.WorldToCamera = WorldToCamera * reflection;
                return reflected;
            }

            // Screen point (GUI coordinates, y down) and distance in front of the camera.
            internal bool ToGui(Vector3 world, out Vector2 gui, out float depth)
            {
                Vector3 v = WorldToCamera.MultiplyPoint3x4(world);
                Vector4 clip = Projection * new Vector4(v.x, v.y, v.z, 1);
                depth = -v.z; gui = Vector2.zero;
                if (clip.w <= 1e-7f || depth <= 0) return false;
                float x = clip.x / clip.w, y = clip.y / clip.w;
                gui = new Vector2(Pixels.x + (x * .5f + .5f) * Pixels.width, ScreenHeight - (Pixels.y + (y * .5f + .5f) * Pixels.height));
                return !(float.IsNaN(gui.x) || float.IsNaN(gui.y) || float.IsInfinity(gui.x) || float.IsInfinity(gui.y));
            }
        }

        // By Claude (0.43.63): puts a point of the path's curve onto this mesh without the
        // camera: looking at it from outside the fabric (along 'outward'), the first spot
        // of this mesh within reach is used; failing that, the nearest spot within reach.
        internal bool ProjectPathPoint(Vector3 point, Vector3 outward, float reach, List<int> scratch, out Hit hit, out float distance)
        {
            bool underCurve;
            return ProjectPathPoint(point, outward, reach, scratch, out hit, out distance, out underCurve);
        }

        // By Claude (0.43.86): underCurve tells whether the spot lies straight under the curve
        // (found by looking along 'outward') or is only this mesh's nearest spot.
        internal bool ProjectPathPoint(Vector3 point, Vector3 outward, float reach, List<int> scratch, out Hit hit, out float distance, out bool underCurve)
        {
            hit = new Hit(); distance = float.MaxValue; underCurve = false;
            if (Surface == null || Positions == null || Triangles == null || UV == null || !(reach > 0)) return false;
            if (outward.sqrMagnitude > 1e-12f)
            {
                Vector3 direction = -outward.normalized, origin = point - direction * reach;
                Hit found;
                if (Raycast(new Ray(origin, direction), out found) && Vector3.Dot(found.Point - origin, direction) <= 2 * reach)
                { hit = found; distance = (found.Point - point).magnitude; underCurve = true; return true; }
            }
            Surface.QuerySphere(point, reach, scratch);
            int best = -1; float bestDistance = reach * reach; Vector3 bestPoint = point;
            foreach (int face in scratch)
            {
                int t = face * 3;
                if (t < 0 || t + 2 >= Triangles.Length) continue;
                int ia = Triangles[t], ib = Triangles[t + 1], ic = Triangles[t + 2];
                if (ia >= Positions.Length || ib >= Positions.Length || ic >= Positions.Length) continue;
                Vector3 closest = Closest(point, Positions[ia], Positions[ib], Positions[ic]);
                float d = (closest - point).sqrMagnitude;
                if (d <= bestDistance) { bestDistance = d; best = face; bestPoint = closest; }
            }
            if (best < 0) return false;
            int at = best * 3, a = Triangles[at], b = Triangles[at + 1], c = Triangles[at + 2];
            Vector3 normal = TexturePaintGeometryNormals.Unit(Vector3.Cross(Positions[b] - Positions[a], Positions[c] - Positions[a]));
            if (Vector3.Dot(normal, outward) < 0) normal = -normal;
            Vector3 bary = Barycentric(bestPoint, Positions[a], Positions[b], Positions[c]);
            hit = new Hit { Point = bestPoint, Normal = normal, Face = best, UV = UV[a] * bary.x + UV[b] * bary.y + UV[c] * bary.z };
            distance = Mathf.Sqrt(bestDistance);
            return true;
        }

        // By Claude (0.43.63): places one curve point on any of the path's meshes. Several
        // reaches are tried (a curve can cut deep under a rounded surface) and the spot
        // nearest the previous placed point wins, so the path stays on the same layer of
        // fabric instead of jumping to a lining underneath.
        internal static bool PlacePathPoint(List<TexturePaintSurface> surfaces, Vector3 point, Vector3 outward, float anchorDistance, float minimumReach, Vector3 previous,
            List<int> scratch, out TexturePaintSurface owner, out Hit hit)
        {
            owner = null; hit = new Hit();
            float best = float.MaxValue; bool bestUnder = false;
            float[] reaches = { Mathf.Max(anchorDistance * .6f, minimumReach), Mathf.Max(anchorDistance * 1.5f, minimumReach), Mathf.Max(anchorDistance * 3f, minimumReach) };
            for (int r = 0; r < reaches.Length; r++)
            {
                if (r > 0 && reaches[r] <= reaches[r - 1] * 1.01f) continue;
                foreach (var s in surfaces)
                {
                    Hit found; float distance; bool under;
                    if (s == null || !s.ProjectPathPoint(point, outward, reaches[r], scratch, out found, out distance, out under)) continue;
                    // By Claude (0.43.86): a spot straight under the curve beats a mesh's nearest
                    // spot (with a bent path across several meshes, the edge of the mesh the path
                    // came from was nearer the previous point than the right spot on the next
                    // mesh, so the line slid along that edge). Among equals, nearest the previous
                    // point wins, which keeps the path on the outer fabric over a lining.
                    float score = (found.Point - previous).sqrMagnitude;
                    if ((under && !bestUnder) || (under == bestUnder && score < best)) { best = score; bestUnder = under; owner = s; hit = found; }
                }
            }
            return owner != null;
        }

        // By Claude (0.43.62): marks every texture pixel whose spot on this mesh is seen
        // inside the closed path (screen polygon). Hidden spots are left alone: a depth
        // picture of this mesh is made over the path's area first, and a pixel counts
        // only when its spot is the nearest surface there. Other meshes do not block.
        internal IEnumerable<int> SelectInsidePath(TexturePaintDocument document, PathView view, List<Vector2> polygon, bool remove,
            Action<int> changed, PathSelectionMirror mirror = null)
        {
            bool edit = document != null && document.ColorSelectionMask != null;
            if ((!edit && mirror == null) || polygon == null || polygon.Count < 3 || Positions == null || Triangles == null || UV == null) yield break;
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            foreach (Vector2 p in polygon) { minX = Mathf.Min(minX, p.x); minY = Mathf.Min(minY, p.y); maxX = Mathf.Max(maxX, p.x); maxY = Mathf.Max(maxY, p.y); }
            if (!(maxX > minX) || !(maxY > minY)) yield break;
            // One cell per screen pixel, coarser for a very large path (at most ~1M cells).
            float cell = Mathf.Max(1f, Mathf.Sqrt((maxX - minX) * (maxY - minY) / 1000000f));
            int gw = Mathf.Max(1, Mathf.CeilToInt((maxX - minX) / cell)), gh = Mathf.Max(1, Mathf.CeilToInt((maxY - minY) / cell));
            var inside = new byte[gw * gh];
            PaintPathCurve.FillPolygon(polygon, minX, minY, cell, gw, gh, inside);
            yield return 1;
            var nearest = new float[gw * gh];
            var nearestFace = new int[gw * gh];
            for (int i = 0; i < nearest.Length; i++) { nearest[i] = float.MaxValue; nearestFace[i] = -1; }
            int faces = Triangles.Length / 3, work = 0;
            var screen = new Vector2[3]; var depth = new float[3];
            // Depth picture of this mesh, only where the path is.
            for (int face = 0; face < faces; face++)
            {
                if (++work % 256 == 0) yield return work;
                if (!ProjectFace(view, face, screen, depth)) continue;
                float fx0 = Mathf.Min(screen[0].x, Mathf.Min(screen[1].x, screen[2].x)), fx1 = Mathf.Max(screen[0].x, Mathf.Max(screen[1].x, screen[2].x));
                float fy0 = Mathf.Min(screen[0].y, Mathf.Min(screen[1].y, screen[2].y)), fy1 = Mathf.Max(screen[0].y, Mathf.Max(screen[1].y, screen[2].y));
                int cx0 = Mathf.Max(0, Mathf.FloorToInt((fx0 - minX) / cell - .5f)), cx1 = Mathf.Min(gw - 1, Mathf.CeilToInt((fx1 - minX) / cell - .5f));
                int cy0 = Mathf.Max(0, Mathf.FloorToInt((fy0 - minY) / cell - .5f)), cy1 = Mathf.Min(gh - 1, Mathf.CeilToInt((fy1 - minY) / cell - .5f));
                if (cx0 > cx1 || cy0 > cy1) continue;
                float area = Cross(screen[1] - screen[0], screen[2] - screen[0]);
                if (Mathf.Abs(area) < 1e-9f) continue;
                for (int cy = cy0; cy <= cy1; cy++)
                    for (int cx = cx0; cx <= cx1; cx++)
                    {
                        int at = cy * gw + cx;
                        if (inside[at] == 0) continue;
                        if (++work % 4096 == 0) yield return work;
                        Vector2 c = new Vector2(minX + (cx + .5f) * cell, minY + (cy + .5f) * cell);
                        float w1 = Cross(c - screen[0], screen[2] - screen[0]) / area;
                        float w2 = Cross(screen[1] - screen[0], c - screen[0]) / area;
                        float w0 = 1 - w1 - w2;
                        if (w0 < -1e-4f || w1 < -1e-4f || w2 < -1e-4f) continue;
                        float d = InterpolateDepth(view.Orthographic, w0, w1, w2, depth);
                        if (d < nearest[at]) { nearest[at] = d; nearestFace[at] = face; }
                    }
            }
            yield return 1;
            if (edit)
                foreach (int step in SelectPathPixels(document, view, minX, minY, maxX, maxY, cell, gw, gh,
                    inside, nearest, nearestFace, remove, changed))
                    yield return step;
            if (mirror != null)
                foreach (int step in mirror.Apply(this, view, minX, minY, maxX, maxY, cell, gw, gh,
                    inside, nearestFace, remove))
                    yield return step;
        }

        private IEnumerable<int> SelectPathPixels(TexturePaintDocument document, PathView view,
            float minX, float minY, float maxX, float maxY, float cell, int gw, int gh,
            byte[] inside, float[] nearest, int[] nearestFace, bool remove, Action<int> changed,
            int[] matchedReceivers = null, int receiver = 0)
        {
            // Every texture pixel of every face seen through the path.
            int width = document.Width, height = document.Height, count = 0;
            int faces = Triangles.Length / 3, work = 0;
            var screen = new Vector2[3]; var depth = new float[3];
            var cutout = matchedReceivers != null && Surface != null ? Surface.Cutout : null;
            for (int face = 0; face < faces; face++)
            {
                if (++work % 256 == 0) yield return work;
                if (!ProjectFace(view, face, screen, depth)) continue;
                float fx0 = Mathf.Min(screen[0].x, Mathf.Min(screen[1].x, screen[2].x)), fx1 = Mathf.Max(screen[0].x, Mathf.Max(screen[1].x, screen[2].x));
                float fy0 = Mathf.Min(screen[0].y, Mathf.Min(screen[1].y, screen[2].y)), fy1 = Mathf.Max(screen[0].y, Mathf.Max(screen[1].y, screen[2].y));
                if (fx1 < minX || fx0 > maxX || fy1 < minY || fy0 > maxY) continue;
                int t = face * 3;
                Vector3 pa = Positions[Triangles[t]], pb = Positions[Triangles[t + 1]], pc = Positions[Triangles[t + 2]];
                Vector2 a = Transform(UV[Triangles[t]]), b = Transform(UV[Triangles[t + 1]]), c = Transform(UV[Triangles[t + 2]]);
                float det = Cross(b - a, c - a); if (Mathf.Abs(det) < 1e-12f) continue;
                int x0 = Mathf.FloorToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x)) * width), x1 = Mathf.CeilToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x)) * width);
                int y0 = Mathf.FloorToInt(Mathf.Min(a.y, Mathf.Min(b.y, c.y)) * height), y1 = Mathf.CeilToInt(Mathf.Max(a.y, Mathf.Max(b.y, c.y)) * height);
                if (((long)x1 - x0 + 1) * ((long)y1 - y0 + 1) > 32000000) throw new InvalidOperationException("Reduce repeated texture tiling before selecting with a path.");
                for (int y = y0; y <= y1; y++) for (int x = x0; x <= x1; x++)
                {
                    if (!Repeat && (x < 0 || y < 0 || x >= width || y >= height)) continue;
                    if (++work % 1024 == 0) yield return work;
                    Vector2 uv = new Vector2((x + .5f) / width, (y + .5f) / height);
                    float v = Cross(uv - a, c - a) / det, w = Cross(b - a, uv - a) / det;
                    if (v < 0 || w < 0 || v + w > 1) continue;
                    Vector2 g; float dist;
                    if (!view.ToGui(pa * (1 - v - w) + pb * v + pc * w, out g, out dist)) continue;
                    int cx = Mathf.FloorToInt((g.x - minX) / cell), cy = Mathf.FloorToInt((g.y - minY) / cell);
                    if (cx < 0 || cy < 0 || cx >= gw || cy >= gh) continue;
                    int at = cy * gw + cx;
                    if (inside[at] == 0) continue;
                    // Seen when this face is the nearest one there, or within a small depth
                    // margin of it (neighbouring faces of the same fabric).
                    if (matchedReceivers == null)
                    {
                        if (nearestFace[at] != face && nearest[at] != float.MaxValue && dist > nearest[at] * 1.004f + 1e-5f) continue;
                    }
                    else
                    {
                        if (matchedReceivers[at] != receiver || (nearestFace[at] != face &&
                            Mathf.Abs(dist - nearest[at]) > PathSelectionMirror.SurfaceTolerance)) continue;
                        if (cutout != null && !cutout.IsVisible(Triangles[t], Triangles[t + 1], Triangles[t + 2], v, w)) continue;
                    }
                    int px = Mod(x, width), py = Mod(y, height), pixel = py * width + px;
                    bool was = document.ColorSelectionMask[pixel] != 0;
                    if (was == !remove) continue;
                    document.MarkColorSelection(pixel, !remove); count++;
                }
            }
            if (changed != null) changed(count);
        }

        private bool ProjectFace(PathView view, int face, Vector2[] screen, float[] depth)
        {
            int t = face * 3;
            for (int k = 0; k < 3; k++)
            {
                int index = Triangles[t + k];
                if (index < 0 || index >= Positions.Length) return false;
                if (!view.ToGui(Positions[index], out screen[k], out depth[k])) return false;
            }
            return true;
        }

        // Perspective: 1/depth changes evenly across the screen; orthographic: depth does.
        private static float InterpolateDepth(bool orthographic, float w0, float w1, float w2, float[] depth)
        {
            if (orthographic) return w0 * depth[0] + w1 * depth[1] + w2 * depth[2];
            float inverse = w0 / depth[0] + w1 / depth[1] + w2 / depth[2];
            return inverse > 0 ? 1f / inverse : float.MaxValue;
        }
    }
}
