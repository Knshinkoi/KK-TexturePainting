using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private static void BakeFaceStitches(BakeJob job, bool outside, float inset, float length, float gap, float thickness, Func<bool> cancel)
        {
            var partsByPiece = new Dictionary<BakePiece, PatternBorder.MeshPart>();
            var faceParts = new List<PatternBorder.MeshPart>();
            foreach (var texture in job.Textures)
            {
                if (texture.Selection != null) continue;
                foreach (var piece in texture.Pieces)
                {
                    var part = PatternPart(piece);
                    // The face outline has private receiver IDs. The existing per-pixel
                    // visibility hook suppresses that receiver in a transparent cutout.
                    if (piece.Cutout != null) part.MirroredPixelVisible = piece.Cutout.IsVisible;
                    partsByPiece.Add(piece, part);
                    faceParts.Add(part);
                }
            }
            if (faceParts.Count == 0) return;
            var lines = PatternBorder.FaceSelectionLines(faceParts, .0003f, cancel);
            if (lines.Count == 0)
            {
                if (job.Textures.Exists(t => t.Selection != null)) return;
                throw new InvalidOperationException("the selected faces have no edge to follow");
            }
            float maxTexel = 0;
            foreach (var texture in job.Textures)
            {
                if (texture.Selection != null) continue;
                foreach (var piece in texture.Pieces)
                {
                    var part = partsByPiece[piece];
                    float size = PatternBorder.StitchReceiverTexels(part, piece.Faces, outside, piece.Scale,
                        texture.Width, texture.Height, cancel);
                    maxTexel = Mathf.Max(maxTexel, size);
                }
            }
            var stitches = PatternBorder.PrepareFaceStitches(lines, inset, length, gap, thickness, maxTexel, cancel);
            foreach (var texture in job.Textures)
            {
                if (texture.Selection != null) continue;
                List<PatternBorder.MeshPart> parts; List<Vector2> scales, offsets; List<bool> repeats;
                PatternParts(texture, partsByPiece, out parts, out scales, out offsets, out repeats);
                byte[] rgba;
                texture.Image = PatternBorder.Bake(stitches, parts, scales, offsets, repeats, texture.Width, texture.Height, 1f, out rgba, cancel);
            }
        }
    }

    internal static partial class PatternBorder
    {
        // World-space displacement for moving one texel along each texture axis.
        // Thread thickness is a pixel setting, even on stretched or non-square UVs.
        internal struct FaceStitchTexel
        {
            internal readonly Vector3 Dx, Dy;
            internal FaceStitchTexel(Vector3 ab, Vector3 ac, Vector2 uvAB, Vector2 uvAC, float area)
            {
                Dx = (ab * uvAC.y - ac * uvAB.y) / area;
                Dy = (ac * uvAB.x - ab * uvAC.x) / area;
            }
            internal float SizeAlong(Vector3 axis)
            {
                float x = Vector3.Dot(Dx, axis), y = Vector3.Dot(Dy, axis);
                return Mathf.Max(.0000001f, Mathf.Sqrt(x*x + y*y));
            }
        }

        internal sealed class FaceStitchStyle
        {
            internal float Inset, Length, Gap, RadiusPixels;

            internal Color Sample(Segment segment, Vector3 point, float distanceSquared, float t, FaceStitchTexel texel)
            {
                float distance = Mathf.Sqrt(distanceSquared);
                Vector3 normal = distance > 1e-8f ? (point - (segment.A + segment.Dir * t)) / distance : segment.Inward;
                float across = (distance - Inset) / texel.SizeAlong(normal);
                float radius = RadiusPixels + .5f;
                if (Mathf.Abs(across) >= radius) return Color.clear;
                float pastEnd = 0;
                if (Gap > 0)
                {
                    float phase = Mathf.Repeat(segment.S0 + t, segment.Period);
                    if (phase > Length)
                        pastEnd = Mathf.Min(phase - Length, segment.Period - phase) / texel.SizeAlong(segment.Dir);
                }
                float coverage = Mathf.Clamp01(radius - Mathf.Sqrt(across * across + pastEnd * pastEnd));
                return new Color(coverage, coverage, coverage, coverage);
            }
        }

        internal static float StitchReceiverTexels(MeshPart part, HashSet<int> selected, bool outside,
            Vector2 scale, int width, int height, Func<bool> cancel)
        {
            Vector2 dimensions = Vector2.Scale(scale, new Vector2(width, height));
            float maxSizeSquared = 0;
            for (int face = 0; face < part.FaceReceivers.Length; face++)
            {
                if ((face & 1023) == 0 && cancel != null && cancel()) throw new OperationCanceledException();
                if (part.FaceReceivers[face] == 0) continue;
                // Face membership also distinguishes the two sides of an edge around a fold.
                if ((selected != null && selected.Contains(face)) == outside) { part.FaceReceivers[face] = 0; continue; }
                int at = 3 * face, a = part.Triangles[at], b = part.Triangles[at + 1], c = part.Triangles[at + 2];
                Vector2 ab = Vector2.Scale(part.UV[b] - part.UV[a], dimensions), ac = Vector2.Scale(part.UV[c] - part.UV[a], dimensions);
                float area = ab.x * ac.y - ab.y * ac.x;
                if (Mathf.Abs(area) < 1e-9f || float.IsNaN(area) || float.IsInfinity(area)) continue;
                var texel = new FaceStitchTexel(part.Positions[b] - part.Positions[a], part.Positions[c] - part.Positions[a], ab, ac, area);
                float sizeSquared = texel.Dx.sqrMagnitude + texel.Dy.sqrMagnitude;
                if (!float.IsInfinity(sizeSquared) && sizeSquared > maxSizeSquared) maxSizeSquared = sizeSquared;
            }
            return Mathf.Sqrt(maxSizeSquared);
        }

        internal static Prepared PrepareFaceStitches(List<BorderLine> lines, float inset, float length,
            float gap, float thickness, float maxTexel, Func<bool> cancel)
        {
            var style = new FaceStitchStyle { Inset = inset, Length = length, Gap = gap, RadiusPixels = thickness * .5f };
            var p = new Prepared {
                Settings = new BorderSettings { Painted = false, Mitre = false, FitLoops = false },
                Stitches = style, Reach = inset + maxTexel * (style.RadiusPixels + .5f)
            };
            IndexLines(p, lines, length + gap, cancel);
            return p;
        }
    }
}
