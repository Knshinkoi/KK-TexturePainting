using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private IEnumerator<int> normalPreviewRows;
        private Dictionary<int,byte[]> normalPreviewTiles;
        private byte[] normalPreviewPixels;
        private Texture2D normalPreviewUpload;
        private PlacementPreviewState normalState;
        private bool hasNormalState;
        private readonly Stopwatch normalPlacementClock = new Stopwatch();

        private struct PlacementPreviewState
        {
            internal Vector2 Center;
            internal float Angle, ScaleX, ScaleY;
            internal bool FlipX, FlipY, Tile, Linear;
            internal int Width, Height;
            internal long Revision;
            internal string MaskKey;
            internal object Uvs, Triangles;
            internal Vector2 MappingScale, MappingOffset;
            internal bool Repeat;

            internal bool Matches(PlacementPreviewState b)
            {
                return Center.Equals(b.Center) && Angle == b.Angle && ScaleX == b.ScaleX && ScaleY == b.ScaleY &&
                    FlipX == b.FlipX && FlipY == b.FlipY && Tile == b.Tile && Linear == b.Linear &&
                    Width == b.Width && Height == b.Height && Revision == b.Revision && MaskKey == b.MaskKey && Uvs == b.Uvs && Triangles == b.Triangles &&
                    MappingScale.Equals(b.MappingScale) && MappingOffset.Equals(b.MappingOffset) && Repeat == b.Repeat;
            }
        }

        private void BeginNormalLayerPlacement(NormalBrushImport import)
        {
            float fit = Mathf.Min(document.Width / (float)import.Width, document.Height / (float)import.Height);
            var p = new ImagePlacement {
                Document = document, Name = import.Name.Length > 40 ? import.Name.Substring(0, 40) : import.Name,
                NormalImage = true, Width = import.Width, Height = import.Height, Pixels = import.LayerPixels,
                Center = new Vector2(document.Width * .5f, document.Height * .5f),
                Tile = import.AllOver, ScaleX = import.AllOver ? fit : 1f, ScaleY = import.AllOver ? fit : 1f
            };
            p.Home = p.Center;
            StartImagePlacement(p);
        }

        private void ResetNormalPlacement()
        {
            if (hasNormalState) lastInspect = -1;
            ReleaseNormalDraft();
            if (normalPreviewRows != null) normalPreviewRows.Dispose();
            normalPreviewRows = null;
            normalPreviewPixels = null;
            normalPreviewTiles = null;
            hasNormalState = false;
            if (normalPreviewUpload) UnityEngine.Object.Destroy(normalPreviewUpload);
            normalPreviewUpload = null;
        }

        private long NormalPlacementBytes()
        {
            long bytes = normalBrushImport != null && normalBrushImport.LayerTarget != null ? normalBrushImport.Rgba.LongLength : 0;
            if (placement != null && placement.NormalImage) bytes += placement.Pixels.LongLength * 4L;
            if (normalPreviewPixels != null) bytes += normalPreviewPixels.LongLength;
            if (normalPreviewUpload) bytes += (long)normalPreviewUpload.width * normalPreviewUpload.height * 4;
            if (normalPreviewTiles != null) bytes += (long)normalPreviewTiles.Count * TexturePaintDocument.TileBytes;
            return bytes + NormalDraftBytes();
        }

        private void EnsurePlacementUploadTarget(int w, int h)
        {
            if (!placementRt || placementRt.width != w || placementRt.height != h)
            {
                if (placementRt) { placementRt.Release(); UnityEngine.Object.Destroy(placementRt); }
                placementRt = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Default)
                    { hideFlags=HideFlags.HideAndDontSave, filterMode=FilterMode.Bilinear, wrapMode=TextureWrapMode.Repeat };
            }
            if (!placementRt.IsCreated() && !placementRt.Create()) throw new InvalidOperationException("The placement preview could not be created.");
        }

        // Produce the preview and the editable layer from the same packed G/A pixels.
        // Work is split across ticks. Moving the handles cancels unfinished rows.
        private void RenderNormalPlacement()
        {
            var p = placement;
            bool masked = UpdatePlacementMask();
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            var state = new PlacementPreviewState {
                Center=p.Center, Angle=p.Angle, ScaleX=p.ScaleX, ScaleY=p.ScaleY, FlipX=p.FlipX, FlipY=p.FlipY,
                Tile=p.Tile, Linear=linear, Width=document.Width, Height=document.Height, Revision=document.GpuRevision, MaskKey=masked ? placementMaskKey : null,
                Uvs=placementMaskUvs, Triangles=placementMaskTriangles, MappingScale=placementMaskScale,
                MappingOffset=placementMaskOffset, Repeat=placementMaskRepeat
            };
            if (!hasNormalState || !normalState.Matches(state))
            {
                if (normalPreviewRows != null) normalPreviewRows.Dispose();
                normalPreviewRows = null; normalPreviewTiles = null;
                bool moving = hasNormalState;
                if (moving && (state.Revision != normalState.Revision || state.Width != normalState.Width || state.Height != normalState.Height))
                    lastInspect = -1;
                normalState = state; hasNormalState = true;
                if (moving || ((long)state.Width * state.Height >= 1024 * 1024 && PlacementBase()))
                {
                    if (document.HasDirty) document.RecomposeDirty();
                    RenderNormalDraft(p, masked ? placementMask : null, linear);
                    // A slider drag also changes the transform, without grabbing a canvas handle.
                    normalRefineAfter = moving ? Time.realtimeSinceStartup + .12f : 0;
                }
            }
            if (normalPreviewRows == null && normalPreviewTiles != null) return;
            if (normalDraftVisible && Time.realtimeSinceStartup < normalRefineAfter) return;
            int w = document.Width, h = document.Height;
            if (normalPreviewRows == null)
            {
                if (document.HasDirty) document.RecomposeDirty();
                if (normalPreviewPixels == null || normalPreviewPixels.Length != document.Composite.Length)
                {
                    EnsureWorkspaceGrowth(document.Composite.LongLength);
                    normalPreviewPixels = new byte[document.Composite.Length];
                }
                Buffer.BlockCopy(document.Composite, 0, normalPreviewPixels, 0, normalPreviewPixels.Length);
                normalPreviewTiles = new Dictionary<int,byte[]>();
                int reserved = 0;
                Action reserve = delegate {
                    if ((long)(normalPreviewTiles.Count + 1) * TexturePaintDocument.TileBytes > TexturePaintDocument.MaxEditableBytes)
                        throw new InvalidOperationException("The normal layer is too large for the editable-paint limit.");
                    if (normalPreviewTiles.Count < reserved) return;
                    int count = 16;
                    while (count > 1 && !AllowWorkspaceGrowth((long)count * TexturePaintDocument.TileBytes)) count /= 2;
                    EnsureWorkspaceGrowth((long)count * TexturePaintDocument.TileBytes);
                    reserved = normalPreviewTiles.Count + count;
                };
                normalPreviewRows = RasterizeImageRows(p, document, 15, masked ? placementMask : null,
                    normalPreviewTiles, normalPreviewPixels, linear, reserve).GetEnumerator();
                placementStatus = "Updating normal preview…";
            }
            normalPlacementClock.Reset(); normalPlacementClock.Start();
            do
            {
                if (normalPreviewRows.MoveNext()) continue;
                normalPreviewRows.Dispose(); normalPreviewRows = null;
                if (!normalPreviewUpload || normalPreviewUpload.width != w || normalPreviewUpload.height != h)
                {
                    if (normalPreviewUpload) UnityEngine.Object.Destroy(normalPreviewUpload);
                    EnsureWorkspaceGrowth((long)w * h * 4);
                    normalPreviewUpload = new Texture2D(w, h, TextureFormat.RGBA32, false, false) { hideFlags=HideFlags.HideAndDontSave };
                }
                normalPreviewUpload.LoadRawTextureData(normalPreviewPixels);
                normalPreviewUpload.Apply(false, false);
                EnsurePlacementUploadTarget(w, h);
                var old = RenderTexture.active;
                bool oldSrgb = GL.sRGBWrite;
                try { GL.sRGBWrite = linear; Graphics.Blit(normalPreviewUpload, placementRt); }
                finally { GL.sRGBWrite = oldSrgb; RenderTexture.active = old; }
                placementOverlayDirty = true; nextReferenceRefresh = 0;
                lastInspect = -1; // Channel views must read the completed placement, including packed X in alpha.
                normalDraftVisible = false;
                placementStatus = normalPreviewTiles.Count == 0 ? "No normal detail in the current placement." : "Normal preview ready.";
                if (previewEnabled) ApplyPreview();
                break;
            } while (normalPlacementClock.ElapsedMilliseconds < 3);
        }
    }
}
