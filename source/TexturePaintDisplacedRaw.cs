using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        // Use the renderer itself so the shader gets exactly the same skinning, tessellation,
        // height texture (including live GPU strokes), UVs and material cutouts in both draws.
        private sealed class DisplacedRaw
        {
            internal Material ColorPass, CoverPass, Blend;
            internal RenderTexture Solid, Alpha, ScreenAlpha, HairMask, HairRgb;
            internal int Forward;
            internal bool Uts, UsesMask;
            internal void Release()
            {
                if (ColorPass) UnityEngine.Object.Destroy(ColorPass);
                if (CoverPass) UnityEngine.Object.Destroy(CoverPass);
                if (Blend) UnityEngine.Object.Destroy(Blend);
                FreeDisplacedImage(ref Solid);
                FreeDisplacedImage(ref Alpha);
                FreeDisplacedImage(ref ScreenAlpha);
                FreeDisplacedImage(ref HairMask);
                FreeDisplacedImage(ref HairRgb);
            }
        }

        private static readonly string[] UnlitUtsColors = {
            "_BaseColor","_Color","_1st_ShadeColor","_2nd_ShadeColor","_HighColor","_RimLightColor",
            "_Ap_RimLightColor","_MatCapColor","_Color2","_Color3","_SpecularColor","_Addcolor" };
        private static readonly string[] UnlitUtsFloats = {
            "_RimLight","_Add_Antipodean_RimLight","_MatCap","_GI_Intensity","_rimV","_SpecularPower",
            "_SpecularPowerNail","_Is_LightColor_Base","_Is_LightColor_1st_Shade","_Is_LightColor_2nd_Shade",
            "_Is_ViewCoord_Scroll","_Is_ColorShift","_Is_ViewShift","_Base_Speed" };
        private Material displacedSolidWriter, displacedAlphaWriter, displacedRgbWriter;
        private int displacedImageId;
        private bool displacedErrorReported;

        private static bool DisplacementShader(Material m, out bool uts)
        {
            uts = false;
#if KKS // By Claude (2026-12-23): not checked with Sunshine's shaders yet, so the flat raw view stays.
            return false;
#else
            if (!PaintGameTarget.TrueColorPreview || !m || !m.shader || !m.shader.isSupported) return false;
            string name = m.shader.name;
            if (name == "xukmi/SkinPlusTess")
                return m.HasProperty("_EmissionMask") && m.HasProperty("_DisplaceTex");
            uts = name == "KKUTS_Tess" || name == "KKUTSitem_Tess" ||
                name == "KKUTSalpha_Tess" || name == "KKUTShair_Tess";
            return uts && m.HasProperty("_Emissive_Tex") && m.HasProperty("_HeightTex");
#endif
        }

        private static void ConfigureDisplaced(Material m, Material live, bool uts)
        {
            m.CopyPropertiesFromMaterial(live);
            if (uts)
            {
                // In KKUTS, replacing MainTex with Unity's black texture clips the entire draw.
                // Keep its alpha and the material masks, and suppress lighting on this copy only.
                foreach (string p in UnlitUtsColors) if (m.HasProperty(p)) m.SetColor(p, Color.black);
                foreach (string p in UnlitUtsFloats) if (m.HasProperty(p)) m.SetFloat(p, 0f);
                m.DisableKeyword("_EMISSIVE_ANIMATION");
                if (m.HasProperty("_Emissive")) m.SetFloat("_Emissive", 1f);
                m.SetColor("_Emissive_Color", Color.white);
                if (m.shader.name == "KKUTShair_Tess")
                {
                    // This variant ignores the emission map. Neutralize all three shade bands.
                    m.SetColor("_Emissive_Color", Color.black);
                    if (m.HasProperty("_Emissive")) m.SetFloat("_Emissive", 0f);
                    m.SetColor("_BaseColor", Color.white);
                    m.SetColor("_1st_ShadeColor", Color.white);
                    m.SetColor("_2nd_ShadeColor", Color.white);
                    m.SetColor("_Color", Color.white);
                    m.SetColor("_Color2", Color.white);
                    m.SetColor("_Color3", Color.white);
                }
            }
            else
            {
                m.SetFloat("_EmissionIntensity", 1f);
                if (m.HasProperty("_EmissionMaskMode")) m.SetFloat("_EmissionMaskMode", 0f);
                m.SetColor("_EmissionColor", Color.white);
            }
        }

        private static void DisplacedImage(Material m, bool uts, Texture image, Vector2 scale, Vector2 offset)
        {
            string p = uts ? "_Emissive_Tex" : "_EmissionMask";
            if (uts && m.shader.name == "KKUTShair_Tess")
            {
                p = "_MainTex";
                m.SetTexture("_1st_ShadeMap", image); m.SetTexture("_2nd_ShadeMap", image);
                m.SetFloat("_Use_BaseAs1st", 1f); m.SetFloat("_Use_1stAs2nd", 1f);
            }
            m.SetTexture(p, image); m.SetTextureScale(p, scale); m.SetTextureOffset(p, offset);
        }

        private static void FreeDisplacedImage(ref RenderTexture rt)
        {
            if (rt) { rt.Release(); UnityEngine.Object.Destroy(rt); }
            rt = null;
        }

        private static void DisplacedBuffer(ref RenderTexture rt, int w, int h, bool color, int samples)
        {
            if (rt && (rt.width != w || rt.height != h || rt.antiAliasing != samples)) FreeDisplacedImage(ref rt);
            if (!rt)
            {
                var format = !color && SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.R8)
                    ? RenderTextureFormat.R8 : RenderTextureFormat.ARGB32;
                rt = new RenderTexture(w, h, 0, format, color ? RenderTextureReadWrite.sRGB : RenderTextureReadWrite.Linear)
                {
                    hideFlags = HideFlags.HideAndDontSave, antiAliasing = samples,
                    name = "Texture Painting - displaced preview", wrapMode = TextureWrapMode.Clamp
                };
            }
            if (!rt.IsCreated() && !rt.Create()) throw new InvalidOperationException("Insufficient preview memory.");
        }

        // Emission alpha is a lighting control in these shaders. Force it to one so that
        // black and hidden RGB replace the whole surface. Retain the real alpha separately.
        private void PrepareDisplacedImages(DisplacedRaw d, Texture image, bool useAlpha)
        {
            if (!displacedSolidWriter)
            {
                displacedSolidWriter = new Material(rawShader) { hideFlags = HideFlags.HideAndDontSave };
                displacedSolidWriter.EnableKeyword("ETC1_EXTERNAL_ALPHA");
                displacedSolidWriter.SetFloat("_EnableExternalAlpha", 1f);
                displacedSolidWriter.SetTexture("_AlphaTex", Texture2D.whiteTexture);
            }
            DisplacedBuffer(ref d.Solid, image.width, image.height, true, 1);
            d.Solid.wrapMode = image.wrapMode; d.Solid.filterMode = image.filterMode;
            RenderTexture previous = RenderTexture.active;
            bool write = GL.sRGBWrite;
            try
            {
                GL.sRGBWrite = QualitySettings.activeColorSpace == ColorSpace.Linear;
                Graphics.Blit(image, d.Solid, displacedSolidWriter, 0);
                if (!useAlpha) return;
                if (!displacedAlphaWriter)
                {
                    displacedAlphaWriter = UiMaterial("Texture Painting - displaced opacity");
                    displacedAlphaWriter.SetVector("_TextureSampleAdd", new Vector4(1,1,1,0));
                }
                DisplacedBuffer(ref d.Alpha, image.width, image.height, false, 1);
                d.Alpha.wrapMode = image.wrapMode; d.Alpha.filterMode = image.filterMode;
                GL.sRGBWrite = false; RenderTexture.active = d.Alpha;
                GL.Clear(false, true, Color.black);
                Graphics.Blit(image, d.Alpha, displacedAlphaWriter, 0);
            }
            finally { RenderTexture.active = previous; GL.sRGBWrite = write; }
        }

        // Hair cuts individual strands out of the main texture's alpha. Preserve that
        // channel while writing the raw RGB and the picking coordinates separately.
        private void PrepareHairImages(DisplacedRaw d, Material live, RawTextureSource source)
        {
            if (!displacedRgbWriter)
            {
                displacedRgbWriter = UiMaterial("Texture Painting - preserve strand alpha");
                displacedRgbWriter.SetFloat("_ColorMask", 14f);
            }
            Texture original = live.mainTexture;
            if (!original) return;
            RenderTexture previous = RenderTexture.active;
            bool write = GL.sRGBWrite;
            try
            {
                if (d.ColorPass)
                {
                    GL.sRGBWrite = QualitySettings.activeColorSpace == ColorSpace.Linear;
                    DisplacedBuffer(ref d.HairRgb, Math.Max(original.width,source.Image.width),
                        Math.Max(original.height,source.Image.height), true, 1);
                    d.HairRgb.filterMode = source.Image.filterMode;
                    d.HairRgb.wrapMode = original.wrapMode;
                    Graphics.Blit(original, d.HairRgb);
                    Graphics.Blit(d.Solid, d.HairRgb, displacedRgbWriter, 0);
                    DisplacedImage(d.ColorPass, true, d.HairRgb, source.Scale, source.Offset);
                }
                int w = Math.Max(256,original.width), h = Math.Max(256,original.height);
                if (d.HairMask && (d.HairMask.width != w || d.HairMask.height != h)) FreeDisplacedImage(ref d.HairMask);
                if (!d.HairMask) d.HairMask = new RenderTexture(w,h,0,RenderTextureFormat.ARGBHalf,RenderTextureReadWrite.Linear)
                    { hideFlags = HideFlags.HideAndDontSave, wrapMode = original.wrapMode, filterMode = original.filterMode };
                GL.sRGBWrite = false;
                Graphics.Blit(original, d.HairMask);
                var mask = d.CoverPass.mainTexture;
                Graphics.Blit(mask, d.HairMask, displacedRgbWriter, 0);
                DisplacedImage(d.CoverPass, true, d.HairMask, Vector2.one, Vector2.zero);
            }
            finally { RenderTexture.active = previous; GL.sRGBWrite = write; }
        }

        private static int DisplacedSamples(Camera camera)
        {
            if (camera.actualRenderingPath == RenderingPath.DeferredShading) return 1;
            return camera.targetTexture ? camera.targetTexture.antiAliasing :
                camera.allowMSAA ? Mathf.Max(1, QualitySettings.antiAliasing) : 1;
        }

        private static void DrawDisplacedPass(CommandBuffer draws, Renderer renderer, int submesh, Material material, int pass)
        {
            // The clone matches the original depth exactly. The regular sprite bias can
            // otherwise expose pixels on the back of a transparent tessellated mesh.
            draws.SetGlobalDepthBias(0f, 0f);
            draws.DrawRenderer(renderer, material, submesh, pass);
            draws.SetGlobalDepthBias(-2f, -.01f);
        }

        private bool TryDrawDisplaced(Camera camera, RawDrawPiece piece, RawTextureSource source,
            int submesh, float opacity, bool textureAlpha, Texture mask, bool primary)
        {
            bool uts;
            if (source.UvChannel != 0 || source.UseSurfaceUvs || (source.SeparateGuideMask && !primary) ||
                !DisplacementShader(source.Original, out uts)) return false;
            Material live;
            if (source.Slot == 0) live = source.Renderer.sharedMaterial;
            else
            {
                var materials = source.Renderer.sharedMaterials;
                if (source.Slot < 0 || source.Slot >= materials.Length) return false;
                live = materials[source.Slot];
            }
            if (!live || live.shader != source.Original.shader) return false;
            int pass = live.FindPass("FORWARD");
            if (pass < 0) return false;

            DisplacedRaw d = piece.Displaced;
            if (d == null || !d.ColorPass || d.ColorPass.shader != live.shader)
            {
                if (d != null) d.Release();
                piece.Displaced = d = new DisplacedRaw {
                    ColorPass = new Material(live) { hideFlags = HideFlags.HideAndDontSave },
                    CoverPass = new Material(live) { hideFlags = HideFlags.HideAndDontSave },
                    Blend = new Material(rawShader) { hideFlags = HideFlags.HideAndDontSave }
                };
            }
            d.Uts = uts; d.Forward = pass;
            d.UsesMask = textureAlpha || (mask && mask != Texture2D.whiteTexture);
            ConfigureDisplaced(d.ColorPass, live, uts);
            ConfigureDisplaced(d.CoverPass, live, uts);
            PrepareDisplacedImages(d, source.Image, textureAlpha);
            DisplacedImage(d.ColorPass, uts, d.Solid, source.Scale, source.Offset);
            int aa = DisplacedSamples(camera);
            if (d.UsesMask)
            {
                DisplacedBuffer(ref d.ScreenAlpha, camera.pixelWidth, camera.pixelHeight, false, aa);
                DisplacedImage(d.CoverPass, uts, textureAlpha ? (Texture)d.Alpha : mask, source.Scale, source.Offset);
            }
            else
            {
                FreeDisplacedImage(ref d.ScreenAlpha);
                if (primary) PrepareDisplacedCoordinates(d, source, camera);
            }
            if (!textureAlpha) FreeDisplacedImage(ref d.Alpha);
            if (live.shader.name == "KKUTShair_Tess")
            {
                if (!primary && !d.UsesMask) DisplacedImage(d.CoverPass, true, Texture2D.whiteTexture, Vector2.one, Vector2.zero);
                PrepareHairImages(d, live, source);
            }
            var draws = RawCommands(source);
            var own = new RenderTargetIdentifier(BuiltinRenderTextureType.CameraTarget);
            var depth = camera.targetTexture ? new RenderTargetIdentifier(camera.targetTexture) : own;
            if (d.UsesMask)
            {
                draws.SetRenderTarget(new RenderTargetIdentifier(d.ScreenAlpha), depth);
                draws.ClearRenderTarget(false, true, Color.clear);
                DrawDisplacedPass(draws, source.Renderer, submesh, d.CoverPass, pass);
                d.Blend.EnableKeyword("ETC1_EXTERNAL_ALPHA");
                d.Blend.SetTexture("_AlphaTex", d.ScreenAlpha);
                d.Blend.SetFloat("_EnableExternalAlpha", 1f);
            }
            else d.Blend.SetFloat("_EnableExternalAlpha", 0f);

            if (opacity >= 1f && !d.UsesMask)
                DrawDisplacedPass(draws, source.Renderer, submesh, d.ColorPass, pass);
            else
            {
                if (displacedImageId == 0) displacedImageId = Shader.PropertyToID("_TexturePaintingDisplacedColor");
                draws.GetTemporaryRT(displacedImageId, -1, -1, 0, FilterMode.Point, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB, aa);
                draws.SetRenderTarget(new RenderTargetIdentifier(displacedImageId), depth);
                draws.ClearRenderTarget(false, true, Color.clear);
                DrawDisplacedPass(draws, source.Renderer, submesh, d.ColorPass, pass);
                d.Blend.color = new Color(1f, 1f, 1f, opacity);
                draws.Blit(displacedImageId, BuiltinRenderTextureType.CameraTarget, d.Blend, 0);
                draws.ReleaseTemporaryRT(displacedImageId);
            }
            return true;
        }

        private void DrawDisplacedCover(DisplacedRaw d, RawTextureSource source, int submesh, float opacity)
        {
            var m = d.CoverPass;
            // Do not change the already queued mask draw. The same mask is shared by
            // the opacity blend and the after-effects restoration.
            if (!d.UsesMask)
            {
                float value = QualitySettings.activeColorSpace == ColorSpace.Linear ? Mathf.LinearToGammaSpace(opacity) : opacity;
                m.SetColor(d.Uts ? "_Emissive_Color" : "_EmissionColor", new Color(value, 1f, 1f, 1f));
                if (m.shader.name == "KKUTShair_Tess")
                {
                    m.SetColor("_Emissive_Color", Color.black);
                    m.SetColor("_BaseColor", new Color(value,1,1,1));
                    m.SetColor("_1st_ShadeColor", new Color(value,1,1,1));
                    m.SetColor("_2nd_ShadeColor", new Color(value,1,1,1));
                }
            }
            DrawDisplacedPass(RawCommands(source), source.Renderer, submesh, m, d.Forward);
        }

        private void ReleaseDisplacedResources()
        {
            if (displacedSolidWriter) UnityEngine.Object.Destroy(displacedSolidWriter);
            if (displacedAlphaWriter) UnityEngine.Object.Destroy(displacedAlphaWriter);
            if (displacedRgbWriter) UnityEngine.Object.Destroy(displacedRgbWriter);
            displacedRgbWriter = null;
            displacedSolidWriter = displacedAlphaWriter = null;
            ReleaseDisplacedCoordinates();
        }
    }
}
