using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal static partial class PatternBorder
    {
        private struct SelectionEdgeUse
        {
            internal int Face;
            // A welded third vertex identifies a selected triangle even if its winding is reversed.
            internal int SelectedThird;
            internal bool Interior;
        }

        // The contour lives on the surface, so crossing a UV or material split does not
        // end it. The receiving mesh includes neighboring faces for Center and Outside.
        internal static List<BorderLine> FaceSelectionLines(List<MeshPart> parts, float weld, Func<bool> cancel)
        {
            int faceCount = 0;
            foreach (var part in parts) faceCount += part.Triangles.Length / 3;
            var parent = new int[faceCount];
            for (int i = 0; i < parent.Length; i++) parent[i] = i;
            var edges = new Dictionary<long, SelectionEdgeUse>();
            var vertices = new BorderWeld(weld);
            int first = 0;
            foreach (var part in parts)
            {
                var ids = new int[part.Positions.Length];
                for (int i = 0; i < ids.Length; i++)
                {
                    if ((i & 1023) == 0 && cancel != null && cancel()) throw new OperationCanceledException();
                    ids[i] = vertices.GetId(part.Positions[i]);
                }
                int count = part.Triangles.Length / 3;
                for (int f = 0; f < count; f++)
                {
                    if ((f & 1023) == 0 && cancel != null && cancel()) throw new OperationCanceledException();
                    int at = f * 3;
                    int a = ids[part.Triangles[at]], b = ids[part.Triangles[at + 1]], c = ids[part.Triangles[at + 2]];
                    if (a == b || b == c || c == a) continue;
                    bool selected = part.Faces != null && part.Faces.Contains(f);
                    AddSelectionEdge(edges, parent, first + f, a, b, c, selected);
                    AddSelectionEdge(edges, parent, first + f, b, c, a, selected);
                    AddSelectionEdge(edges, parent, first + f, c, a, b, selected);
                }
                first += count;
            }

            var boundaries = new Dictionary<int, Dictionary<long, Vector3>>();
            int visited = 0;
            foreach (var pair in edges)
            {
                if ((visited++ & 1023) == 0 && cancel != null && cancel()) throw new OperationCanceledException();
                var use = pair.Value;
                if (use.Interior || use.SelectedThird < 0) continue;
                int group = RimGroup(parent, use.Face);
                Dictionary<long, Vector3> outline;
                if (!boundaries.TryGetValue(group, out outline))
                    boundaries.Add(group, outline = new Dictionary<long, Vector3>());
                int a = (int)(pair.Key >> 32), b = (int)pair.Key;
                outline.Add(pair.Key, EdgeInward(vertices.Points[a], vertices.Points[b], vertices.Points[use.SelectedThird]));
            }

            var result = new List<BorderLine>();
            foreach (var boundary in boundaries)
            {
                if (cancel != null && cancel()) throw new OperationCanceledException();
                foreach (var line in Chain(boundary.Value, vertices.Points))
                {
                    // Negative ids distinguish connected face selections from the path/rim receiver ids.
                    line.Receivers = new List<int>(line.Points.Count);
                    for (int i = 0; i < line.Points.Count; i++) line.Receivers.Add(~boundary.Key);
                    result.Add(line);
                }
            }
            first = 0;
            foreach (var part in parts)
            {
                // Only worker-local MeshParts are widened. The captured and live selections remain intact.
                int count = part.Triangles.Length / 3;
                part.FaceReceivers = new int[count];
                for (int f = 0; f < count; f++)
                {
                    if ((f & 1023) == 0 && cancel != null && cancel()) throw new OperationCanceledException();
                    int group = RimGroup(parent, first + f);
                    if (boundaries.ContainsKey(group)) part.FaceReceivers[f] = ~group;
                }
                part.Faces = null;
                first += count;
            }
            return result;
        }

        private static void AddSelectionEdge(Dictionary<long, SelectionEdgeUse> edges, int[] parent,
            int face, int a, int b, int third, bool selected)
        {
            long key = MeshEdgeKey(a, b);
            SelectionEdgeUse use;
            if (edges.TryGetValue(key, out use)) JoinRimGroups(parent, face, use.Face);
            else use = new SelectionEdgeUse { Face = face, SelectedThird = -1 };
            if (selected)
            {
                if (use.SelectedThird < 0) use.SelectedThird = third;
                else if (use.SelectedThird != third) use.Interior = true;
            }
            edges[key] = use;
        }
    }
}
