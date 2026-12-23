using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class RawDrawPiece
        {
            internal Material Material, GuideRgb;
            internal Material Cover; // By Claude (0.50.292)
            internal DisplacedRaw Displaced;
            internal RenderTexture GuideAlpha;
            internal Mesh Input, UvMesh;
            internal Vector2[] LastUv, MappedUv;
            internal Vector2 Scale, Offset;
            internal bool HasTint;
            internal int VertexCount, SubMeshes;
            internal readonly BrushGeometryStamp Pose = new BrushGeometryStamp();
            internal int Channel = -1;
            internal int Pass;

            internal void Release()
            {
                if (Material) UnityEngine.Object.Destroy(Material);
                if (GuideRgb) UnityEngine.Object.Destroy(GuideRgb);
                if (Cover) UnityEngine.Object.Destroy(Cover);
                if (Displaced != null) Displaced.Release();
                if (UvMesh) UnityEngine.Object.Destroy(UvMesh);
                if (GuideAlpha) { GuideAlpha.Release(); UnityEngine.Object.Destroy(GuideAlpha); }
            }
        }

        private readonly List<RawTextureSource> rawSources = new List<RawTextureSource>();
        private readonly Dictionary<long, RawDrawPiece> rawPieces = new Dictionary<long, RawDrawPiece>();
        private readonly List<long> rawStalePieces = new List<long>();
        private readonly List<Color32> rawVertexColors = new List<Color32>();
        private MaterialPropertyBlock rawRendererProperties;
        private Camera rawCamera;
        private CommandBuffer rawOpaque, rawTransparent;
        private Shader rawShader;
        private int rawPass;
        private Material rawGuideBlend, rawGuideAlphaWriter;
        private int rawMaskedGuideId;

        private void UpdateRawTexturePreview(Camera camera)
        {
            CollectRawTextureSources(rawSources);
            float opacity = rawTextureOn3D ? rawTextureOpacity : 0f;
            if (opacity > 0f && rawSources.Count > 1) KeepFocusedRawPass();
            PrepareNativeGarmentGuides(rawSources, opacity);
            RenderRawTextureSources(camera, rawSources, opacity);
        }

        private void KeepFocusedRawPass()
        {
            bool hasFocused = false;
            foreach (var source in rawSources)
                if (source.Renderer == target && source.Slot == slot) { hasFocused = true; break; }
            if (!hasFocused) return;
            Mesh mesh = null;
            for (int i = rawSources.Count - 1; i >= 0; --i)
            {
                var source = rawSources[i];
                if (source.Renderer != target || source.Slot == slot) continue;
                if (!mesh) mesh = ClothingUvController.MeshForRenderer(target);
                if (PaintingMeshIdentity.SubmeshForMaterial(mesh, source.Slot) == PaintingMeshIdentity.SubmeshForMaterial(mesh, slot))
                    rawSources.RemoveAt(i);
            }
        }

        private void RenderRawTextureSources(Camera camera, List<RawTextureSource> sources, float opacity)
        {
            opacity = Mathf.Clamp01(opacity);
            bool showGuide = false;
            foreach (RawTextureSource source in sources)
                if (source.Guide && source.GuideOpacity > 0f) { showGuide = true; break; }
            if (!camera || sources.Count == 0 || (opacity <= 0f && !showGuide && !HeightPickingWanted())) { ReleaseRawTexturePreview(); return; }
            if (rawCamera != camera || rawOpaque == null)
            {
                ReleaseRawCamera();
                rawCamera = camera;
                rawOpaque = new CommandBuffer { name = "Texture Painting - raw opaque surfaces" };
                rawTransparent = new CommandBuffer { name = "Texture Painting - raw transparent surfaces" };
                camera.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, rawOpaque);
                camera.AddCommandBuffer(CameraEvent.AfterForwardAlpha, rawTransparent);
            }
            rawOpaque.Clear();
            rawTransparent.Clear();
            if (!rawShader) rawShader = Shader.Find("Sprites/Default");
            if (!rawShader || !rawShader.isSupported)
                throw new InvalidOperationException("The unlit shader for the 3D texture preview is unavailable.");
            ++rawPass;
            displacedSurface = null;
            // The original shader and our unlit shader can round the very same
            // posed triangle to different depth values as the camera moves.
            // Offset only these coincident draws; scene depth still occludes them.
            // Two depth steps handle flat faces. A small slope term covers the
            // blazer's folded fabric while keeping close, raised trim visible.
            const float units = -2f, slope = -.01f;
            rawOpaque.SetGlobalDepthBias(units, slope);
            rawTransparent.SetGlobalDepthBias(units, slope);
            foreach (RawTextureSource source in sources)
            {
                if (opacity > 0f) DrawRawLayer(camera, source, opacity, false);
                else if (source.PaintCoverage || (source.SeparateGuideMask && source.GuideVisibility))
                    DrawRawLayer(camera, source, 1f, false);
            }
            foreach (RawTextureSource source in sources)
            {
                if (!source.Guide || source.GuideOpacity <= 0f) continue;
                float guide = source.UseEditedAlpha || source.GuideUsesInverseAlpha ? 1f : Mathf.Clamp01(source.GuideOpacity);
                float paint = source.UseEditedAlpha ? 1f - source.GuideOpacity : source.PaintCoverage ? 1f : 0f;
                if (source.SeparateGuideMask)
                {
                    DrawMaskedRawGuide(camera, source, guide);
                    continue;
                }
                DrawRawLayer(camera, source, guide, true);
                if (paint > 0f) DrawRawLayer(camera, source, paint, false, true);
            }
            DrawTrueColorCover(camera, sources, opacity); // By Claude (0.50.292)
            UpdateHeightPicking(camera, sources);
            rawOpaque.SetGlobalDepthBias(0f, 0f);
            rawTransparent.SetGlobalDepthBias(0f, 0f);
            ExpireRawDraws();
            ExpireRawChannels();
        }

        // The paint and guide may use different UV sets or tiling on the
        // same triangle. Assemble alpha and RGB independently in camera space;
        // only the finished guide is blended over the existing shaded/raw mix.
        private void DrawMaskedRawGuide(Camera camera, RawTextureSource source, float strength)
        {
            if (!rawGuideBlend)
            {
                rawMaskedGuideId = Shader.PropertyToID("_TexturePaintingMaskedGuide");
                rawGuideBlend = new Material(rawShader) { hideFlags = HideFlags.HideAndDontSave };
            }
            var draws = RawCommands(source);
            int aa = camera.targetTexture ? camera.targetTexture.antiAliasing : camera.allowMSAA ? Mathf.Max(1, QualitySettings.antiAliasing) : 1;
            if (camera.actualRenderingPath == RenderingPath.DeferredShading) aa = 1;
            draws.GetTemporaryRT(rawMaskedGuideId, -1, -1, 0, FilterMode.Point, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default, aa);
            draws.SetRenderTarget(rawMaskedGuideId, BuiltinRenderTextureType.CameraTarget);
            draws.ClearRenderTarget(false, true, Color.clear);
            DrawRawLayer(camera, source, strength, false, true);
            DrawRawLayer(camera, source, 1f, true);
            draws.Blit(rawMaskedGuideId, BuiltinRenderTextureType.CameraTarget, rawGuideBlend, 0);
            draws.ReleaseTemporaryRT(rawMaskedGuideId);
        }

        private void DrawRawLayer(Camera camera, RawTextureSource source, float opacity, bool guide, bool restorePaint = false)
        {
            Renderer renderer = source.Renderer;
            if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy ||
                renderer.shadowCastingMode == ShadowCastingMode.ShadowsOnly ||
                (camera.cullingMask & (1 << renderer.gameObject.layer)) == 0) return;
            Mesh mesh = ClothingUvController.MeshForRenderer(renderer);
            int submesh = PaintingMeshIdentity.SubmeshForMaterial(mesh, source.Slot);
            if (submesh < 0) return;
            Texture edited = source.Image;
            if (guide)
            {
                source.Image = source.Guide;
                source.UvChannel = 0;
                source.UseSurfaceUvs = false;
                source.Surface = null;
                source.Scale = source.GuideScale;
                source.Offset = source.GuideOffset;
            }
            bool inspectPaint = !guide && rawTextureOn3D && rawTextureOpacity > 0f;
            // Keep the original RGBA image for guide coverage and opacity calculations.
            if (inspectPaint && inspect >= 1 && inspect <= 4 && !(restorePaint && source.SeparateGuideMask))
                source.Image = RawInspectionChannel(source);
            if (!source.Image) return;
            // The guide can use different coordinates and opacity on the same slot.
            // A command buffer retains the material reference, so the paint
            // restoration draw needs its own material even on the same slot.
            long key = GarmentGuideKey(renderer, guide ? ~source.Slot : restorePaint ? source.Slot | (1 << 30) : source.Slot);
            RawDrawPiece piece;
            if (!rawPieces.TryGetValue(key, out piece))
                rawPieces.Add(key, piece = new RawDrawPiece());
            piece.Pass = rawPass;
            if (!piece.Material)
            {
                piece.Material = new Material(rawShader) { hideFlags = HideFlags.HideAndDontSave, name = "Texture Painting - raw texture" };
                // The game's sprite shader can read RGB and alpha from separate
                // textures. A constant white alpha exposes even hidden RGB and
                // leaves opacity under the slider's control, with no image copies.
                piece.Material.EnableKeyword("ETC1_EXTERNAL_ALPHA");
            }
            piece.Material.mainTexture = source.Image;
            bool textureAlpha = (restorePaint && source.UseEditedAlpha) || (inspectPaint && inspect == 5 && !restorePaint);
            piece.Material.SetFloat("_EnableExternalAlpha", textureAlpha ? 0f : 1f);
            Texture alpha = Texture2D.whiteTexture;
            if (restorePaint && source.PaintCoverage) alpha = source.PaintCoverage;
            bool writeGuideAlpha = source.SeparateGuideMask ? restorePaint : guide;
            if (writeGuideAlpha && source.GuideVisibility) alpha = source.GuideVisibility;
            if (writeGuideAlpha && source.GuideUsesInverseAlpha && source.GuideOpacity < 1f)
                alpha = InvertedGuideAlpha(piece, edited, 1f - source.GuideOpacity);
            try
            {
                if (TryDrawDisplaced(camera, piece, source, submesh, opacity, textureAlpha, alpha, !guide && !restorePaint)) return;
            }
            catch (Exception ex)
            {
                if (!displacedErrorReported)
                {
                    displacedErrorReported = true;
                    Message("Using the regular 3D preview. The raised surface could not be shown. " + ex.Message);
                }
            }
            if (piece.Displaced != null) { piece.Displaced.Release(); piece.Displaced = null; }
            piece.Material.SetTexture("_AlphaTex", alpha);
            piece.Material.color = new Color(1f, 1f, 1f, opacity);

            // Draw solid pieces before the game's transparent hair, glass and effects.
            // The original transparent piece must draw first when it is the subject.
            Material drawMaterial = piece.Material;
            if (source.SeparateGuideMask && guide)
            {
                if (!piece.GuideRgb)
                {
                    piece.GuideRgb = UiMaterial("Texture Painting - masked guide RGB");
                    piece.GuideRgb.SetFloat("unity_GUIZTestMode", (float)CompareFunction.LessEqual);
                    piece.GuideRgb.SetFloat("_ColorMask", 14f);
                    piece.GuideRgb.SetVector("_TextureSampleAdd", new Vector4(0, 0, 0, 1));
                }
                piece.GuideRgb.mainTexture = source.Guide;
                drawMaterial = piece.GuideRgb;
            }
            DrawRawSurface(RawCommands(source), piece, source, mesh, submesh, drawMaterial);
        }

        private CommandBuffer RawCommands(RawTextureSource source)
        {
            return source.Original && source.Original.renderQueue > 2500 ? rawTransparent : rawOpaque;
        }

        // Underneath uses 1 - texture alpha * (1 - guide strength). Preserve
        // zero-alpha RGB by sampling the guide independently of this small mask.
        private Texture InvertedGuideAlpha(RawDrawPiece piece, Texture edited, float amount)
        {
            int width, height;
            GuideSize(edited.width, edited.height, out width, out height);
            if (piece.GuideAlpha && (piece.GuideAlpha.width != width || piece.GuideAlpha.height != height))
            {
                piece.GuideAlpha.Release();
                UnityEngine.Object.Destroy(piece.GuideAlpha);
                piece.GuideAlpha = null;
            }
            if (!piece.GuideAlpha)
            {
                var format = SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.R8)
                    ? RenderTextureFormat.R8 : RenderTextureFormat.ARGB32;
                piece.GuideAlpha = new RenderTexture(width, height, 0, format, RenderTextureReadWrite.Linear);
                piece.GuideAlpha.hideFlags = HideFlags.HideAndDontSave;
                piece.GuideAlpha.name = "Texture Painting - guide through texture alpha";
                piece.GuideAlpha.filterMode = FilterMode.Bilinear;
            }
            if (!piece.GuideAlpha.IsCreated() && !piece.GuideAlpha.Create())
                throw new InvalidOperationException("Could not create the guide opacity mask.");
            piece.GuideAlpha.wrapMode = edited.wrapMode;
            if (!rawGuideAlphaWriter)
                rawGuideAlphaWriter = new Material(rawShader) { hideFlags = HideFlags.HideAndDontSave };
            var previous = RenderTexture.active;
            try
            {
                RenderTexture.active = piece.GuideAlpha;
                GL.Clear(false, true, Color.white);
                rawGuideAlphaWriter.color = new Color(0, 0, 0, amount);
                Graphics.Blit(edited, piece.GuideAlpha, rawGuideAlphaWriter, 0);
            }
            finally { RenderTexture.active = previous; }
            return piece.GuideAlpha;
        }

        private void DrawRawSurface(CommandBuffer draws, RawDrawPiece piece, RawTextureSource source, Mesh input, int submesh, Material material)
        {
            SkinnedMeshRenderer skin = source.Renderer as SkinnedMeshRenderer;
            if (piece.Input != input || piece.VertexCount != input.vertexCount || piece.SubMeshes != input.subMeshCount)
            {
                if (piece.UvMesh) UnityEngine.Object.Destroy(piece.UvMesh);
                piece.UvMesh = null;
                piece.Input = input;
                piece.VertexCount = input.vertexCount;
                piece.SubMeshes = input.subMeshCount;
                piece.Channel = -1;
                piece.LastUv = null;
                piece.MappedUv = null;
                piece.HasTint = !input.isReadable;
                if (input.isReadable)
                {
                    input.GetColors(rawVertexColors);
                    foreach (Color32 c in rawVertexColors)
                        if (c.r != 255 || c.g != 255 || c.b != 255 || c.a != 255) { piece.HasTint = true; break; }
                }
            }
            bool simpleUvs = source.UvChannel == 0 && !source.UseSurfaceUvs &&
                source.Scale == Vector2.one && source.Offset == Vector2.zero;
            if (simpleUvs && !piece.HasTint)
            {
                if (!skin)
                {
                    draws.DrawMesh(input, source.Renderer.localToWorldMatrix, material, submesh, 0);
                    return;
                }
                // Preserve animation on the GPU for the normal case. A renderer
                // property block could override our raw texture or white alpha.
                if (rawRendererProperties == null) rawRendererProperties = new MaterialPropertyBlock();
                skin.GetPropertyBlock(rawRendererProperties);
                if (rawRendererProperties.isEmpty)
                {
                    draws.DrawRenderer(skin, material, submesh, 0);
                    return;
                }
            }
            bool created = !piece.UvMesh;
            if (created)
            {
                piece.UvMesh = skin ? new Mesh() : UnityEngine.Object.Instantiate(input);
                piece.UvMesh.hideFlags = HideFlags.HideAndDontSave;
                if (skin) piece.UvMesh.MarkDynamic();
            }
            bool rebaked = skin && (created || piece.Pose.Changed(skin));
            if (rebaked)
            {
                skin.BakeMesh(piece.UvMesh);
                piece.Pose.Capture(skin);
            }
            // Sprite materials use vertex colors and untransformed UV0. Strip
            // tint and apply the very same mapping as paint picking privately.
            if ((created || rebaked) && piece.HasTint) piece.UvMesh.colors32 = null;
            Vector2[] captured = source.Surface == null ? null : source.Surface.UV;
            bool remap = piece.Channel != source.UvChannel || piece.LastUv != captured ||
                piece.Scale != source.Scale || piece.Offset != source.Offset;
            if (remap)
            {
                Vector2[] uv = captured ?? (source.UvChannel == 1 ? input.uv2 : input.uv);
                if (uv.Length != piece.UvMesh.vertexCount) return;
                if (piece.MappedUv == null || piece.MappedUv.Length != uv.Length) piece.MappedUv = new Vector2[uv.Length];
                for (int i = 0; i < uv.Length; ++i)
                    piece.MappedUv[i] = Vector2.Scale(uv[i], source.Scale) + source.Offset;
                piece.Channel = source.UvChannel;
                piece.LastUv = captured;
                piece.Scale = source.Scale;
                piece.Offset = source.Offset;
            }
            if (remap || rebaked) piece.UvMesh.uv = piece.MappedUv;
            // BakeMesh has already applied scale from the renderer's transform hierarchy.
            Matrix4x4 matrix = skin
                ? Matrix4x4.TRS(skin.transform.position, skin.transform.rotation, Vector3.one)
                : source.Renderer.localToWorldMatrix;
            draws.DrawMesh(piece.UvMesh, matrix, material, submesh, 0);
        }

        private void ExpireRawDraws()
        {
            rawStalePieces.Clear();
            foreach (var pair in rawPieces) if (pair.Value.Pass != rawPass) rawStalePieces.Add(pair.Key);
            foreach (long key in rawStalePieces) { rawPieces[key].Release(); rawPieces.Remove(key); }
        }

        private void ReleaseRawCamera()
        {
            ReleaseTrueColor(); // By Claude (0.50.292)
            ReleaseDisplacedResources();
            if (rawOpaque != null)
            {
                if (rawCamera) rawCamera.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, rawOpaque);
                rawOpaque.Release(); rawOpaque = null;
            }
            if (rawTransparent != null)
            {
                if (rawCamera) rawCamera.RemoveCommandBuffer(CameraEvent.AfterForwardAlpha, rawTransparent);
                rawTransparent.Release(); rawTransparent = null;
            }
            rawCamera = null;
        }

        private void ReleaseRawTexturePreview()
        {
            ClearRawChannels();
            if (rawOpaque == null && rawPieces.Count == 0 && rawSources.Count == 0) return;
            ReleaseRawCamera();
            rawSources.Clear();
            foreach (var piece in rawPieces.Values) piece.Release();
            rawPieces.Clear();
            rawStalePieces.Clear();
            rawVertexColors.Clear();
            if (rawGuideBlend) UnityEngine.Object.Destroy(rawGuideBlend);
            if (rawGuideAlphaWriter) UnityEngine.Object.Destroy(rawGuideAlphaWriter);
            rawGuideBlend = rawGuideAlphaWriter = null;
        }
    }
}
