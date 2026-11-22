using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // Taper only inside the selected area. Both results are immutable once
    // prepared, so the baker's UV row workers can share them.
    internal static class FormShadeSelection
    {
        internal static float Weight(float distance, float reach)
        {
            if (reach <= 0f || distance >= reach) return 1f;
            float x = Mathf.Clamp01(distance / reach);
            return x * x * (3f - 2f * x);
        }

        internal sealed class FaceTaper
        {
            private readonly Vector3[] positions;
            private readonly float[] distances;
            private readonly byte[] boundary;
            private readonly float reach;

            internal FaceTaper(Vector3[] positions, float[] distances, byte[] boundary, float reach)
            {
                this.positions = positions; this.distances = distances;
                this.boundary = boundary; this.reach = reach;
            }

            internal float Distance(int face, int a, int b, int c, Vector3 weights)
            {
                float da = distances[a], db = distances[b], dc = distances[c];
                byte edges = boundary[face];
                float interpolated = da * weights.x + db * weights.y + dc * weights.z;
                if (edges == 0 && (da > 0f || db > 0f || dc > 0f)) return interpolated;

                Vector3 pa = positions[a], pb = positions[b], pc = positions[c];
                Vector3 point = pa * weights.x + pb * weights.y + pc * weights.z;
                float nearest = reach * reach;
                if ((edges & 1) != 0) nearest = Math.Min(nearest, SegmentDistanceSquared(point, pa, pb));
                if ((edges & 2) != 0) nearest = Math.Min(nearest, SegmentDistanceSquared(point, pb, pc));
                if ((edges & 4) != 0) nearest = Math.Min(nearest, SegmentDistanceSquared(point, pc, pa));
                // A one-face selection has three boundary vertices. Measure its
                // true in-face distances so it can still shade between those vertices.
                if (da == 0f && db == 0f && dc == 0f)
                {
                    if (edges == 0)
                        nearest = Math.Min(nearest, Math.Min((point - pa).sqrMagnitude,
                            Math.Min((point - pb).sqrMagnitude, (point - pc).sqrMagnitude)));
                    return Mathf.Sqrt(nearest);
                }
                return Math.Min(interpolated, Mathf.Sqrt(nearest));
            }

            internal float Weight(int face, int a, int b, int c, Vector3 weights)
            { return FormShadeSelection.Weight(Distance(face, a, b, c, weights), reach); }
        }

        private struct Edge
        {
            internal int A, B, NextA, NextB;
            internal float Length;
            internal int Third, Uses;
            internal bool Outside;
        }

        internal static FaceTaper FaceDistances(Vector3[] positions, int[] triangles, HashSet<int> selected,
            HashSet<int> topology, float maximum, Func<bool> cancel)
        {
            if (selected == null || selected.Count == 0 || maximum <= 0f) return null;

            int[] group;
            BakeSurfaceSides.WeldTopology(positions, triangles, null, out group, cancel);
            var edges = new List<Edge>();
            var byEnds = new Dictionary<long, int>();
            var links = new int[positions.Length];
            for (int i = 0; i < links.Length; i++) links[i] = -1;
            int work = 0;
            foreach (int face in selected)
            {
                if ((++work & 255) == 0) CheckCancel(cancel);
                for (int corner = 0; corner < 3; corner++)
                {
                    int at = face * 3;
                    int a = group[triangles[at + corner]], b = group[triangles[at + (corner + 1) % 3]];
                    if (a == b) continue;
                    long key = EdgeKey(a, b);
                    int index;
                    if (byEnds.TryGetValue(key, out index))
                    {
                        Edge repeated = edges[index];
                        repeated.Uses = 2;
                        edges[index] = repeated;
                        continue;
                    }
                    byEnds.Add(key, edges.Count);
                    var edge = new Edge { A = a, B = b, NextA = links[a], NextB = links[b],
                        Length = (positions[a] - positions[b]).magnitude,
                        Third = triangles[at + (corner + 2) % 3], Uses = 1 };
                    links[a] = links[b] = edges.Count;
                    edges.Add(edge);
                }
            }

            int faceCount = triangles.Length / 3;
            int boundaryEdges = 0;
            for (int face = 0; face < faceCount; face++)
            {
                if ((face & 255) == 0) CheckCancel(cancel);
                if (selected.Contains(face) || (topology != null && !topology.Contains(face))) continue;
                for (int k = 0; k < 3; k++)
                {
                    int a = triangles[face * 3 + k], b = triangles[face * 3 + (k + 1) % 3];
                    int edgeIndex;
                    if (!byEnds.TryGetValue(EdgeKey(group[a], group[b]), out edgeIndex)) continue;
                    Edge edge = edges[edgeIndex];
                    if (edge.Uses != 1 || edge.Outside) continue;
                    int third = triangles[face * 3 + (k + 2) % 3];
                    // An exact reverse copy using the same raw vertices is not
                    // an unselected neighbor across the outline.
                    if ((positions[edge.Third] - positions[third]).sqrMagnitude <= 4e-10f) continue;
                    edge.Outside = true;
                    edges[edgeIndex] = edge;
                    boundaryEdges++;
                }
            }

            if (boundaryEdges == 0) return null;
            var flags = new byte[faceCount];
            foreach (int face in selected)
            {
                if ((++work & 255) == 0) CheckCancel(cancel);
                for (int k = 0; k < 3; k++)
                {
                    int a = group[triangles[face * 3 + k]], b = group[triangles[face * 3 + (k + 1) % 3]];
                    int edge;
                    if (byEnds.TryGetValue(EdgeKey(a, b), out edge) && edges[edge].Outside)
                        flags[face] |= (byte)(1 << k);
                }
            }

            var distance = new float[positions.Length];
            for (int i = 0; i < distance.Length; i++) distance[i] = maximum;
            var heap = new List<Arrival>();
            foreach (Edge edge in edges)
            {
                if ((++work & 1023) == 0) CheckCancel(cancel);
                if (!edge.Outside) continue;
                Update(edge.A, 0f, distance, heap);
                Update(edge.B, 0f, distance, heap);
            }
            while (heap.Count != 0)
            {
                if ((++work & 255) == 0) CheckCancel(cancel);
                Arrival item = Pop(heap);
                if (item.Distance != distance[item.Vertex]) continue;
                for (int index = links[item.Vertex]; index >= 0;)
                {
                    Edge edge = edges[index];
                    bool atA = item.Vertex == edge.A;
                    Update(atA ? edge.B : edge.A, item.Distance + edge.Length, distance, heap);
                    index = atA ? edge.NextA : edge.NextB;
                }
            }
            // Representatives are the first used vertices in each welded group.
            // Copy to a new array to keep this independent of group order.
            var originalDistances = new float[positions.Length];
            for (int i = 0; i < originalDistances.Length; i++) originalDistances[i] = distance[group[i]];
            return new FaceTaper(positions, originalDistances, flags, maximum);
        }

        private struct Arrival { internal int Vertex; internal float Distance; }

        private static void Update(int vertex, float distance, float[] best, List<Arrival> heap)
        {
            if (distance >= best[vertex]) return;
            best[vertex] = distance;
            var item = new Arrival { Vertex = vertex, Distance = distance };
            int i = heap.Count;
            heap.Add(item);
            while (i > 0)
            {
                int parent = (i - 1) / 2;
                if (heap[parent].Distance <= item.Distance) break;
                heap[i] = heap[parent];
                i = parent;
            }
            heap[i] = item;
        }

        private static Arrival Pop(List<Arrival> heap)
        {
            Arrival first = heap[0], last = heap[heap.Count - 1];
            heap.RemoveAt(heap.Count - 1);
            if (heap.Count == 0) return first;
            int i = 0;
            while (i * 2 + 1 < heap.Count)
            {
                int child = i * 2 + 1;
                if (child + 1 < heap.Count && heap[child + 1].Distance < heap[child].Distance) child++;
                if (last.Distance <= heap[child].Distance) break;
                heap[i] = heap[child];
                i = child;
            }
            heap[i] = last;
            return first;
        }

        private static long EdgeKey(int a, int b)
        { return ((long)Math.Min(a, b) << 32) | (uint)Math.Max(a, b); }

        private static float SegmentDistanceSquared(Vector3 point, Vector3 a, Vector3 b)
        {
            Vector3 delta = b - a;
            float sq = delta.sqrMagnitude;
            return sq > 1e-18f ? (point - a - delta * Mathf.Clamp01(Vector3.Dot(point - a, delta) / sq)).sqrMagnitude :
                (point - a).sqrMagnitude;
        }

        // Compact capped chamfer distances in eighths of a texel. The small
        // metric approximation avoids a float atlas and a second texture pass.
        private const int Straight = 8, Diagonal = 11;

        internal sealed class PixelTaper
        {
            private readonly byte[] mask;
            private readonly ushort[] distances;
            private readonly int width;
            internal PixelTaper(byte[] mask, ushort[] distances, int width)
            { this.mask = mask; this.distances = distances; this.width = width; }

            internal bool Allows(int x, int y) { return mask[y * width + x] != 0; }

            internal float Distance(int x, int y)
            {
                int index = y * width + x;
                if (mask[index] == 0) return 0f;
                return distances == null ? float.MaxValue : Math.Max(0f, distances[index] / (float)Straight - .5f);
            }

            internal float Weight(int x, int y, float reachPixels)
            {
                return Allows(x, y) ? FormShadeSelection.Weight(Distance(x, y), reachPixels) : 0f;
            }
        }

        internal static PixelTaper PixelDistances(byte[] selection, int width, int height, int maximumPixels, bool repeat,
            Func<bool> cancel)
        {
            if (selection == null || width <= 0 || height <= 0 || (long)width * height != selection.Length) return null;
            if (maximumPixels <= 0) return new PixelTaper(selection, null, width);
            bool allowed = false, outside = false;
            for (int i = 0; i < selection.Length && !(allowed && outside); i++)
            {
                if ((i & 65535) == 0) CheckCancel(cancel);
                if (selection[i] == 0) outside = true; else allowed = true;
            }
            if (!allowed || !outside) return new PixelTaper(selection, null, width);

            var distances = new ushort[selection.Length];
            ushort cap = (ushort)(Math.Min(maximumPixels, (ushort.MaxValue - Diagonal) / Straight) * Straight + 4);
            bool crossesSeam = false;
            int minX = width, maxX = -1, minY = height, maxY = -1;
            for (int y = 0; y < height; y++)
            {
                if ((y & 31) == 0) CheckCancel(cancel);
                int offset = y * width, firstX = width, lastX = -1;
                for (int x = 0; x < width; x++)
                {
                    if (selection[offset + x] == 0) continue;
                    distances[offset + x] = cap;
                    if (firstX == width) firstX = x;
                    lastX = x;
                }
                if (lastX < 0) continue;
                minX = Math.Min(minX, firstX);
                maxX = Math.Max(maxX, lastX);
                if (minY == height) minY = y;
                maxY = y;
                if (repeat && (minX == 0 || maxX == width - 1 || minY == 0 || maxY == height - 1)) crossesSeam = true;
            }
            Sweep(distances, width, height, minX, minY, maxX, maxY, 1, crossesSeam, cancel);
            Sweep(distances, width, height, minX, minY, maxX, maxY, -1, crossesSeam, cancel);
            if (crossesSeam)
            {
                // A second sweep in each direction lets a diagonal wavefront
                // finish crossing both seams of a repeated texture.
                Sweep(distances, width, height, minX, minY, maxX, maxY, 1, true, cancel);
                Sweep(distances, width, height, minX, minY, maxX, maxY, -1, true, cancel);
            }
            return new PixelTaper(selection, distances, width);
        }

        private static void Sweep(ushort[] distance, int width, int height, int minX, int minY, int maxX, int maxY,
            int dir, bool repeat, Func<bool> cancel)
        {
            int y = dir > 0 ? minY : maxY, endY = dir > 0 ? maxY + 1 : minY - 1;
            int startX = dir > 0 ? minX : maxX, endX = dir > 0 ? maxX + 1 : minX - 1;
            for (; y != endY; y += dir)
            {
                if ((y & 31) == 0) CheckCancel(cancel);
                int previous = Address(y - dir, height, repeat);
                int offset = y * width;
                for (int x = startX; x != endX; x += dir)
                {
                    int index = offset + x;
                    int nearest = distance[index];
                    if (nearest == 0) continue;
                    int before = Address(x - dir, width, repeat);
                    if (before >= 0) nearest = Math.Min(nearest, distance[offset + before] + Straight);
                    if (previous >= 0)
                    {
                        int row = previous * width;
                        nearest = Math.Min(nearest, distance[row + x] + Straight);
                        if (before >= 0) nearest = Math.Min(nearest, distance[row + before] + Diagonal);
                        int after = Address(x + dir, width, repeat);
                        if (after >= 0) nearest = Math.Min(nearest, distance[row + after] + Diagonal);
                    }
                    distance[index] = (ushort)nearest;
                }
            }
        }

        private static int Address(int coordinate, int count, bool repeat)
        {
            if (coordinate < 0) return repeat ? count - 1 : -1;
            return coordinate >= count ? (repeat ? 0 : -1) : coordinate;
        }

        private static void CheckCancel(Func<bool> cancel)
        { if (cancel != null && cancel()) throw new OperationCanceledException(); }
    }
}
