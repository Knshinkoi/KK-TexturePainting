using System;
using System.Collections.Generic;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using UnityEngine;

namespace ClothingFitPreview
{
    // Trace concave edges in welded geometry, then draw both UV copies of each
    // segment with the same width. A chain can pass through a texture seam.
    internal static class BakeInkLines
    {
        private sealed class Edge
        {
            internal int A, B, FirstFace, SecondFace = -1, Opposite, Count = 1;
            internal float Length, DistanceFromATip, DistanceFromBTip;
            internal Vector3 Delta;
            internal bool Traced;

            internal int Other(int point) { return point == A ? B : A; }
        }

        private static void Include(Dictionary<long, Edge> edges, int a, int b, int opposite, int face)
        {
            if (a == b) return;
            long key = ((long)Math.Min(a, b) << 32) | (uint)Math.Max(a, b);
            Edge edge;
            if (!edges.TryGetValue(key, out edge))
                edges.Add(key, new Edge { A = a, B = b, FirstFace = face, Opposite = opposite });
            else if (++edge.Count == 2) edge.SecondFace = face;
        }

        private static void Attach(List<Edge>[] uses, int index, Edge edge)
        {
            if (uses[index] == null) uses[index] = new List<Edge>();
            uses[index].Add(edge);
        }

        internal static AmbientOcclusionBake.TexelSample Sampler(Vector3[] points, int[] triangles, PaintCutout cutout,
            float creaseCosine, float halfWidth, float taper, Func<bool> cancel,
            HashSet<int> topologyFaces = null, Dictionary<int, int> sharedTopologyFaces = null)
        {
            int[] weld;
            BakeSurfaceSides.WeldTopology(points, triangles, topologyFaces, out weld);
            int faceCount = triangles.Length / 3;
            var normals = new Vector3[faceCount];
            var edges = new Dictionary<long, Edge>();
            for (int face = 0; face < faceCount; face++)
            {
                if (cancel()) throw new OperationCanceledException();
                if (topologyFaces != null && !topologyFaces.Contains(face)) continue;
                int at = face * 3;
                int a = weld[triangles[at]], b = weld[triangles[at + 1]], c = weld[triangles[at + 2]];
                Vector3 normal = Vector3.Cross(points[b] - points[a], points[c] - points[a]);
                if (normal.sqrMagnitude <= 1e-20f) continue;
                normals[face] = normal.normalized;
                Include(edges, a, b, c, face);
                Include(edges, b, c, a, face);
                Include(edges, c, a, b, face);
            }
            var links = new List<Edge>[points.Length];
            var byFace = new List<Edge>[faceCount];
            var creases = new List<Edge>();
            foreach (var edge in edges.Values)
            {
                if (cancel()) throw new OperationCanceledException();
                if (edge.Count != 2) continue;
                // The opposite point sits above the second face in a hollow
                // crease and below it on a raised ridge. Ignore folded-back sheets.
                Vector3 first = normals[edge.FirstFace], second = normals[edge.SecondFace];
                float bend = Vector3.Dot(first, second);
                if (bend > creaseCosine || bend < -.94f ||
                    Vector3.Dot(second, points[edge.Opposite] - points[edge.A]) <= 0) continue;
                edge.Delta = points[edge.B] - points[edge.A];
                edge.Length = edge.Delta.magnitude;
                if (edge.Length <= 1e-7f) continue;
                creases.Add(edge);
                Attach(links, edge.A, edge); Attach(links, edge.B, edge);
                Attach(byFace, edge.FirstFace, edge); Attach(byFace, edge.SecondFace, edge);
            }
            // Start at tips and junctions. Remaining edges form closed loops.
            for (int point = 0; point < links.Length; point++)
            {
                if (links[point] == null || links[point].Count == 2) continue;
                foreach (var edge in links[point]) Trace(links, edge, point);
            }
            foreach (var edge in creases) Trace(links, edge, edge.A);

            return delegate(int face, int a, int b, int c, Vector3 weights)
            {
                if (cutout != null && !cutout.IsVisible(a, b, c, weights.y, weights.z)) return -1;
                int topologyFace;
                if (sharedTopologyFaces != null && sharedTopologyFaces.TryGetValue(face, out topologyFace)) face = topologyFace;
                var lines = byFace[face];
                if (lines == null) return 0;
                Vector3 p = points[a] * weights.x + points[b] * weights.y + points[c] * weights.z;
                float coverage = 0;
                foreach (var edge in lines)
                {
                    Vector3 from = points[edge.A], delta = edge.Delta;
                    float along = Mathf.Clamp01(Vector3.Dot(p - from, delta) / delta.sqrMagnitude);
                    float tipDistance = Mathf.Min(edge.DistanceFromATip + along * edge.Length,
                                                  edge.DistanceFromBTip + (1 - along) * edge.Length);
                    float radius = halfWidth * (taper <= 0 ? 1 : Mathf.Clamp01(tipDistance / taper));
                    if (radius <= 1e-7f) continue;
                    float distance = (p - from - along * delta).magnitude;
                    if (distance < radius)
                        coverage = Mathf.Max(coverage, Mathf.InverseLerp(radius, radius * .8f, distance));
                }
                return coverage;
            };
        }

        private static void Trace(List<Edge>[] links, Edge first, int start)
        {
            if (first.Traced) return;
            var chain = new List<Edge>();
            Edge current = first;
            int point = start;
            float length = 0;
            while (!current.Traced)
            {
                current.Traced = true;
                chain.Add(current);
                length += current.Length;
                point = current.Other(point);
                if (links[point].Count != 2) break;
                current = links[point][0] == current ? links[point][1] : links[point][0];
            }
            bool startTip = links[start].Count == 1, endTip = links[point].Count == 1;
            float distance = 0;
            point = start;
            foreach (var edge in chain)
            {
                float from = startTip ? distance : float.PositiveInfinity;
                distance += edge.Length;
                float to = endTip ? length - distance : float.PositiveInfinity;
                if (edge.A == point) { edge.DistanceFromATip = from; edge.DistanceFromBTip = to; }
                else { edge.DistanceFromATip = to; edge.DistanceFromBTip = from; }
                point = edge.Other(point);
            }
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private int dirtStyle;
        private bool taperedInk { get { return dirtStyle == 1; } }
        private bool CreaseShadows { get { return dirtStyle == 2; } }
        private bool creaseMesh = true;
        private float creaseRadiusMm = 8f, creaseThreshold = 6f;
        private float creaseIgnoreDetailMm = 1f;
        private bool CreaseUsesMaps { get { return bakeNormalMap[BakeCavity] || bakeDetailNormalMap[BakeCavity]; } }
        private bool HasCreaseSource { get { return creaseMesh || bakeNormalMap[BakeCavity] || bakeDetailNormalMap[BakeCavity]; } }
        private float inkCreaseAngle = 28, inkTaperMm = 12;

        private static readonly GUIContent[] DirtStyle = {
            new GUIContent("Soft dirt", "Shade the hollows of folds with a soft band."),
            new GUIContent("Tapered ink", "Draw a sharp line along strong creases. Open ends narrow into points; joined lines keep their width."),
            new GUIContent("Crease shadows", "Paint sharp shadows where the surface bends inward, such as the grooves between muscles.")
        };

        private void DrawInkSettings(UiTheme theme)
        {
            dirtStyle = GUILayout.Toolbar(dirtStyle, DirtStyle, theme.BakeSetting);
            if (CreaseShadows)
            {
                GUILayout.BeginHorizontal();
                creaseMesh = GUILayout.Toggle(creaseMesh, new GUIContent("Mesh shape", "Use folds in the shape of the selected mesh."));
                bakeNormalMap[BakeCavity] = GUILayout.Toggle(bakeNormalMap[BakeCavity], new GUIContent("Normal map", "Include grooves in the material's normal map."));
                bakeDetailNormalMap[BakeCavity] = GUILayout.Toggle(bakeDetailNormalMap[BakeCavity], new GUIContent("Detail normal map", "Include grooves in the material's detail normal map."));
                GUILayout.EndHorizontal();
                if (CreaseUsesMaps)
                    creaseIgnoreDetailMm = PatternSlider("Ignore fine detail", creaseIgnoreDetailMm, 0f, 5f, .1f, Mm(creaseIgnoreDetailMm),
                        "Average nearby normal-map directions before finding creases. Raise this to suppress fine hatching. Zero uses the original detail.", theme);
                creaseRadiusMm = Mathf.Round(PaintSlider("Crease scale", creaseRadiusMm, 1, 30, " mm",
                    "The distance used to measure a fold. Increase it to pick up broader grooves.", theme, false));
                creaseThreshold = Mathf.Round(PaintSlider("Crease threshold", creaseThreshold, 1, 60, "°",
                    "Raise this to leave paint only in the deepest corners. Lower it to include shallower folds.", theme, false));
            }
            if (!taperedInk) return;
            inkCreaseAngle = Mathf.Round(PaintSlider("Minimum crease angle", inkCreaseAngle, 5, 120, "°",
                "The tightness a fold needs before it gets a line. Raise this to ink only strong folds.", theme, false));
            inkTaperMm = Mathf.Round(PaintSlider("Taper length", inkTaperMm, 0, 50, " mm",
                "How far from an open end the ink line starts getting thinner. Zero keeps a uniform width.", theme, false));
        }

        private static float[] RasterizeInk(BakePiece piece, BakeFrame frame, int width, int height, Func<bool> cancel)
        {
            var sample = BakeInkLines.Sampler(piece.Positions, piece.Triangles, piece.Cutout,
                frame.InkThreshold, frame.DirtWidth * .5f, frame.InkTaper, cancel, piece.TopologyFaces, piece.SharedTopologyFaces);
            return AmbientOcclusionBake.RasterizeSamples(piece.UV, piece.Triangles, piece.Faces, null, width, height,
                piece.Scale, piece.Offset, piece.Repeat, sample, cancel);
        }
    }
}
