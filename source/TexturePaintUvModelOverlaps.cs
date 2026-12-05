using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private TexturePaintUvOverlaps.Result uvModelOverlapResult;
        private readonly List<UvIslandTint> uvModelOverlapTints = new List<UvIslandTint>();

        private struct UvTintSample
        {
            private readonly int a, b, c;
            private readonly Vector2 weights;

            internal UvTintSample(TexturePaintUvOverlaps.Face face, Vector2 weights, int offset)
            {
                a = face.A - offset;
                b = face.B - offset;
                c = face.C - offset;
                this.weights = weights;
            }

            internal Vector3 Position(Vector3[] pose)
            {
                return pose[a] + (pose[b] - pose[a]) * weights.x + (pose[c] - pose[a]) * weights.y;
            }

            internal Vector2 MaskUv(Vector2[] uv)
            {
                return uv[a] + (uv[b] - uv[a]) * weights.x + (uv[c] - uv[a]) * weights.y;
            }
        }

        private sealed partial class UvTintChunk
        {
            private readonly UvTintSample[] samples;

            internal UvTintChunk(TexturePaintUvOverlaps.Result result, List<int> patches, int start, int count,
                int offset, int slotIndex, Vector3[] pose)
            {
                Slot = slotIndex;
                samples = new UvTintSample[count * 3];
                indices = new int[samples.Length];
                vertices = new Vector3[samples.Length];
                for (int p = 0; p < count; ++p)
                {
                    var patch = result.Triangles[patches[start + p]];
                    Vector2 a = patch.A.OtherWeights, b = patch.B.OtherWeights, c = patch.C.OtherWeights;
                    int i = p * 3;
                    samples[i] = new UvTintSample(patch.OtherFace, a, offset);
                    samples[i + 1] = new UvTintSample(patch.OtherFace, b, offset);
                    samples[i + 2] = new UvTintSample(patch.OtherFace, c, offset);
                    // A mirrored UV shell can reverse the triangle winding in texture
                    // space. Preserve the physical face's winding for shader culling.
                    Vector2 ab = b - a, ac = c - a;
                    bool forward = ab.x * ac.y - ab.y * ac.x >= 0f;
                    indices[i] = i;
                    indices[i + 1] = forward ? i + 1 : i + 2;
                    indices[i + 2] = forward ? i + 2 : i + 1;
                }
                InitializeMesh(pose);
            }
        }

        private UvEditPart UvTintPart(int vertex)
        {
            foreach (var part in uvParts)
                if (vertex >= part.Offset && vertex < part.Offset + part.Count) return part;
            return null;
        }

        private void BuildUvOverlapTints(TexturePaintUvOverlaps.Result result)
        {
            if (result.Triangles.Count == 0) return;
            var owners = new UvEditPart[uvIslands.Faces.Length];
            var slotByFace = new int[uvIslands.Faces.Length][];
            foreach (int island in result.OtherIslands)
            {
                var part = UvTintPart(uvIslands.Faces[island][0]);
                owners[island] = part;
                if (part != null && part.Slots.Count > 1)
                    slotByFace[island] = new int[uvIslands.Faces[island].Length / 3];
            }
            // Island faces retain the input triangle order across the included
            // slots. This also distinguishes duplicate triangles drawn in two slots.
            var seen = new int[owners.Length];
            foreach (var part in uvParts)
            {
                if (part.Slots.Count < 2 || Array.IndexOf(owners, part) < 0) continue;
                foreach (int slotIndex in part.Slots)
                {
                    int[] triangles = part.Mesh.GetTriangles(PaintingMeshIdentity.SubmeshForMaterial(part.Mesh, slotIndex));
                    for (int i = 0; i < triangles.Length; i += 3)
                    {
                        int island = uvIslands.IslandOf[part.Offset + triangles[i]];
                        if (slotByFace[island] != null) slotByFace[island][seen[island]++] = slotIndex;
                    }
                }
            }

            var groups = new Dictionary<UvEditPart, Dictionary<int, List<int>>>();
            for (int i = 0; i < result.Triangles.Count; ++i)
            {
                var patch = result.Triangles[i];
                int island = patch.OtherIsland;
                var part = owners[island];
                if (part == null) continue;
                int slotIndex = part.Slots.Count == 1 ? part.Slots[0] : slotByFace[island][patch.OtherFace.Index];
                Dictionary<int, List<int>> slots;
                if (!groups.TryGetValue(part, out slots)) groups.Add(part, slots = new Dictionary<int, List<int>>());
                List<int> patches;
                if (!slots.TryGetValue(slotIndex, out patches)) slots.Add(slotIndex, patches = new List<int>());
                patches.Add(i);
            }
            foreach (var group in groups)
            {
                var tint = new UvIslandTint { Part = group.Key };
                uvModelOverlapTints.Add(tint);
                Vector3[] pose = UvModelWorldPositions(tint.Part, out tint.LastPose);
                foreach (var slot in group.Value)
                {
                    // Three vertices per clipped triangle. Stay below the Unity
                    // player's 16-bit vertex limit in each temporary draw mesh.
                    const int trianglesPerChunk = 20000;
                    for (int start = 0; start < slot.Value.Count; start += trianglesPerChunk)
                        tint.Chunks.Add(new UvTintChunk(result, slot.Value, start,
                            Math.Min(trianglesPerChunk, slot.Value.Count - start), tint.Part.Offset, slot.Key, pose));
                }
            }
        }

        private void DrawUvOverlapTints(Camera camera, Matrix4x4 offset)
        {
            var result = uvShowOverlaps ? CurrentUvOverlaps() : null;
            try
            {
                if (result != uvModelOverlapResult)
                {
                    ClearUvOverlapTints();
                    if (result == null) return;
                    BuildUvOverlapTints(result);
                    uvModelOverlapResult = result;
                }
                Color ink = UvOverlapColor;
                ink.a = .65f;
                foreach (var tint in uvModelOverlapTints) DrawUvTint(camera, tint, -1, ink, offset);
            }
            catch (Exception ex)
            {
                ClearUvOverlapTints();
                uvModelOverlapResult = result;
                Message("UV overlap highlight: " + ex.Message);
            }
        }

        private void ClearUvOverlapTints()
        {
            foreach (var tint in uvModelOverlapTints)
                foreach (var chunk in tint.Chunks) UnityEngine.Object.Destroy(chunk.Mesh);
            uvModelOverlapTints.Clear();
            uvModelOverlapResult = null;
        }
    }
}
