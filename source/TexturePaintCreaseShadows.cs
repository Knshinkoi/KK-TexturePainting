using System;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private struct CreaseTriangle
        {
            internal Vector3 GradientB, GradientC;
            internal float Area, Step, Facing;
        }

        private static float[] RasterizeCreaseShadows(BakePiece piece, BakeFrame frame, int width, int height,
            byte[] visibility, Func<bool> cancel)
        {
            int[] indices = piece.Triangles;
            var triangles = new CreaseTriangle[indices.Length / 3];
            for (int face = 0; face < triangles.Length; face++)
            {
                if ((face & 1023) == 0 && cancel != null && cancel()) throw new OperationCanceledException();
                if (piece.TopologyFaces != null && !piece.TopologyFaces.Contains(face) &&
                    piece.Faces != null && !piece.Faces.Contains(face)) continue;
                int at = face * 3;
                Vector3 p = piece.Positions[indices[at]];
                Vector3 ab = piece.Positions[indices[at + 1]] - p, ac = piece.Positions[indices[at + 2]] - p;
                Vector3 cross = Vector3.Cross(ab, ac);
                float areaSquared = cross.sqrMagnitude;
                if (areaSquared < 1e-24f) continue;
                float longest = Mathf.Sqrt(Mathf.Max(ab.sqrMagnitude, Mathf.Max(ac.sqrMagnitude, (ac - ab).sqrMagnitude)));
                // Negative object scales reverse the winding in world space.
                // Use shading normals only to identify the outside of the mesh.
                bool inverted = piece.Normals != null && Vector3.Dot(cross, piece.Normals[indices[at]] +
                    piece.Normals[indices[at + 1]] + piece.Normals[indices[at + 2]]) < 0f;
                triangles[face] = new CreaseTriangle {
                    GradientB = Vector3.Cross(ac, cross) / areaSquared,
                    GradientC = Vector3.Cross(cross, ab) / areaSquared,
                    Area = Mathf.Sqrt(areaSquared), Step = Mathf.Min(.5f, frame.CreaseRadius * .5f / longest),
                    Facing = inverted ? -1f : 1f
                };
            }
            float[] shape = frame.CreaseMesh ? MeshCreaseBend(piece, triangles, frame.CreaseRadius, cancel) : null;
            var maps = piece.FormMaps == null ? null : piece.FormMaps.CreaseSampler(triangles, frame.CreaseRadius, frame.CreaseFilterRadius, cancel);
            AmbientOcclusionBake.TexelSample shadow = delegate(int face, int a, int b, int c, Vector3 weights)
            {
                float bend = shape == null ? 0f : shape[a] * weights.x + shape[b] * weights.y + shape[c] * weights.z;
                if (maps != null) bend += maps(face, a, b, c, weights);
                // A short transition gives the painted shadow a crisp edge.
                return Mathf.Clamp01((bend - frame.CreaseCutoff) / .025f);
            };
            return AmbientOcclusionBake.RasterizeVisibleSamples(piece.UV, indices, piece.Faces, null, width, height,
                piece.Scale, piece.Offset, piece.Repeat, shadow, cancel, piece.VisibleEdges, visibility);
        }

        private static float[] MeshCreaseBend(BakePiece piece, CreaseTriangle[] triangles, float radius, Func<bool> cancel)
        {
            int[] group; bool[] used; Vector3[] normals;
            BakeSurfaceSides.WeldNormals(piece.Positions, null, piece.Triangles, piece.TopologyFaces, out group, out used, out normals);
            var bend = new float[group.Length];
            var area = new float[group.Length];
            for (int face = 0; face < triangles.Length; face++)
            {
                if ((face & 1023) == 0 && cancel != null && cancel()) throw new OperationCanceledException();
                if (piece.TopologyFaces != null && !piece.TopologyFaces.Contains(face)) continue;
                CreaseTriangle tri = triangles[face];
                int at = face * 3, a = group[piece.Triangles[at]], b = group[piece.Triangles[at + 1]], c = group[piece.Triangles[at + 2]];
                // Converging outward normals indicate a hollow. Measure their signed
                // divergence in world units so UV stretching does not affect the threshold.
                float contribution = -radius * tri.Facing * tri.Area * (Vector3.Dot(normals[b] - normals[a], tri.GradientB) +
                    Vector3.Dot(normals[c] - normals[a], tri.GradientC));
                bend[a] += contribution; bend[b] += contribution; bend[c] += contribution;
                area[a] += tri.Area; area[b] += tri.Area; area[c] += tri.Area;
            }
            var result = new float[group.Length];
            for (int i = 0; i < result.Length; i++)
                if (area[group[i]] > 0) result[i] = bend[group[i]] / area[group[i]];
            return result;
        }
    }
}
