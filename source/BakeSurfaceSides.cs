using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // The position of a seam vertex does not identify its receiving side.
    // Keep the shape and its texture mapping together when collapsing a doubled shell.
    internal static class BakeSurfaceSides
    {
        private const float PositionStep = .00001f, PositionTolerance = .00002f, NearTwinGap = .002f;
        private const float ReverseCosine = -.95f, TopologyCosine = -.85f, BodyProbe = .08f;
        private const long UvUnits = 1000000;

        internal static HashSet<int> ExteriorFaces(Vector3[] points, Vector2[] uv, int[] triangles,
            HashSet<int> selected, Vector2 scale, Vector2 offset, bool repeat, PaintCutout cutout,
            Func<BrushSurface> orientationBody, Func<bool> cancel)
        {
            int faceCount = triangles.Length / 3;
            if (faceCount < 2 || (selected != null && selected.Count < 2)) return selected;
            var normals = new Vector3[faceCount];
            var pairs = FindTwins(points, uv, triangles, selected, scale, offset, repeat, cutout, normals, cancel);
            if (!pairs.Exists(pair => pair.Exact)) return selected;

            // Use the mesh's own connectivity for the orientation vote. Welding
            // positions here can bridge the front and back through a few irregular
            // points, even when all their other normals face opposite directions.
            var parent = new int[points.Length];
            for (int i = 0; i < parent.Length; i++) parent[i] = i;
            for (int i = 0; i < triangles.Length; i += 3)
            {
                if ((i & 1023) == 0) CheckCancel(cancel);
                int a = Find(parent, triangles[i]);
                parent[Find(parent, triangles[i + 1])] = a;
                parent[Find(parent, triangles[i + 2])] = a;
            }
            var sheet = new int[faceCount];
            var size = new int[points.Length];
            for (int f = 0; f < faceCount; f++)
            {
                sheet[f] = Find(parent, triangles[f * 3]);
                if (selected == null || selected.Contains(f)) size[sheet[f]]++;
            }

            var sheets = new Dictionary<long, List<FacePair>>();
            var remove = new List<int>();
            BrushSurface body = orientationBody == null ? null : orientationBody();
            foreach (FacePair pair in pairs)
            {
                int a = sheet[pair.A], b = sheet[pair.B];
                if (a == b)
                {
                    // Some duplicated front/back triangles even use the same indices.
                    // Only exact twins in this sheet can safely be reduced independently.
                    if (pair.Exact)
                    {
                        Vector3 point = FaceCenter(points, triangles, pair.A);
                        remove.Add(BodyVote(body, point, normals[pair.A]) < 0 ? pair.A : pair.B);
                    }
                    continue;
                }
                if (a > b)
                {
                    ListAdd(sheets, PairKey(b, a), new FacePair { A = pair.B, B = pair.A, Exact = pair.Exact });
                    continue;
                }
                ListAdd(sheets, PairKey(a, b), pair);
            }

            foreach (List<FacePair> twins in sheets.Values)
            {
                CheckCancel(cancel);
                int exact = 0;
                foreach (FacePair pair in twins) if (pair.Exact) exact++;
                if (exact == 0) continue;
                int smaller = Math.Min(size[sheet[twins[0].A]], size[sheet[twins[0].B]]);
                // Extend through small pose differences only after exact twins establish
                // that these are substantially the same two surfaces.
                bool withNearTwins = exact >= 4 && (long)exact * 5 >= (long)smaller * 4;
                bool firstIsExterior = PreferFirst(twins, points, triangles, normals, body, cancel);
                foreach (FacePair pair in twins)
                    if (pair.Exact || withNearTwins) remove.Add(firstIsExterior ? pair.B : pair.A);
            }

            if (remove.Count == 0) return selected;
            var result = selected == null ? new HashSet<int>() : new HashSet<int>(selected);
            if (selected == null) for (int f = 0; f < faceCount; f++) result.Add(f);
            foreach (int face in remove) result.Remove(face);
            return result;
        }

        private struct FacePair
        {
            internal int A, B;
            internal bool Exact;
        }

        private struct UvPoint : IEquatable<UvPoint>, IComparable<UvPoint>
        {
            internal long U, V;
            public int CompareTo(UvPoint other)
            {
                int u = U.CompareTo(other.U);
                return u != 0 ? u : V.CompareTo(other.V);
            }
            public bool Equals(UvPoint other) { return U == other.U && V == other.V; }
            public override bool Equals(object other) { return other is UvPoint && Equals((UvPoint)other); }
            public override int GetHashCode() { unchecked { return U.GetHashCode() * 397 ^ V.GetHashCode(); } }
        }

        private struct UvFace : IEquatable<UvFace>
        {
            internal UvPoint A, B, C;
            public bool Equals(UvFace other) { return A.Equals(other.A) && B.Equals(other.B) && C.Equals(other.C); }
            public override bool Equals(object other) { return other is UvFace && Equals((UvFace)other); }
            public override int GetHashCode()
            { unchecked { return (A.GetHashCode() * 397 ^ B.GetHashCode()) * 397 ^ C.GetHashCode(); } }
        }

        private struct Corners
        {
            internal int A, B, C;
        }

        private static bool ReadUvFace(Vector2[] uv, int offset, int[] triangles, Vector2 scale, Vector2 translation,
            bool repeat, out UvFace key, out Corners corner)
        {
            int a = triangles[offset], b = triangles[offset + 1], c = triangles[offset + 2];
            Vector2 x = Vector2.Scale(uv[a], scale) + translation;
            Vector2 y = Vector2.Scale(uv[b], scale) + translation;
            Vector2 z = Vector2.Scale(uv[c], scale) + translation;
            key = new UvFace(); corner = new Corners();
            if (!Finite(x) || !Finite(y) || !Finite(z)) return false;

            UvPoint p = Quantize(x), q = Quantize(y), r = Quantize(z);
            if (repeat)
            {
                long u = Tile(Math.Min(p.U, Math.Min(q.U, r.U)));
                long v = Tile(Math.Min(p.V, Math.Min(q.V, r.V)));
                p.U -= u; q.U -= u; r.U -= u;
                p.V -= v; q.V -= v; r.V -= v;
            }
            if (p.CompareTo(q) > 0) { Swap(ref p, ref q); Swap(ref a, ref b); }
            if (q.CompareTo(r) > 0) { Swap(ref q, ref r); Swap(ref b, ref c); }
            if (p.CompareTo(q) > 0) { Swap(ref p, ref q); Swap(ref a, ref b); }
            if (p.Equals(q) || q.Equals(r)) return false;
            key = new UvFace { A = p, B = q, C = r };
            corner = new Corners { A = a, B = b, C = c };
            return true;
        }

        private static UvPoint Quantize(Vector2 p)
        { return new UvPoint { U = (long)Math.Round((double)p.x * UvUnits), V = (long)Math.Round((double)p.y * UvUnits) }; }

        private static long Tile(long p)
        { return p - ((p % UvUnits + UvUnits) % UvUnits); }

        private static bool Finite(Vector2 p)
        { return Math.Abs(p.x) <= 100000000 && Math.Abs(p.y) <= 100000000; }

        private static List<FacePair> FindTwins(Vector3[] points, Vector2[] uv, int[] triangles, HashSet<int> selected,
            Vector2 scale, Vector2 offset, bool repeat, PaintCutout cutout, Vector3[] normals, Func<bool> cancel)
        {
            int count = normals.Length;
            var byUv = new Dictionary<UvFace, int>();
            var repeated = new Dictionary<int, List<int>>();
            var corners = new Corners[count];
            var taken = new bool[count];
            var pairs = new List<FacePair>();
            for (int f = 0; f < count; f++)
            {
                if ((f & 255) == 0) CheckCancel(cancel);
                if (selected != null && !selected.Contains(f)) continue;
                UvFace key;
                Corners current;
                if (!ReadUvFace(uv, f * 3, triangles, scale, offset, repeat, out key, out current)) continue;
                Vector3 normal = Unit(AmbientOcclusionBake.FaceNormal(points, triangles, f));
                if (normal.sqrMagnitude == 0) continue;
                normals[f] = normal;
                corners[f] = current;
                int first;
                if (!byUv.TryGetValue(key, out first)) { byUv.Add(key, f); continue; }
                List<int> faces;
                if (!repeated.TryGetValue(first, out faces))
                    repeated.Add(first, faces = new List<int> { first });
                faces.Add(f);
            }

            foreach (List<int> matches in repeated.Values)
            {
                CheckCancel(cancel);
                int axis = OrderMatches(matches, corners, points);
                AddMatches(matches, corners, points, normals, taken, axis, cutout, PositionTolerance, true, pairs, cancel);
                // A close lining must not take an exact reverse. Only consider
                // near twins after exact pairs have been claimed.
                AddMatches(matches, corners, points, normals, taken, axis, cutout, NearTwinGap, false, pairs, cancel);
            }
            return pairs;
        }

        // Atlas regions can repeat on many unrelated parts. Sort by their widest
        // world axis so they are not all compared against one another.
        private static int OrderMatches(List<int> matches, Corners[] corners, Vector3[] points)
        {
            Vector3 min = points[corners[matches[0]].A], max = min;
            foreach (int face in matches)
            {
                Vector3 p = points[corners[face].A];
                min = Vector3.Min(min, p); max = Vector3.Max(max, p);
            }
            Vector3 length = max - min;
            int axis = length.x >= length.y && length.x >= length.z ? 0 : length.y >= length.z ? 1 : 2;
            matches.Sort(delegate(int a, int b)
            {
                int position = points[corners[a].A][axis].CompareTo(points[corners[b].A][axis]);
                return position != 0 ? position : a.CompareTo(b);
            });
            return axis;
        }

        private static void AddMatches(List<int> matches, Corners[] corners, Vector3[] points, Vector3[] normals,
            bool[] taken, int axis, PaintCutout cutout, float gapLimit, bool exact, List<FacePair> pairs, Func<bool> cancel)
        {
            for (int i = 0; i < matches.Count; i++)
            {
                if ((i & 255) == 0) CheckCancel(cancel);
                int face = matches[i];
                if (taken[face]) continue;
                float point = points[corners[face].A][axis];
                float closest = gapLimit * gapLimit;
                int best = -1;
                for (int j = i + 1; j < matches.Count; j++)
                {
                    if ((j & 1023) == 0) CheckCancel(cancel);
                    int other = matches[j];
                    if (points[corners[other].A][axis] - point > gapLimit) break;
                    if (taken[other] || Vector3.Dot(normals[face], normals[other]) > ReverseCosine) continue;
                    float gap = MaxGapSquared(points, corners[face], corners[other]);
                    if ((best >= 0 && gap >= closest) || gap > closest || !SameCutout(cutout, corners[face], corners[other]))
                        continue;
                    closest = gap; best = other;
                    if (gap == 0) break;
                }
                if (best < 0) continue;
                taken[face] = taken[best] = true;
                pairs.Add(new FacePair { A = face, B = best, Exact = exact });
            }
        }

        private static float MaxGapSquared(Vector3[] points, Corners a, Corners b)
        {
            return Math.Max((points[a.A] - points[b.A]).sqrMagnitude,
                Math.Max((points[a.B] - points[b.B]).sqrMagnitude, (points[a.C] - points[b.C]).sqrMagnitude));
        }

        private static bool SameCutout(PaintCutout cutout, Corners a, Corners b)
        {
            if (cutout == null) return true;
            var uv = cutout.UV;
            if (uv == null || Math.Max(Math.Max(a.A, b.A), Math.Max(Math.Max(a.B, b.B), Math.Max(a.C, b.C))) >= uv.Length)
                return false;
            Vector2 shift = uv[a.A] - uv[b.A];
            if (cutout.Repeat) shift = new Vector2(Mathf.Round(shift.x), Mathf.Round(shift.y));
            else shift = Vector2.zero;
            const float toleranceSquared = 1e-12f;
            return (uv[a.A] - uv[b.A] - shift).sqrMagnitude <= toleranceSquared &&
                (uv[a.B] - uv[b.B] - shift).sqrMagnitude <= toleranceSquared &&
                (uv[a.C] - uv[b.C] - shift).sqrMagnitude <= toleranceSquared;
        }

        private static bool PreferFirst(List<FacePair> pairs, Vector3[] points, int[] triangles,
            Vector3[] normals, BrushSurface body, Func<bool> cancel)
        {
            Vector3 center = Vector3.zero;
            int count = 0;
            foreach (FacePair pair in pairs)
                if (pair.Exact) { center += FaceCenter(points, triangles, pair.A); count++; }
            center /= count;

            double volume = 0, volumeArea = 0;
            float bodyWeight = 0, bodyDirection = 0;
            int exact = 0, stride = Math.Max(1, (count + 127) / 128);
            foreach (FacePair pair in pairs)
            {
                if (!pair.Exact) continue;
                int sample = exact++;
                if ((sample & 255) == 0) CheckCancel(cancel);
                Vector3 faceCenter = FaceCenter(points, triangles, pair.A);
                float area = AmbientOcclusionBake.FaceNormal(points, triangles, pair.A).magnitude;
                volume += area * Vector3.Dot(normals[pair.A], faceCenter - center);
                volumeArea += area;
                if (body == null || sample % stride != 0) continue;
                int vote = BodyVote(body, faceCenter, normals[pair.A]);
                if (vote == 0) continue;
                bodyWeight += area;
                bodyDirection += area * vote;
            }
            if (bodyWeight > 0 && Math.Abs(bodyDirection) > bodyWeight * .2f) return bodyDirection > 0;
            if (Math.Abs(volume) > volumeArea * PositionTolerance) return volume > 0;
            return pairs[0].A < pairs[0].B;
        }

        private static Vector3 FaceCenter(Vector3[] points, int[] triangles, int face)
        {
            int at = face * 3;
            return (points[triangles[at]] + points[triangles[at + 1]] + points[triangles[at + 2]]) / 3;
        }

        private static int BodyVote(BrushSurface body, Vector3 point, Vector3 normal)
        {
            if (body == null) return 0;
            float behind = BodyDistance(body, point, -normal), ahead = BodyDistance(body, point, normal);
            if (behind + PositionTolerance < ahead) return 1;
            if (ahead + PositionTolerance < behind) return -1;
            return 0;
        }

        private static float BodyDistance(BrushSurface body, Vector3 point, Vector3 direction)
        {
            BrushSurface.Hit hit;
            if (!body.Raycast(new Ray(point, direction), BodyProbe, out hit)) return float.PositiveInfinity;
            Vector3 a, b, c;
            body.GetWorldTriangle(hit.Face, out a, out b, out c);
            return Vector3.Dot(Vector3.Cross(b - a, c - a), direction) < 0 ? hit.Distance : float.PositiveInfinity;
        }

        private struct Cell : IEquatable<Cell>
        {
            private readonly int x, y, z;
            internal Cell(Vector3 p)
            { x = Mathf.RoundToInt(p.x / PositionStep); y = Mathf.RoundToInt(p.y / PositionStep); z = Mathf.RoundToInt(p.z / PositionStep); }
            public bool Equals(Cell other) { return x == other.x && y == other.y && z == other.z; }
            public override bool Equals(object other) { return other is Cell && Equals((Cell)other); }
            public override int GetHashCode()
            { unchecked { return x * 73856093 ^ y * 19349663 ^ z * 83492791; } }
        }

        private struct PositionFace : IEquatable<PositionFace>
        {
            internal int A, B, C;
            internal PositionFace(int a, int b, int c)
            {
                if (a > b) Swap(ref a, ref b);
                if (b > c) Swap(ref b, ref c);
                if (a > b) Swap(ref a, ref b);
                A = a; B = b; C = c;
            }
            public bool Equals(PositionFace other) { return A == other.A && B == other.B && C == other.C; }
            public override bool Equals(object other) { return other is PositionFace && Equals((PositionFace)other); }
            public override int GetHashCode()
            { unchecked { return (A * 397 ^ B) * 397 ^ C; } }
        }

        // For explicit selections keep the full topology of separately indexed
        // sides. Exact reverse faces with identical indices instead share an
        // edge graph and UVs, so their receiving face can use the same topology.
        internal static HashSet<int> TopologyForSelection(int[] triangles, HashSet<int> exterior, Func<bool> cancel,
            out Dictionary<int, int> sharedFaces)
        {
            sharedFaces = null;
            if (exterior == null) return null;
            var owners = new Dictionary<PositionFace, int>();
            int count = triangles.Length / 3;
            for (int face = 0; face < count; face++)
            {
                if ((face & 1023) == 0) CheckCancel(cancel);
                if (exterior.Contains(face))
                    owners[new PositionFace(triangles[face * 3], triangles[face * 3 + 1], triangles[face * 3 + 2])] = face;
            }
            var topology = new HashSet<int>(exterior);
            for (int face = 0; face < count; face++)
            {
                if ((face & 1023) == 0) CheckCancel(cancel);
                if (exterior.Contains(face)) continue;
                int owner;
                if (!owners.TryGetValue(new PositionFace(triangles[face * 3], triangles[face * 3 + 1],
                    triangles[face * 3 + 2]), out owner))
                    topology.Add(face);
                else
                {
                    if (sharedFaces == null) sharedFaces = new Dictionary<int, int>();
                    sharedFaces.Add(face, owner);
                }
            }
            return sharedFaces != null ? topology : null;
        }

        internal static void WeldTopology(Vector3[] positions, int[] triangles, HashSet<int> faces, out int[] group, Func<bool> cancel = null)
        {
            bool[] used;
            Vector3[] normal;
            Weld(positions, null, triangles, faces, -1, null, out group, out used, out normal, cancel);
            var first = new Dictionary<PositionFace, Vector3>();
            var split = new HashSet<Cell>();
            for (int f = 0; f < triangles.Length / 3; f++)
            {
                if ((f & 255) == 0) CheckCancel(cancel);
                if (faces != null && !faces.Contains(f)) continue;
                int at = f * 3;
                var key = new PositionFace(group[triangles[at]], group[triangles[at + 1]], group[triangles[at + 2]]);
                if (key.A == key.B || key.B == key.C) continue;
                Vector3 direction = Unit(AmbientOcclusionBake.FaceNormal(positions, triangles, f)), previous;
                if (!first.TryGetValue(key, out previous)) first.Add(key, direction);
                else if (Vector3.Dot(previous, direction) < ReverseCosine)
                {
                    split.Add(new Cell(positions[key.A]));
                    split.Add(new Cell(positions[key.B]));
                    split.Add(new Cell(positions[key.C]));
                }
            }
            if (split.Count != 0)
                Weld(positions, null, triangles, faces, TopologyCosine, split, out group, out used, out normal, cancel);
        }

        // Keep normal UV seams joined through ordinary folds. Reserve the split
        // for near-opposed sides that would cancel the receiving direction.
        internal static void WeldNormals(Vector3[] positions, Vector3[] normals, int[] triangles, HashSet<int> faces,
            out int[] group, out bool[] used, out Vector3[] normal, float directionCosine = TopologyCosine)
        {
            Weld(positions, normals, triangles, faces, directionCosine, null, out group, out used, out normal);
        }

        private static void Weld(Vector3[] positions, Vector3[] normals, int[] triangles, HashSet<int> faces,
            float directionCosine, HashSet<Cell> split, out int[] group, out bool[] used, out Vector3[] normal, Func<bool> cancel = null)
        {
            int n = positions.Length;
            group = new int[n]; used = new bool[n]; normal = new Vector3[n];
            var accumulated = new Vector3[n];
            var fallback = new Vector3[n];
            bool given = normals != null && normals.Length == n;
            for (int f = 0; f < triangles.Length / 3; f++)
            {
                if ((f & 255) == 0) CheckCancel(cancel);
                if (faces != null && !faces.Contains(f)) continue;
                Vector3 faceNormal = AmbientOcclusionBake.FaceNormal(positions, triangles, f);
                for (int j = 0; j < 3; j++)
                {
                    int i = triangles[f * 3 + j];
                    used[i] = true;
                    accumulated[i] += given && normals[i].sqrMagnitude > 1e-20f ? normals[i] : faceNormal;
                    if (fallback[i].sqrMagnitude == 0) fallback[i] = faceNormal;
                }
            }
            var first = new Dictionary<Cell, int>();
            var next = new int[n];
            var direction = new Vector3[n];
            for (int i = 0; i < n; i++)
            {
                group[i] = i;
                if ((i & 255) == 0) CheckCancel(cancel);
                if (!used[i]) continue;
                direction[i] = Unit(accumulated[i]);
                if (direction[i].sqrMagnitude == 0)
                {
                    accumulated[i] = fallback[i];
                    direction[i] = Unit(accumulated[i]);
                }
                var key = new Cell(positions[i]);
                float cosine = split != null && !split.Contains(key) ? -1 : directionCosine;
                int head;
                if (!first.TryGetValue(key, out head)) head = -1;
                int leader = head;
                for (; leader >= 0; leader = next[leader])
                {
                    if ((positions[i] - positions[leader]).sqrMagnitude > PositionTolerance * PositionTolerance) continue;
                    if (cosine > -1 && (Vector3.Dot(direction[i], direction[leader]) < cosine ||
                        Vector3.Dot(direction[i], Unit(normal[leader])) < cosine)) continue;
                    break;
                }
                if (leader < 0)
                {
                    leader = i; next[i] = head; first[key] = i;
                }
                group[i] = leader;
                normal[leader] += accumulated[i];
            }
            for (int i = 0; i < n; i++) if (used[i] && group[i] == i) normal[i] = Unit(normal[i]);
        }

        private static Vector3 Unit(Vector3 vector)
        {
            float magnitude = vector.sqrMagnitude;
            return magnitude > 1e-30f ? vector / Mathf.Sqrt(magnitude) : Vector3.zero;
        }

        private static int Find(int[] parent, int vertex)
        {
            while (parent[vertex] != vertex) { parent[vertex] = parent[parent[vertex]]; vertex = parent[vertex]; }
            return vertex;
        }

        private static void ListAdd(Dictionary<long, List<FacePair>> lists, long key, FacePair pair)
        {
            List<FacePair> list;
            if (!lists.TryGetValue(key, out list)) lists.Add(key, list = new List<FacePair>());
            list.Add(pair);
        }

        private static long PairKey(int a, int b) { return ((long)a << 32) | (uint)b; }

        private static void Swap<T>(ref T a, ref T b) { T temp = a; a = b; b = temp; }

        private static void CheckCancel(Func<bool> cancel)
        { if (cancel != null && cancel()) throw new OperationCanceledException(); }
    }
}

