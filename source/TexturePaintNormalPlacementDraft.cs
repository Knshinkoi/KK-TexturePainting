using System;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        // Only the moving image's footprint needs a new appearance. Bound the number of
        // CPU samples per motion event; keep the existing texture at full detail outside it.
        private const int NormalDraftSide = 192;
        private bool normalDraftVisible;
        private float normalRefineAfter;
        private Rect normalDraftRect, normalDraftUv;
        private Texture2D normalDraftTexture, normalDraftChannel;
        private Material normalDraftCopy;
        private Color32[] normalDraftPixels, normalDraftGray;
        private readonly byte[] normalDraftTexel = new byte[8];
        private int normalDraftInspect;
        private RenderTexture rawNormalDraft;
        private Texture rawNormalBase;
        private int rawNormalChannel, rawNormalBaseWidth, rawNormalBaseHeight;

        private void ReleaseNormalDraft()
        {
            ReleaseRawNormalDraftChannel();
            if (normalDraftTexture) UnityEngine.Object.Destroy(normalDraftTexture);
            if (normalDraftChannel) UnityEngine.Object.Destroy(normalDraftChannel);
            if (normalDraftCopy) UnityEngine.Object.Destroy(normalDraftCopy);
            normalDraftTexture = normalDraftChannel = null; normalDraftCopy = null;
            normalDraftPixels = normalDraftGray = null;
            normalDraftVisible = false; normalRefineAfter = 0; normalDraftInspect = 0;
        }

        private long NormalDraftBytes()
        {
            long bytes = normalDraftPixels == null ? 0 : normalDraftPixels.LongLength * 4;
            long gray = normalDraftGray == null ? 0 : normalDraftGray.LongLength * 4;
            return bytes * (normalDraftTexture ? 3 : 1) + gray * (normalDraftChannel ? 3 : 1) +
                (rawNormalDraft ? (long)rawNormalDraft.width * rawNormalDraft.height * 4 : 0);
        }

        private Texture2D NewNormalDraftTexture(int width, int height, bool channel)
        {
            return new Texture2D(width, height, TextureFormat.RGBA32, false, channel) {
                hideFlags=HideFlags.HideAndDontSave, wrapMode=TextureWrapMode.Clamp, filterMode=FilterMode.Bilinear
            };
        }

        private void RenderNormalDraft(ImagePlacement p, byte[] mask, bool linear)
        {
            int w = document.Width, h = document.Height;
            EnsurePlacementUploadTarget(w, h);
            int tw = Math.Min(w, NormalDraftSide), th = Math.Min(h, NormalDraftSide);
            if (normalDraftTexture && (normalDraftTexture.width != tw || normalDraftTexture.height != th))
                ReleaseNormalDraft();
            if (normalDraftPixels == null)
            {
                EnsureWorkspaceGrowth((long)tw * th * 12);
                normalDraftPixels = new Color32[tw * th];
                normalDraftTexture = NewNormalDraftTexture(tw, th, false);
            }
            int x0, y0, x1, y1;
            p.DestinationBounds(w, h, out x0, out y0, out x1, out y1);
            int width = x1 - x0, height = y1 - y0;
            int cols = Math.Min(tw, width), rows = Math.Min(th, height);
            normalDraftRect = new Rect(x0 / (float)w, y0 / (float)h, width / (float)w, height / (float)h);
            normalDraftUv = new Rect(0, 0, cols / (float)tw, rows / (float)th);
            if (cols > 0 && rows > 0)
            {
                float angle = p.Angle * Mathf.Deg2Rad, cos = Mathf.Cos(angle), sin = Mathf.Sin(angle);
                float invX = 1f / p.ScaleX, invY = 1f / p.ScaleY;
                byte[] background = document.Composite;
                for (int row = 0; row < rows; row++)
                {
                    int y = y0 + (int)((row + .5f) * height / rows);
                    for (int col = 0; col < cols; col++)
                    {
                        int x = x0 + (int)((col + .5f) * width / cols), pixel = y * w + x, at = pixel * 4;
                        var color = new Color32(background[at], background[at+1], background[at+2], background[at+3]);
                        if (mask == null || mask[pixel] != 0)
                        {
                            Vector2 uv = p.ImageCoordinate(x + .5f - p.Center.x, y + .5f - p.Center.y, cos, sin, invX, invY);
                            float red, green, blue, alpha;
                            if (p.Sample(uv.x, uv.y, out red, out green, out blue, out alpha))
                            {
                                byte coverage = (byte)Mathf.Clamp(Mathf.RoundToInt(alpha * 255), 0, 255);
                                if (mask != null) coverage = (byte)((coverage * mask[pixel] + 127) / 255);
                                NormalLayerImage.Store(normalDraftTexel, 0, red, green, coverage, cos, sin, p.FlipX, p.FlipY, linear);
                                color.g = (byte)((normalDraftTexel[1] * coverage + color.g * (255 - coverage) + 127) / 255);
                                color.a = (byte)((normalDraftTexel[3] * coverage + color.a * (255 - coverage) + 127) / 255);
                            }
                        }
                        normalDraftPixels[row * tw + col] = color;
                    }
                    if (cols < tw) normalDraftPixels[row * tw + cols] = normalDraftPixels[row * tw + cols - 1];
                }
                if (rows < th) Array.Copy(normalDraftPixels, (rows - 1) * tw, normalDraftPixels, rows * tw, tw);
                normalDraftTexture.SetPixels32(normalDraftPixels);
                normalDraftTexture.Apply(false, false);
            }

            RenderTexture prior = RenderTexture.active;
            bool priorSrgb = GL.sRGBWrite;
            try
            {
                GL.sRGBWrite = linear;
                Graphics.Blit(PlacementBase(), placementRt);
                if (cols > 0 && rows > 0)
                    CopyNormalDraftFootprint(normalDraftTexture, placementRt, linear);
            }
            finally { GL.sRGBWrite = priorSrgb; RenderTexture.active = prior; }
            if (!normalDraftVisible) lastInspect = -1;
            normalDraftVisible = true; normalDraftInspect = 0; rawNormalChannel = 0;
            placementStatus = "Positioning normal layer…";
            placementOverlayDirty = true; nextReferenceRefresh = 0;
            if (previewEnabled) ApplyPreview();
        }

        private Material NormalCopyMaterial()
        {
            if (!normalDraftCopy)
            {
                var shader = Shader.Find("Hidden/BlitCopy");
                if (!shader) throw new InvalidOperationException("The normal placement preview shader is unavailable.");
                normalDraftCopy = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            }
            return normalDraftCopy;
        }

        private void CopyNormalDraftFootprint(Texture image, RenderTexture destination, bool linear)
        {
            RenderTexture.active = destination;
            GL.sRGBWrite = linear;
            NormalCopyMaterial().mainTexture = image;
            GL.PushMatrix();
            try
            {
                GL.LoadOrtho();
                if (!normalDraftCopy.SetPass(0)) throw new InvalidOperationException("The normal placement preview could not be drawn.");
                Rect rect = normalDraftRect, uv = normalDraftUv;
                GL.Begin(GL.QUADS);
                try
                {
                    GL.Color(Color.white);
                    GL.TexCoord2(0, 0); GL.Vertex3(rect.xMin, rect.yMin, 0);
                    GL.TexCoord2(uv.xMax, 0); GL.Vertex3(rect.xMax, rect.yMin, 0);
                    GL.TexCoord2(uv.xMax, uv.yMax); GL.Vertex3(rect.xMax, rect.yMax, 0);
                    GL.TexCoord2(0, uv.yMax); GL.Vertex3(rect.xMin, rect.yMax, 0);
                }
                finally { GL.End(); }
            }
            finally { GL.PopMatrix(); }
        }

        private void PrepareNormalDraftChannel(int channel)
        {
            if (!normalDraftChannel)
            {
                EnsureWorkspaceGrowth(normalDraftPixels.LongLength * 12);
                normalDraftChannel = NewNormalDraftTexture(normalDraftTexture.width, normalDraftTexture.height, true);
                normalDraftGray = new Color32[normalDraftPixels.Length];
            }
            if (normalDraftInspect != channel)
            {
                for (int i = 0; i < normalDraftPixels.Length; i++)
                {
                    Color32 color = normalDraftPixels[i];
                    byte v = channel == 1 ? color.r : channel == 2 ? color.g : channel == 3 ? color.b : color.a;
                    normalDraftGray[i] = new Color32(v, v, v, 255);
                }
                normalDraftChannel.SetPixels32(normalDraftGray);
                normalDraftChannel.Apply(false, false);
                normalDraftInspect = channel;
            }
        }

        private void DrawNormalDraftChannel(Rect image, int channel, bool alphaBlend)
        {
            if (normalDraftRect.width <= 0 || normalDraftRect.height <= 0) return;
            PrepareNormalDraftChannel(channel);
            var region = new Rect(image.x + image.width * normalDraftRect.x, image.y + image.height * (1f-normalDraftRect.yMax),
                image.width * normalDraftRect.width, image.height * normalDraftRect.height);
#if KKS
            DrawCanvasImage(region, normalDraftChannel, normalDraftUv, alphaBlend, false);
#else
            GUI.DrawTextureWithTexCoords(region, normalDraftChannel, normalDraftUv, alphaBlend);
#endif
        }

        private Texture RawNormalDraftChannel(Texture baseChannel, int channel)
        {
            if (!normalDraftVisible || !baseChannel || normalDraftRect.width <= 0 || normalDraftRect.height <= 0)
                return baseChannel;
            if (rawNormalDraft && rawNormalDraft.IsCreated() && rawNormalBase == baseChannel && rawNormalChannel == channel)
                return rawNormalDraft;
            PrepareNormalDraftChannel(channel);
            if (!rawNormalDraft || !rawNormalDraft.IsCreated() ||
                rawNormalBaseWidth != baseChannel.width || rawNormalBaseHeight != baseChannel.height)
            {
                ReleaseRawNormalDraftChannel();
                int w = baseChannel.width, h = baseChannel.height;
                while (!AllowWorkspaceGrowth((long)w * h * 4))
                {
                    if (w == 1 && h == 1) return baseChannel;
                    w = Math.Max(1, w / 2); h = Math.Max(1, h / 2);
                }
                rawNormalDraft = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear) {
                    hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear,
                    name = "Texture Painting - normal draft channel"
                };
                if (!rawNormalDraft.Create())
                {
                    ReleaseRawNormalDraftChannel();
                    return baseChannel;
                }
            }
            rawNormalDraft.wrapMode = placementRt.wrapMode;
            RenderTexture prior = RenderTexture.active;
            bool priorSrgb = GL.sRGBWrite;
            try
            {
                GL.sRGBWrite = false;
                Graphics.Blit(baseChannel, rawNormalDraft);
                CopyNormalDraftFootprint(normalDraftChannel, rawNormalDraft, false);
            }
            finally { GL.sRGBWrite = priorSrgb; RenderTexture.active = prior; }
            rawNormalBase = baseChannel; rawNormalChannel = channel;
            rawNormalBaseWidth = baseChannel.width; rawNormalBaseHeight = baseChannel.height;
            return rawNormalDraft;
        }

        private void ReleaseRawNormalDraftChannel()
        {
            if (rawNormalDraft) { rawNormalDraft.Release(); UnityEngine.Object.Destroy(rawNormalDraft); }
            rawNormalDraft = null; rawNormalBase = null; rawNormalChannel = 0;
        }
    }
}
