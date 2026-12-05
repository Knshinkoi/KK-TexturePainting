using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private readonly Dictionary<UvEditPart, UvCheckerPart> uvCheckerParts = new Dictionary<UvEditPart, UvCheckerPart>();
        private readonly List<int> uvCheckerFacing = new List<int>();
        private Camera uvCheckerCamera;
        private CommandBuffer uvCheckerOpaque, uvCheckerTransparent, uvCheckerLastRaw;
        private Material uvCheckerDisplay, uvCheckerMaskWriter, uvCheckerRgb, uvCheckerBlend;
        private MaterialPropertyBlock uvCheckerProperties;
        private Texture2D uvCheckerTile;
        private RenderTexture uvCheckerAtlas;
        private Vector2 uvCheckerMapping;
        private int uvCheckerWidth, uvCheckerHeight, uvCheckerCell;
        private bool uvCheckerWrap, uvCheckerFailed;
        private static readonly int UvCheckerImage = Shader.PropertyToID("_TexturePaintingUvCheckerSurface");

        private sealed class UvCheckerPart
        {
            internal int Pose = -1;
            internal readonly List<UvTintChunk> Chunks = new List<UvTintChunk>();
        }

        private sealed partial class UvTintChunk
        {
            internal Mesh CheckerMaskMesh;
            private Vector2[] checkerCoordinates, checkerSource, checkerMaskSource;
            private Vector2 checkerScale, checkerOffset;

            internal void UpdateCheckerUvs(Vector2[] positions, int start, Vector2 scale, Vector2 offset, bool dragging)
            {
                if (!dragging && positions == checkerSource && scale == checkerScale && offset == checkerOffset) return;
                if (checkerCoordinates == null) checkerCoordinates = new Vector2[source.Length];
                for (int i = 0; i < source.Length; i++)
                    checkerCoordinates[i] = Vector2.Scale(positions[start + source[i]], scale) + offset;
                Mesh.uv = checkerCoordinates;
                checkerSource = positions; checkerScale = scale; checkerOffset = offset;
            }

            internal void UpdateCheckerMask(PaintCutout cutout)
            {
                if (CheckerMaskMesh && checkerMaskSource == cutout.UV) return;
                if (!CheckerMaskMesh)
                {
                    CheckerMaskMesh = UnityEngine.Object.Instantiate(Mesh);
                    CheckerMaskMesh.name = "UV checker cutout";
                    CheckerMaskMesh.hideFlags = HideFlags.HideAndDontSave;
                }
                var maskUvs = new Vector2[source.Length];
                for (int i = 0; i < source.Length; i++) maskUvs[i] = cutout.UV[source[i]];
                CheckerMaskMesh.uv = maskUvs;
                checkerMaskSource = cutout.UV;
            }
        }

        private static int CheckerAxis(int pixels, int cell, bool repeat, out float uvFactor)
        {
            if (!repeat)
            {
                int count = (pixels + cell - 1) / cell;
                uvFactor = (float)pixels / (cell * count);
                return count;
            }
            // Whole pairs repeat using just two texels, even on an 8K canvas.
            if (repeat && pixels % (2 * cell) == 0)
            {
                uvFactor = (float)pixels / (2 * cell);
                return 2;
            }
            // For an odd atlas width, preserve its final partial square and wrap
            // exactly at the real texture edge. A clamped texture keeps its edge.
            int divisor = cell;
            while (divisor > 1 && pixels % divisor != 0) divisor /= 2;
            uvFactor = 1f;
            return pixels / divisor;
        }

        private Texture UvCheckerTexture()
        {
            if (!uvCheckerTile)
            {
                uvCheckerTile = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                uvCheckerTile.name = "UV checker tile";
                uvCheckerTile.hideFlags = HideFlags.HideAndDontSave;
                var dark = new Color32(65, 65, 65, 255);
                var light = new Color32(205, 205, 205, 255);
                uvCheckerTile.SetPixels32(new[] { dark, light, light, dark });
                uvCheckerTile.filterMode = FilterMode.Point;
                uvCheckerTile.wrapMode = TextureWrapMode.Repeat;
                uvCheckerTile.Apply(false, true);
            }
            int w = document.Width, h = document.Height, cell = Mathf.Max(1, uvCheckerSize);
            if (uvCheckerWidth != w || uvCheckerHeight != h || uvCheckerCell != cell || uvCheckerWrap != uvRepeat)
            {
                ReleaseUvCheckerAtlas();
                float x, y;
                int cols = CheckerAxis(w, cell, uvRepeat, out x), rows = CheckerAxis(h, cell, uvRepeat, out y);
                uvCheckerMapping = new Vector2(x, y);
                var periods = new Vector2(w / (2f * cell * x), h / (2f * cell * y));
                if (!uvRepeat || periods != Vector2.one)
                {
                    uvCheckerAtlas = new RenderTexture(cols, rows, 0, RenderTextureFormat.ARGB32);
                    uvCheckerAtlas.name = "UV checker atlas";
                    uvCheckerAtlas.hideFlags = HideFlags.HideAndDontSave;
                    uvCheckerAtlas.filterMode = FilterMode.Point;
                    uvCheckerAtlas.wrapMode = uvRepeat ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
                    if (!uvCheckerAtlas.Create()) throw new InvalidOperationException("Could not allocate the checker preview.");
                    var previous = RenderTexture.active;
                    bool srgb = GL.sRGBWrite;
                    try
                    {
                        RenderTexture.active = uvCheckerAtlas;
                        GL.sRGBWrite = uvCheckerAtlas.sRGB;
                        GL.PushMatrix();
                        try
                        {
                            GL.LoadOrtho();
                            uvCheckerDisplay.mainTexture = uvCheckerTile;
                            if (!uvCheckerDisplay.SetPass(0)) throw new InvalidOperationException("Could not draw the checker atlas.");
                            GL.Begin(GL.QUADS);
                            GL.Color(Color.white);
                            GL.TexCoord2(0, 0); GL.Vertex3(0, 0, 0);
                            GL.TexCoord2(periods.x, 0); GL.Vertex3(1, 0, 0);
                            GL.TexCoord2(periods.x, periods.y); GL.Vertex3(1, 1, 0);
                            GL.TexCoord2(0, periods.y); GL.Vertex3(0, 1, 0);
                            GL.End();
                        }
                        finally { GL.PopMatrix(); }
                    }
                    finally { RenderTexture.active = previous; GL.sRGBWrite = srgb; }
                }
                uvCheckerWidth = w; uvCheckerHeight = h; uvCheckerCell = cell; uvCheckerWrap = uvRepeat;
            }
            return uvCheckerAtlas ? (Texture)uvCheckerAtlas : uvCheckerTile;
        }

        private static Material UvCheckerMaterial(Shader shader, ColorWriteMask channels)
        {
            var material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            material.SetColor("_Color", Color.white);
            material.SetVector("_ClipRect", new Vector4(-32767, -32767, 32767, 32767));
            material.SetVector("_TextureSampleAdd", Vector4.zero);
            material.SetFloat("unity_GUIZTestMode", (float)CompareFunction.LessEqual);
            material.SetFloat("_ColorMask", (int)channels);
            return material;
        }

        private void PrepareUvCheckerCamera(Camera camera)
        {
            if (!camera || camera != Camera.main)
            {
                if (camera && camera == uvCheckerCamera) ReleaseUvCheckerCommands();
                return;
            }
            if (!uvShowChecker || !uvEditActive || disposed || !InProjectWork || !CanEditTarget || originalShown ||
                uvCheckerFailed || document == null || !UvTargetCurrent())
            {
                ReleaseUvCheckerPreview();
                if (!uvShowChecker) uvCheckerFailed = false;
                return;
            }
            try
            {
                if (!uvCheckerDisplay)
                {
                    var shader = Shader.Find("UI/Default");
                    var blend = Shader.Find("Sprites/Default");
                    if (!shader || !shader.isSupported || !blend || !blend.isSupported)
                        throw new InvalidOperationException("The checker display shader is unavailable.");
                    uvCheckerDisplay = UvCheckerMaterial(shader, ColorWriteMask.All);
                    uvCheckerMaskWriter = UvCheckerMaterial(shader, ColorWriteMask.All);
                    uvCheckerMaskWriter.SetVector("_TextureSampleAdd", new Vector4(1f, 1f, 1f, 0f));
                    uvCheckerRgb = UvCheckerMaterial(shader, ColorWriteMask.Red | ColorWriteMask.Green | ColorWriteMask.Blue);
                    uvCheckerBlend = new Material(blend) { hideFlags = HideFlags.HideAndDontSave };
                    uvCheckerProperties = new MaterialPropertyBlock();
                }
                // Attach after raw/guide buffers, including when those are enabled mid-edit.
                if (uvCheckerCamera != camera || uvCheckerLastRaw != rawOpaque)
                {
                    ReleaseUvCheckerCommands();
                    uvCheckerCamera = camera; uvCheckerLastRaw = rawOpaque;
                    uvCheckerOpaque = new CommandBuffer { name = "Texture Painting - opaque UV checker" };
                    uvCheckerTransparent = new CommandBuffer { name = "Texture Painting - transparent UV checker" };
                    camera.AddCommandBuffer(CameraEvent.BeforeForwardAlpha, uvCheckerOpaque);
                    camera.AddCommandBuffer(CameraEvent.AfterForwardAlpha, uvCheckerTransparent);
                }
                uvCheckerOpaque.Clear(); uvCheckerTransparent.Clear();
                var grid = UvCheckerTexture();
                // Same coincident-surface bias as the raw preview. Other objects
                // retain their normal depth and transparency order.
                uvCheckerOpaque.SetGlobalDepthBias(-2f, -.01f);
                uvCheckerTransparent.SetGlobalDepthBias(-2f, -.01f);
                foreach (var part in uvParts) DrawUvCheckerPart(camera, part, grid);
                uvCheckerOpaque.SetGlobalDepthBias(0f, 0f);
                uvCheckerTransparent.SetGlobalDepthBias(0f, 0f);
            }
            catch (Exception ex)
            {
                ReleaseUvCheckerPreview(); uvCheckerFailed = true;
                Message("UV checker: " + ex.Message);
            }
        }

        private void DrawUvCheckerPart(Camera camera, UvEditPart part, Texture grid)
        {
            var renderer = part.Renderer;
            if (!renderer || !renderer.enabled || !renderer.gameObject.activeInHierarchy ||
                (camera.cullingMask & (1 << renderer.gameObject.layer)) == 0) return;
            int revision;
            var pose = UvModelWorldPositions(part, out revision);
            if (pose == null || pose.Length != part.Count) return;
            UvCheckerPart preview;
            if (!uvCheckerParts.TryGetValue(part, out preview))
            {
                preview = new UvCheckerPart();
                uvCheckerParts.Add(part, preview);
                foreach (int slotIndex in part.Slots)
                {
                    var faces = part.Mesh.GetTriangles(PaintingMeshIdentity.SubmeshForMaterial(part.Mesh, slotIndex));
                    for (int start = 0; start < faces.Length; start += 60000)
                        preview.Chunks.Add(new UvTintChunk(faces, start, Math.Min(60000, faces.Length - start),
                            0, pose, uvTintRemap, slotIndex));
                }
                preview.Pose = revision;
            }
            var materials = UvModelMaterials(renderer, part.Mesh);
            var positions = uvSpreadPositions ?? uvDragPositions ?? uvPositions;
            var scale = Vector2.Scale(uvScale, uvCheckerMapping);
            var offset = Vector2.Scale(uvOffset, uvCheckerMapping);
            bool moved = preview.Pose != revision;
            foreach (var chunk in preview.Chunks)
            {
                if (moved) chunk.UpdatePose(pose);
                Material original = chunk.Slot < materials.Length ? materials[chunk.Slot] : null;
                if (!PaintSurfaceVisibility.DrawsPaintSurface(renderer, original)) continue;
                chunk.UpdateCheckerUvs(positions, part.Offset, scale, offset, positions == uvDragPositions || positions == uvSpreadPositions);
                var cutout = UvModelCutout(renderer, chunk.Slot, part.Mesh, original);
                if (cutout != null) chunk.UpdateCheckerMask(cutout);
                chunk.PrepareFacing(UvModelCullMode(renderer, original), camera, moved, uvCheckerFacing);
                var draws = original.renderQueue > 2500 ? uvCheckerTransparent : uvCheckerOpaque;
                if (cutout == null)
                {
                    QueueUvCheckerMesh(draws, chunk.Mesh, uvCheckerDisplay, grid);
                    continue;
                }
                // A UV2 checker and a UV0 cutout can have unrelated layouts.
                // Combine RGB and coverage in camera space against the scene depth.
                int aa = camera.targetTexture ? camera.targetTexture.antiAliasing :
                    camera.allowMSAA ? Mathf.Max(1, QualitySettings.antiAliasing) : 1;
                if (camera.actualRenderingPath == RenderingPath.DeferredShading) aa = 1;
                // Unity 5.6's CameraTarget depth alias refers to the backbuffer
                // even when a camera has an explicit texture target.
                RenderTargetIdentifier depth = camera.targetTexture ? new RenderTargetIdentifier(camera.targetTexture) :
                    new RenderTargetIdentifier(BuiltinRenderTextureType.CameraTarget);
                int width = camera.targetTexture ? camera.targetTexture.width : -1;
                int height = camera.targetTexture ? camera.targetTexture.height : -1;
                draws.GetTemporaryRT(UvCheckerImage, width, height, 0, FilterMode.Point, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default, aa);
                draws.SetRenderTarget(UvCheckerImage, depth);
                draws.ClearRenderTarget(false, true, Color.clear);
                QueueUvCheckerMesh(draws, chunk.CheckerMaskMesh, uvCheckerMaskWriter, UvTintMaskTexture(renderer, chunk.Slot, cutout));
                QueueUvCheckerMesh(draws, chunk.Mesh, uvCheckerRgb, grid);
                draws.Blit(UvCheckerImage, BuiltinRenderTextureType.CameraTarget, uvCheckerBlend, 0);
                draws.ReleaseTemporaryRT(UvCheckerImage);
            }
            preview.Pose = revision;
        }

        private void QueueUvCheckerMesh(CommandBuffer draws, Mesh mesh, Material material, Texture image)
        {
            uvCheckerProperties.SetTexture("_MainTex", image);
            draws.DrawMesh(mesh, Matrix4x4.identity, material, 0, 0, uvCheckerProperties);
        }

        private void ReleaseUvCheckerCommands()
        {
            if (uvCheckerOpaque != null)
            {
                if (uvCheckerCamera) uvCheckerCamera.RemoveCommandBuffer(CameraEvent.BeforeForwardAlpha, uvCheckerOpaque);
                uvCheckerOpaque.Release(); uvCheckerOpaque = null;
            }
            if (uvCheckerTransparent != null)
            {
                if (uvCheckerCamera) uvCheckerCamera.RemoveCommandBuffer(CameraEvent.AfterForwardAlpha, uvCheckerTransparent);
                uvCheckerTransparent.Release(); uvCheckerTransparent = null;
            }
            uvCheckerCamera = null; uvCheckerLastRaw = null;
        }

        private void ReleaseUvCheckerAtlas()
        {
            if (uvCheckerAtlas) { uvCheckerAtlas.Release(); UnityEngine.Object.Destroy(uvCheckerAtlas); }
            uvCheckerAtlas = null; uvCheckerWidth = 0;
        }

        private void ReleaseUvCheckerPreview()
        {
            if (uvCheckerOpaque == null && !uvCheckerDisplay && !uvCheckerTile && uvCheckerParts.Count == 0) return;
            ReleaseUvCheckerCommands();
            foreach (var preview in uvCheckerParts.Values)
                foreach (var chunk in preview.Chunks)
                {
                    if (chunk.CheckerMaskMesh) UnityEngine.Object.Destroy(chunk.CheckerMaskMesh);
                    UnityEngine.Object.Destroy(chunk.Mesh);
                }
            uvCheckerParts.Clear(); uvCheckerFacing.Clear();
            if (uvCheckerDisplay) UnityEngine.Object.Destroy(uvCheckerDisplay);
            if (uvCheckerMaskWriter) UnityEngine.Object.Destroy(uvCheckerMaskWriter);
            if (uvCheckerRgb) UnityEngine.Object.Destroy(uvCheckerRgb);
            if (uvCheckerBlend) UnityEngine.Object.Destroy(uvCheckerBlend);
            if (uvCheckerTile) UnityEngine.Object.Destroy(uvCheckerTile);
            uvCheckerDisplay = uvCheckerMaskWriter = uvCheckerRgb = uvCheckerBlend = null;
            uvCheckerTile = null; uvCheckerProperties = null;
            ClearUvTintMasks();
            ReleaseUvCheckerAtlas();
        }
    }
}
