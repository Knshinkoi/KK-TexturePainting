using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private string lastBrushBoxEngine;
        private bool forceGpuBrushBoxes;
        private CanvasBoxRequest pendingCanvasBrushBox;

        private sealed class CanvasBoxRequest
        {
            internal TexturePaintDocument Owner;
            internal TextureProject Project;
            internal Renderer Renderer;
            internal int Slot, Width, Height, Revision;
            internal bool Grouped;
            internal byte[] Mask;
        }

        private bool TryBrushBoxDevice(out IntPtr anchor, out string reason)
        {
            anchor = IntPtr.Zero;
            if (!preferGpu) { reason = "CPU selected"; return false; }
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11)
            { reason = "Direct3D 11 unavailable"; return false; }
            try
            {
                LoadGpuApi();
                if (!TexturePaintGpuNative.SupportsBrushBox) { reason = "GPU helper needs updating"; return false; }
                anchor = Texture2D.whiteTexture.GetNativeTexturePtr();
                reason = anchor == IntPtr.Zero ? "no graphics device" : null;
                return anchor != IntPtr.Zero;
            }
            catch (Exception ex) { reason = ex.Message; return false; }
        }

        private void CancelBrushBoxWork()
        {
            pendingCanvasDragPaint = null;
            pendingCanvasBrushBox = null;
            CancelModelBrushBox();
        }

        private bool CurrentCanvasBox(CanvasBoxRequest box)
        {
            return pendingCanvasBrushBox == box && active && enabled && SelectingBrushBox &&
                activeProject == box.Project && document == box.Owner && target == box.Renderer && slot == box.Slot &&
                MultiMeshPainting == box.Grouped && document.Width == box.Width && document.Height == box.Height &&
                document.SelectionRevision == box.Revision && document.ColorSelectionMask == box.Mask;
        }

        private IEnumerable<int> FinishCanvasBrushBox(CanvasBoxRequest box, IntPtr anchor, int[] rectangles, bool add, bool remove)
        {
            int handle = 0;
            try
            {
                if (!CurrentCanvasBox(box)) yield break;
                string fallback = null;
                int state = 0;
                byte[] hits = null;
                try
                {
                    handle = TexturePaintGpuNative.BrushBoxCanvas(anchor, box.Width, box.Height, rectangles);
                    if (handle <= 0) fallback = "GPU rectangle unavailable";
                }
                catch (Exception ex) { fallback = ex.Message; }
                if (handle > 0)
                {
                    hits = new byte[checked(box.Width * box.Height)];
                    float started = Time.realtimeSinceStartup;
                    while (CurrentCanvasBox(box))
                    {
                        try
                        {
                            GL.IssuePluginEvent(gpuRenderCallback, 1);
                            state = TexturePaintGpuNative.BrushBoxRead(handle, hits);
                        }
                        catch (Exception ex) { fallback = ex.Message; break; }
                        if (state == 1) break;
                        if (state < 0) { fallback = "GPU readback failed"; break; }
                        if (Time.realtimeSinceStartup - started >= 5f) { fallback = "GPU readback timed out"; break; }
                        yield return 0;
                    }
                }
                if (!CurrentCanvasBox(box)) yield break;
                if (state != 1) hits = CanvasBrushBoxCoverage(box.Width, box.Height, rectangles);
                Attempt(delegate {
                    ApplyBrushBoxMasks(new Dictionary<TexturePaintDocument, byte[]> { { box.Owner, hits } }, add, remove, box.Grouped);
                    lastBrushBoxEngine = state == 1 ? "GPU · 2D texture" : "CPU · " + fallback;
                });
            }
            finally
            {
                if (handle > 0) TexturePaintGpuNative.BrushBoxRelease(handle);
                if (pendingCanvasBrushBox == box) pendingCanvasBrushBox = null;
            }
        }
    }
}
