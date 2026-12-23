using System;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private RenderTexture canvasOutlineTexture;
        private Material canvasOutlineMaterial;
        private bool canvasOutlineUnavailable;

        // Draw lines in a clipping texture, then composite an ordinary GUI
        // rectangle. The ring never depends on rotating GUI strips at its edge.
        private void DrawCanvasOutline(Rect visible, Vector2 pointer, bool ring, bool straightGuide)
        {
            if (visible.width <= 0 || visible.height <= 0 || (!ring && !straightGuide)) return;
            Vector2 radii = tool == 2 ? new Vector2(radius, radius) :
                new Vector2(radius * Mathf.Min(1f, brushAspect), radius * Mathf.Min(1f, 1f / brushAspect));
            float rotation = -brushRotation * Mathf.Deg2Rad;
            Color color = tool == 1 ? new Color(1, .6f, .4f) : tool == 2 ? selectedEdgeColor : paintColor;
            color.a = 1;
            if (!canvasOutlineUnavailable)
            {
                try
                {
                    PrepareCanvasOutline(visible);
                    RenderCanvasOutline(visible, pointer, ring, straightGuide, radii, rotation, color);
                    Color prior = GUI.color;
                    try
                    {
                        GUI.color = Color.white;
                        StoredColorPictures.Begin(true);
                        GUI.DrawTexture(visible, canvasOutlineTexture, ScaleMode.StretchToFill, true);
                    }
                    finally { GUI.color = prior; StoredColorPictures.End(); }
                    return;
                }
                catch (Exception error)
                {
                    DisposeCanvasOutline();
                    canvasOutlineUnavailable = true;
                    Debug.LogWarning("Clothing Fit: using the backup 2D outline renderer. " + error.Message);
                }
            }

            if (ring)
            {
                Vector2 last = CanvasPreviewGeometry.EllipsePoint(pointer, radii, rotation, 0);
                for (int i = 1; i <= 64; i++)
                {
                    Vector2 next = CanvasPreviewGeometry.EllipsePoint(pointer, radii, rotation, i * Mathf.PI / 32f);
                    Vector2 start = last, end = next;
                    if (CanvasPreviewGeometry.ClipLine(visible, ref start, ref end)) RawLine(start, end, color, 1f);
                    last = next;
                }
            }
            Vector2 from = canvasStart, to = pointer;
            if (straightGuide && CanvasPreviewGeometry.ClipLine(visible, ref from, ref to)) RawLine(from, to, paintColor, 1f);
        }

        private void PrepareCanvasOutline(Rect visible)
        {
            int width = Mathf.Clamp(Mathf.CeilToInt(visible.width), 1, 1536);
            int height = Mathf.Clamp(Mathf.CeilToInt(visible.height), 1, 768);
            if (canvasOutlineTexture && (canvasOutlineTexture.width != width || canvasOutlineTexture.height != height))
                ReleaseCanvasOutlineTexture();
            if (!canvasOutlineTexture)
            {
                canvasOutlineTexture = new RenderTexture(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear);
                canvasOutlineTexture.name = "Clothing Fit 2D brush outline";
                canvasOutlineTexture.hideFlags = HideFlags.HideAndDontSave;
                canvasOutlineTexture.filterMode = FilterMode.Bilinear;
                canvasOutlineTexture.wrapMode = TextureWrapMode.Clamp;
            }
            if (!canvasOutlineTexture.IsCreated() && !canvasOutlineTexture.Create())
                throw new InvalidOperationException("Could not allocate the brush outline.");
            if (canvasOutlineMaterial) return;
            Shader shader = Shader.Find("Hidden/Internal-Colored");
            if (!shader) throw new InvalidOperationException("The line shader is unavailable.");
            canvasOutlineMaterial = new Material(shader);
            canvasOutlineMaterial.hideFlags = HideFlags.HideAndDontSave;
            canvasOutlineMaterial.SetInt("_SrcBlend", 1);
            canvasOutlineMaterial.SetInt("_DstBlend", 0);
            canvasOutlineMaterial.SetInt("_Cull", 0);
            canvasOutlineMaterial.SetInt("_ZWrite", 0);
            canvasOutlineMaterial.SetInt("_ZTest", 8);
        }

        private void RenderCanvasOutline(Rect visible, Vector2 pointer, bool ring, bool straightGuide,
            Vector2 radii, float rotation, Color color)
        {
            RenderTexture previous = RenderTexture.active;
            bool srgb = GL.sRGBWrite;
            try
            {
                RenderTexture.active = canvasOutlineTexture;
                GL.sRGBWrite = false;
                GL.Clear(false, true, Color.clear);
                GL.PushMatrix();
                try
                {
                    GL.LoadOrtho();
                    if (!canvasOutlineMaterial.SetPass(0)) throw new InvalidOperationException("Could not draw lines.");
                    GL.Begin(GL.LINES);
                    try
                    {
                        if (ring)
                        {
                            GL.Color(color);
                            Vector2 last = CanvasPreviewGeometry.EllipsePoint(pointer, radii, rotation, 0);
                            for (int i = 1; i <= 64; i++)
                            {
                                Vector2 next = CanvasPreviewGeometry.EllipsePoint(pointer, radii, rotation, i * Mathf.PI / 32f);
                                EmitCanvasLine(visible, last, next);
                                last = next;
                            }
                        }
                        if (straightGuide)
                        {
                            GL.Color(new Color(paintColor.r, paintColor.g, paintColor.b, 1));
                            EmitCanvasLine(visible, canvasStart, pointer);
                        }
                    }
                    finally { GL.End(); }
                }
                finally { GL.PopMatrix(); }
            }
            finally { RenderTexture.active = previous; GL.sRGBWrite = srgb; }
        }

        private static void EmitCanvasLine(Rect visible, Vector2 a, Vector2 b)
        {
            if (!CanvasPreviewGeometry.ClipLine(visible, ref a, ref b)) return;
            Vector2 first = CanvasPreviewGeometry.ToUv(a, visible), last = CanvasPreviewGeometry.ToUv(b, visible);
            GL.Vertex3(first.x, first.y, 0);
            GL.Vertex3(last.x, last.y, 0);
        }

        private void ReleaseCanvasOutlineTexture()
        {
            if (!canvasOutlineTexture) return;
            canvasOutlineTexture.Release();
            UnityEngine.Object.Destroy(canvasOutlineTexture);
            canvasOutlineTexture = null;
        }

        private void DisposeCanvasOutline()
        {
            ReleaseCanvasOutlineTexture();
            if (canvasOutlineMaterial) UnityEngine.Object.Destroy(canvasOutlineMaterial);
            canvasOutlineMaterial = null;
            canvasOutlineUnavailable = false;
        }
    }
}
