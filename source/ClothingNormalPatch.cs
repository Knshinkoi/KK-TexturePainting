using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.46.0): painted vertex normals in the card, like ClothingUvPatch: only the
    // changed vertices, each with its original normal (so a different mesh layout is never
    // given these edits) and its painted normal. Normals are in the mesh's resting pose.
    internal static class ClothingNormalPatch
    {
        private const float Changed = 1e-5f, Match = 2e-3f;

        private static bool Finite(Vector3 v)
        {
            return !float.IsNaN(v.x) && !float.IsNaN(v.y) && !float.IsNaN(v.z) &&
                !float.IsInfinity(v.x) && !float.IsInfinity(v.y) && !float.IsInfinity(v.z);
        }

        // Null when nothing differs from the original.
        internal static byte[] Encode(Vector3[] original, Vector3[] edited)
        {
            if (original == null || edited == null || original.Length != edited.Length)
                throw new InvalidOperationException("The mesh changed. Choose it again before painting normals.");
            int changed = 0;
            for (int i = 0; i < original.Length; i++)
            {
                if (!Finite(edited[i])) throw new InvalidOperationException("A painted normal is invalid.");
                if ((edited[i] - original[i]).sqrMagnitude <= Changed * Changed) continue;
                if (edited[i].sqrMagnitude < 1e-12f) throw new InvalidOperationException("A painted normal is invalid.");
                changed++;
            }
            if (changed == 0) return null;
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(original.Length);
                writer.Write(changed);
                for (int i = 0; i < original.Length; i++)
                {
                    if ((edited[i] - original[i]).sqrMagnitude <= Changed * Changed) continue;
                    Vector3 n = edited[i].normalized;
                    writer.Write(i);
                    writer.Write(original[i].x); writer.Write(original[i].y); writer.Write(original[i].z);
                    writer.Write(n.x); writer.Write(n.y); writer.Write(n.z);
                }
                return stream.ToArray();
            }
        }

        // By Claude (0.50.233): why a saved normals edit does not fit, in plain words (see TryApply).
        internal static string DescribeMisfit(byte[] patch, Vector3[] baseline)
        {
            if (baseline == null || baseline.Length == 0) return "this mesh has no normals";
            try
            {
                using (var reader = new BinaryReader(new MemoryStream(patch)))
                {
                    int vertices = reader.ReadInt32();
                    if (vertices != baseline.Length) return "it was saved for a mesh with " + vertices + " points, this one has " + baseline.Length;
                    int count = reader.ReadInt32();
                    if (count < 0 || count > baseline.Length) return "the saved data is damaged";
                    int matching = 0, tiny = 0;
                    float worst = 0f;
                    for (int k = 0; k < count; k++)
                    {
                        int i = reader.ReadInt32();
                        var original = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                        var edited = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                        if (i < 0 || i >= baseline.Length || !Finite(original) || !Finite(edited) || edited.sqrMagnitude < 1e-12f) return "the saved data is damaged";
                        float off = (baseline[i] - original).magnitude;
                        if (off <= Match) { matching++; continue; }
                        if (off > worst) worst = off;
                        if (off <= .02f) tiny++;
                    }
                    if (reader.BaseStream.Position != reader.BaseStream.Length) return "the saved data is damaged";
                    return SavedEditMisfitText.Points(count, matching, tiny, worst,
                        "small differences in the game's normals", "the mesh's normals are different now");
                }
            }
            catch (EndOfStreamException) { return "the saved data is damaged"; }
        }
        // False when the patch belongs to another layout (vertex count or original normals differ).
        internal static bool TryApply(byte[] patch, Vector3[] baseline, out Vector3[] result)
        {
            result = baseline;
            if (patch == null) return true;
            if (baseline == null) return false;
            try
            {
                using (var reader = new BinaryReader(new MemoryStream(patch)))
                {
                    if (reader.ReadInt32() != baseline.Length) return false;
                    int count = reader.ReadInt32();
                    if (count < 0 || count > baseline.Length) return false;
                    var copy = (Vector3[])baseline.Clone();
                    for (int k = 0; k < count; k++)
                    {
                        int i = reader.ReadInt32();
                        var original = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                        var edited = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                        if (i < 0 || i >= baseline.Length || !Finite(original) || !Finite(baseline[i]) ||
                            !Finite(edited) || edited.sqrMagnitude < 1e-12f) return false;
                        if ((baseline[i] - original).sqrMagnitude > Match * Match) return false;
                        copy[i] = edited.normalized;
                    }
                    if (reader.BaseStream.Position != reader.BaseStream.Length) return false;
                    result = copy;
                    return true;
                }
            }
            catch (EndOfStreamException) { return false; }
        }

        // Tangents follow painted normals (Gram-Schmidt), so normal maps still sit correctly.
        internal static Vector4[] FollowNormals(Vector4[] tangents, Vector3[] normals, Vector4[] into)
        {
            if (tangents == null || normals == null || tangents.Length != normals.Length) return tangents;
            if (into == null || into.Length != tangents.Length) into = new Vector4[tangents.Length];
            for (int i = 0; i < tangents.Length; i++)
            {
                Vector3 t = new Vector3(tangents[i].x, tangents[i].y, tangents[i].z), n = normals[i];
                Vector3 o = t - n * Vector3.Dot(n, t);
                if (o.sqrMagnitude < 1e-12f) o = Vector3.Cross(n, Mathf.Abs(n.y) < .9f ? Vector3.up : Vector3.right);
                o.Normalize();
                into[i] = new Vector4(o.x, o.y, o.z, tangents[i].w == 0 ? 1 : tangents[i].w);
            }
            return into;
        }
    }

    // By Claude (0.47.0): neighbours for Smooth. Points at the same place (UV seams) form one
    // group, so they always get the same normal and no hard line appears.
    internal sealed class NormalAdjacency
    {
        internal int[] Group;
        internal int[][] Members, Neighbours;
    }

    // By Claude (0.46.0): the math of the Normals brush (testable outside the game).
    internal static class VertexNormalBrushMath
    {
        internal static int SelectionPixel(Vector2 uv, Vector2 scale, Vector2 offset, bool repeat, int width, int height)
        {
            uv = Vector2.Scale(uv, scale) + offset;
            if (float.IsNaN(uv.x) || float.IsInfinity(uv.x) || float.IsNaN(uv.y) || float.IsInfinity(uv.y)) return -1;
            float u = repeat ? uv.x - Mathf.Floor(uv.x) : Mathf.Clamp01(uv.x);
            float v = repeat ? uv.y - Mathf.Floor(uv.y) : Mathf.Clamp01(uv.y);
            int x = Mathf.Min((int)(u * width), width - 1), y = Mathf.Min((int)(v * height), height - 1);
            return y * width + x;
        }

        // Rest pose -> world for one vertex: the bone matrices (bone.localToWorld x bindpose)
        // blended by the vertex's weights, as Unity's skinning does.
        internal static Matrix4x4 Blend(Matrix4x4[] bones, BoneWeight w)
        {
            var m = new Matrix4x4();
            Add(ref m, bones, w.boneIndex0, w.weight0); Add(ref m, bones, w.boneIndex1, w.weight1);
            Add(ref m, bones, w.boneIndex2, w.weight2); Add(ref m, bones, w.boneIndex3, w.weight3);
            return m;
        }
        private static void Add(ref Matrix4x4 m, Matrix4x4[] bones, int index, float weight)
        {
            if (weight <= 0 || index < 0 || index >= bones.Length) return;
            Matrix4x4 b = bones[index];
            for (int i = 0; i < 16; i++) m[i] += b[i] * weight;
        }

        // A world direction as the resting-pose normal that shows it in this pose
        // (normals transform with the inverse transpose, so back with the transpose).
        // (Plain arithmetic, no Unity engine calls, so it is also checked outside the game.)
        // By Claude (0.49.0): Spherize. The direction straight out of an ellipsoid around 'center'
        // (its surface normal through the point's own shell): the gradient of
        // (x/size.x)^2 + (y/size.y)^2 + (z/size.z)^2 in the given unit axes. Zero at the centre.
        internal static Vector3 Spherize(Vector3 point, Vector3 center, Vector3 axisX, Vector3 axisY, Vector3 axisZ, Vector3 size)
        {
            Vector3 d = point - center;
            float x = Vector3.Dot(d, axisX) / (size.x * size.x), y = Vector3.Dot(d, axisY) / (size.y * size.y), z = Vector3.Dot(d, axisZ) / (size.z * size.z);
            Vector3 g = axisX * x + axisY * y + axisZ * z;
            float length = g.magnitude;
            return length > 1e-12f ? g / length : Vector3.zero;
        }

        // By Claude (0.50.0): the angle (degrees) that turns 'from' to 'to' around 'axis' (positive the
        // way Quaternion.AngleAxis turns), from their parts across the axis.
        internal static float TurnAngle(Vector3 from, Vector3 to, Vector3 axis)
        {
            axis = axis.normalized;
            Vector3 a = from - axis * Vector3.Dot(from, axis), b = to - axis * Vector3.Dot(to, axis);
            if (a.sqrMagnitude < 1e-12f || b.sqrMagnitude < 1e-12f) return 0f;
            return (float)(Math.Atan2(Vector3.Dot(Vector3.Cross(a, b), axis), Vector3.Dot(a, b)) * 180.0 / Math.PI);
        }

        // By Claude (0.50.0): x and y made unit and square to each other, z = x cross y (keeps a turned
        // frame from drifting).
        internal static void Orthonormal(ref Vector3 x, ref Vector3 y, out Vector3 z)
        {
            x = x.normalized;
            y = (y - x * Vector3.Dot(y, x)).normalized;
            z = Vector3.Cross(x, y);
        }

        internal static Vector3 RestFromWorld(Matrix4x4 m, Vector3 world)
        {
            var r = new Vector3(m.m00 * world.x + m.m10 * world.y + m.m20 * world.z,
                m.m01 * world.x + m.m11 * world.y + m.m21 * world.z,
                m.m02 * world.x + m.m12 * world.y + m.m22 * world.z);
            return r.sqrMagnitude < 1e-12f ? world.normalized : r.normalized;
        }
        // The inverse transpose of the 3x3 part is its cofactor matrix over the determinant.
        internal static Vector3 WorldFromRest(Matrix4x4 m, Vector3 rest)
        {
            float c00 = m.m11 * m.m22 - m.m12 * m.m21, c01 = m.m12 * m.m20 - m.m10 * m.m22, c02 = m.m10 * m.m21 - m.m11 * m.m20;
            float c10 = m.m02 * m.m21 - m.m01 * m.m22, c11 = m.m00 * m.m22 - m.m02 * m.m20, c12 = m.m01 * m.m20 - m.m00 * m.m21;
            float c20 = m.m01 * m.m12 - m.m02 * m.m11, c21 = m.m02 * m.m10 - m.m00 * m.m12, c22 = m.m00 * m.m11 - m.m01 * m.m10;
            float det = m.m00 * c00 + m.m01 * c01 + m.m02 * c02;
            var w = new Vector3(c00 * rest.x + c01 * rest.y + c02 * rest.z, c10 * rest.x + c11 * rest.y + c12 * rest.z, c20 * rest.x + c21 * rest.y + c22 * rest.z);
            if (det < 0) w = -w;
            return w.sqrMagnitude < 1e-12f ? rest.normalized : w.normalized;
        }

        // By Claude (0.47.0): groups of points at the same place and the groups next to each one.
        internal static NormalAdjacency BuildAdjacency(Vector3[] positions, int[] triangles)
        {
            if (positions == null || triangles == null) return null;
            var groupOf = new Dictionary<Vector3, int>();
            var group = new int[positions.Length];
            var members = new List<List<int>>();
            for (int v = 0; v < positions.Length; v++)
            {
                int g;
                if (!groupOf.TryGetValue(positions[v], out g)) { g = members.Count; groupOf.Add(positions[v], g); members.Add(new List<int>()); }
                group[v] = g; members[g].Add(v);
            }
            var near = new HashSet<int>[members.Count];
            for (int t = 0; t + 2 < triangles.Length; t += 3)
            {
                int a = triangles[t], b = triangles[t + 1], c = triangles[t + 2];
                if (a < 0 || b < 0 || c < 0 || a >= group.Length || b >= group.Length || c >= group.Length) continue;
                Link(near, group[a], group[b]); Link(near, group[b], group[c]); Link(near, group[c], group[a]);
            }
            var result = new NormalAdjacency { Group = group, Members = new int[members.Count][], Neighbours = new int[members.Count][] };
            for (int g = 0; g < members.Count; g++)
            {
                result.Members[g] = members[g].ToArray();
                result.Neighbours[g] = near[g] == null ? new int[0] : new List<int>(near[g]).ToArray();
            }
            return result;
        }
        private static void Link(HashSet<int>[] near, int a, int b)
        {
            if (a == b) return;
            if (near[a] == null) near[a] = new HashSet<int>(); near[a].Add(b);
            if (near[b] == null) near[b] = new HashSet<int>(); near[b].Add(a);
        }

        // The group's own direction plus its neighbours' (each group counts once).
        internal static Vector3 NeighbourAverage(int group, int[][] members, int[][] neighbours, Vector3[] normals)
        {
            Vector3 sum = GroupDirection(members[group], normals);
            foreach (int g in neighbours[group]) sum += GroupDirection(members[g], normals);
            return sum.sqrMagnitude < 1e-12f ? GroupDirection(members[group], normals) : sum.normalized;
        }
        private static Vector3 GroupDirection(int[] members, Vector3[] normals)
        {
            Vector3 sum = Vector3.zero;
            foreach (int v in members) sum += normals[v];
            return sum.sqrMagnitude < 1e-12f ? normals[members[0]] : sum.normalized;
        }

        // Brush weight at 'distance' (0 centre .. radius edge); softness above 1 also fades the centre.
        internal static float Falloff(float distance, float radius, float softness)
        {
            if (radius <= 0 || distance >= radius) return 0;
            float inner = radius * (1 - Mathf.Clamp(softness, 0f, 2f));
            if (distance <= inner) return 1;
            float t = (distance - inner) / Mathf.Max(1e-6f, radius - inner);
            if (BrushFalloff.Custom) return BrushFalloff.Weight(t); // By Claude (0.50.277)
            return 1 - t * t * (3 - 2 * t);
        }

        // One stroke turns each vertex at most 'reach' of the way from where it was when the
        // stroke started; going over it again in the same stroke never turns it further.
        internal static Vector3 Turn(Vector3 start, Vector3 target, float reach)
        {
            reach = Mathf.Clamp01(reach);
            Vector3 from = start.normalized, to = target.normalized;
            if (reach >= 1) return to;
            float dot = Mathf.Clamp(Vector3.Dot(from, to), -1f, 1f);
            if (dot > .99999f) return (from + (to - from) * reach).normalized;
            if (dot < -.99999f)
            {
                // Opposite: turn about any axis across them.
                Vector3 axis = Vector3.Cross(from, Mathf.Abs(from.y) < .9f ? Vector3.up : Vector3.right).normalized;
                float half = reach * Mathf.PI;
                return (from * (float)Math.Cos(half) + axis * (float)Math.Sin(half)).normalized;
            }
            float angle = (float)Math.Acos(dot), sin = (float)Math.Sin(angle);
            Vector3 r = from * ((float)Math.Sin((1 - reach) * angle) / sin) + to * ((float)Math.Sin(reach * angle) / sin);
            return r.sqrMagnitude < 1e-12f ? from : r.normalized;
        }
    }
}
