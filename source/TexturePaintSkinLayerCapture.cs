using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed class SkinCaptureMismatchException : InvalidOperationException
    {
        internal readonly bool CanUseCardSkin;
        internal SkinCaptureMismatchException(string message, bool canUseCardSkin = false) : base(message) { CanUseCardSkin = canUseCardSkin; }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private static readonly FieldInfo skinSourceField = typeof(CustomTextureCreate).GetField("texMain", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo skinMaterialField = typeof(CustomTextureCreate).GetField("matCreate", BindingFlags.Instance | BindingFlags.NonPublic);

        // Render into a private destination. Rebuilding the live skin would overwrite
        // other projects' previews and could change a renderer managed by Material Editor.
        private void CaptureSkinLayerStages(int part, int width, int height, bool hasUnder, bool hasOver,
            out byte[] clean, out byte[] underOnly, out byte[] full, out byte[] overOnly)
        {
            try
            {
                CaptureSkinStages(part, width, height, hasUnder, hasOver, false, true, out clean, out underOnly, out full, out overOnly);
            }
            catch (SkinCaptureMismatchException ex)
            {
                if (!ex.CanUseCardSkin) throw;
                CaptureSkinStages(part, width, height, hasUnder, hasOver, true, true, out clean, out underOnly, out full, out overOnly);
            }
        }

        private void CaptureSkinStages(int part, int width, int height, bool hasUnder, bool hasOver, bool fromCard, bool verifyScene,
            out byte[] clean, out byte[] underOnly, out byte[] full, out byte[] overOnly)
        {
            if (!character || (part != 1 && part != 2)) throw new InvalidOperationException("Choose the character's body or face skin.");
            var generator = part == 1 ? character.customTexCtrlBody : character.customTexCtrlFace;
            var source = generator == null || skinSourceField == null ? null : skinSourceField.GetValue(generator) as Texture;
            var template = generator == null || skinMaterialField == null ? null : skinMaterialField.GetValue(generator) as Material;
            var live = generator == null ? null : generator.GetCreateTexture() as RenderTexture;
            if (skinSourceField == null || (!source && !character.releaseCustomInputTexture) || !template || !live || !live.IsCreated())
                throw new InvalidOperationException("The generated skin texture is not ready. Refresh the character and try again.");
            if (live.width > MaxImportSize || live.height > MaxImportSize)
                throw new InvalidOperationException("The generated skin exceeds the supported texture size.");

            int underType = part == 1 ? SkinOverlayBridge.BodyUnder : SkinOverlayBridge.FaceUnder;
            int overType = part == 1 ? SkinOverlayBridge.BodyOver : SkinOverlayBridge.FaceOver;
            var under = SkinOverlayBridge.Stored(character, underType);
            var over = SkinOverlayBridge.Stored(character, overType);
            var otherUnder = SkinOverlayBridge.OtherSkinTextures(character, underType, under);
            var otherOver = SkinOverlayBridge.OtherSkinTextures(character, overType, over);
            var withUnder = new List<Texture2D>(otherUnder);
            var withOver = new List<Texture2D>(otherOver);
            if (hasUnder && under) withUnder.Insert(0, under);
            if (hasOver && over) withOver.Insert(0, over);

            int stages = (hasUnder ? 2 : 1) * (hasOver ? 2 : 1);
            RenderTexture previous = RenderTexture.active;
            bool write = GL.sRGBWrite;
            RenderTexture output = null, readback = null;
            Texture2D readable = null;
            Material material = null;
            try
            {
                material = new Material(template) { hideFlags = HideFlags.HideAndDontSave };
                source = StudioSkinInputs.RestoreInputs(character, part == 1, material, source, skinSourceField, fromCard);
                if (source.width > MaxImportSize || source.height > MaxImportSize)
                    throw new InvalidOperationException("The generated skin exceeds the supported texture size.");
                EnsureWorkspaceGrowth((long)width * height * 4 * (stages + 1) + (long)live.width * live.height * 8 +
                    (long)source.width * source.height * 4);
                output = new RenderTexture(live.width, live.height, live.depth, live.format,
                    live.sRGB ? RenderTextureReadWrite.sRGB : RenderTextureReadWrite.Linear)
                {
                    hideFlags = HideFlags.HideAndDontSave, useMipMap = live.useMipMap,
                    filterMode = live.filterMode, anisoLevel = live.anisoLevel, wrapMode = live.wrapMode
                };
                if (!output.Create()) throw new InvalidOperationException("Could not allocate a private skin texture.");
                readback = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
                readable = new Texture2D(width, height, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave };
                clean = ReadSkinLayerStage(source, material, output, otherUnder, otherOver, readback, readable);
                underOnly = hasUnder ? ReadSkinLayerStage(source, material, output, withUnder, otherOver, readback, readable) : clean;
                overOnly = hasOver ? ReadSkinLayerStage(source, material, output, otherUnder, withOver, readback, readable) : clean;
                full = hasUnder && hasOver ? ReadSkinLayerStage(source, material, output, withUnder, withOver, readback, readable) :
                    hasOver ? overOnly : underOnly;
                if (verifyScene && (hasUnder || hasOver))
                {
                    bool underVisible = hasUnder && SkinOverlayBridge.StoredShown(character, underType);
                    bool overVisible = hasOver && SkinOverlayBridge.StoredShown(character, overType);
                    var expected = underVisible ? (overVisible ? full : underOnly) : (overVisible ? overOnly : clean);
                    var shown = ReadSkinStagePixels(live, readback, readable);
                    for (int i = 0; i < expected.Length; i++)
                        if (Math.Abs(expected[i] - shown[i]) > 2)
                            throw new SkinCaptureMismatchException(fromCard
                                ? "The Studio skin differs from the card. Use the card’s skin as the base to edit its artwork separately, or keep the Studio base and add hidden layers."
                                : "The generated skin includes a change that could not be separated from its artwork.", KKAPI.Studio.StudioAPI.InsideStudio);
                }
            }
            finally
            {
                RenderTexture.active = previous;
                GL.sRGBWrite = write;
                if (readable) UnityEngine.Object.Destroy(readable);
                if (readback) RenderTexture.ReleaseTemporary(readback);
                if (output) { output.Release(); UnityEngine.Object.Destroy(output); }
                if (material) UnityEngine.Object.Destroy(material);
            }
        }

        // KK draws underlays on source skin, processes that image through its skin
        // shader (including makeup), then draws overlays. Match the size and color
        // space of each native pass before sampling at the painting resolution.
        private static byte[] ReadSkinLayerStage(Texture source, Material material, RenderTexture output,
            List<Texture2D> under, List<Texture2D> over, RenderTexture readback, Texture2D readable)
        {
            RenderTexture underSurface = null;
            try
            {
                GL.sRGBWrite = true;
                Graphics.SetRenderTarget(output);
                GL.Clear(false, true, Color.clear);
                Graphics.SetRenderTarget(null);
                if (under.Count != 0)
                {
                    underSurface = RenderTexture.GetTemporary(source.width, source.height, output.depth, output.format);
                    Graphics.Blit(source, underSurface);
                    SkinOverlayBridge.ApplySkinTextures(underSurface, under);
                }
                Graphics.Blit(underSurface ? (Texture)underSurface : source, output, material, 0);
                SkinOverlayBridge.ApplySkinTextures(output, over);
                return ReadSkinStagePixels(output, readback, readable);
            }
            finally
            {
                if (underSurface) RenderTexture.ReleaseTemporary(underSurface);
            }
        }

        private static byte[] ReadSkinStagePixels(RenderTexture skin, RenderTexture readback, Texture2D readable)
        {
            // Same sRGB encoding as ReadPaintPixels; reuse one CPU surface for every stage.
            GL.sRGBWrite = QualitySettings.activeColorSpace == ColorSpace.Linear;
            Graphics.Blit(skin, readback);
            RenderTexture.active = readback;
            readable.ReadPixels(new Rect(0, 0, readback.width, readback.height), 0, 0, false);
            return readable.GetRawTextureData();
        }
    }
}
