using System;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.282): one map from a texture's transparency and the material's separate alpha mask.
    internal static class PaintCutoutMerge
    {
        private const float Edge = .0001f;

        // Null when the two can't be lined up pixel by pixel. A repeating texture is fine while the mesh stays
        // inside one copy of it, or when the mask repeats in step with it.
        internal static PaintCutout Combine(PaintCutout main, PaintCutout mask, Vector2 mainScale, Vector2 mainOffset, Vector2 maskScale, Vector2 maskOffset)
        {
            if (!(Mathf.Abs(mainScale.x) > 1e-6f) || !(Mathf.Abs(mainScale.y) > 1e-6f) || main.UV.Length == 0 || main.UV.Length != mask.UV.Length) return null;
            Vector2 low = main.UV[0], high = low;
            foreach (var uv in main.UV) { low = Vector2.Min(low, uv); high = Vector2.Max(high, uv); }
            Vector2 tile = Vector2.zero;
            if (main.Repeat) tile = new Vector2(Mathf.Floor(low.x + Edge), Mathf.Floor(low.y + Edge));
            if (low.x < tile.x - Edge || low.y < tile.y - Edge || high.x > tile.x + 1f + Edge || high.y > tile.y + 1f + Edge)
            {
                if (!main.Repeat || !mask.Repeat || !InStep(mainScale.x, mainOffset.x, maskScale.x, maskOffset.x) ||
                    !InStep(mainScale.y, mainOffset.y, maskScale.y, maskOffset.y)) return null;
                tile = Vector2.zero;
            }
            var coverage = new byte[main.Coverage.Length];
            for (int y = 0; y < main.Height; y++)
            {
                float v = ((y + .5f) / main.Height + tile.y - mainOffset.y) / mainScale.y * maskScale.y + maskOffset.y;
                for (int x = 0; x < main.Width; x++)
                {
                    int i = y * main.Width + x;
                    if (main.Coverage[i] == 0) continue;
                    float u = ((x + .5f) / main.Width + tile.x - mainOffset.x) / mainScale.x * maskScale.x + maskOffset.x;
                    if (mask.VisibleAt(u, v)) coverage[i] = main.Coverage[i];
                }
            }
            return new PaintCutout(main.UV, coverage, main.Width, main.Height, main.Repeat, main.PointFilter, main.Threshold);
        }

        private static bool InStep(float scale, float offset, float otherScale, float otherOffset)
        {
            float shift = otherOffset - offset;
            return Mathf.Abs(scale - otherScale) < 1e-5f && Mathf.Abs(shift - Mathf.Round(shift)) < 1e-4f;
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private readonly System.Collections.Generic.Dictionary<long,CutoutBinding> coverAlphaBindings = new System.Collections.Generic.Dictionary<long,CutoutBinding>();

        // Edits shown on other meshes update their preview image in place, so its identity alone does not tell.
        private long CutoutVersion(Renderer renderer, int index, string property, Texture image)
        {
            ReferenceSlot shown; ReferenceImage live;
            return renderer && image && referenceSlots.TryGetValue(ChecklistSlot(renderer, index), out shown) &&
                shown.Properties.TryGetValue(property, out live) && live.Display == image ? live.Revision + 2 : 0;
        }

        // Everything the see-through map of one mesh depends on.
        private long SeeThroughStamp(Renderer renderer, int index, Material material)
        {
            long stamp = material.GetInstanceID();
            unchecked
            {
                foreach (string property in new[] { "_MainTex", CutoutMaskProperty })
                {
                    if (!material.HasProperty(property)) continue;
                    Texture image = material.GetTexture(property);
                    stamp = stamp * 1099511628211L + (image ? image.GetInstanceID() : 0);
                    stamp = stamp * 1099511628211L + CutoutVersion(renderer, index, property, image);
                    stamp = stamp * 1099511628211L + material.GetTextureScale(property).GetHashCode();
                    stamp = stamp * 1099511628211L + material.GetTextureOffset(property).GetHashCode();
                }
                foreach (string property in new[] { "_Cutoff", "_alpha_a", "_alpha_b", "_AlphaOptionCutoff" })
                    if (material.HasProperty(property)) stamp = stamp * 1099511628211L + material.GetFloat(property).GetHashCode();
            }
            return stamp;
        }

        private void NoteSeeThrough(MultiBlocker blocker)
        {
            blocker.Stamp = blocker.Material ? SeeThroughStamp(blocker.Renderer, blocker.Slot, blocker.Material) : 0;
            blocker.NextLook = Time.realtimeSinceStartup + .25f;
        }

        // A mesh in the way keeps its captured pose, but its transparency can be edited or undone meanwhile.
        // Looked at a few times per second and never during a stroke, which keeps the map it started with.
        private void RefreshSeeThrough(MultiBlocker blocker)
        {
            if (blocker.Unreadable || blocker.Tree == null || gesture || Busy || finishStroke || !blocker.Renderer) return;
            float now = Time.realtimeSinceStartup;
            if (now < blocker.NextLook && now > blocker.NextLook - 1f) return;
            blocker.NextLook = now + .25f;
            Material[] materials = blocker.Renderer.sharedMaterials;
            Material current = blocker.Slot < materials.Length ? materials[blocker.Slot] : null;
            if (!current) return;
            long stamp = SeeThroughStamp(blocker.Renderer, blocker.Slot, current);
            if (stamp == blocker.Stamp) return;
            blocker.Material = current; blocker.Stamp = stamp;
            try { blocker.Tree.Cutout = ResolvePaintCutout(blocker.Renderer, blocker.Slot, blocker.Mesh, current, null, true); }
            catch (UnityException) { }
            catch (ArgumentException) { }
        }

        // Why a mesh that looks see-through still stops the brush. Nothing found means it is simply solid there.
        private PaintBlock SeeThroughReason(MultiBlocker front, BrushSurface.Hit hit, string name, string target)
        {
            Material material = front.Material;
            if (front.Unreadable || !material || !material.HasProperty("_MainTex")) return default(PaintBlock);
            Texture image = AssignedPaintTexture(material, "_MainTex");
            float weightB, weightC;
            if (!UsableCutoutImage(image) || !front.Tree.Weights(hit, out weightB, out weightC)) return default(PaintBlock);
            CutoutImage pixels = CutoutPixels(image, CutoutChannels.Alpha, CutoutVersion(front.Renderer, front.Slot, "_MainTex", image));
            if (pixels.Coverage == null) return default(PaintBlock);
            float limit = MainAlphaThreshold(material);
            PaintCutout alpha = BindCutout(coverAlphaBindings, front.Renderer, front.Slot, front.Mesh, material, "_MainTex", null, image, pixels, MainAlphaVisible);
            return alpha == null ? default(PaintBlock) :
                PaintBlock.SeeThroughCover(name, target, alpha.Value(hit.A, hit.B, hit.C, weightB, weightC), limit, material.shader ? material.shader.name : "");
        }

        // Color painted where the mesh's own transparency hides it. Every point under the brush has to be invisible.
        private PaintBlock InvisiblePart(Vector2 pointer, bool multi, MultiPaintTarget part)
        {
            if ((tool != 0 && tool != CloneTool) || DrawingMode || UsingBrushBox || !(multi ? MultiPaintsMainColor : mode == 0 && !mainTransparency)) return default(PaintBlock);
            Material material = multi ? part.Original : SourceMaterial();
            TexturePaintDocument doc = multi ? part.Document : document;
            TexturePaintSurface piece = multi ? part.Surface : surface;
            float threshold = MainAlphaThreshold(material);
            if (threshold <= 0f || doc.PaintingMaskLayer) return default(PaintBlock);
            int limit = Mathf.Min(255, Mathf.CeilToInt(threshold * 255f));
            Vector2 uv = piece.Transform(hover.UV);
            if (CompositeAlpha(doc, new Vector2(uv.x * doc.Width, uv.y * doc.Height)) >= limit) return default(PaintBlock);
            Camera camera = Camera.main;
            if (!camera) return default(PaintBlock);
            SampleBrush(camera, pointer, TouchRadius, multi, multi ? multiViewTargets.Count : 1);
            foreach (var sample in touchGrid)
            {
                if (sample.Part < 0) continue;
                TexturePaintDocument under = multi ? multiViewTargets[sample.Part].Document : document;
                if (under != doc || CompositeAlpha(under, sample.Texel) >= limit) return default(PaintBlock);
            }
            return PaintBlock.InvisiblePart(BlockMeshName(multi ? part.Renderer : target, multi ? part.Slot : slot), multi);
        }
        private static int CompositeAlpha(TexturePaintDocument doc, Vector2 texel)
        {
            int x = Mathf.FloorToInt(texel.x) % doc.Width, y = Mathf.FloorToInt(texel.y) % doc.Height;
            if (x < 0) x += doc.Width;
            if (y < 0) y += doc.Height;
            return doc.Composite[(y * doc.Width + x) * 4 + 3];
        }
    }

    internal sealed partial class TexturePaintDocument
    {
        internal bool PaintingMaskLayer { get { return ActiveIsMask; } }
    }
}
