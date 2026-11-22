using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // Geometry-only form shading. The worker measures a raised surface against
    // its neighborhood. The UV sampler shades the side of that form that turns
    // away from the requested light.
    internal static class BakeFormShading
    {
        internal static Analysis Analyze(Vector3[] positions, Vector3[] normals, int[] triangles,
            HashSet<int> receivers, HashSet<int> context, bool featherSelection,
            float widthMeters, float taperMeters, Func<bool> cancel)
        {
            CheckCancel(cancel);
            float width = Mathf.Clamp(widthMeters, .004f, .12f);
            float taper = Mathf.Clamp(taperMeters, 0f, .2f);
            HashSet<int> geometry = IncludeReceivers(context, receivers);
            int[] welded; bool[] used; Vector3[] weldedNormals;
            BakeSurfaceSides.WeldNormals(positions, normals, triangles, geometry,
                out welded, out used, out weldedNormals);
            CheckCancel(cancel);

            var ids = new int[positions.Length];
            var points = new List<Vector3>();
            var surfaceNormals = new List<Vector3>();
            for (int i = 0; i < positions.Length; i++)
            {
                if ((i & 1023) == 0) CheckCancel(cancel);
                if (!used[i]) { ids[i] = -1; continue; }
                if (welded[i] != i) { ids[i] = ids[welded[i]]; continue; }
                ids[i] = points.Count;
                points.Add(positions[i]);
                surfaceNormals.Add(weldedNormals[i]);
            }

            var point = points.ToArray();
            var normal = surfaceNormals.ToArray();
            Graph graph = Graph.Build(point, ids, triangles, geometry, cancel);
            float featureScale = Mathf.Clamp(width * .88f + .009f, .012f, .105f);
            float detailScale = Mathf.Min(.007f, featureScale * .23f);
            float reliefAllowance = Mathf.Lerp(.020f, .008f, Smooth(.022f, .105f, width));
            var filter = new Diffusion(graph);
            Vector3[] detailPoints = filter.Filter(point, detailScale, cancel);
            Vector3[] basePoints = filter.Filter(point, featureScale, cancel);
            Vector3[] detailNormals = filter.Filter(normal, detailScale, cancel);
            Vector3[] baseNormals = filter.Filter(normal, featureScale, cancel);
            var slope = new Vector3[point.Length];
            var lift = new float[point.Length];
            var height = new float[point.Length];
            for (int i = 0; i < point.Length; i++)
            {
                if ((i & 1023) == 0) CheckCancel(cancel);
                Vector3 baseline = baseNormals[i].normalized;
                Vector3 detail = detailNormals[i].normalized;
                if (baseline.sqrMagnitude == 0 || detail.sqrMagnitude == 0) continue;
                baseNormals[i] = baseline;
                slope[i] = detail - baseline * Vector3.Dot(detail, baseline);
                height[i] = Vector3.Dot(detailPoints[i] - basePoints[i], baseline);
                lift[i] = Smooth(-featureScale * reliefAllowance, featureScale * .022f, height[i]);
            }

            var selection = featherSelection && taper > 0
                ? FormShadeSelection.FaceDistances(positions, triangles, receivers, geometry, taper, cancel) : null;
            float[] ridgeHeight = width < .079f
                ? LocalHeights(height, baseNormals, graph, featureScale, cancel) : null;
            return new Analysis(ids, point, baseNormals, slope, lift, height, ridgeHeight, graph, selection, width, taper);
        }

        private static HashSet<int> IncludeReceivers(HashSet<int> context, HashSet<int> receivers)
        {
            if (context == null || receivers == null) return context;
            foreach (int face in receivers)
                if (!context.Contains(face))
                {
                    var result = new HashSet<int>(context);
                    result.UnionWith(receivers);
                    return result;
                }
            return context;
        }

        private static float[] LocalHeights(float[] height, Vector3[] normals, Graph graph, float scale, Func<bool> cancel)
        {
            float reach = Mathf.Clamp(scale * .87f, .012f, .055f);
            var previous = new float[height.Length];
            for (int i = 0; i < height.Length; i++) previous[i] = Mathf.Max(0, height[i]);
            var next = new float[height.Length];
            for (int pass = 0; pass < 3; pass++)
            {
                for (int i = 0; i < height.Length; i++)
                {
                    if ((i & 1023) == 0) CheckCancel(cancel);
                    float maximum = previous[i];
                    for (int e = graph.Start[i]; e < graph.Start[i + 1]; e++)
                    {
                        float length = graph.Length[e];
                        if (length > reach) continue;
                        int j = graph.To[e];
                        if (Vector3.Dot(normals[i], normals[j]) < .54f) continue;
                        float candidate = previous[j] * (1 - .28f * length / reach);
                        if (candidate > maximum) maximum = candidate;
                    }
                    next[i] = maximum;
                }
                var swap = previous; previous = next; next = swap;
            }
            return previous;
        }

        internal sealed class Analysis
        {
            private readonly int[] vertices;
            private readonly Vector3[] points, baseline, slope;
            private readonly float[] lift, height, ridgeHeight;
            private readonly Graph graph;
            private readonly FormShadeSelection.FaceTaper selection;
            private readonly float width, taper;

            internal Analysis(int[] vertices, Vector3[] points, Vector3[] baseline,
                Vector3[] slope, float[] lift, float[] height, float[] ridgeHeight,
                Graph graph, FormShadeSelection.FaceTaper selection,
                float width, float taper)
            {
                this.vertices = vertices;
                this.points = points;
                this.baseline = baseline;
                this.slope = slope;
                this.lift = lift;
                this.height = height;
                this.ridgeHeight = ridgeHeight;
                this.graph = graph;
                this.selection = selection;
                this.width = width;
                this.taper = taper;
            }

            internal AmbientOcclusionBake.TexelSample Sampler(Vector3 directionToLight, PaintCutout cutout, Func<bool> cancel)
            {
                Vector3 light = directionToLight.normalized;
                var turning = new float[points.Length];
                var tangent = new Vector3[points.Length];
                for (int i = 0; i < points.Length; i++)
                {
                    if ((i & 1023) == 0) CheckCancel(cancel);
                    turning[i] = Mathf.Max(0, -Vector3.Dot(slope[i], light));
                    tangent[i] = (light - baseline[i] * Vector3.Dot(baseline[i], light)).normalized;
                }
                float[] peaks = LocalPeaks(turning, tangent, cancel);
                float broad = Smooth(.022f, .079f, width);
                float softenEnds = Smooth(0f, .11f, taper);

                // Interpolate the continuous geometric fields before applying the
                // band thresholds. Interpolating a hard mask would show triangles.
                return delegate(int face, int a, int b, int c, Vector3 weights)
                {
                    if (cutout != null && !cutout.IsVisible(a, b, c, weights.y, weights.z)) return -1;
                    int x = vertices[a], y = vertices[b], z = vertices[c];
                    if (x < 0 || y < 0 || z < 0) return 0;
                    float turn = Sample(turning, x, y, z, weights);
                    if (turn <= .012f) return 0;
                    float rise = Sample(lift, x, y, z, weights);
                    if (rise <= 0) return 0;
                    float nearPeak = Mathf.Max(turn, Sample(peaks, x, y, z, weights));
                    float ratio = turn / nearPeak;
                    if (ridgeHeight != null)
                    {
                        // Narrow widths follow the low part of a rise and leave its
                        // crest clear, even where a coarse mesh retains some tilt.
                        float crest = Mathf.Max(.0008f, Sample(ridgeHeight, x, y, z, weights));
                        float level = Sample(height, x, y, z, weights) / crest;
                        float lowerSlope = Smooth(-.25f, .07f, level) * (1 - Smooth(.24f, .58f, level));
                        rise *= Mathf.Lerp(lowerSlope, 1f, broad);
                    }
                    float taperTip = Smooth(.02f, .074f, nearPeak);
                    float narrow = Mathf.Lerp(.58f, .20f, broad) + .24f * softenEnds * (1 - taperTip);
                    float solid = Mathf.Lerp(.94f, .67f, broad);
                    float band = Smooth(narrow, solid, ratio);
                    float strength = Smooth(.012f, Mathf.Lerp(.063f, .085f, broad), turn);
                    float shade = rise * strength * band * Mathf.Lerp(1f, taperTip, softenEnds);
                    if (shade > 0 && selection != null)
                        shade *= selection.Weight(face, a, b, c, weights);
                    return shade;
                };
            }

            private float[] LocalPeaks(float[] turn, Vector3[] tangent, Func<bool> cancel)
            {
                // Follow connected steps along the light's tangent. A few
                // bounded passes locate the strong rise without crossing layers.
                float reach = Mathf.Clamp(width * .65f, .008f, .046f);
                var previous = (float[])turn.Clone();
                var next = new float[turn.Length];
                for (int pass = 0; pass < 3; pass++)
                {
                    for (int i = 0; i < turn.Length; i++)
                    {
                        if ((i & 1023) == 0) CheckCancel(cancel);
                        float maximum = previous[i];
                        for (int e = graph.Start[i]; e < graph.Start[i + 1]; e++)
                        {
                            float length = graph.Length[e];
                            if (length > reach || length <= 1e-8f) continue;
                            int j = graph.To[e];
                            float along = Mathf.Abs(Vector3.Dot(points[j] - points[i], tangent[i]));
                            if (along < length * .45f) continue;
                            float candidate = previous[j] * (1 - .34f * length / reach);
                            if (candidate > maximum) maximum = candidate;
                        }
                        next[i] = maximum;
                    }
                    var swap = previous; previous = next; next = swap;
                }
                return previous;
            }

            private static float Sample(float[] values, int a, int b, int c, Vector3 weights)
            {
                return values[a] * weights.x + values[b] * weights.y + values[c] * weights.z;
            }
        }

        // Symmetric cotangent weights on the welded surface. Negative weights
        // on obtuse faces are clamped after summing the contributions on each edge.
        internal sealed class Graph
        {
            internal int[] Start, To;
            internal float[] Weight, Length, Mass, Sum;

            internal static Graph Build(Vector3[] points, int[] vertices, int[] triangles,
                HashSet<int> context, Func<bool> cancel)
            {
                int n = points.Length;
                var mass = new float[n];
                var degree = new int[n];
                var edges = new Dictionary<long, float>();
                for (int i = 0; i < triangles.Length; i += 3)
                {
                    if ((i & 1023) == 0) CheckCancel(cancel);
                    if (context != null && !context.Contains(i / 3)) continue;
                    int a = vertices[triangles[i]], b = vertices[triangles[i + 1]], c = vertices[triangles[i + 2]];
                    if (a == b || b == c || c == a || a < 0 || b < 0 || c < 0) continue;
                    Vector3 ab = points[b] - points[a], ac = points[c] - points[a], bc = points[c] - points[b];
                    float area = Vector3.Cross(ab, ac).magnitude;
                    if (area < 1e-10f) continue;
                    float third = area / 6f;
                    mass[a] += third; mass[b] += third; mass[c] += third;
                    float inv = .5f / area;
                    AddEdge(edges, degree, b, c, Vector3.Dot(ab, ac) * inv);
                    AddEdge(edges, degree, c, a, -Vector3.Dot(ab, bc) * inv);
                    AddEdge(edges, degree, a, b, Vector3.Dot(ac, bc) * inv);
                }

                var start = new int[n + 1];
                for (int i = 0; i < n; i++) start[i + 1] = start[i] + degree[i];
                int length = start[n];
                var graph = new Graph
                {
                    Start = start, To = new int[length], Weight = new float[length],
                    Length = new float[length], Mass = mass, Sum = new float[n]
                };
                Array.Clear(degree, 0, degree.Length);
                int edge = 0;
                foreach (var pair in edges)
                {
                    if ((edge++ & 1023) == 0) CheckCancel(cancel);
                    int a = (int)(pair.Key >> 32), b = (int)(uint)pair.Key;
                    float weight = Mathf.Clamp(pair.Value, 0f, 18f);
                    float distance = (points[a] - points[b]).magnitude;
                    graph.Set(start[a] + degree[a]++, a, b, weight, distance);
                    graph.Set(start[b] + degree[b]++, b, a, weight, distance);
                }
                for (int i = 0; i < n; i++) mass[i] = Mathf.Max(1e-10f, mass[i]);
                return graph;
            }

            private void Set(int at, int a, int b, float weight, float length)
            {
                To[at] = b;
                Weight[at] = weight;
                Length[at] = length;
                Sum[a] += weight;
            }

            private static void AddEdge(Dictionary<long, float> edges, int[] degree, int a, int b, float weight)
            {
                if (a > b) { int swap = a; a = b; b = swap; }
                long key = ((long)a << 32) | (uint)b;
                float previous;
                if (!edges.TryGetValue(key, out previous)) { degree[a]++; degree[b]++; }
                edges[key] = previous + weight;
            }
        }

        // Two implicit diffusion steps with a fixed iteration cap, reusing all
        // work arrays for both fields and both scales. Each solve is O(edges).
        private sealed class Diffusion
        {
            private readonly Graph graph;
            private readonly Vector3[] residual, direction, applied;
            private readonly float[] diagonal;

            internal Diffusion(Graph graph)
            {
                this.graph = graph;
                int n = graph.Mass.Length;
                residual = new Vector3[n];
                direction = new Vector3[n];
                applied = new Vector3[n];
                diagonal = new float[n];
            }

            internal Vector3[] Filter(Vector3[] input, float radius, Func<bool> cancel)
            {
                var result = (Vector3[])input.Clone();
                float time = radius * radius * .25f;
                for (int i = 0; i < diagonal.Length; i++) diagonal[i] = 1f / (graph.Mass[i] + time * graph.Sum[i]);
                Step(result, time, cancel);
                Step(result, time, cancel);
                return result;
            }

            private void Step(Vector3[] field, float time, Func<bool> cancel)
            {
                // Solve for the correction to the existing field. Subtracting
                // Neighbors preserves a constant plane or translation exactly.
                double energy = 0;
                for (int i = 0; i < field.Length; i++)
                {
                    if ((i & 2047) == 0) CheckCancel(cancel);
                    residual[i] = Laplace(field, i) * -time;
                    direction[i] = residual[i] * diagonal[i];
                    energy += Vector3.Dot(residual[i], direction[i]);
                }
                double tolerance = Math.Max(1e-24, energy * 1e-8);
                for (int step = 0; step < 24 && energy > tolerance; step++)
                {
                    CheckCancel(cancel);
                    double denominator = 0;
                    for (int i = 0; i < field.Length; i++)
                    {
                        if ((i & 2047) == 0) CheckCancel(cancel);
                        applied[i] = direction[i] * graph.Mass[i] + Laplace(direction, i) * time;
                        denominator += Vector3.Dot(direction[i], applied[i]);
                    }
                    if (denominator <= 1e-24) break;
                    float scale = (float)(energy / denominator);
                    double next = 0;
                    for (int i = 0; i < field.Length; i++)
                    {
                        field[i] += direction[i] * scale;
                        residual[i] -= applied[i] * scale;
                        next += residual[i].sqrMagnitude * diagonal[i];
                    }
                    float ratio = (float)(next / energy);
                    for (int i = 0; i < field.Length; i++)
                        direction[i] = residual[i] * diagonal[i] + direction[i] * ratio;
                    energy = next;
                }
            }

            private Vector3 Laplace(Vector3[] field, int vertex)
            {
                Vector3 sum = Vector3.zero, at = field[vertex];
                for (int e = graph.Start[vertex]; e < graph.Start[vertex + 1]; e++)
                    sum += (at - field[graph.To[e]]) * graph.Weight[e];
                return sum;
            }
        }

        private static float Smooth(float low, float high, float value)
        {
            float t = Mathf.Clamp01((value - low) / (high - low));
            return t * t * (3 - 2 * t);
        }

        private static void CheckCancel(Func<bool> cancel)
        {
            if (cancel != null && cancel()) throw new OperationCanceledException();
        }
    }
}
