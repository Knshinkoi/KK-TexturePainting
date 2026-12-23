using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using UnityEngine.Rendering;

namespace ClothingFitPreview
{
    // By Claude (0.50.292): runs after the camera's own screen effects and puts the untinted raw texture back.
    internal sealed class RawTextureAfterEffects : MonoBehaviour
    {
        internal RenderTexture Scene, Cover;
        internal Material Blend;

        private void OnRenderImage(RenderTexture source, RenderTexture destination)
        {
            if (Scene && Cover && Blend && source)
            {
                Blend.SetTexture("_AlphaTex", Cover);
                Graphics.Blit(Scene, source, Blend);
            }
            Graphics.Blit(source, destination);
        }
    }

    // By Claude (0.50.292): textures in their real colors (user request).
    // 2D view: the game draws in linear color and its interface doesn't convert back, so color images came out darker.
    // Raw texture on 3D: the camera's screen effects (color correction, bloom...) tinted it. The scene is copied just
    // before them, with the raw texture, guides, selections and things in front, and put back where the raw texture shows.
    internal sealed partial class TexturePaintingPanel
    {
        private RenderTexture trueColorScene, trueColorCover;
        private CommandBuffer trueColorSnapshot;
        private RawTextureAfterEffects trueColorEffect;
        private Material trueColorBlend;
        private readonly List<MonoBehaviour> trueColorScripts = new List<MonoBehaviour>();
        private int trueColorScriptCount;
        private bool trueColorFailed;

        // color: the image holds colors. The one-channel views already hold the numbers to show.
        private static void DrawCanvasImage(Rect area, Texture image, Rect coords, bool blend, bool color)
        {
            bool before = GL.sRGBWrite;
            try
            {
#if !KKS // Sunshine's interface already converts color images. By Claude (2026-12-23)
                if (color && PaintGameTarget.TrueColorPreview && QualitySettings.activeColorSpace == ColorSpace.Linear) GL.sRGBWrite = true;
#endif
                StoredColorPictures.Begin(!color);
                GUI.DrawTextureWithTexCoords(area, image, coords, blend);
            }
            finally { GL.sRGBWrite = before; StoredColorPictures.End(); }
        }

        // After every raw and guide draw, while the depth offset is still set.
        private void DrawTrueColorCover(Camera camera, List<RawTextureSource> sources, float opacity)
        {
            // Maker narrows and offsets the camera while its controls are visible.
            // Image effects work in camera-local pixels. Use the same-sized snapshot
            // for either layout and skip only a viewport with no drawable pixels.
            if (opacity <= 0f || trueColorFailed || !PaintGameTarget.TrueColorPreview ||
                camera.pixelWidth <= 0 || camera.pixelHeight <= 0)
            {
                ReleaseTrueColor();
                return;
            }
            try
            {
                PrepareTrueColor(camera);
                var own = new RenderTargetIdentifier(BuiltinRenderTextureType.CameraTarget);
                // Unity 5.6's CameraTarget depth alias refers to the backbuffer even when a camera has an explicit texture target.
                var depth = camera.targetTexture ? new RenderTargetIdentifier(camera.targetTexture) : own;
                rawOpaque.SetRenderTarget(new RenderTargetIdentifier(trueColorCover), depth);
                rawOpaque.ClearRenderTarget(false, true, Color.clear);
                rawTransparent.SetRenderTarget(new RenderTargetIdentifier(trueColorCover), depth);
                foreach (RawTextureSource source in sources)
                {
                    RawDrawPiece piece;
                    if (!source.Renderer || !rawPieces.TryGetValue(GarmentGuideKey(source.Renderer, source.Slot), out piece) || piece.Pass != rawPass) continue;
                    Mesh mesh = ClothingUvController.MeshForRenderer(source.Renderer);
                    int submesh = mesh ? PaintingMeshIdentity.SubmeshForMaterial(mesh, source.Slot) : -1;
                    if (submesh < 0) continue;
                    if (piece.Displaced != null)
                    {
                        DrawDisplacedCover(piece.Displaced, source, submesh, opacity);
                        continue;
                    }
                    if (!piece.Cover)
                    {
                        piece.Cover = UiMaterial("Texture Painting - raw texture area");
                        piece.Cover.SetFloat("unity_GUIZTestMode", (float)CompareFunction.LessEqual);
                        piece.Cover.SetFloat("_ColorMask", 15f);
                    }
                    // With transparency: only as much as the texture covers the shaded model.
                    bool textureAlpha = inspect == 5;
                    piece.Cover.mainTexture = textureAlpha ? source.Image : Texture2D.whiteTexture;
                    piece.Cover.SetVector("_TextureSampleAdd", textureAlpha ? new Vector4(1, 1, 1, 0) : Vector4.zero);
                    piece.Cover.color = new Color(1f, 1f, 1f, opacity);
                    DrawRawSurface(RawCommands(source), piece, source, mesh, submesh, piece.Cover);
                }
                rawOpaque.SetRenderTarget(own);
                rawTransparent.SetRenderTarget(own);
            }
            catch (Exception ex)
            {
                // The raw texture itself still works; only its tint stays.
                trueColorFailed = true;
                ReleaseTrueColor();
                Message("The raw texture on 3D keeps the game's screen effects: " + ex.Message);
            }
        }

        private void PrepareTrueColor(Camera camera)
        {
            int width = camera.pixelWidth, height = camera.pixelHeight;
            int smooth = camera.targetTexture ? camera.targetTexture.antiAliasing : camera.allowMSAA ? Mathf.Max(1, QualitySettings.antiAliasing) : 1;
            if (camera.actualRenderingPath == RenderingPath.DeferredShading) smooth = 1;
            var coverFormat = displacedSurface != null ? RenderTextureFormat.ARGBHalf :
                SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.R8) ? RenderTextureFormat.R8 : RenderTextureFormat.ARGB32;
            if (trueColorScene && (trueColorScene.width != width || trueColorScene.height != height || trueColorCover.antiAliasing != smooth ||
                trueColorCover.format != coverFormat)) ReleaseTrueColorImages();
            if (!trueColorScene)
            {
                trueColorScene = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) {
                    name = "Texture Painting - scene before screen effects", hideFlags = HideFlags.HideAndDontSave };
                trueColorCover = new RenderTexture(width, height, 0, coverFormat,
                    RenderTextureReadWrite.Linear) { name = "Texture Painting - raw texture area", hideFlags = HideFlags.HideAndDontSave, antiAliasing = smooth };
            }
            if ((!trueColorScene.IsCreated() && !trueColorScene.Create()) || (!trueColorCover.IsCreated() && !trueColorCover.Create()))
                throw new InvalidOperationException("there is not enough graphics memory.");
            if (!trueColorBlend)
            {
                trueColorBlend = new Material(rawShader) { hideFlags = HideFlags.HideAndDontSave, name = "Texture Painting - raw texture after effects" };
                trueColorBlend.EnableKeyword("ETC1_EXTERNAL_ALPHA");
                trueColorBlend.SetFloat("_EnableExternalAlpha", 1f);
            }
#if KKS
            // By Claude (2026-12-23): Sunshine's other effect plugins may already work at "before image effects", ahead of us.
            // Copy the finished scene one step earlier, after everything that draws on the camera (selections, mirror...).
            Camera.onPostRender -= CopyTrueColorScene;
            Camera.onPostRender += CopyTrueColorScene;
#else
            if (trueColorSnapshot == null)
            {
                trueColorSnapshot = new CommandBuffer { name = "Texture Painting - scene before screen effects" };
                camera.AddCommandBuffer(CameraEvent.BeforeImageEffects, trueColorSnapshot);
            }
            trueColorSnapshot.Clear();
            trueColorSnapshot.Blit(new RenderTargetIdentifier(BuiltinRenderTextureType.CameraTarget), new RenderTargetIdentifier(trueColorScene));
#endif

            // Effects run in the order they were added. Move behind one that was added later.
            camera.GetComponents(trueColorScripts);
            if (trueColorEffect && trueColorScripts.Count != trueColorScriptCount)
                for (int i = trueColorScripts.IndexOf(trueColorEffect) + 1; i < trueColorScripts.Count; i++)
                    if (trueColorScripts[i] && HasScreenEffect(trueColorScripts[i].GetType())) { RemoveTrueColorEffect(); break; }
            trueColorScriptCount = trueColorScripts.Count;
            trueColorScripts.Clear();
            if (!trueColorEffect) { trueColorEffect = camera.gameObject.AddComponent<RawTextureAfterEffects>(); trueColorScriptCount = -1; }
            trueColorEffect.Scene = trueColorScene;
            trueColorEffect.Cover = trueColorCover;
            trueColorEffect.Blend = trueColorBlend;
        }

#if KKS
        // By Claude (2026-12-23)
        private void CopyTrueColorScene(Camera camera)
        {
            if (camera != rawCamera || !trueColorScene || !trueColorEffect) return;
            RenderTexture drawn = RenderTexture.active;
            if (!drawn) return;
            try { Graphics.Blit(drawn, trueColorScene); }
            finally { RenderTexture.active = drawn; }
        }
#endif

        private static bool HasScreenEffect(Type type)
        {
            if (type == typeof(RawTextureAfterEffects)) return false;
            for (; type != null && type != typeof(MonoBehaviour); type = type.BaseType)
                foreach (var method in type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    if (method.Name == "OnRenderImage") return true;
            return false;
        }

        private void RemoveTrueColorEffect()
        {
            if (trueColorEffect)
            {
                trueColorEffect.enabled = false;
                trueColorEffect.Scene = trueColorEffect.Cover = null; trueColorEffect.Blend = null;
                UnityEngine.Object.Destroy(trueColorEffect);
            }
            trueColorEffect = null;
        }

        private void ReleaseTrueColorImages()
        {
            if (trueColorScene) { trueColorScene.Release(); UnityEngine.Object.Destroy(trueColorScene); }
            if (trueColorCover) { trueColorCover.Release(); UnityEngine.Object.Destroy(trueColorCover); }
            trueColorScene = trueColorCover = null;
        }

        // Before rawCamera changes: the snapshot is attached to it.
        private void ReleaseTrueColor()
        {
#if KKS
            Camera.onPostRender -= CopyTrueColorScene;
#endif
            RemoveTrueColorEffect();
            if (trueColorSnapshot != null)
            {
                if (rawCamera) rawCamera.RemoveCommandBuffer(CameraEvent.BeforeImageEffects, trueColorSnapshot);
                trueColorSnapshot.Release(); trueColorSnapshot = null;
            }
            ReleaseTrueColorImages();
            if (trueColorBlend) UnityEngine.Object.Destroy(trueColorBlend);
            trueColorBlend = null;
        }
    }
}
