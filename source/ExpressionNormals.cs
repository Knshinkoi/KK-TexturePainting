using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal static class ExpressionNormals
    {
        private struct Edit
        {
            internal int Vertex;
            internal Quaternion Rotation;
        }

        // For any combination of frame weights, R(n + sum(w*d)) = R(n) + sum(w*R(d)).
        // Keep the authored delta magnitudes, including zero and intermediate frames.
        internal static Vector4[] Apply(Mesh copy, Mesh source, Vector3[] original, Vector3[] edited,
            Vector4[] tangentBuffer, bool rebuildFrames)
        {
            copy.normals = edited;
            Vector4[] tangents = source.tangents;
            bool hasTangents = tangents.Length == edited.Length;
            if (hasTangents)
            {
                if (tangentBuffer == null || tangentBuffer.Length != tangents.Length)
                    tangentBuffer = new Vector4[tangents.Length];
                Array.Copy(tangents, tangentBuffer, tangents.Length);
            }
            List<Edit> changes = rebuildFrames ? new List<Edit>() : null;
            for (int i = 0; i < edited.Length; i++)
            {
                if ((edited[i] - original[i]).sqrMagnitude <= 1e-10f || original[i].sqrMagnitude < 1e-12f) continue;
                Quaternion rotation = Quaternion.FromToRotation(original[i], edited[i]);
                if (changes != null) changes.Add(new Edit { Vertex = i, Rotation = rotation });
                if (hasTangents)
                {
                    Vector4 t = tangents[i];
                    Vector3 direction = rotation * new Vector3(t.x, t.y, t.z);
                    tangentBuffer[i] = new Vector4(direction.x, direction.y, direction.z, t.w);
                }
            }
            if (hasTangents) copy.tangents = tangentBuffer;
            if (changes != null && changes.Count > 0) RebuildFrames(copy, source, changes, original, edited, tangents, tangentBuffer);
            return tangentBuffer;
        }

        // Only called on a fresh, unassigned copy. Source remains the baseline for every stroke.
        private static void RebuildFrames(Mesh copy, Mesh source, List<Edit> changes, Vector3[] original,
            Vector3[] edited, Vector4[] originalTangents, Vector4[] editedTangents)
        {
            var positions = new Vector3[source.vertexCount];
            var normals = new Vector3[positions.Length];
            var tangents = new Vector3[positions.Length];
            LocalSurface[] surfaces = null;
            Vector3[] rest = null;
            bool hasTangents = originalTangents.Length == positions.Length;
            copy.ClearBlendShapes();
            for (int shape = 0; shape < source.blendShapeCount; shape++)
            {
                string name = source.GetBlendShapeName(shape);
                int frames = source.GetBlendShapeFrameCount(shape);
                for (int frame = 0; frame < frames; frame++)
                {
                    Array.Clear(positions, 0, positions.Length);
                    Array.Clear(normals, 0, normals.Length);
                    Array.Clear(tangents, 0, tangents.Length);
                    source.GetBlendShapeFrameVertices(shape, frame, positions, normals, tangents);
                    bool authoredNormals = HasDeltas(normals), authoredTangents = HasDeltas(tangents);
                    bool useSurface = (!authoredNormals || (hasTangents && !authoredTangents)) && HasDeltas(positions);
                    if (useSurface && surfaces == null)
                    {
                        rest = source.vertices;
                        surfaces = LocalSurface.Build(rest, source.triangles, changes);
                    }
                    foreach (Edit edit in changes)
                    {
                        int i = edit.Vertex;
                        normals[i] = edit.Rotation * normals[i];
                        tangents[i] = edit.Rotation * tangents[i];
                        Quaternion motion;
                        if (useSurface && surfaces[i].TryMotion(i, rest, positions, out motion))
                        {
                            // Position-only shapes (including KK's stock head) have no authored
                            // lighting change. Carry only the brush rotation into the posed frame.
                            Quaternion posedEdit = motion * edit.Rotation * Quaternion.Inverse(motion);
                            if (!authoredNormals) normals[i] = posedEdit * original[i] - edited[i];
                            if (hasTangents && !authoredTangents)
                                tangents[i] = posedEdit * (Vector3)originalTangents[i] - (Vector3)editedTangents[i];
                        }
                    }
                    copy.AddBlendShapeFrame(name, source.GetBlendShapeFrameWeight(shape, frame), positions,
                        authoredNormals || HasDeltas(normals) ? normals : null,
                        authoredTangents || HasDeltas(tangents) ? tangents : null);
                }
                if (copy.blendShapeCount != shape + 1 || copy.GetBlendShapeFrameCount(shape) != frames)
                    throw new InvalidOperationException("Unity could not reproduce the expression frames for " + name + ".");
            }
        }

        private static bool HasDeltas(Vector3[] values)
        {
            for (int i = 0; i < values.Length; i++) if (values[i].sqrMagnitude > 0) return true;
            return false;
        }

        // Use the area-weighted surface normal and the same reference edge in both poses.
        // Only collect triangles touching an edited vertex. Flat translations need no correction.
        private sealed class LocalSurface
        {
            private readonly List<int> neighbours = new List<int>(); // successive oriented triangle pairs
            private int edge = -1;
            private Quaternion inverseRest;

            internal static LocalSurface[] Build(Vector3[] rest, int[] triangles, List<Edit> edits)
            {
                var result = new LocalSurface[rest.Length];
                foreach (Edit edit in edits) result[edit.Vertex] = new LocalSurface();
                for (int t = 0; t < triangles.Length; t += 3)
                    for (int j = 0; j < 3; j++)
                    {
                        LocalSurface s = result[triangles[t + j]];
                        if (s == null) continue;
                        s.neighbours.Add(triangles[t + (j + 1) % 3]);
                        s.neighbours.Add(triangles[t + (j + 2) % 3]);
                    }
                foreach (Edit edit in edits)
                {
                    LocalSurface s = result[edit.Vertex];
                    Quaternion orientation;
                    if (s.Frame(edit.Vertex, rest, null, out orientation)) s.inverseRest = Quaternion.Inverse(orientation);
                    else s.edge = -1;
                }
                return result;
            }

            private bool Frame(int i, Vector3[] rest, Vector3[] delta, out Quaternion orientation)
            {
                orientation = Quaternion.identity;
                Vector3 area = Vector3.zero;
                bool moved = false;
                for (int j = 0; j < neighbours.Count; j += 2)
                {
                    int b = neighbours[j], c = neighbours[j + 1];
                    Vector3 ab = rest[b] - rest[i], ac = rest[c] - rest[i];
                    if (delta != null)
                    {
                        Vector3 db = delta[b] - delta[i], dc = delta[c] - delta[i];
                        moved |= db.sqrMagnitude > 1e-20f || dc.sqrMagnitude > 1e-20f;
                        ab += db; ac += dc;
                    }
                    area += Vector3.Cross(ab, ac);
                }
                if ((delta != null && !moved) || area.sqrMagnitude < 1e-28f) return false;
                Vector3 normal = area / Mathf.Sqrt(area.sqrMagnitude);
                if (delta == null)
                {
                    float longest = 0;
                    foreach (int neighbour in neighbours)
                    {
                        Vector3 d = rest[neighbour] - rest[i];
                        float length = Vector3.Cross(normal,d).sqrMagnitude;
                        if (length > longest) { longest = length; edge = neighbour; }
                    }
                }
                if (edge < 0) return false;
                Vector3 reference = rest[edge] - rest[i];
                if (delta != null) reference += delta[edge] - delta[i];
                Vector3 tangent = reference - normal * Vector3.Dot(reference, normal);
                if (tangent.sqrMagnitude < 1e-18f) return false;
                orientation = Quaternion.LookRotation(normal, tangent / Mathf.Sqrt(tangent.sqrMagnitude));
                return true;
            }

            internal bool TryMotion(int i, Vector3[] rest, Vector3[] delta, out Quaternion motion)
            {
                motion = Quaternion.identity;
                if (edge < 0 || !Frame(i, rest, delta, out motion)) return false;
                motion = motion * inverseRest;
                return true;
            }
        }
    }
}
