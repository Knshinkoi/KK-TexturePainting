using System;
using System.Collections.Generic;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        // A separate setting per effect. Tapered ink shares the Dirt lines controls.
        private int ignoreVisibleBakeEdges;

        private static bool UsesVisibleBakeEdges(int effect)
        {
            return effect == BakeOmbre || effect == BakeWet || effect == BakeHem ||
                effect == BakeEdges || effect == BakeCavity;
        }

        private bool FollowVisibleBakeEdges(int effect)
        {
            return UsesVisibleBakeEdges(effect) && (ignoreVisibleBakeEdges & (1 << effect)) == 0;
        }

        private void DrawVisibleBakeEdges(int effect)
        {
            if (!UsesVisibleBakeEdges(effect)) return;
            bool positional = effect == BakeOmbre || effect == BakeWet;
            bool follow = GUILayout.Toggle(FollowVisibleBakeEdges(effect), new GUIContent("Follow visible edges",
                positional ? "Measure the gradient from the fabric that shows on the model. Main texture transparency and Alpha mask cutouts can move its start and end. Turn off to measure from the whole mesh." :
                "Also use the edges of holes and hems cut out by the Main texture's transparency or the Alpha mask. The width is measured on the visible fabric."));
            if (follow) ignoreVisibleBakeEdges &= ~(1 << effect);
            else ignoreVisibleBakeEdges |= 1 << effect;
        }

        private sealed class BakeVisibilityCapture
        {
            internal readonly Dictionary<long, CutoutImage> Images = new Dictionary<long, CutoutImage>();
            internal readonly Dictionary<long, CutoutBinding> Bindings = new Dictionary<long, CutoutBinding>();
            internal long Bytes;
        }

        private BakeVisibleEdges.Surface CaptureBakeVisibility(BakePiece piece, BakeVisibilityCapture capture)
        {
            var renderer = piece.Renderer;
            var mesh = ClothingUvController.MeshForRenderer(renderer);
            if (!mesh) return null;
            var materials = renderer.sharedMaterials;
            if (piece.Slot < 0 || piece.Slot >= materials.Length) return null;
            var material = materials[piece.Slot];
            if (!material) return null;
            float threshold = MainAlphaThreshold(material);
            var main = threshold > 0f
                ? ReadBakeCutout(capture, renderer, piece.Slot, mesh, material, "_MainTex", CutoutChannels.Alpha, threshold) : null;
            var alpha = AssignedPaintTexture(material, CutoutMaskProperty);
            CutoutChannels channels;
            var mask = alpha && TryMaskCutoutRule(material, alpha.filterMode == FilterMode.Point, out channels, out threshold)
                ? ReadBakeCutout(capture, renderer, piece.Slot, mesh, material, CutoutMaskProperty, channels, threshold) : null;
            if (main == null && mask == null) return null;
            return new BakeVisibleEdges.Surface { Positions = piece.Positions, Triangles = piece.Triangles, Main = main, Mask = mask };
        }

        private PaintCutout ReadBakeCutout(BakeVisibilityCapture capture, Renderer renderer, int slot, Mesh mesh,
            Material material, string property, CutoutChannels channels, float threshold)
        {
            var image = AssignedPaintTexture(material, property);
            if (!UsableCutoutImage(image)) return null;
            long key = ((long)image.GetInstanceID() << 32) | (uint)channels;
            CutoutImage pixels;
            if (!capture.Images.TryGetValue(key, out pixels))
            {
                // Snapshot the material currently on the model, including its
                // live paint preview. A render texture can change in place.
                EnsureWorkspaceGrowth(capture.Bytes + 12L * image.width * image.height);
                try { pixels = ReadCutoutImage(image, channels); }
                catch (UnityException) { pixels = new CutoutImage(); }
                catch (ArgumentException) { pixels = new CutoutImage(); }
                capture.Images.Add(key, pixels);
                if (pixels.Coverage != null) capture.Bytes += pixels.Coverage.LongLength;
            }
            if (pixels.Coverage == null && threshold > 1f)
                pixels = new CutoutImage { Width = 1, Height = 1, Coverage = new byte[] { 255 } };
            if (pixels.Coverage == null || pixels.Minimum / 255f >= threshold) return null;
            return BindCutout(capture.Bindings, renderer, slot, mesh, material, property, null, image, pixels, threshold);
        }

        private static void ApplyVisibleBakeRange(BakeJob job, BakeFrame frame, Func<bool> cancel)
        {
            var range = new BakeVisibleEdges.Range();
            foreach (var texture in job.Textures)
                foreach (var piece in texture.Pieces)
                {
                    if (piece.VisibleEdges != null)
                        range.Include(BakeVisibleEdges.Measure(piece.VisibleEdges, frame.Axis, frame.Up, cancel));
                    else
                        foreach (var point in piece.Positions) range.Add(point, frame.Axis, frame.Up);
                }
            if (!range.Any) throw new InvalidOperationException("none of the selected fabrics is visible through its textures");
            frame.AxisMin = range.Minimum; frame.AxisMax = range.Maximum; frame.Lowest = range.Lowest;
        }

        private static float[] RasterizeVisibleBakePiece(BakePiece piece, BakeFrame frame, int effect, float edgeWidth,
            int width, int height, byte[] visibility, Func<bool> cancel, Action<float> progress)
        {
            AmbientOcclusionBake.TexelSample sample = null;
            float[] vertex = null;
            var receiver = piece.VisibleEdges;
            if (effect == BakeOmbre || effect == BakeWet)
            {
                sample = delegate(int face, int a, int b, int c, Vector3 bary)
                {
                    var point = piece.Positions[a] * bary.x + piece.Positions[b] * bary.y + piece.Positions[c] * bary.z;
                    return effect == BakeOmbre
                        ? BakeMore.OmbreValue(Vector3.Dot(point, frame.Axis), frame.AxisMin, frame.AxisMax, frame.OmbreStart, frame.OmbreEnd, frame.OmbreFlip)
                        : BakeMore.WetValue(Vector3.Dot(point, frame.Up), frame.Lowest, frame.WetHeight, frame.WetEdge, frame.WetHem, frame.WetHemExtra); // By Claude (0.50.247): + hem band
                };
            }
            else
            {
                if (effect == BakeCavity && frame.TaperedInk)
                    sample = BakeInkLines.Sampler(piece.Positions, piece.Triangles, receiver == null ? piece.Cutout : null,
                        frame.InkThreshold, frame.DirtWidth * .5f, frame.InkTaper, cancel, piece.TopologyFaces, piece.SharedTopologyFaces);
                else
                    vertex = effect == BakeEdges
                        ? BakeEffects.VertexConvexity(piece.Positions, piece.Normals, piece.Triangles, piece.Faces, piece.Cutout, edgeWidth, cancel, progress)
                        : MoreBakeValues(effect, piece, frame, null, cancel, progress);
                if (receiver != null)
                {
                    receiver.Faces = piece.TopologyFaces;
                    float reach = effect == BakeHem ? frame.HemWidth : effect == BakeEdges ? edgeWidth : frame.DirtWidth * (frame.TaperedInk ? .5f : 1f);
                    var contour = BakeVisibleEdges.Band(receiver, reach, cancel);
                    var geometric = sample;
                    sample = delegate(int face, int a, int b, int c, Vector3 bary)
                    {
                        float value = geometric == null ? vertex[a] * bary.x + vertex[b] * bary.y + vertex[c] * bary.z : geometric(face, a, b, c, bary);
                        return Math.Max(value, contour(face, a, b, c, bary));
                    };
                }
            }
            return AmbientOcclusionBake.RasterizeVisibleSamples(piece.UV, piece.Triangles, piece.Faces, vertex, width, height,
                piece.Scale, piece.Offset, piece.Repeat, sample, cancel, receiver, visibility);
        }
    }
}
