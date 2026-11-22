using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal static class BakeVisibleEdges
    {
        internal sealed class Surface
        {
            internal Vector3[] Positions;
            internal int[] Triangles;
            internal HashSet<int> Faces;
            internal PaintCutout Main, Mask;

            internal bool HasCutouts { get { return Main != null || Mask != null; } }
        }

        internal struct Range
        {
            internal bool Any;
            internal float Minimum, Maximum, Lowest;

            internal void Add(Vector3 point, Vector3 axis, Vector3 up)
            {
                float along = Vector3.Dot(point, axis), height = Vector3.Dot(point, up);
                if (!Any) { Any = true; Minimum = Maximum = along; Lowest = height; return; }
                Minimum = Math.Min(Minimum, along); Maximum = Math.Max(Maximum, along); Lowest = Math.Min(Lowest, height);
            }

            internal void Include(Range other)
            {
                if (!other.Any) return;
                if (!Any) { this = other; return; }
                Minimum = Math.Min(Minimum, other.Minimum);
                Maximum = Math.Max(Maximum, other.Maximum);
                Lowest = Math.Min(Lowest, other.Lowest);
            }
        }

        internal static bool Visible(Surface surface, int a, int b, int c, Vector3 bary)
        {
            return (surface.Main == null || surface.Main.IsVisible(a, b, c, bary.y, bary.z)) &&
                (surface.Mask == null || surface.Mask.IsVisible(a, b, c, bary.y, bary.z));
        }

        internal static Range Measure(Surface surface, Vector3 axis, Vector3 up, Func<bool> cancel)
        {
            var range = new Range();
            Trace(surface, (face, point) => range.Add(point, axis, up),
                (face, a, b) => { range.Add(a, axis, up); range.Add(b, axis, up); }, cancel);
            return range;
        }

        // Trace the mask in the triangle's own coordinates. The Main and Alpha
        // images can have different tiling, filtering, UVs and resolutions.
        // The temporary grid is two rows wide and never duplicates the atlas.
        private static void Trace(Surface surface, Action<int, Vector3> sample, Action<int, Vector3, Vector3> edge, Func<bool> cancel)
        {
            int count = surface.Triangles.Length / 3;
            var resolution = new int[count];
            long total = 0;
            for (int face = 0; face < count; face++)
            {
                if ((face & 127) == 0 && cancel != null && cancel()) throw new OperationCanceledException();
                if (surface.Faces != null && !surface.Faces.Contains(face)) continue;
                int a = surface.Triangles[face * 3], b = surface.Triangles[face * 3 + 1], c = surface.Triangles[face * 3 + 2];
                int detail = Mathf.Clamp(Mathf.CeilToInt(Math.Max(MaskDetail(surface.Main, a, b, c), MaskDetail(surface.Mask, a, b, c))), 1, 384);
                resolution[face] = detail;
                total += (long)detail * detail;
            }
            const long sampleBudget = 5000000;
            float scale = total <= sampleBudget ? 1 : Mathf.Sqrt(sampleBudget / (float)total);
            var previous = new bool[385]; var current = new bool[385];
            for (int face = 0; face < count; face++)
            {
                if (resolution[face] == 0) continue;
                int steps = Math.Max(1, (int)(resolution[face] * scale));
                var triangle = new Face(surface, face);
                float step = 1f / steps;
                for (int y = 0; y <= steps; y++)
                {
                    if (cancel != null && cancel()) throw new OperationCanceledException();
                    int last = steps - y;
                    float v = y * step;
                    bool allVisible = true, anyVisible = false;
                    for (int x = 0; x <= last; x++)
                    {
                        bool shown = triangle.Visible(x * step, v);
                        current[x] = shown;
                        allVisible &= shown; anyVisible |= shown;
                    }
                    if (sample != null && anyVisible)
                    {
                        // The extrema of a linear value on a shown row are its
                        // first and last visible samples, irrespective of holes.
                        int low = 0, high = last;
                        while (!current[low]) low++;
                        while (!current[high]) high--;
                        sample(face, triangle.Point(low * step, v));
                        if (low != high) sample(face, triangle.Point(high * step, v));
                    }
                    if (y != 0 && (anyVisible || triangle.PreviousAny) && (!allVisible || !triangle.PreviousAll))
                    {
                        float oldV = (y - 1) * step;
                        for (int x = 0; x <= last; x++)
                        {
                            var a = new Vector2(x * step, oldV);
                            var b = new Vector2((x + 1) * step, oldV);
                            var c = new Vector2(x * step, v);
                            Emit(triangle, a, b, c, previous[x], previous[x + 1], current[x], edge);
                            if (x < last)
                                Emit(triangle, b, c, new Vector2((x + 1) * step, v), previous[x + 1], current[x], current[x + 1], edge);
                        }
                    }
                    triangle.PreviousAny = anyVisible; triangle.PreviousAll = allVisible;
                    var swap = previous; previous = current; current = swap;
                }
            }
        }

        private struct Face
        {
            private readonly Surface surface;
            private readonly int a, b, c;
            internal readonly int Index;
            internal bool PreviousAny, PreviousAll;

            internal Face(Surface surface, int face)
            {
                this.surface = surface; Index = face;
                a = surface.Triangles[face * 3]; b = surface.Triangles[face * 3 + 1]; c = surface.Triangles[face * 3 + 2];
                PreviousAny = PreviousAll = false;
            }

            internal Vector3 Point(float v, float w)
            {
                return surface.Positions[a] * (1 - v - w) + surface.Positions[b] * v + surface.Positions[c] * w;
            }

            internal bool Visible(float v, float w)
            {
                return BakeVisibleEdges.Visible(surface, a, b, c, new Vector3(1 - v - w, v, w));
            }

            internal Vector3 Crossing(Vector2 a, Vector2 b, bool aVisible)
            {
                for (int i = 0; i < 6; i++)
                {
                    var middle = (a + b) * .5f;
                    if (Visible(middle.x, middle.y) == aVisible) a = middle;
                    else b = middle;
                }
                return Point((a.x + b.x) * .5f, (a.y + b.y) * .5f);
            }
        }

        private static void Emit(Face face, Vector2 a, Vector2 b, Vector2 c, bool va, bool vb, bool vc,
            Action<int, Vector3, Vector3> emit)
        {
            if (va == vb && vb == vc) return;
            if (vb == vc) emit(face.Index, face.Crossing(a, b, va), face.Crossing(a, c, va));
            else if (va == vc) emit(face.Index, face.Crossing(b, a, vb), face.Crossing(b, c, vb));
            else emit(face.Index, face.Crossing(c, a, vc), face.Crossing(c, b, vc));
        }

        private static float MaskDetail(PaintCutout mask, int a, int b, int c)
        {
            if (mask == null || (uint)a >= mask.UV.Length || (uint)b >= mask.UV.Length || (uint)c >= mask.UV.Length) return 1;
            var u = mask.UV[a]; var v = mask.UV[b]; var w = mask.UV[c];
            float detail = Math.Max((Math.Max(u.x, Math.Max(v.x, w.x)) - Math.Min(u.x, Math.Min(v.x, w.x))) * mask.Width,
                (Math.Max(u.y, Math.Max(v.y, w.y)) - Math.Min(u.y, Math.Min(v.y, w.y))) * mask.Height);
            return Mathf.Min(detail, 384);
        }

        internal const long BandScratchBytes = 32L * 1024 * 1024;
        private const int MaximumSegments = 65536;

        // Keep a cutout band on the cloth it belongs to, including across welded
        // UV seams. Neighboring disconnected islands do not borrow its distance.
        internal static AmbientOcclusionBake.TexelSample Band(Surface surface, float width, Func<bool> cancel)
        {
            int[] weld;
            BakeSurfaceSides.WeldTopology(surface.Positions, surface.Triangles, null, out weld, cancel);
            var groups = new int[weld.Length];
            for (int i = 0; i < groups.Length; i++) groups[i] = i;
            var normals = new Vector3[surface.Triangles.Length / 3];
            for (int f = 0; f < normals.Length; f++)
            {
                int a = surface.Triangles[f * 3], b = surface.Triangles[f * 3 + 1], c = surface.Triangles[f * 3 + 2];
                groups[Root(groups, weld[b])] = Root(groups, weld[a]);
                groups[Root(groups, weld[c])] = Root(groups, weld[a]);
                var ab = surface.Positions[b] - surface.Positions[a];
                var ac = surface.Positions[c] - surface.Positions[a];
                normals[f] = Vector3.Cross(ab, ac).normalized;
            }
            for (int i = 0; i < groups.Length; i++) groups[i] = Root(groups, groups[i]);
            var index = new EdgeIndex(width);
            Trace(surface, null, (face, a, b) => index.Add(a, b, normals[face], groups[weld[surface.Triangles[face * 3]]]), cancel);
            TraceWeldedSeams(surface, weld, groups, normals, index, cancel);
            index.Prepare(cancel);
            return delegate(int face, int a, int b, int c, Vector3 bary)
            {
                if (!Visible(surface, a, b, c, bary)) return -1f;
                var point = surface.Positions[a] * bary.x + surface.Positions[b] * bary.y + surface.Positions[c] * bary.z;
                return index.Strength(point, normals[face], groups[weld[a]]);
            };
        }

        private struct SeamFace
        {
            internal int Face, From, To;
        }

        // If a mask completely hides one UV island, neither neighboring face
        // contains a transition. The visible side of their welded edge is still
        // a cutout edge when the two sides sample different UV coordinates.
        private static void TraceWeldedSeams(Surface surface, int[] weld, int[] groups, Vector3[] normals, EdgeIndex index, Func<bool> cancel)
        {
            var first = new Dictionary<long, SeamFace>();
            for (int f = 0; f < normals.Length; f++)
            {
                if ((f & 127) == 0 && cancel != null && cancel()) throw new OperationCanceledException();
                if (surface.Faces != null && !surface.Faces.Contains(f)) continue;
                for (int k = 0; k < 3; k++)
                {
                    int from = k, to = (k + 1) % 3;
                    int a = weld[surface.Triangles[f * 3 + from]], b = weld[surface.Triangles[f * 3 + to]];
                    if (a == b) continue;
                    if (a > b) { int swap = a; a = b; b = swap; swap = from; from = to; to = swap; }
                    long key = ((long)a << 32) | (uint)b;
                    SeamFace neighbor;
                    if (!first.TryGetValue(key, out neighbor))
                    {
                        first.Add(key, new SeamFace { Face = f, From = from, To = to });
                        continue;
                    }
                    if (neighbor.Face == f || Vector3.Dot(normals[f], normals[neighbor.Face]) <= 0f) continue;
                    int a0 = surface.Triangles[f * 3 + from], a1 = surface.Triangles[f * 3 + to];
                    int b0 = surface.Triangles[neighbor.Face * 3 + neighbor.From], b1 = surface.Triangles[neighbor.Face * 3 + neighbor.To];
                    if (!DifferentSeamMapping(surface.Main, a0, a1, b0, b1) &&
                        !DifferentSeamMapping(surface.Mask, a0, a1, b0, b1)) continue;
                    float detail = Math.Max(Math.Max(MaskDetail(surface.Main, a0, a1, a1), MaskDetail(surface.Main, b0, b1, b1)),
                        Math.Max(MaskDetail(surface.Mask, a0, a1, a1), MaskDetail(surface.Mask, b0, b1, b1)));
                    int steps = Mathf.Clamp(Mathf.CeilToInt(detail), 1, 384);
                    var here = new Face(surface, f); var there = new Face(surface, neighbor.Face);
                    var h0 = Corner(from); var h1 = Corner(to);
                    var t0 = Corner(neighbor.From); var t1 = Corner(neighbor.To);
                    for (int step = 0; step < steps; step++)
                    {
                        float middle = (step + .5f) / steps;
                        var hc = h0 + (h1 - h0) * middle;
                        var tc = t0 + (t1 - t0) * middle;
                        bool hereVisible = here.Visible(hc.x, hc.y);
                        if (hereVisible == there.Visible(tc.x, tc.y)) continue;
                        var start = h0 + (h1 - h0) * (step / (float)steps);
                        var end = h0 + (h1 - h0) * ((step + 1f) / steps);
                        index.Add(here.Point(start.x, start.y), here.Point(end.x, end.y),
                            hereVisible ? normals[f] : normals[neighbor.Face], groups[a]);
                    }
                }
            }
        }

        private static Vector2 Corner(int corner)
        {
            return corner == 0 ? Vector2.zero : corner == 1 ? Vector2.right : Vector2.up;
        }

        private static bool DifferentSeamMapping(PaintCutout map, int a0, int a1, int b0, int b1)
        {
            return map != null && (uint)a0 < map.UV.Length && (uint)a1 < map.UV.Length &&
                (uint)b0 < map.UV.Length && (uint)b1 < map.UV.Length &&
                (!map.UV[a0].Equals(map.UV[b0]) || !map.UV[a1].Equals(map.UV[b1]));
        }

        private static int Root(int[] parents, int value)
        {
            while (value != parents[value]) { parents[value] = parents[parents[value]]; value = parents[value]; }
            return value;
        }

        // A nearest-segment tree avoids scanning hundreds of tiny cutout
        // segments for every texel, especially when a wide band is selected.
        private sealed class EdgeIndex
        {
            private struct Edge
            {
                internal Vector3 A, B, Normal;
                internal float InverseLengthSquared;
                internal int Group;
            }

            private struct Node
            {
                internal Vector3 Min, Max;
                internal int Start, Count, Left, Right, Group;
            }

            private sealed class CompareCenters : IComparer<Edge>
            {
                private readonly int axis;
                internal CompareCenters(int axis) { this.axis = axis; }
                public int Compare(Edge a, Edge b) { return (a.A[axis] + a.B[axis]).CompareTo(b.A[axis] + b.B[axis]); }
            }

            private static readonly CompareCenters[] axes = { new CompareCenters(0), new CompareCenters(1), new CompareCenters(2) };
            private readonly float width;
            private readonly List<Edge> edges = new List<Edge>();
            private readonly List<Node> nodes = new List<Node>();
            private int root = -1;

            internal EdgeIndex(float width) { this.width = Mathf.Max(1e-5f, width); }

            internal void Add(Vector3 a, Vector3 b, Vector3 normal, int group)
            {
                float length = (b - a).sqrMagnitude;
                if (length <= 1e-16f) return;
                if (edges.Count == MaximumSegments)
                    throw new InvalidOperationException("the cutout has too many edges for this bake. Try a simpler mask or turn off Follow visible edges");
                edges.Add(new Edge { A = a, B = b, InverseLengthSquared = 1f / length, Normal = normal, Group = group });
            }

            internal void Prepare(Func<bool> cancel)
            {
                if (edges.Count != 0) root = Build(0, edges.Count, cancel);
            }

            private int Build(int start, int count, Func<bool> cancel)
            {
                if (cancel != null && cancel()) throw new OperationCanceledException();
                var first = edges[start];
                var node = new Node { Min = Vector3.Min(first.A, first.B), Max = Vector3.Max(first.A, first.B),
                    Start = start, Count = count, Left = -1, Right = -1, Group = first.Group };
                for (int i = start + 1; i < start + count; i++)
                {
                    var edge = edges[i];
                    node.Min = Vector3.Min(node.Min, Vector3.Min(edge.A, edge.B));
                    node.Max = Vector3.Max(node.Max, Vector3.Max(edge.A, edge.B));
                    if (edge.Group != node.Group) node.Group = -1;
                }
                if (count > 8)
                {
                    var span = node.Max - node.Min;
                    int axis = span.x >= span.y && span.x >= span.z ? 0 : span.y >= span.z ? 1 : 2;
                    edges.Sort(start, count, axes[axis]);
                    int half = count / 2;
                    node.Left = Build(start, half, cancel);
                    node.Right = Build(start + half, count - half, cancel);
                }
                nodes.Add(node);
                return nodes.Count - 1;
            }

            internal float Strength(Vector3 point, Vector3 normal, int group)
            {
                if (root < 0) return 0;
                float nearest = width * width;
                Search(root, DistanceSquared(nodes[root], point), point, normal, group, ref nearest);
                float t = Mathf.Clamp01(1 - Mathf.Sqrt(nearest) / width);
                return t * t * (3 - 2 * t);
            }

            private void Search(int index, float bound, Vector3 point, Vector3 normal, int group, ref float nearest)
            {
                if (bound >= nearest) return;
                var node = nodes[index];
                if (node.Group >= 0 && node.Group != group) return;
                if (node.Left >= 0)
                {
                    float left = DistanceSquared(nodes[node.Left], point), right = DistanceSquared(nodes[node.Right], point);
                    if (right < left)
                    {
                        Search(node.Right, right, point, normal, group, ref nearest);
                        Search(node.Left, left, point, normal, group, ref nearest);
                    }
                    else
                    {
                        Search(node.Left, left, point, normal, group, ref nearest);
                        Search(node.Right, right, point, normal, group, ref nearest);
                    }
                    return;
                }
                for (int i = node.Start; i < node.Start + node.Count; i++)
                {
                    var edge = edges[i];
                    if (edge.Group != group || Vector3.Dot(edge.Normal, normal) <= 0) continue;
                    Vector3 from = point - edge.A, delta = edge.B - edge.A;
                    float along = Mathf.Clamp01(Vector3.Dot(from, delta) * edge.InverseLengthSquared);
                    nearest = Math.Min(nearest, (from - delta * along).sqrMagnitude);
                }
            }

            private static float DistanceSquared(Node node, Vector3 point)
            {
                float x = Math.Max(0, Math.Max(node.Min.x - point.x, point.x - node.Max.x));
                float y = Math.Max(0, Math.Max(node.Min.y - point.y, point.y - node.Max.y));
                float z = Math.Max(0, Math.Max(node.Min.z - point.z, point.z - node.Max.z));
                return x * x + y * y + z * z;
            }
        }
    }
}
