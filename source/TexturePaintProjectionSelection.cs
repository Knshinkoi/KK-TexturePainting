using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        // A brush/color selection belongs to a texture. Face and island selections
        // belong to a surface. Keep these tests identical for the preview and Place.
        private static byte[] ProjectionPixels(TexturePaintDocument doc)
        {
            return doc.HasColorRestriction && doc.ColorSelectionCount > 0 ? doc.ColorSelectionMask : null;
        }

        private static bool HasProjectionSelection(TexturePaintSurface mesh, TexturePaintDocument doc)
        {
            return mesh.SelectedFaces.Count != 0 || ProjectionPixels(doc) != null;
        }

        private sealed class ProjectionMask
        {
            internal Texture2D Texture;
            internal byte[] Source;
            internal int Revision, Count;
            internal List<Rect> ClearRuns;
            internal int Width, Height;
        }

        private readonly Dictionary<TexturePaintDocument, ProjectionMask> projectionMasks =
            new Dictionary<TexturePaintDocument, ProjectionMask>();
        private ulong projectionClipKey;

        private bool ProjectionSelectionCurrent(ImageProjectionRun run)
        {
            return !run.InSelection || run.SelectionKey == ProjectionSelectionKey(ProjectionSurfaces());
        }

        // Include all participating surfaces, even when the displayed texture didn't
        // change. Swapping two selections with equal pixel/face counts must redraw.
        private static ulong ProjectionSelectionKey(List<ProjectionTarget> targets)
        {
            unchecked
            {
                ulong key = 1;
                foreach (var t in targets)
                {
                    var doc = t.Document;
                    var pixels = ProjectionPixels(doc);
                    key = key * 397 ^ (uint)t.Renderer.GetInstanceID();
                    key = key * 397 ^ (uint)doc.GetHashCode();
                    key = key * 397 ^ FormSelectionKey(t.Surface, doc);
                    if (pixels == null) continue;
                    key = key * 397 ^ (uint)pixels.GetHashCode();
                    key = key * 397 ^ (uint)doc.ColorSelectionCount;
                }
                return key;
            }
        }

        // Reuse a single-channel GPU mask throughout a drag. There is no need to
        // rasterize faces on the CPU or run a texture-sized loop on each mouse move.
        private ProjectionMask ProjectionPixelStencil(TexturePaintDocument doc)
        {
            var pixels = ProjectionPixels(doc);
            if (pixels == null) return null;
            ProjectionMask mask;
            if (projectionMasks.TryGetValue(doc, out mask) && (mask.Texture || mask.ClearRuns != null) &&
                mask.Source == pixels && mask.Revision == doc.SelectionRevision && mask.Count == doc.ColorSelectionCount &&
                mask.Width == doc.Width && mask.Height == doc.Height) return mask;
            if (mask != null && mask.Texture) UnityEngine.Object.Destroy(mask.Texture);
            mask = new ProjectionMask { Source = pixels, Revision = doc.SelectionRevision, Count = doc.ColorSelectionCount,
                Width = doc.Width, Height = doc.Height };
            if (placement.NormalImage) mask.ClearRuns = ProjectionClearRuns(pixels, doc.Width, doc.Height);
            if (mask.ClearRuns != null) return projectionMasks[doc] = mask;
            EnsureWorkspaceGrowth(pixels.LongLength);
            var texture = new Texture2D(doc.Width, doc.Height, TextureFormat.Alpha8, false, true)
            {
                name = "Texture Painting projection selection", hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp
            };
            try
            {
                texture.LoadRawTextureData(pixels);
                texture.Apply(false, true);
            }
            catch { UnityEngine.Object.Destroy(texture); throw; }
            mask.Texture = texture;
            return projectionMasks[doc] = mask;
        }

        // Normal images are shown through a second pass over the model. Copy their
        // straight RGBA once and clear the outside with the projector's transparent
        // border texel. Blending onto transparent black would apply the alpha twice.
        // Cache runs while dragging. For a very fragmented selection bound the
        // geometry cost by using the same single-channel stencil as color painting.
        private static List<Rect> ProjectionClearRuns(byte[] mask, int width, int height)
        {
            var runs = new List<Rect>();
            // Merge identical spans on neighbouring rows before submitting quads.
            // A rectangular selection needs at most four, even on a 4K texture.
            var lastByColumn = new int[width];
            for (int y = 0; y < height; y++)
            {
                int row = y * width;
                for (int x = 0; x < width;)
                {
                    if (mask[row + x] != 0) { x++; continue; }
                    int start = x++;
                    while (x < width && mask[row + x] == 0) x++;
                    int previous = lastByColumn[start] - 1;
                    if (previous >= 0)
                    {
                        var span = runs[previous];
                        if (span.yMax == y && span.xMax == x)
                        {
                            span.height += 1;
                            runs[previous] = span;
                            continue;
                        }
                    }
                    if (runs.Count == 16384) return null;
                    runs.Add(new Rect(start, y, x - start, 1));
                    lastByColumn[start] = runs.Count;
                }
            }
            for (int i = 0; i < runs.Count; i++)
            {
                var span = runs[i];
                runs[i] = new Rect(span.x / width, span.y / height, span.width / width, span.height / height);
            }
            return runs;
        }

        private static void ClearOutsideProjection(List<Rect> runs)
        {
            GL.Begin(GL.QUADS);
            try
            {
                GL.Color(Color.white);
                GL.TexCoord2(0, 0);
                foreach (var r in runs)
                {
                    GL.Vertex3(r.xMin, r.yMin, 0); GL.Vertex3(r.xMax, r.yMin, 0);
                    GL.Vertex3(r.xMax, r.yMax, 0); GL.Vertex3(r.xMin, r.yMax, 0);
                }
            }
            finally { GL.End(); }
        }

        private void ReleaseProjectionMasks()
        {
            foreach (var mask in projectionMasks.Values)
                if (mask.Texture) UnityEngine.Object.Destroy(mask.Texture);
            projectionMasks.Clear();
        }

        // The focused and other checked textures use the same drawing pass. A
        // transparent destination is used only for the normal-map aiming overlay.
        private void RenderProjectedDocument(List<ProjectionTarget> targets, TexturePaintDocument doc,
            Texture source, RenderTexture destination, bool draw)
        {
            var previous = RenderTexture.active;
            bool srgb = GL.sRGBWrite;
            try
            {
                if (source) Graphics.Blit(source, destination);
                RenderTexture.active = destination;
                GL.sRGBWrite = QualitySettings.activeColorSpace == ColorSpace.Linear;
                if (!source) GL.Clear(true, true, Color.clear);
                if (!draw) return;
                var mask = placementInSelection ? ProjectionPixelStencil(doc) : null;
                var stencil = mask != null ? mask.Texture : null;
                int bits = placement.NormalImage ? 15 : ChannelBits;
                var material = stencil ? PlacementStencilMaterial(bits) :
                    placement.NormalImage ? NormalCopyMaterial() : PlacementMaterial(bits);
                if (stencil) WriteImageStencil(stencil);
                material.mainTexture = placement.Projector.Bordered;
                GL.PushMatrix();
                try
                {
                    GL.LoadOrtho();
                    if (!material.SetPass(0)) throw new InvalidOperationException("The image preview could not be drawn.");
                    GL.Begin(GL.TRIANGLES);
                    try
                    {
                        foreach (var t in targets)
                        {
                            if (t.Document != doc || (placementInSelection && !HasProjectionSelection(t.Surface, doc))) continue;
                            DrawProjectedUvTriangles(t.Surface, ProjectedFor(t.Surface), placement, placement.Projector,
                                placementInSelection && t.Surface.SelectedFaces.Count != 0, placement.NormalImage ? 1f : 1f - placementSeeThrough);
                        }
                    }
                    finally { GL.End(); }
                    if (mask != null && mask.ClearRuns != null) ClearOutsideProjection(mask.ClearRuns);
                }
                finally { GL.PopMatrix(); }
            }
            finally { RenderTexture.active = previous; GL.sRGBWrite = srgb; }
        }
    }
}
