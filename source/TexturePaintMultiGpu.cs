using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        // gpuMain is shared with the flat-canvas path for the inspected texture.
        // The other images retain their own contexts between strokes. The list
        // contains only the contexts participating in this particular gesture.
        private readonly Dictionary<TexturePaintDocument,GpuPaintTarget> multiGpuExtras = new Dictionary<TexturePaintDocument,GpuPaintTarget>();
        private readonly List<GpuPaintTarget> multiGpuStrokeTargets = new List<GpuPaintTarget>();
        private MultiGpuGeometryBook multiGpuBook;
        private string multiGpuStatus = "";
        private float multiCommitStarted;

        private MultiPaintTarget FindSeamAnchor(TexturePaintDocument working)
        {
            return multiTargets.Find(part => part.Document == working && part.Visible && part.Renderer == target && part.Slot == slot) ??
                multiTargets.Find(part => part.Document == working && part.Visible);
        }

        private long MultiSeamFingerprint(TexturePaintDocument working, MultiPaintTarget anchor)
        {
            unchecked
            {
                long hash = 236732343L;
                hash = hash * 31 + anchor.Renderer.GetInstanceID();
                hash = hash * 31 + anchor.Slot;
                foreach (var part in multiTargets)
                {
                    if(part.Document!=working || !part.Renderer || !part.Original)continue;
                    hash=hash*31+part.Renderer.GetInstanceID();hash=hash*31+part.Slot;
                    hash=hash*31+TexturePaintGpuSeams.Fingerprint(part.Surface,part.Source,working.Width,working.Height,SeamOptions);
                }
                return hash;
            }
        }

        private Dictionary<Renderer,Dictionary<int,Material>> MultiSeamSlots(TexturePaintDocument working)
        {
            var selected=new Dictionary<Renderer,Dictionary<int,Material>>();
            foreach (var part in multiTargets)
            {
                if(part.Document!=working || !part.Renderer || !part.Original)continue;
                Dictionary<int,Material> slots;
                if(!selected.TryGetValue(part.Renderer,out slots))selected.Add(part.Renderer,slots=new Dictionary<int,Material>());
                slots[part.Slot]=part.Original;
            }
            return selected;
        }

        private void PrepareExtraGpuSeams(GpuPaintTarget item)
        {
            // Changing the padding setting or group membership releases contexts.
            if (!exportPadding) return;
            var part = FindSeamAnchor(item.Document);
            if (part == null) return;
            long fingerprint = MultiSeamFingerprint(item.Document, part);
            if (item.HasGroupSeams && item.GroupSeamFingerprint == fingerprint) return;
            string note;
            uint[] pairs=TexturePaintGpuSeams.BuildWithMaterials(part.Renderer,part.Slot,part.Original,part.Property,item.Document.Width,
                item.Document.Height,part.Surface,SeamOptions,out note,MultiSeamSlots(item.Document),MultiOriginalMaterial);
            item.ReadySequence=TexturePaintGpuNative.Check(item.Id,TexturePaintGpuNative.SetSeams(item.Id,pairs));
            item.Ready=false;item.HasGroupSeams=true;item.GroupSeamFingerprint=fingerprint;
        }

        private void ReleaseMultiGpuExtras()
        {
            multiGpuStrokeTargets.Clear();
            multiGpuBook = null;
            foreach (var entry in multiGpuExtras.Values)
            {
                var retiring = entry;
                RetireGpuTarget(ref retiring);
            }
            multiGpuExtras.Clear();
        }

        private void FallBackMultiGpu(Exception error)
        {
            ReleaseGpuTargets();
            gpuDecided = true;
            gpuFailed = !(error is NotSupportedException);
            gpuFallback = error.Message;
            multiGpuStatus = "CPU · " + error.Message;
            Message("Using CPU multi-mesh painting. " + error.Message);
        }

        private bool PrepareMultiGpu(bool useWrap, bool requireStableRound = false)
        {
            if (gpuDecided) return gpuStroke;
            gpuDecided = true;
            if (!preferGpu || gpuFailed)
            {
                multiGpuStatus = preferGpu ? "CPU · " + gpuFallback : "CPU selected";
                return false;
            }
            try
            {
                if (SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Direct3D11)
                    throw new NotSupportedException("Multi-mesh GPU painting needs Direct3D 11.");
                LoadGpuApi();
                if (requireStableRound && !TexturePaintGpuNative.SupportsStableRound)
                    throw new NotSupportedException("The GPU helper needs updating for fine round strokes. CPU painting keeps the brush width.");
                if(useWrap && !TexturePaintGpuNative.SupportsCoverageWrap)
                    throw new NotSupportedException("The installed GPU helper needs updating for surface-distance wrapping. The CPU keeps the same wrapped stroke.");
                if (!TexturePaintGpuNative.SupportsMultiMesh)
                    throw new NotSupportedException("The installed native paint helper does not support multi-mesh strokes.");
                if (useWrap && !TexturePaintGpuNative.SupportsMultiMeshWrap)
                    throw new NotSupportedException("The installed native paint helper does not support wrapping across joined meshes. The CPU will keep the same wrapped stroke.");
                var book = BuildMultiGpuGeometryBook(useWrap);
                long bytes = 0;
                int count = 0;
                foreach (var working in book.Documents)
                {
                    count++;
                    bytes += (long)working.Width * working.Height * 72 + (long)book.Scene.Length * 192 + book.PaintScene.ExtraBytes;
                }
                // A checked piece may have become hidden between strokes. A
                // resident hidden image still occupies memory on this device.
                foreach (var entry in multiGpuExtras)
                    if (!entry.Key.InStroke)
                        bytes += (long)TexturePaintGpuNative.Status(entry.Value.Id).GpuBytes;
                long available = PaintMemoryPreferences.Bytes;
                if (count == 0) throw new NotSupportedException("No selected texture is visible to this camera.");
                if (bytes > available)
                    throw new NotSupportedException("The checked textures need approximately "+Math.Ceiling(bytes/1048576d)+" MiB; the GPU painting allowance is "+PaintMemoryPreferences.MiB+" MiB. Adjust it in Painting engine options or use fewer/smaller textures.");

                // By Claude (0.43.46): a target that already holds this book's layout refits.
                pendingSceneLayout = book; pendingSceneVersion = 0;
                try {
                foreach (var working in book.Documents)
                {
                    GpuPaintTarget item;
                    if (working == document)
                    {
                        PrepareGpuTarget(ref gpuMain, working, book.PaintScene, book.Repeat(working));
                        item = gpuMain;
                    }
                    else
                    {
                        multiGpuExtras.TryGetValue(working,out item);
                        // PrepareGpuTarget can create an id before a later upload
                        // fails; retain it for render-thread cleanup in that case.
                        try { PrepareGpuTarget(ref item, working, book.PaintScene, book.Repeat(working)); }
                        finally { if (item != null) multiGpuExtras[working] = item; }
                    }
                    item.Stroke = item.Commit = 0;
                    multiGpuStrokeTargets.Add(item);
                }
                } finally { pendingSceneLayout = null; }
                multiGpuBook = book;
                gpuStroke = true;
                gpuFallback = "";
                multiGpuStatus = "GPU · " + count + (count == 1 ? " texture" : " textures");
                GL.IssuePluginEvent(gpuRenderCallback, 1);
                return true;
            }
            catch (Exception ex) { FallBackMultiGpu(ex); return false; }
        }

        private bool BeginReadyMultiGpuTargets()
        {
            // Start only after every participating image is resident. A failure
            // here can still replay these input samples on the CPU without loss.
            foreach (var item in multiGpuStrokeTargets)
                if (item.Stroke == 0 && !GpuTargetReady(item)) return false;
            foreach (var item in multiGpuStrokeTargets)
            {
                if (item.Stroke != 0) continue;
                int begin = TexturePaintGpuNative.Begin(item.Id);
                if (begin == -2) return false;
                item.Stroke = TexturePaintGpuNative.Check(item.Id,begin);
            }
            return true;
        }

        private IEnumerable<int> RunMultiSamples(List<PaintSample> samples, Color color, int bits, float flow, float opacity,
            float softness, bool erase, TextureBrushShape shape, bool originalColors,bool wrap,float maximumBend,int blur=0,
            bool fitStamp=false,float stampAspect=1f)
        {
            if ((blur==0 || TexturePaintGpuNative.SupportsGpuBlur) && TexturePaintGpuNative.PaintsShape(shape) && PrepareMultiGpu(wrap,samples[0].StableRound)) // By Claude (0.43.56): Blur on the GPU with helper 2026-11-15d
            {
                float started = Time.realtimeSinceStartup;
                while (gpuStroke)
                {
                    bool ready = false;
                    try
                    {
                        ready = BeginReadyMultiGpuTargets();
                        if (!ready && Time.realtimeSinceStartup - started > 10f)
                            throw new InvalidOperationException("The graphics card did not finish preparing the selected textures.");
                    }
                    catch (Exception ex)
                    {
                        if (gpuSubmitted) throw;
                        FallBackMultiGpu(ex);
                    }
                    if (ready || !gpuStroke) break;
                    yield return 0;
                }
            }
            if (!gpuStroke)
            {
                foreach (int work in RunMultiCpuSamples(samples,color,bits,flow,opacity,softness,erase,shape,originalColors,wrap,maximumBend,blur,fitStamp,stampAspect))
                    yield return work;
                yield break;
            }
            foreach (var sample in samples)
            {
                MultiWrapGeometry.PreparedPatch patch = null;
                if (wrap)
                {
                    var prepared = new MultiStampPatch();
                    foreach (int work in PrepareMultiStampPatch(multiGpuBook.WrapGeometry, sample, shape, maximumBend, fitStamp, stampAspect, prepared))
                        yield return work;
                    if (prepared.Cancelled) yield break;
                    patch = prepared.Patch;
                }
                foreach (var item in multiGpuStrokeTargets)
                {
                    var packets = multiGpuBook.Dab(item.Document,sample.Hit,sample.Radius,sample.Right,sample.Up,shape,sample.View,patch);
                    foreach (int work in SubmitGpuPacket(item,packets,sample,color,bits,flow,opacity,softness,erase,false,shape,
                        wrap,item.Repeat,originalColors,128u,patch==null?null:patch.Patch,blur,blur>0?MultiTexelMask(item.Document):null)) yield return work;
                }
            }
        }

        // By Claude (0.43.56): Blur's surface mask for one texture in multi-mesh painting: the
        // texels of every visible checked piece that uses this texture. Rebuilt only when one
        // of those pieces' masks changes.
        private sealed class MultiTexelMaskCache { internal uint[] Union; internal readonly List<uint[]> Parts = new List<uint[]>(); }
        private readonly Dictionary<TexturePaintDocument, MultiTexelMaskCache> multiTexelMasks = new Dictionary<TexturePaintDocument, MultiTexelMaskCache>();
        private readonly List<uint[]> multiTexelMaskParts = new List<uint[]>();
        private uint[] MultiTexelMask(TexturePaintDocument working)
        {
            multiTexelMaskParts.Clear();
            foreach (var target in multiTargets)
                if (target.Visible && target.Document == working && target.Surface != null && target.Surface.Surface != null)
                    multiTexelMaskParts.Add(target.Surface.PaintedTexelMask(working.Width, working.Height));
            if (multiTexelMaskParts.Count == 0) return null;
            MultiTexelMaskCache cache;
            if (!multiTexelMasks.TryGetValue(working, out cache)) multiTexelMasks.Add(working, cache = new MultiTexelMaskCache());
            bool same = cache.Union != null && cache.Parts.Count == multiTexelMaskParts.Count;
            for (int i = 0; same && i < multiTexelMaskParts.Count; i++) same = ReferenceEquals(cache.Parts[i], multiTexelMaskParts[i]);
            if (same) return cache.Union;
            if (multiTexelMaskParts.Count == 1) cache.Union = multiTexelMaskParts[0];
            else
            {
                var union = new uint[multiTexelMaskParts[0].Length];
                foreach (var part in multiTexelMaskParts) for (int i = 0; i < union.Length && i < part.Length; i++) union[i] |= part[i];
                cache.Union = union;
            }
            cache.Parts.Clear(); cache.Parts.AddRange(multiTexelMaskParts);
            return cache.Union;
        }

        private bool FinishMultiGpuStroke()
        {
            if(!gpuCommitting){multiCommitStarted=Time.realtimeSinceStartup;gpuCommitting=true;}
            foreach (var item in multiGpuStrokeTargets)
            {
                if (item.Commit != 0) continue;
                int commit = TexturePaintGpuNative.Commit(item.Id,item.Stroke);
                if (commit == -2) return WaitForMultiReadback();
                item.Commit = TexturePaintGpuNative.Check(item.Id,commit);
            }
            foreach (var item in multiGpuStrokeTargets)
                if (!GpuReadbackReady(item)) return WaitForMultiReadback();
            // No document commits history until ALL imports have succeeded.
            // PumpJobs calls CancelJobs on failure, restoring every open stroke.
            foreach (var item in multiGpuStrokeTargets) ImportGpuResult(item);
            multiHistory.Commit();
            foreach (var item in multiGpuStrokeTargets) item.Revision = item.Document.GpuRevision;
            multiGpuStrokeTargets.Clear(); multiGpuBook=null;
            gpuStroke = gpuCommitting = gpuDecided = false;
            lastInspect = -1; nextUpload = 0;
            return true;
        }

        private bool WaitForMultiReadback()
        {
            if(Time.realtimeSinceStartup-multiCommitStarted>20f)
                throw new InvalidOperationException("The graphics card did not finish returning the stroke. Its changes were cancelled.");
            return false;
        }
    }
}
