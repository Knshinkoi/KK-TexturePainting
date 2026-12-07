using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.49.4): points of different meshes that sit at the same spot (where the face meets
    // the body at the neck, or face pieces meet each other). Each group holds every point (of any of
    // the meshes, seam duplicates included) at that spot, and only groups reaching two or more meshes
    // are returned.
    internal static class MeshSeamMatcher
    {
        internal struct Point { internal int Mesh, Vertex; }

        internal static List<List<Point>> Groups(IList<Vector3[]> positions, float tolerance)
        {
            var result = new List<List<Point>>();
            if (positions == null || positions.Count < 2 || !(tolerance > 0)) return result;
            int total = 0; var start = new int[positions.Count];
            for (int m = 0; m < positions.Count; m++) { start[m] = total; total += positions[m] == null ? 0 : positions[m].Length; }
            var parent = new int[total]; for (int i = 0; i < total; i++) parent[i] = i;
            var grid = new Dictionary<long, List<int>>();
            float cell = tolerance;
            for (int m = 0; m < positions.Count; m++)
            {
                Vector3[] p = positions[m]; if (p == null) continue;
                for (int v = 0; v < p.Length; v++)
                {
                    int x = Mathf.FloorToInt(p[v].x / cell), y = Mathf.FloorToInt(p[v].y / cell), z = Mathf.FloorToInt(p[v].z / cell);
                    int me = start[m] + v;
                    for (int dx = -1; dx <= 1; dx++) for (int dy = -1; dy <= 1; dy++) for (int dz = -1; dz <= 1; dz++)
                    {
                        List<int> near;
                        if (!grid.TryGetValue(Key(x + dx, y + dy, z + dz), out near)) continue;
                        foreach (int other in near)
                        {
                            int om = MeshOf(start, other);
                            if ((positions[om][other - start[om]] - p[v]).sqrMagnitude <= tolerance * tolerance) Union(parent, me, other);
                        }
                    }
                    long key = Key(x, y, z); List<int> list;
                    if (!grid.TryGetValue(key, out list)) grid.Add(key, list = new List<int>(2));
                    list.Add(me);
                }
            }
            var size = new int[total];
            for (int i = 0; i < total; i++) size[Find(parent, i)]++;
            var byRoot = new Dictionary<int, List<Point>>();
            for (int m = 0; m < positions.Count; m++)
            {
                if (positions[m] == null) continue;
                for (int v = 0; v < positions[m].Length; v++)
                {
                    int root = Find(parent, start[m] + v);
                    if (size[root] < 2) continue; // most points: alone at their spot
                    List<Point> group;
                    if (!byRoot.TryGetValue(root, out group)) byRoot.Add(root, group = new List<Point>(2));
                    group.Add(new Point { Mesh = m, Vertex = v });
                }
            }
            foreach (var group in byRoot.Values)
            {
                int first = group[0].Mesh; bool several = false;
                foreach (var point in group) if (point.Mesh != first) { several = true; break; }
                if (several) result.Add(group);
            }
            return result;
        }

        private static int MeshOf(int[] start, int index)
        {
            int m = start.Length - 1;
            while (m > 0 && start[m] > index) m--;
            return m;
        }
        private static long Key(int x, int y, int z) { return (long)(((ulong)(uint)(x & 0x1fffff) << 42) | ((ulong)(uint)(y & 0x1fffff) << 21) | (ulong)(uint)(z & 0x1fffff)); }
        private static int Find(int[] parent, int i) { while (parent[i] != i) { parent[i] = parent[parent[i]]; i = parent[i]; } return i; }
        private static void Union(int[] parent, int a, int b)
        {
            int ra = Find(parent, a), rb = Find(parent, b);
            if (ra == rb) return;
            if (ra < rb) parent[rb] = ra; else parent[ra] = rb;
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        // By Claude (0.49.4): X-ray for the Normals brush: reach every point inside it, also parts
        // hidden behind another surface and sides facing away.
        private bool normalsXray;

        // By Claude (0.49.4): "Match where meshes meet". Every spot shared by two or more checked meshes
        // gets one direction: the average of their current directions there. With a selection, only the
        // selected points change (all points still count for the average). One Undo step.
        private void MatchNormalSeams()
        {
            var renderers = new List<Renderer>(); var meshes = new List<NormalMesh>(); var positions = new List<Vector3[]>(); var allowed = new List<bool[]>();
            var scratch = new Dictionary<Renderer, NormalMesh>();
            double edges = 0; int edgeCount = 0;
            foreach (var pair in NormalSurfaces())
            {
                NormalMesh m = PrepareNormalMesh(pair.Key, scratch);
                Vector3[] p = pair.Value.Positions;
                if (m.Problem != null || p == null || p.Length != m.Working.Length) continue;
                renderers.Add(pair.Key); meshes.Add(m); positions.Add(p); allowed.Add(NormalSelectionMask(pair.Key, pair.Value));
                int[] t = pair.Value.Triangles;
                if (t != null) for (int i = 0; i + 2 < t.Length && i < 3000; i += 3) { edges += (p[t[i]] - p[t[i + 1]]).magnitude; edgeCount++; }
            }
            if (meshes.Count < 2) { Message("Check two or more editable meshes to match where they meet."); return; }
            float tolerance = edgeCount == 0 ? .0005f : Mathf.Max(1e-6f, (float)(edges / edgeCount) * .05f);
            var groups = MeshSeamMatcher.Groups(positions, tolerance);
            int stamp = -Time.frameCount - 13, changed = 0;
            var touched = new bool[meshes.Count];
            foreach (var group in groups)
            {
                Vector3 sum = Vector3.zero;
                foreach (var point in group) sum += VertexNormalBrushMath.WorldFromRest(NormalRestToWorld(meshes[point.Mesh], point.Vertex, stamp), meshes[point.Mesh].Working[point.Vertex]);
                if (sum.sqrMagnitude < 1e-12f) continue;
                Vector3 shared = sum.normalized;
                foreach (var point in group)
                {
                    bool[] a = allowed[point.Mesh];
                    if (a != null && (point.Vertex >= a.Length || !a[point.Vertex])) continue;
                    NormalMesh m = meshes[point.Mesh];
                    m.Working[point.Vertex] = VertexNormalBrushMath.RestFromWorld(NormalRestToWorld(m, point.Vertex, stamp), shared);
                    touched[point.Mesh] = true; changed++;
                }
            }
            var step = new NormalStep();
            for (int i = 0; i < meshes.Count; i++)
            {
                if (!touched[i]) continue;
                CommitPaintedNormals(renderers[i], meshes[i].Working);
                step.Renderers.Add(renderers[i]); step.Before.Add(meshes[i].StrokeStart); step.After.Add((Vector3[])meshes[i].Working.Clone());
            }
            normalsVersion++;
            PushNormalStep(step);
            Message(changed == 0 ? (groups.Count == 0 ? "The checked meshes don't meet anywhere." : "No selected points where the meshes meet.") :
                "Matched " + changed.ToString("N0") + " points where " + (groups.Count == 1 ? "the meshes meet" : "the meshes meet (" + groups.Count.ToString("N0") + " spots)") + ". " + PaintUndoShortcut.Label + " undoes it.");
        }
    }
}
