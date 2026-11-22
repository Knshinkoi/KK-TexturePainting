using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintSurface
    {
        internal sealed class PathSelectionReceiver
        {
            internal readonly TexturePaintSurface Surface;
            internal readonly TexturePaintDocument Document;
            internal readonly Bounds Reach;

            internal PathSelectionReceiver(TexturePaintSurface surface, TexturePaintDocument document)
            {
                Surface = surface;
                Document = document;
                Bounds reach = surface.Bounds;
                reach.Expand(2f * PathSelectionMirror.SurfaceTolerance);
                Reach = reach;
            }
        }

        internal sealed class PathSelectionMirror
        {
            internal const float SurfaceTolerance = .006f;
            // MirrorHit gives a six millimetre reach at this probe size.
            private const float ProbeRadius = .05f;
            private readonly Vector3 origin, normal;
            private readonly List<PathSelectionReceiver> receivers;
            private readonly bool[] usedReceivers;
            private int[] matchedReceivers, matchedFaces;
            private float[] matchedDepth;

            internal PathSelectionMirror(Vector3 origin, Vector3 normal, IEnumerable<PathSelectionReceiver> receivers)
            {
                this.origin = origin;
                this.normal = normal.normalized;
                this.receivers = new List<PathSelectionReceiver>(receivers);
                usedReceivers = new bool[this.receivers.Count];
            }

            internal IEnumerable<int> Apply(TexturePaintSurface source, PathView view,
                float minX, float minY, float maxX, float maxY, float cell, int width, int height,
                byte[] inside, int[] sourceFaces, bool remove)
            {
                if (receivers.Count == 0) yield break;
                if (matchedReceivers == null || matchedReceivers.Length != sourceFaces.Length)
                {
                    matchedReceivers = new int[sourceFaces.Length];
                    matchedFaces = new int[sourceFaces.Length];
                    matchedDepth = new float[sourceFaces.Length];
                }
                else Array.Clear(matchedReceivers, 0, matchedReceivers.Length);
                Array.Clear(usedReceivers, 0, usedReceivers.Length);

                var reflection = view.Reflected(origin, normal);
                var screen = new Vector2[3];
                var depth = new float[3];
                int projected = -1, work = 0, totalMatches = 0;
                Vector3 a = Vector3.zero, b = Vector3.zero, c = Vector3.zero, faceNormal = Vector3.zero;
                float area = 0f;
                var cutout = source.Surface != null ? source.Surface.Cutout : null;

                // Match the world-space surface visible in each cell, then convert
                // through the receiving mesh's UV map in the reflected view.
                for (int at = 0; at < sourceFaces.Length; at++)
                {
                    if (++work % 256 == 0) yield return work;
                    int face = sourceFaces[at];
                    if (face < 0 || inside[at] == 0) continue;
                    int t = face * 3;
                    if (face != projected)
                    {
                        if (!source.ProjectFace(view, face, screen, depth)) { projected = -1; continue; }
                        area = Cross(screen[1] - screen[0], screen[2] - screen[0]);
                        if (Mathf.Abs(area) < 1e-9f) { projected = -1; continue; }
                        a = source.Positions[source.Triangles[t]];
                        b = source.Positions[source.Triangles[t + 1]];
                        c = source.Positions[source.Triangles[t + 2]];
                        faceNormal = TexturePaintGeometryNormals.Unit(Vector3.Cross(b - a, c - a));
                        projected = face;
                    }
                    Vector2 center = new Vector2(minX + (at % width + .5f) * cell, minY + (at / width + .5f) * cell);
                    float v = Cross(center - screen[0], screen[2] - screen[0]) / area;
                    float w = Cross(screen[1] - screen[0], center - screen[0]) / area;
                    float u = 1f - v - w;
                    if (!view.Orthographic)
                    {
                        u /= depth[0]; v /= depth[1]; w /= depth[2];
                        float sum = u + v + w;
                        if (sum <= 0f) continue;
                        u /= sum; v /= sum; w /= sum;
                    }
                    if (cutout != null && !cutout.IsVisible(source.Triangles[t], source.Triangles[t + 1], source.Triangles[t + 2], v, w)) continue;
                    Vector3 point = a * u + b * v + c * w;
                    Vector3 towardsCamera = view.Orthographic ? -view.Forward : view.Eye - point;
                    var sourceHit = new Hit
                    {
                        Face = face,
                        Point = point,
                        Normal = Vector3.Dot(faceNormal, towardsCamera) < 0f ? -faceNormal : faceNormal
                    };
                    int receiver;
                    Hit match;
                    if (!TryMatch(sourceHit, out receiver, out match)) continue;
                    Vector2 reflectedPoint;
                    float reflectedDepth;
                    if (!reflection.ToGui(match.Point, out reflectedPoint, out reflectedDepth)) continue;

                    matchedReceivers[at] = receiver + 1;
                    matchedFaces[at] = match.Face;
                    matchedDepth[at] = reflectedDepth;
                    if (!usedReceivers[receiver])
                    {
                        usedReceivers[receiver] = true;
                        totalMatches++;
                    }
                }
                if (totalMatches == 0) yield break;

                for (int receiver = 0; receiver < receivers.Count; receiver++)
                {
                    if (!usedReceivers[receiver]) continue;
                    var match = receivers[receiver];
                    foreach (int step in match.Surface.SelectPathPixels(match.Document, reflection,
                        minX, minY, maxX, maxY, cell, width, height, inside, matchedDepth, matchedFaces,
                        remove, null, matchedReceivers, receiver + 1))
                        yield return step;
                }
            }

            private bool TryMatch(Hit source, out int receiver, out Hit match)
            {
                receiver = -1;
                match = new Hit();
                Vector3 expected = ReflectPoint(source.Point, origin, normal);
                float best = float.PositiveInfinity;
                for (int i = 0; i < receivers.Count; i++)
                {
                    var candidate = receivers[i];
                    if (!candidate.Reach.Contains(expected)) continue;
                    Hit hit;
                    if (!candidate.Surface.MirrorHit(source, origin, normal, ProbeRadius, out hit)) continue;
                    float distance = (hit.Point - expected).sqrMagnitude;
                    if (distance >= best) continue;
                    best = distance;
                    receiver = i;
                    match = hit;
                }
                return receiver >= 0;
            }
        }
    }
}
