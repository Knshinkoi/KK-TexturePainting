using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class GarmentGuideCopy
        {
            internal Texture2D Texture;
            internal long Revision;
            internal int Frame;
        }

        private bool guideOnGarment;
        private readonly Dictionary<TexturePaintDocument, GarmentGuideCopy> garmentGuideCopies = new Dictionary<TexturePaintDocument, GarmentGuideCopy>();
        private readonly List<TexturePaintDocument> garmentGuideStaleCopies = new List<TexturePaintDocument>();
        private byte[] garmentGuidePixels;
        private Material garmentGuideDraw;

        private static readonly GUIContent GarmentGuideContent = new GUIContent("Show guide on 3D",
            "Show the guide on each checked material using the selected placement. Painting and the eyedropper still use the texture you are editing.");

        private void DrawGarmentGuideOption()
        {
            guideOnGarment = ExplainedGUILayout.Toggle(guideOnGarment, GarmentGuideContent, GUILayout.ExpandWidth(false));
        }

        private bool GarmentGuideWanted
        {
            get
            {
                return guideOnGarment && guideShown && guideProperty != null && guideStrength > 0f &&
                    enabled && active && previewEnabled && !originalShown && !pickingScreenColor;
            }
        }

        private static long GarmentGuideKey(Renderer renderer, int slot) { return ((long)renderer.GetInstanceID() << 32) | (uint)slot; }

        private void AddGarmentGuide(ref RawTextureSource source, string editedProperty)
        {
            Material material = source.Original;
            if (!GarmentGuideWanted || guideProperty == editedProperty || !material.HasProperty(guideProperty) ||
                UsesHairGlossShaderMapping(material, editedProperty) || UsesHairGlossShaderMapping(material, guideProperty)) return;
            Texture guide = GarmentGuideSourceFor(source.Renderer, source.Slot, material);
            if (!guide) return;
            source.Guide = guide;
            source.GuideScale = material.GetTextureScale(guideProperty);
            source.GuideOffset = material.GetTextureOffset(guideProperty);
            source.GuideOpacity = guideStrength;
        }

        private Texture GarmentGuideSourceFor(Renderer renderer, int pieceSlot, Material original)
        {
            TexturePaintDocument edited = FindGuideDocument(renderer, pieceSlot, guideProperty);
            if (edited == null) return AssignedPaintTexture(original, guideProperty);
            if (guideTexture && ReferenceEquals(guideBuiltFrom, edited) && guideProperty == guideBuiltProperty &&
                edited.GpuRevision == guideBuiltRevision) return guideTexture;
            GarmentGuideCopy copy;
            if (!garmentGuideCopies.TryGetValue(edited, out copy)) garmentGuideCopies.Add(edited, copy = new GarmentGuideCopy { Revision = long.MinValue });
            copy.Frame = Time.frameCount;
            if (!copy.Texture || copy.Revision != edited.GpuRevision)
            {
                int width, height; GuideSize(edited.Width, edited.Height, out width, out height);
                if (!copy.Texture || copy.Texture.width != width || copy.Texture.height != height)
                {
                    if (copy.Texture) UnityEngine.Object.Destroy(copy.Texture);
                    copy.Texture = new Texture2D(width, height, TextureFormat.RGBA32, false, false);
                    copy.Texture.name = "CF garment guide copy"; copy.Texture.hideFlags = HideFlags.HideAndDontSave;
                    copy.Texture.filterMode = FilterMode.Bilinear;
                }
                Texture shown = AssignedPaintTexture(original, guideProperty);
                copy.Texture.wrapMode = !shown || shown.wrapMode == TextureWrapMode.Repeat ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
                copy.Texture.LoadRawTextureData(OpaqueGuidePixels(edited, width, height, ref garmentGuidePixels));
                copy.Texture.Apply(false, false);
                copy.Revision = edited.GpuRevision;
            }
            return copy.Texture;
        }

        private void ExpireGarmentGuideCopies()
        {
            garmentGuideStaleCopies.Clear();
            foreach (var pair in garmentGuideCopies)
                if (pair.Value.Frame != Time.frameCount) garmentGuideStaleCopies.Add(pair.Key);
            foreach (var key in garmentGuideStaleCopies)
            {
                if (garmentGuideCopies[key].Texture) UnityEngine.Object.Destroy(garmentGuideCopies[key].Texture);
                garmentGuideCopies.Remove(key);
            }
            if (garmentGuideCopies.Count == 0) garmentGuidePixels = null;
        }

        private void ReleaseGarmentGuideCopies()
        {
            garmentGuidePixels = null;
            if (garmentGuideCopies.Count == 0) return;
            foreach (var copy in garmentGuideCopies.Values) if (copy.Texture) UnityEngine.Object.Destroy(copy.Texture);
            garmentGuideCopies.Clear();
            garmentGuideStaleCopies.Clear();
        }

        // opaque: ignore the image's own transparency (UI/Default adds 1 to the sampled
        // alpha; the result is limited to 1). colorMask: 14 = color only, 15 = all.
        private void DrawGarmentGuideLayer(Texture source, Rect coords, float alpha, bool opaque, float colorMask)
        {
            if (!source || alpha <= 0f) return;
            garmentGuideDraw.mainTexture = source;
            garmentGuideDraw.SetVector("_TextureSampleAdd", opaque ? new Vector4(0, 0, 0, 1) : Vector4.zero);
            if (garmentGuideDraw.HasProperty("_ColorMask")) garmentGuideDraw.SetFloat("_ColorMask", colorMask);
            GL.PushMatrix();
            try
            {
                GL.LoadOrtho();
                if (!garmentGuideDraw.SetPass(0)) throw new InvalidOperationException("The garment guide could not be drawn.");
                GL.Begin(GL.QUADS);
                try
                {
                    GL.Color(new Color(1f, 1f, 1f, Mathf.Clamp01(alpha)));
                    GL.TexCoord2(coords.xMin, coords.yMin); GL.Vertex3(0, 0, 0);
                    GL.TexCoord2(coords.xMax, coords.yMin); GL.Vertex3(1, 0, 0);
                    GL.TexCoord2(coords.xMax, coords.yMax); GL.Vertex3(1, 1, 0);
                    GL.TexCoord2(coords.xMin, coords.yMax); GL.Vertex3(0, 1, 0);
                }
                finally { GL.End(); }
            }
            finally { GL.PopMatrix(); }
        }

    }
}
