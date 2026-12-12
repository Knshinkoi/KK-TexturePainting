using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.92): more Bake effects worked out per mesh point (pure math, worker
    // thread): Top light, Thickness glow helpers, Hem fade, Ombre, Dust and Wet. Dirt lines
    // reuse BakeEffects.VertexConvexity (the hollow side).
    internal static class BakeMore
    {
        // Prefer captured normals. The geometric fallback shares direction across same-facing seams.
        internal static Vector3[] PointNormals(Vector3[] positions, Vector3[] normals, int[] triangles, HashSet<int> faces = null)
        {
            int n = positions.Length;
            var result = new Vector3[n];
            if (normals != null && normals.Length == n)
            {
                for (int i = 0; i < n; i++) result[i] = normals[i].sqrMagnitude > 1e-20f ? normals[i].normalized : Vector3.zero;
                return result;
            }
            int[] group; bool[] used; Vector3[] sum;
            BakeSurfaceSides.WeldNormals(positions, null, triangles, faces, out group, out used, out sum);
            for (int i = 0; i < n; i++)
                if (used[i]) result[i] = sum[group[i]];
            return result;
        }

        // How much each point faces 'toward' (-1 away .. 1 straight at it).
        internal static float[] Facing(Vector3[] normals, Vector3 toward)
        {
            toward.Normalize();
            var result = new float[normals.Length];
            for (int i = 0; i < normals.Length; i++) result[i] = Vector3.Dot(normals[i], toward);
            return result;
        }

        // Top light, stored as (facing + 1) / 2 so it fits the 0..1 picture (decoded when
        // the layer is made: above half lit, below half shaded).
        internal static float[] TopLight(Vector3[] normals, Vector3 light)
        {
            var f = Facing(normals, light);
            for (int i = 0; i < f.Length; i++) f[i] = (f[i] + 1) * .5f;
            return f;
        }

        // Distance along the surface from the garment's open edges (hems, sleeve ends, the neck):
        // edges used by one face only, after joining points at the same position.
        internal static float[] EdgeDistance(Vector3[] positions, int[] triangles, Func<bool> cancel, HashSet<int> topologyFaces = null)
        {
            int n = positions.Length;
            int[] group;
            BakeSurfaceSides.WeldTopology(positions, triangles, topologyFaces, out group);
            var uses = new Dictionary<long, int>();
            var neighbors = new Dictionary<int, List<int>>();
            Func<int, int, long> key = delegate(int a, int b) { return a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a; };
            for (int f = 0; f + 2 < triangles.Length; f += 3)
            {
                if (topologyFaces != null && !topologyFaces.Contains(f / 3)) continue;
                for (int k = 0; k < 3; k++)
                {
                    int a = group[triangles[f + k]], b = group[triangles[f + (k + 1) % 3]];
                    if (a == b) continue;
                    long e = key(a, b); int count;
                    uses[e] = uses.TryGetValue(e, out count) ? count + 1 : 1;
                    if (count == 0)
                    {
                        List<int> list;
                        if (!neighbors.TryGetValue(a, out list)) neighbors[a] = list = new List<int>(); list.Add(b);
                        if (!neighbors.TryGetValue(b, out list)) neighbors[b] = list = new List<int>(); list.Add(a);
                    }
                }
            }
            var distance = new float[n];
            for (int i = 0; i < n; i++) distance[i] = float.MaxValue;
            var heap = new List<KeyValuePair<float, int>>();
            foreach (var pair in uses)
            {
                if (pair.Value != 1) continue;
                int a = (int)(pair.Key >> 32), b = (int)(pair.Key & 0xffffffffL);
                if (distance[a] > 0) { distance[a] = 0; Push(heap, 0, a); }
                if (distance[b] > 0) { distance[b] = 0; Push(heap, 0, b); }
            }
            int work = 0;
            while (heap.Count > 0)
            {
                var top = Pop(heap);
                int at = top.Value;
                if (top.Key > distance[at]) continue;
                if ((++work & 4095) == 0 && cancel != null && cancel()) throw new OperationCanceledException();
                List<int> list;
                if (!neighbors.TryGetValue(at, out list)) continue;
                foreach (int next in list)
                {
                    float d = distance[at] + (positions[at] - positions[next]).magnitude;
                    if (d < distance[next]) { distance[next] = d; Push(heap, d, next); }
                }
            }
            for (int i = 0; i < n; i++) distance[i] = distance[group[i]];
            return distance;
        }

        private static void Push(List<KeyValuePair<float, int>> heap, float d, int v)
        {
            heap.Add(new KeyValuePair<float, int>(d, v));
            int i = heap.Count - 1;
            while (i > 0) { int p = (i - 1) / 2; if (heap[p].Key <= heap[i].Key) break; var t = heap[p]; heap[p] = heap[i]; heap[i] = t; i = p; }
        }

        private static KeyValuePair<float, int> Pop(List<KeyValuePair<float, int>> heap)
        {
            var top = heap[0]; var last = heap[heap.Count - 1]; heap.RemoveAt(heap.Count - 1);
            if (heap.Count > 0)
            {
                heap[0] = last; int i = 0;
                while (true)
                {
                    int l = i * 2 + 1, r = l + 1, m = i;
                    if (l < heap.Count && heap[l].Key < heap[m].Key) m = l;
                    if (r < heap.Count && heap[r].Key < heap[m].Key) m = r;
                    if (m == i) break;
                    var t = heap[m]; heap[m] = heap[i]; heap[i] = t; i = m;
                }
            }
            return top;
        }

        // Hem fade: full at the open edge, fading out over 'width' meters.
        internal static float[] HemFade(float[] distance, float width)
        {
            var result = new float[distance.Length];
            for (int i = 0; i < result.Length; i++)
            {
                float v = distance[i] >= float.MaxValue ? 0 : Mathf.Clamp01(1 - distance[i] / Mathf.Max(1e-5f, width));
                result[i] = v * v * (3 - 2 * v);
            }
            return result;
        }

        // Ombre: position along 'axis' between min and max (over all the meshes, so it flows
        // across them), faded in from start to end (0..1 of that range).
        internal static float[] Ombre(Vector3[] positions, Vector3 axis, float min, float max, float start, float end, bool flip)
        {
            var result = new float[positions.Length];
            for (int i = 0; i < positions.Length; i++)
                result[i] = OmbreValue(Vector3.Dot(positions[i], axis), min, max, start, end, flip);
            return result;
        }

        internal static bool TryTwoPointAxis(Vector3 start, Vector3 end, out Vector3 axis, out float min, out float max)
        {
            Vector3 delta = end - start;
            float length = delta.magnitude;
            min = max = 0f; axis = Vector3.zero;
            if (length < .0001f) return false;
            axis = delta / length;
            min = Vector3.Dot(start, axis);
            max = min + length;
            return true;
        }

        internal static float OmbreValue(float along, float min, float max, float start, float end, bool flip)
        {
            float range = Mathf.Max(1e-6f, max - min), a = Mathf.Min(start, end), b = Mathf.Max(start, end);
            float t = (along - min) / range;
            float v = b - a < 1e-4f ? (t >= a ? 1 : 0) : Mathf.Clamp01((t - a) / (b - a));
            v = v * v * (3 - 2 * v);
            return flip ? 1 - v : v;
        }

        // Dust: surfaces that face up. 'spread' 0..1: how far from straight up still gathers dust.
        internal static float[] Dust(Vector3[] normals, Vector3 up, float spread)
        {
            var f = Facing(normals, up);
            float none, scale;
            DustRange(spread, out none, out scale);
            for (int i = 0; i < f.Length; i++) f[i] = DustFacing(f[i], none, scale);
            return f;
        }

        internal static void DustRange(float spread, out float none, out float scale)
        {
            float limit = Mathf.Clamp01(spread) * 90f;
            none = Mathf.Cos(Mathf.Min(90, limit + 15) * Mathf.Deg2Rad);
            float full = Mathf.Cos(Mathf.Max(0, limit - 15) * Mathf.Deg2Rad);
            scale = 1f / Mathf.Max(1e-4f, full - none);
        }

        internal static float DustFacing(float dot, float none, float scale)
        {
            float v = Mathf.Clamp01((dot - none) * scale);
            return v * v * (3f - 2f * v);
        }

        // Wet: everything below 'height' meters above the lowest point (over all the meshes),
        // with a soft edge 'soft' meters wide.
        // By Claude (0.50.247): + a darker band at the hem (hemWidth, hemExtra; values above 1 darken more).
        internal static float[] Wet(Vector3[] positions, Vector3 up, float lowest, float height, float soft, float hemWidth, float hemExtra)
        {
            var result = new float[positions.Length];
            for (int i = 0; i < positions.Length; i++)
                result[i] = WetValue(Vector3.Dot(positions[i], up), lowest, height, soft, hemWidth, hemExtra);
            return result;
        }

        internal static float WetValue(float along, float lowest, float height, float soft, float hemWidth, float hemExtra)
        {
            float value = WetValue(along, lowest, height, soft);
            if (hemExtra <= 0 || hemWidth <= 0) return value;
            float t = Mathf.Clamp01((along - lowest) / hemWidth);
            return value + hemExtra * (1 - t * t * (3 - 2 * t));
        }

        internal static float WetValue(float along, float lowest, float height, float soft)
        {
            soft = Mathf.Max(1e-4f, soft);
            float v = Mathf.Clamp01((height + soft * .5f - (along - lowest)) / soft);
            return v * v * (3 - 2 * v);
        }

        // Thickness glow: 1 where nothing is behind the cloth (light can pass through), 0 where
        // the body or more cloth is right behind it. 'behind' is how enclosed the back side is.
        internal static float[] Glow(float[] behind)
        {
            var result = new float[behind.Length];
            for (int i = 0; i < result.Length; i++) result[i] = Mathf.Clamp01(1 - behind[i]);
            return result;
        }
    }
}
