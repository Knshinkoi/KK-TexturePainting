using System;
using System.Collections.Generic;
using System.Threading;
using UnityEngine;

namespace ClothingFitPreview
{
    // A work item publishes Result/Error before IsCompleted. The worker sees
    // only a private geometry snapshot; it never paints or calls Unity APIs.
    internal sealed class TexturePaintStampFitWork
    {
        internal readonly TexturePaintStampFitRequest Request;
        internal volatile bool IsCompleted;
        internal volatile bool IsCancelled;
        internal TexturePaintWrapPatch Result;
        internal Exception Error;

        internal TexturePaintStampFitWork(TexturePaintStampFitRequest request) { Request = request; }
        internal void Cancel() { IsCancelled = true; }
    }

    // At most one calculation and one pending request per owner. Hover may
    // replace its pending request; stroke dispatch submits one at a time and
    // waits in the existing paint queue, preserving impression/undo order.
    internal sealed class TexturePaintStampFitWorker : IDisposable
    {
        private readonly object gate = new object();
        private TexturePaintStampFitWork pending, active;
        private bool running, disposed;

        internal TexturePaintStampFitWork Queue(TexturePaintStampFitRequest request)
        {
            if (request == null) throw new ArgumentNullException("request");
            var work = new TexturePaintStampFitWork(request);
            lock (gate)
            {
                if (disposed) { work.Cancel(); work.IsCompleted = true; return work; }
                if (pending != null) { pending.Cancel(); pending.IsCompleted = true; }
                pending = work;
                if (!running)
                {
                    running = true;
                    try
                    {
                        if (!ThreadPool.QueueUserWorkItem(Run))
                            throw new InvalidOperationException("The image wrapping worker could not be started.");
                    }
                    catch (Exception error)
                    {
                        running = false; pending = null;
                        work.Error = error; work.IsCompleted = true;
                    }
                }
            }
            return work;
        }

        internal void Cancel()
        {
            lock (gate) CancelLocked();
        }

        private void CancelLocked()
        {
            if (active != null) active.Cancel();
            if (pending != null) { pending.Cancel(); pending.IsCompleted = true; pending = null; }
        }

        private void Run(object ignored)
        {
            for (;;)
            {
                TexturePaintStampFitWork work;
                lock (gate)
                {
                    if (disposed || pending == null) { running = false; return; }
                    work = pending; pending = null; active = work;
                }
                try
                {
                    if (!work.IsCancelled)
                    {
                        TexturePaintWrapPatch result = work.Request.Solve(delegate { return work.IsCancelled; });
                        if (!work.IsCancelled) work.Result = result;
                    }
                }
                catch (Exception error) { work.Error = error; }
                finally
                {
                    work.IsCompleted = true;
                    lock (gate) { if (ReferenceEquals(active, work)) active = null; }
                }
            }
        }

        public void Dispose()
        {
            // No main-thread join: the cancelled calculation owns all of its
            // data and simply retires when it reaches its next cancellation check.
            lock (gate) { disposed = true; CancelLocked(); }
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private readonly TexturePaintStampFitWorker stampFitWorker = new TexturePaintStampFitWorker();
        private bool stampFitStrokeEnabled, stampFitFailureLogged;
        private int stampFitGeneration;

        private bool CanFitImageStamp
        {
            get
            {
                return wrapSurface && brushShape != null && (tool == 0 || tool == 1) &&
                    !Spraying && !IsNormalTarget &&
                    !canvasStroke && !UvEditing && placement == null && document != null &&
                    !document.IsNormalMap &&
                    (PaintAcrossCheckedMeshes || !(paintOvertex1 && mode == 0 && !mainTransparency && document.Companion != null));
            }
        }

        private void BeginStampFitStroke()
        {
            ++stampFitGeneration;
            stampFitWorker.Cancel();
            stampFitStrokeEnabled = alternativeStampWrapping && CanFitImageStamp;
            stampFitFailureLogged = false;
        }

        private void CancelStampFitJobs()
        {
            ++stampFitGeneration;
            stampFitStrokeEnabled = false;
            stampFitWorker.Cancel();
            CancelStampFitHover();
        }

        private sealed class StampFitOutcome
        {
            internal TexturePaintWrapPatch Patch;
            internal bool Cancelled;
        }

        // A pending stamp may outlive a pose refresh, target switch or layer
        // replacement. Never apply its finished map to the new receiver.
        private sealed class StampFitTarget
        {
            private readonly TexturePaintSurface geometry;
            private readonly BrushSurface captured;
            private readonly int revision;
            private readonly Vector3[] positions;
            private readonly int[] indices;
            private readonly Vector2[] uv;
            private readonly TexturePaintDocument document;
            private readonly TexturePaintLayer layer;

            internal StampFitTarget(TexturePaintSurface surface, TexturePaintDocument edits)
            {
                geometry=surface; captured=surface.Surface; revision=captured.Revision;
                positions=surface.Positions; indices=surface.Triangles; uv=surface.UV;
                document=edits; layer=edits.Active;
            }

            internal bool Matches(TexturePaintSurface surface, TexturePaintDocument edits)
            {
                return surface==geometry && edits==document && edits.Active==layer &&
                    captured==surface.Surface && captured.Revision==revision &&
                    positions==surface.Positions && indices==surface.Triangles && uv==surface.UV;
            }
        }

        private static TexturePaintStampFitRequest CaptureStampFit(TexturePaintSurface owner, TexturePaintSurface.Hit hit,
            float size, Vector3 right, Vector3 up, float bend, TextureBrushShape shape, float aspect, MultiWrapGeometry shared)
        {
            return shared == null
                ? TexturePaintStampFitRequest.Capture(owner, hit, size, right, up, bend, shape, aspect)
                : shared.CaptureStampFit(owner, hit, size, right, up, bend, shape, aspect);
        }

        private IEnumerable<int> PrepareImageStampFit(TexturePaintSurface geometry, PaintSample sample,
            TextureBrushShape shape, float aspect, float maximumBend, StampFitOutcome outcome, MultiWrapGeometry shared = null)
        {
            int generation = stampFitGeneration;
            // Stop speculative work while painting. Keep both completed results
            // so the primary dab and its mirrored dab can each use an exact match.
            directStampFitHover.DiscardUnfinished();
            mirroredStampFitHover.DiscardUnfinished();
            TexturePaintWrapPatch cached;
            if (TryTakeStampHoverPatch(directStampFitHover, geometry, sample.Hit, sample.Radius,
                    sample.Right, sample.Up, maximumBend, shape, aspect, shared, out cached) ||
                TryTakeStampHoverPatch(mirroredStampFitHover, geometry, sample.Hit, sample.Radius,
                    sample.Right, sample.Up, maximumBend, shape, aspect, shared, out cached))
            {
                outcome.Patch = cached;
                yield break;
            }

            TexturePaintStampFitRequest request = null;
            try
            {
                request = CaptureStampFit(geometry, sample.Hit, sample.Radius,
                    sample.Right, sample.Up, maximumBend, shape, aspect, shared);
            }
            catch (Exception error) { LogStampFitFailure(error); }
            if (request == null) yield break;

            TexturePaintStampFitWork work = stampFitWorker.Queue(request);
            try
            {
                while (!work.IsCompleted)
                {
                    if (generation != stampFitGeneration || disposed) { outcome.Cancelled = true; yield break; }
                    // Current==0 yields the whole frame, so a slow map cannot
                    // spin inside PumpJobs' six-millisecond painting budget.
                    yield return 0;
                }
                if (work.IsCancelled || generation != stampFitGeneration || disposed)
                { outcome.Cancelled = true; yield break; }
                if (work.Error != null) LogStampFitFailure(work.Error);
                outcome.Patch = work.Result;
            }
            finally { work.Cancel(); }
        }

        private void LogStampFitFailure(Exception error)
        {
            if (stampFitFailureLogged) return;
            stampFitFailureLogged = true;
            Debug.LogWarning("Clothing Fit: alternative image stamp wrapping used the usual method for an impression. " + error);
        }
    }
}
