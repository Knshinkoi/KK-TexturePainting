using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // Connectivity is geometry-only. Preserve indexed edges first; proximity
    // repairs only complete, mutually unambiguous boundary-edge pairs.
    internal sealed class TexturePaintWrapTopology
    {
        internal readonly int[,] Neighbours, MatchingEdges;
        internal readonly Vector3[] Normals;
        internal readonly float[,] EdgeBends;
        internal readonly int[] VertexIds;
        internal static float MaximumCorner = 180f * Mathf.Deg2Rad; // By Claude (0.50.287): the default of Sharpest corner to cross
        internal static float SeamJoinDistance = .00002f;
        private readonly float weld;
        private readonly Vector3[] positions;
        private readonly int[] triangles;
        private readonly BrushSurface surface;
        private readonly int revision;

        internal int Next(int face, int edge)
        {
            int next = Neighbours[face, edge];
            return next >= 0 && EdgeBends[face, edge] <= MaximumCorner + 1e-4f ? next : -1;
        }

        private struct PointKey : IEquatable<PointKey>
        {
            private readonly long x, y, z;
            internal PointKey(Vector3 p, double scale)
            { x = (long)Math.Floor(p.x * scale); y = (long)Math.Floor(p.y * scale); z = (long)Math.Floor(p.z * scale); }
            private PointKey(long x, long y, long z) { this.x = x; this.y = y; this.z = z; }
            internal PointKey Offset(int dx, int dy, int dz) { return new PointKey(x + dx, y + dy, z + dz); }
            public bool Equals(PointKey p) { return x == p.x && y == p.y && z == p.z; }
            public override bool Equals(object p) { return p is PointKey && Equals((PointKey)p); }
            public override int GetHashCode() { unchecked { return (x.GetHashCode() * 397 ^ y.GetHashCode()) * 397 ^ z.GetHashCode(); } }
        }

        private struct Edge : IEquatable<Edge>
        {
            private readonly int a, b, part;
            internal Edge(int x, int y, int part) { a = Math.Min(x, y); b = Math.Max(x, y); this.part = part; }
            public bool Equals(Edge e) { return a == e.a && b == e.b && part == e.part; }
            public override bool Equals(object e) { return e is Edge && Equals((Edge)e); }
            public override int GetHashCode() { unchecked { return (a * 397 ^ b) * 397 ^ part; } }
        }

        // faceParts is optional for one material. A combined carrier supplies
        // one part identity per face, with globally unique vertex indices.
        internal TexturePaintWrapTopology(TexturePaintSurface owner, int[] faceParts = null)
        {
            if (owner == null || owner.Positions == null || owner.Triangles == null)
                throw new ArgumentException("The wrap surface has no geometry.");
            positions = owner.Positions; triangles = owner.Triangles;
            int count = triangles.Length / 3;
            if (faceParts != null && faceParts.Length != count)
                throw new ArgumentException("Each wrap face needs its source part identity.");
            weld = Mathf.Max(.0000001f, SeamJoinDistance);
            surface = owner.Surface; revision = surface == null ? 0 : surface.Revision;
            Neighbours = new int[count, 3]; MatchingEdges = new int[count, 3];
            Normals = new Vector3[count]; EdgeBends = new float[count, 3];
            VertexIds = new int[positions.Length];
            for (int i = 0; i < VertexIds.Length; i++) VertexIds[i] = i;
            var edges = new Dictionary<Edge, List<int>>();
            for (int face = 0; face < count; face++)
            {
                int at = face * 3;
                Normals[face] = TexturePaintGeometryNormals.Unit(Vector3.Cross(
                    positions[triangles[at + 1]] - positions[triangles[at]],
                    positions[triangles[at + 2]] - positions[triangles[at]]));
                for (int edge = 0; edge < 3; edge++)
                {
                    Neighbours[face, edge] = MatchingEdges[face, edge] = -1;
                    var key = new Edge(triangles[at + edge], triangles[at + (edge + 1) % 3], faceParts == null ? 0 : faceParts[face]);
                    List<int> members;
                    if (!edges.TryGetValue(key, out members)) { members = new List<int>(2); edges.Add(key, members); }
                    members.Add(at + edge);
                }
            }

            var boundaries = new List<int>();
            foreach (var pair in edges)
            {
                List<int> members = pair.Value;
                if (members.Count == 2) Connect(members[0], members[1]);
                else if (members.Count == 1) boundaries.Add(members[0]);
                // An edge with three or more faces is ambiguous. It is neither
                // connected arbitrarily nor offered as a repairable boundary.
            }
            JoinBoundaries(boundaries);
            for (int i = 0; i < VertexIds.Length; i++) VertexIds[i] = Root(i);
        }

        private bool Connect(int first, int second)
        {
            int f = first / 3, e = first % 3, g = second / 3, h = second % 3;
            if (f == g || Normals[f].sqrMagnitude < .5f || Normals[g].sqrMagnitude < .5f) return false;
            if ((positions[triangles[f * 3 + (e + 2) % 3]] - positions[triangles[g * 3 + (h + 2) % 3]]).sqrMagnitude < 1e-12f) return false;
            Neighbours[f, e] = g; MatchingEdges[f, e] = h;
            Neighbours[g, h] = f; MatchingEdges[g, h] = e;
            EdgeBends[f, e] = EdgeBends[g, h] = (float)Math.Acos(Math.Max(-1, Math.Min(1, Vector3.Dot(Normals[f], Normals[g]))));
            return true;
        }

        private void JoinBoundaries(List<int> boundaries)
        {
            var starts = new Dictionary<PointKey, List<int>>();
            foreach (int edge in boundaries)
            {
                var key = new PointKey(positions[triangles[edge]], 1d / weld);
                List<int> bucket;
                if (!starts.TryGetValue(key, out bucket)) { bucket = new List<int>(); starts.Add(key, bucket); }
                bucket.Add(edge);
            }
            var matches = new Dictionary<int, int>();
            foreach (int edge in boundaries)
            {
                int face = edge / 3, local = edge % 3;
                // Consistently wound neighbouring faces traverse a shared edge
                // in opposite directions, so search starts near this edge's end.
                var key = new PointKey(positions[triangles[face * 3 + (local + 1) % 3]], 1d / weld);
                int match = -1, matchCount = 0;
                for (int dz = -1; dz <= 1; dz++) for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
                {
                    List<int> candidates;
                    if (!starts.TryGetValue(key.Offset(dx, dy, dz), out candidates)) continue;
                    foreach (int candidate in candidates)
                    {
                        if (!CompatibleBoundary(edge, candidate)) continue;
                        match = candidate; matchCount++;
                    }
                }
                if (matchCount == 1) matches[edge] = match;
            }
            foreach (var pair in matches)
            {
                int reverse;
                if (pair.Key >= pair.Value || !matches.TryGetValue(pair.Value, out reverse) || reverse != pair.Key) continue;
                if (!Connect(pair.Key, pair.Value)) continue;
                int f = pair.Key / 3, e = pair.Key % 3, g = pair.Value / 3, h = pair.Value % 3;
                Union(triangles[f * 3 + e], triangles[g * 3 + (h + 1) % 3]);
                Union(triangles[f * 3 + (e + 1) % 3], triangles[g * 3 + h]);
            }
        }

        private bool CompatibleBoundary(int first, int second)
        {
            int f = first / 3, e = first % 3, g = second / 3, h = second % 3;
            if (f == g || Normals[f].sqrMagnitude < .5f || Normals[g].sqrMagnitude < .5f) return false;
            Vector3 a = positions[triangles[f * 3 + e]], b = positions[triangles[f * 3 + (e + 1) % 3]];
            Vector3 c = positions[triangles[f * 3 + (e + 2) % 3]];
            Vector3 u = positions[triangles[g * 3 + h]], v = positions[triangles[g * 3 + (h + 1) % 3]];
            Vector3 w = positions[triangles[g * 3 + (h + 2) % 3]];
            float length = (b - a).magnitude, otherLength = (v - u).magnitude;
            if (length < 1e-10f || otherLength < 1e-10f) return false;
            // A large user tolerance must not turn partial/tiny edges into
            // complete matches. Both endpoints must agree within one tenth of
            // the shorter edge as well as the requested seam distance.
            float tolerance = Mathf.Min(weld, Mathf.Min(length, otherLength) * .1f);
            float squared = tolerance * tolerance;
            if ((a - v).sqrMagnitude > squared || (b - u).sqrMagnitude > squared) return false;
            if (Vector3.Dot((b - a) / length, (u - v) / otherLength) < .98f) return false;
            Vector3 direction = (b - a) / length;
            Vector3 inward = c - a; inward -= direction * Vector3.Dot(inward, direction);
            Vector3 otherInward = w - u; otherInward -= direction * Vector3.Dot(otherInward, direction);
            if (inward.sqrMagnitude < 1e-20f || otherInward.sqrMagnitude < 1e-20f) return false;
            // Coincident/flat-folded faces on the same side do not establish
            // which sheet is the continuation. Keep that ambiguity closed.
            if (Vector3.Dot(TexturePaintGeometryNormals.Unit(inward), TexturePaintGeometryNormals.Unit(otherInward)) > .9999f) return false;
            return true;
        }

        private int Root(int vertex)
        {
            int root = vertex;
            while (VertexIds[root] != root) root = VertexIds[root];
            while (VertexIds[vertex] != vertex) { int next = VertexIds[vertex]; VertexIds[vertex] = root; vertex = next; }
            return root;
        }
        private void Union(int a, int b)
        {
            a = Root(a); b = Root(b);
            if (a != b) VertexIds[Math.Max(a, b)] = Math.Min(a, b);
        }
        internal bool Matches(TexturePaintSurface owner)
        {
            return weld == Mathf.Max(.0000001f, SeamJoinDistance) && positions == owner.Positions && triangles == owner.Triangles &&
                surface == owner.Surface && revision == (owner.Surface == null ? 0 : owner.Surface.Revision);
        }
    }
}
