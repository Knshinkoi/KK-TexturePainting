using System;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.97): GPU warm-up. The first stroke on a texture used to prepare the
    // GPU target on the click: copy every layer to the graphics card, build the scene of
    // the painted mesh and the meshes that can hide it, and wait for the card. Now that
    // happens once while the brush rests over the model (a paint tool chosen, nothing
    // running), so the first click only does the quick refresh later strokes already do.
    // It prepares exactly what the first stroke would (same memory, just earlier), and
    // runs again after the targets were released (another mesh, texture, mode or engine).
    internal sealed partial class TexturePaintingPanel
    {
        private object gpuWarmDocument, gpuWarmTarget;
        private bool gpuWarmMulti, gpuWarmWrap;
        private int gpuWarmCount = -1;
        private float gpuWarmHoverSince = -1f, gpuWarmNextTry;

        private bool GpuWarmToolChosen
        { get { return tool == 0 || tool == 1 || tool == 5 || (tool == 4 && !PaintAcrossCheckedMeshes); } }

        private void TickGpuWarmUp()
        {
            if (!active || !enabled || !CanEditTarget || !textureGeometryReady || document == null || surface == null ||
                !preferGpu || gpuFailed || Busy || gesture || finishStroke || multiHistory.IsOpen || document.InStroke ||
                !GpuWarmToolChosen || !hasHover || UvEditing || placement != null || canvasStroke)
            { gpuWarmHoverSince = -1f; return; }
            float now = Time.realtimeSinceStartup;
            if (gpuWarmHoverSince < 0f) gpuWarmHoverSince = now;
            // The brush rests over the model for a moment, so a quick pass over it does nothing.
            if (now - gpuWarmHoverSince < .25f || now < gpuWarmNextTry) return;
            int count = PaintAcrossCheckedMeshes ? multiTargets.Count : 0;
            // Already prepared for this texture and mode (gpuMain is null again once released).
            // A warm-up that fell back to CPU is not repeated; the stroke decides as before.
            if (ReferenceEquals(gpuWarmDocument, document) && gpuWarmMulti == PaintAcrossCheckedMeshes && gpuWarmWrap == wrapSurface && gpuWarmCount == count &&
                ReferenceEquals(gpuWarmTarget, gpuMain)) return;
            gpuWarmNextTry = now + 2f;
            try
            {
                if (PaintAcrossCheckedMeshes) PrepareMultiGpu(wrapSurface); // the same scene the stroke asks for
                else TryPrepareGpu(PrepareCompanion());
                if (gpuMain != null) GL.IssuePluginEvent(gpuRenderCallback, 1);
            }
            catch (Exception) { } // the stroke reports the same problem when it starts
            finally
            {
                // Only the GPU images and scene stay prepared; the stroke itself starts fresh.
                gpuStroke = false; gpuDecided = false; gpuCommitting = false; gpuSubmitted = false;
                multiGpuBook = null; multiGpuStrokeTargets.Clear();
                if (gpuMain != null) { gpuMain.Stroke = 0; gpuMain.Commit = 0; }
                if (gpuLinked != null) { gpuLinked.Stroke = 0; gpuLinked.Commit = 0; }
                gpuWarmDocument = document; gpuWarmMulti = PaintAcrossCheckedMeshes; gpuWarmWrap = wrapSurface; gpuWarmCount = count; gpuWarmTarget = gpuMain;
            }
        }
    }
}
