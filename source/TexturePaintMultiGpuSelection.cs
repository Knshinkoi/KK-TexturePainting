using System;
using System.Collections.Generic;
using UnityEngine;
using Native = ClothingFitPreview.TexturePaintGpuNative;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class CheckedSelectionTarget
        {
            internal GpuPaintTarget Gpu;
            internal byte[] Working;
            internal uint[] Known, Read;
            internal bool Uploaded, Touched;
            internal int Request;
        }

        private MultiGpuGeometryBook selectionBook;
        private List<CheckedSelectionTarget> selectionTargets;
        private Dictionary<MultiPaintTarget,MultiGpuGeometryBook.Target> selectionReceivers;
        private int selectionLayers;
        private GpuSmearBlockers selectionBlockers;
        private bool selectionCpuOnly;
        private List<PaintSample> pendingSelectionDabs;

        private void EndMultiSelectionGpu()
        {
            selectionBook = null;
            selectionTargets = null;
            selectionReceivers = null;
            selectionBlockers = null;
            selectionCpuOnly = false;
            pendingSelectionDabs = null;
        }

        private void QueueMultiSelectionDabs(List<PaintSample> samples)
        {
            if (samples.Count == 0 || multiBrushEdits == null) return;
            // Merge input received while a previous group is waiting for its readback.
            // Keep a bound on each batch so a long drag still updates the visible selection.
            if (pendingSelectionDabs != null && pendingSelectionDabs.Count + samples.Count <= 256)
            {
                pendingSelectionDabs.AddRange(samples);
                return;
            }
            pendingSelectionDabs = samples;
            jobs.Enqueue(RunMultiSelectionDabs(samples).GetEnumerator());
        }

        private IEnumerable<int> RunMultiSelectionDabs(List<PaintSample> samples)
        {
            if (pendingSelectionDabs == samples) pendingSelectionDabs = null;
            if (!selectionCpuOnly && preferGpu && !gpuSelectionBroken && !gpuFailed)
            {
                using (var job = RunCheckedSelectionGpu(samples).GetEnumerator())
                {
                    while (true)
                    {
                        bool more;
                        try { more = job.MoveNext(); }
                        catch (Exception error)
                        {
                            // No document receives this batch until every touched GPU target has
                            // returned its bits. Earlier confirmed batches are already in the masks.
                            if (selectionTargets != null) ReleaseGpuTargets();
                            EndMultiSelectionGpu();
                            selectionCpuOnly = true;
                            multiGpuStatus = "CPU · Brush selection · " + error.Message;
                            break;
                        }
                        if (!more) yield break;
                        yield return job.Current;
                    }
                }
            }
            else if (!selectionCpuOnly)
            {
                selectionCpuOnly = true;
                multiGpuStatus = "CPU · Brush selection" + (preferGpu ? " · GPU unavailable" : "");
            }
            foreach (int step in RasterMultiSelection(samples)) yield return step;
        }

        private void PrepareCheckedSelectionGpu()
        {
            if (SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Direct3D11)
                throw new NotSupportedException("GPU brush selection needs Direct3D 11.");
            LoadGpuApi();
            if (!Native.SupportsMultiSelection)
                throw new NotSupportedException("The installed helper uses CPU brush selection for checked meshes.");

            var book = BuildMultiGpuGeometryBook(false);
            selectionReceivers = new Dictionary<MultiPaintTarget,MultiGpuGeometryBook.Target>();
            selectionLayers = multiViewLayers;
            foreach (var part in multiViewTargets)
                if (part.Visible) selectionReceivers.Add(part, new MultiGpuGeometryBook.Target(part.Document,part.Surface));
            selectionBlockers = new GpuSmearBlockers(multiBlockers);
            CheckSelectionReceivers();
            var eligible = new HashSet<TexturePaintDocument>(book.Documents);
            long gpuBytes = (long)GpuWorkspaceBytes(), workingBytes = 0;
            foreach (var edit in multiBrushEdits)
            {
                var doc = edit.Document;
                if (!eligible.Contains(doc)) continue;
                long pixels = (long)doc.Width * doc.Height;
                GpuPaintTarget resident;
                if (doc == document) resident = gpuMain;
                else multiGpuExtras.TryGetValue(doc, out resident);
                long existing = resident == null ? 0L : (long)Native.Status(resident.Id).GpuBytes;
                long expected = pixels * (doc.IsNormalMap ? 77L : 73L) + (long)book.Scene.Length * 192 + book.PaintScene.ExtraBytes + GuideAndChannelGpuBytes(doc);
                gpuBytes += Math.Max(0L, expected - existing);
                workingBytes += ((pixels + 31) / 32) * 8;
            }
            if (gpuBytes > PaintMemoryPreferences.Bytes || !AllowWorkspaceGrowth(workingBytes))
                throw new NotSupportedException("These masks exceed the available painting memory.");

            selectionBook = book;
            selectionTargets = new List<CheckedSelectionTarget>();
            gpuSelectionSyncedMask = null; // gpuMain's selection bits now belong to this group.
            preparingSelection = true;
            pendingSceneLayout = book;
            pendingSceneVersion = 0;
            try
            {
                foreach (var edit in multiBrushEdits)
                {
                    var doc = edit.Document;
                    if (!eligible.Contains(doc)) continue;
                    var gpu = PrepareCheckedGpuTarget(doc, book.PaintScene, book.Repeat(doc));
                    int words = (doc.Width * doc.Height + 31) / 32;
                    var targetBits = new CheckedSelectionTarget { Gpu = gpu, Working = doc.ColorSelectionMask,
                        Known = new uint[words], Read = new uint[words] };
                    if (doc.ColorSelectionCount != 0) PackSelection(targetBits.Working, targetBits.Known);
                    selectionTargets.Add(targetBits);
                }
            }
            finally { pendingSceneLayout = null; preparingSelection = false; }
            GL.IssuePluginEvent(gpuRenderCallback, 1);
        }

        private void CheckSelectionReceivers()
        {
            int count = 0;
            foreach (var item in multiTargets)
            {
                if (item.Document == null || item.Surface == null || item.Surface.Surface == null || !item.Visible) continue;
                MultiGpuGeometryBook.Target captured;
                if (!selectionReceivers.TryGetValue(item,out captured) || captured.Document != item.Document || captured.Surface != item.Surface)
                    throw new NotSupportedException("A checked surface is outside the captured camera view.");
                count++;
            }
            if (count != selectionReceivers.Count || selectionLayers != multiViewLayers)
                throw new NotSupportedException("A checked surface changed during the selection.");
            if (!selectionBlockers.Matches(multiBlockers))
                throw new NotSupportedException("A blocking mesh changed visibility.");
        }

        private void WaitForSelectionGpu(float started, GpuPaintTarget target)
        {
            if (Native.Status(target.Id).Failed != 0) throw new InvalidOperationException(Native.Error(target.Id));
            if (Time.realtimeSinceStartup - started > 15f)
                throw new InvalidOperationException("The GPU did not return the brush selection in time.");
            GL.IssuePluginEvent(gpuRenderCallback, 1);
        }

        private IEnumerable<int> RunCheckedSelectionGpu(List<PaintSample> samples)
        {
            if (selectionBook == null) PrepareCheckedSelectionGpu();
            CheckSelectionReceivers();
            bool touched = false;
            foreach (var entry in selectionTargets)
            {
                var gpu = entry.Gpu; var doc = gpu.Document;
                if (!ReferenceEquals(doc.ColorSelectionMask, entry.Working))
                    throw new InvalidOperationException("A checked selection changed during the stroke.");
                entry.Touched = false;
                foreach (var sample in samples)
                {
                    var triangles = selectionBook.SelectionDab(doc, sample.Hit, sample.Radius, sample.View);
                    if (triangles.Length == 0) continue;
                    float start = Time.realtimeSinceStartup;
                    if (!entry.Uploaded)
                    {
                        int upload;
                        while ((upload = Native.SetSelectionTarget(gpu.Id, doc.ColorSelectionCount == 0 ? null : entry.Known)) == -2)
                        { WaitForSelectionGpu(start, gpu); yield return 0; }
                        gpu.SelectionSequence = Native.Check(gpu.Id, upload);
                        entry.Uploaded = true;
                    }
                    var brush = new Native.Parameters { Width = (uint)doc.Width, Height = (uint)doc.Height,
                        TriangleCount = (uint)triangles.Length, Channels = 15, Mode = brushSelectionErasing ? 6u : 5u,
                        Flags = 128u | (gpu.Repeat ? 4u : 0u), Hit = sample.Hit.Point, Normal = sample.Hit.Normal,
                        View = sample.View, Radius = sample.Radius, DepthLimit = sample.Radius * .45f,
                        VisibilityTolerance = Mathf.Max(.000015f, sample.Radius * .001f), Flow = 1, Opacity = 1 };
                    int result;
                    while ((result = Native.SelectDab(gpu.Id, triangles, triangles.Length, ref brush)) == -2)
                    { WaitForSelectionGpu(start, gpu); yield return 0; }
                    Native.Check(gpu.Id, result);
                    entry.Touched = touched = true;
                    yield return 1;
                }
                if (entry.Touched)
                {
                    float start = Time.realtimeSinceStartup;
                    while ((entry.Request = Native.RequestSelection(gpu.Id)) == -2)
                    { WaitForSelectionGpu(start, gpu); yield return 0; }
                    Native.Check(gpu.Id, entry.Request);
                }
            }
            if (!touched) yield break;
            GL.IssuePluginEvent(gpuRenderCallback, 1);
            float readStart = Time.realtimeSinceStartup;
            foreach (var entry in selectionTargets)
            {
                if (!entry.Touched) continue;
                while (Native.SelectionSequence(entry.Gpu.Id) < entry.Request)
                { WaitForSelectionGpu(readStart, entry.Gpu); yield return 0; }
                if (Native.CopySelection(entry.Gpu.Id, entry.Read) != entry.Request)
                    throw new InvalidOperationException("A brush selection readback was replaced.");
            }
            // Group publication never yields. CPU fallback only replays an unpublished batch.
            CheckSelectionReceivers();
            foreach (var entry in selectionTargets)
                if (entry.Touched && !ReferenceEquals(entry.Gpu.Document.ColorSelectionMask, entry.Working))
                    throw new InvalidOperationException("A checked selection changed during readback.");
            foreach (var entry in selectionTargets)
                if (entry.Touched) ApplyGpuSelection(entry.Gpu.Document, entry.Known, entry.Read);
            multiGpuStatus = "GPU · Brush selection (GPU surface lookup)";
            colorDisplayDirty = true;
        }
    }
}
