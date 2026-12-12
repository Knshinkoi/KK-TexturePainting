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
        private GpuSmearPackets multiSmearPackets;
        private GpuSmearLookup multiSmearLookup;
        private bool useSmearLookup;
        private long smearLookupHeadroom;
        private string multiGpuStatus = "";
        private float multiCommitStarted;

        private MultiPaintTarget FindSeamAnchor(TexturePaintDocument working)
        {
            var first = multiTargets.Find(part => part.Document == working && part.Visible);
            if (first == null) return null;
            var garment = PaddingGarmentRoot(first.Renderer);
            if (garment && !multiTargets.Exists(part => part.Document == working && part.Renderer && part.Original &&
                PaddingGarmentRoot(part.Renderer) != garment))
                return first; // The entire checked garment owns this layout regardless of 2D focus.
            return multiTargets.Find(part => part.Document == working && part.Visible && part.Renderer == target && part.Slot == slot) ?? first;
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

        private uint[] BuildMultiDocumentSeams(TexturePaintDocument working, MultiPaintTarget anchor, out string note)
        {
            return TexturePaintGpuSeams.BuildWithSharedLayouts(anchor.Renderer, anchor.Slot, anchor.Original, anchor.Property,
                working.Width, working.Height, anchor.Surface, SeamOptions, out note, MultiSeamSlots(working), MultiOriginalMaterial,
                (renderer, materialSlot) =>
                {
                    var part = FindMultiTarget(renderer, materialSlot);
                    return part != null && part.Document == working ? part.Surface : null;
                });
        }

        private uint[] DirectSkinStrokeSeams(TexturePaintDocument working)
        {
            if (!exportPadding || working.Active.SkinSource == SkinLayerSource.None || working.Active.IsMask ||
                working.Property == ClothingMaskProperty) return null;
            if (working == document)
            {
                if (surface == null) return null;
                EnsureGpuSeams();
                return gpuSeamPairs;
            }
            var anchor = FindSeamAnchor(working);
            if (anchor == null || anchor.Surface == null) return null;
            long fingerprint = MultiSeamFingerprint(working, anchor);
            if (anchor.SkinStrokePairs == null || anchor.SkinStrokeFingerprint != fingerprint || anchor.SkinStrokePadVersion != referencePadVersion)
            {
                string note;
                anchor.SkinStrokePairs = BuildMultiDocumentSeams(working, anchor, out note);
                anchor.SkinStrokeFingerprint = fingerprint;
                anchor.SkinStrokePadVersion = referencePadVersion;
            }
            return anchor.SkinStrokePairs;
        }

        private static int BeginGpuTargetStroke(GpuPaintTarget item)
        {
            return item.Document.HasSkinStrokeSeams ? TexturePaintGpuNative.BeginSkinStroke(item.Id) : TexturePaintGpuNative.Begin(item.Id);
        }

        private void PrepareExtraGpuSeams(GpuPaintTarget item)
        {
            // Changing the padding setting or group membership releases contexts.
            if (!exportPadding || item.Document.Property == ClothingMaskProperty) return;
            var part = FindSeamAnchor(item.Document);
            if (part == null) return;
            long fingerprint = MultiSeamFingerprint(item.Document, part);
            bool layerPriority = item.Document.UsesLayerPriorityPadding;
            if (item.HasGroupSeams && item.GroupSeamFingerprint == fingerprint && item.LayerPriorityPadding == layerPriority) return;
            string note;
            uint[] pairs=part.SkinStrokePairs != null && part.SkinStrokeFingerprint == fingerprint && part.SkinStrokePadVersion == referencePadVersion
                ? part.SkinStrokePairs : BuildMultiDocumentSeams(item.Document,part,out note);
            item.ReadySequence=TexturePaintGpuNative.Check(item.Id,TexturePaintGpuNative.SetSeams(item.Id,pairs,layerPriority));
            item.Ready=false;item.HasGroupSeams=true;item.GroupSeamFingerprint=fingerprint;
            item.LayerPriorityPadding=layerPriority;
        }

        private void ReleaseMultiGpuExtras()
        {
            ClearMultiCloneSource();
            multiSmearPackets = null;
            multiSmearLookup = null;
            multiSmearBlockers = null;
            useSmearLookup = false;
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
            gpuFallback = GpuFallbackText(error, true); // By Claude (0.50.220): names the meshes when the mask buffer is full
            multiGpuStatus = "CPU · " + error.Message;
            Message("Using CPU multi-mesh painting. " + gpuFallback);
        }

        private GpuPaintTarget PrepareCheckedGpuTarget(TexturePaintDocument working, PaintGpuScene scene, bool repeat)
        {
            if (working == document)
            {
                PrepareGpuTarget(ref gpuMain, working, scene, repeat);
                return gpuMain;
            }
            GpuPaintTarget item;
            multiGpuExtras.TryGetValue(working, out item);
            // A failed upload can still own a native context that needs render-thread cleanup.
            try { PrepareGpuTarget(ref item, working, scene, repeat); }
            finally { if (item != null) multiGpuExtras[working] = item; }
            return item;
        }

        private bool PrepareMultiGpu(bool useWrap, bool requireStableRound = false, bool requireLining = false, bool smear = false, DrawingSession guided = null)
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
                if (smear && !TexturePaintGpuNative.SupportsGroupedSmear)
                    throw new NotSupportedException("The installed GPU helper predates multimesh Smear.");
                if(requireLining && !TexturePaintGpuNative.SupportsLining) throw new NotSupportedException("The installed GPU helper predates lining painting. Using CPU painting for this stroke.");
                CheckCloneGpuSupport();
                if (requireStableRound && !TexturePaintGpuNative.SupportsStableRound)
                    throw new NotSupportedException("The GPU helper needs updating for fine round strokes. CPU painting keeps the brush width.");
                if(useWrap && !TexturePaintGpuNative.SupportsCoverageWrap)
                    throw new NotSupportedException("The installed GPU helper needs updating for surface-distance wrapping. The CPU keeps the same wrapped stroke.");
                if (!TexturePaintGpuNative.SupportsMultiMesh)
                    throw new NotSupportedException("The installed native paint helper does not support multi-mesh strokes.");
                if (useWrap && !TexturePaintGpuNative.SupportsMultiMeshWrap)
                    throw new NotSupportedException("The installed native paint helper does not support wrapping across joined meshes. The CPU will keep the same wrapped stroke.");
                MultiGpuGeometryBook book = null;
                useSmearLookup = smear && TexturePaintGpuNative.SupportsSmearLookup;
                if (useSmearLookup)
                {
                    // The local donor ray needs to distinguish individual meshes even in a wrapped stroke.
                    try
                    {
                        book = BuildMultiGpuGeometryBook(false);
                        multiSmearBlockers = new GpuSmearBlockers(multiBlockers);
                    }
                    catch (NotSupportedException) { useSmearLookup = false; }
                }
                else if (!smear) book = BuildMultiGpuGeometryBook(useWrap,guided);
                var textures = new Dictionary<TexturePaintDocument,bool>();
                if (smear)
                {
                    foreach (var targetPart in multiViewTargets)
                        if (targetPart.Visible && targetPart.Document != null && targetPart.Surface != null && targetPart.Surface.Surface != null)
                            textures[targetPart.Document] = targetPart.Surface.Repeat;
                    if (textures.Count > GpuSmearPackets.MaxContexts)
                        throw new NotSupportedException("Multimesh GPU Smear supports up to 256 separate textures per stroke.");
                }
                else foreach (var working in book.Documents) textures.Add(working, book.Repeat(working));
                long bytes = 0;
                int count = textures.Count;
                foreach (var working in textures.Keys)
                {
                    if (runningClone != null && book != null) bytes += CloneScratchBytes + (long)book.Scene.Length * 32;
                    long workingBytes = (long)working.Width * working.Height * (smear && working.IsNormalMap ? 76 : 72) + GuideAndChannelGpuBytes(working);
                    if (book != null) workingBytes += (long)book.Scene.Length * 192 + book.PaintScene.ExtraBytes;
                    bytes += workingBytes;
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

                smearLookupHeadroom = available - bytes;
                // By Claude (0.43.46): a target that already holds this book's layout refits.
                pendingSceneLayout = book; pendingSceneVersion = 0;
                try {
                foreach (var texture in textures)
                {
                    var working = texture.Key;
                    var scene = book == null ? default(PaintGpuScene) : book.PaintScene;
                    var item = PrepareCheckedGpuTarget(working, scene, texture.Value);
                    item.Stroke = item.Commit = 0;
                    multiGpuStrokeTargets.Add(item);
                }
                } finally { pendingSceneLayout = null; }
                multiGpuBook = book;
                gpuStroke = true;
                gpuFallback = "";
                multiGpuStatus = smear ? (useSmearLookup ? "GPU · Smear (GPU surface lookup)" : "GPU · Smear (CPU surface lookup)") :
                    "GPU · " + count + (count == 1 ? " texture" : " textures");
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
                int begin = BeginGpuTargetStroke(item);
                if (begin == -2) return false;
                item.Stroke = TexturePaintGpuNative.Check(item.Id,begin);
            }
            return true;
        }

        private IEnumerable<int> RunMultiSamples(List<PaintSample> samples, Color color, int bits, float flow, float opacity,
            float softness, bool erase, TextureBrushShape shape, bool originalColors,bool wrap,float maximumBend,int blur=0,
            bool fitStamp=false,float stampAspect=1f,bool smear=false)
        {
            bool liningEnabled=samples[0].LiningMaximum > 0f;
            bool canPrepare = smear ? !liningEnabled : (blur==0 || TexturePaintGpuNative.SupportsGpuBlur) && TexturePaintGpuNative.PaintsShape(shape);
            if (canPrepare && PrepareMultiGpu(!smear && wrap, !smear && samples[0].StableRound, liningEnabled, smear))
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
            if (smear && gpuStroke && useSmearLookup && TexturePaintGpuNative.PaintsShape(shape))
            {
                bool joined = !multiViewTargets.Exists(t => t.Document != null && t.Document.IsNormalMap);
                var geometry = SmearGeometry(samples,wrap,joined);
                for (int index = 0; index < samples.Count; index++)
                {
                    var sample = samples[index];
                    if (sample.Delta.sqrMagnitude < 1e-14f) continue;
                    using (var job = SubmitSmearLookup(sample,geometry,joined,color,bits,flow,opacity,softness,
                        shape,originalColors,wrap,maximumBend,fitStamp,stampAspect).GetEnumerator())
                    {
                        while (true)
                        {
                            bool more;
                            try { more = job.MoveNext(); }
                            catch (NotSupportedException)
                            {
                                // No lookup command was accepted for this dab. Earlier GPU dabs remain
                                // on these same contexts; continue at this sample without replaying them.
                                samples = samples.GetRange(index,samples.Count-index);
                                useSmearLookup = false;
                                break;
                            }
                            if (!more) break;
                            yield return job.Current;
                        }
                    }
                    if (!useSmearLookup) break;
                }
                if (useSmearLookup) yield break;
            }
            if (smear && gpuStroke)
            {
                useSmearLookup = false;
                multiGpuStatus = "GPU · Smear (CPU surface lookup)";
                if (multiSmearPackets == null) multiSmearPackets = new GpuSmearPackets(multiGpuStrokeTargets);
                var mapped = RasterMultiSamples(samples,color,bits,flow,opacity,softness,erase,shape,originalColors,
                    wrap,maximumBend,blur,fitStamp,stampAspect,true,multiSmearPackets);
                // Capacity limits are knowable only after mapping the actual brush footprint.
                // A first oversized dab can still use the CPU. Later failures cancel the entire group.
                var smearDab = GetGroupedSmearDab();
                using (var job = mapped.GetEnumerator())
                {
                    smearDab.CollectGpuPixel = multiSmearPackets.Collect;
                    try
                    {
                        while (true)
                        {
                            bool more;
                            try { more = job.MoveNext(); }
                            catch (GpuSmearCapacityException ex)
                            {
                                if (gpuSubmitted) throw;
                                FallBackMultiGpu(ex);
                                break;
                            }
                            if (!more) yield break;
                            yield return job.Current;
                        }
                    }
                    finally { smearDab.CollectGpuPixel = null; }
                }
            }
            if (!gpuStroke)
            {
                if (smear) multiGpuStatus = "CPU · Smear" + (preferGpu && !string.IsNullOrEmpty(gpuFallback) ? " · " + gpuFallback : "");
                foreach (int work in RunMultiCpuSamples(samples,color,bits,flow,opacity,softness,erase,shape,originalColors,wrap,maximumBend,blur,fitStamp,stampAspect,smear))
                    yield return work;
                yield break;
            }
            foreach (var sample in samples)
            {
                var lining=liningEnabled ? PairLining(sample,true) : null;
                if (sample.LiningOnly && lining == null) { NoteLiningMiss(); continue; }
                MultiWrapGeometry.PreparedPatch patch = null;
                if (wrap && !sample.LiningOnly)
                {
                    var prepared = new MultiStampPatch();
                    foreach (int work in PrepareMultiStampPatch(multiGpuBook.WrapGeometry, sample, shape, maximumBend, fitStamp, stampAspect, prepared))
                        yield return work;
                    if (prepared.Cancelled) yield break;
                    patch = prepared.Patch;
                }
                foreach (var item in multiGpuStrokeTargets)
                {
                    bool primary = false;
                    if (!sample.LiningOnly)
                    {
                        var packets = multiGpuBook.Dab(item.Document,sample.Hit,sample.Radius,sample.Right,sample.Up,shape,sample.View,patch);
                        primary = packets.Length != 0;
                        foreach (int work in SubmitGpuPacket(item,packets,sample,color,bits,flow,opacity,softness,erase,false,shape,
                            wrap,item.Repeat,originalColors,128u,patch==null?null:patch.Patch,blur,blur>0?MultiTexelMask(item.Document):null)) yield return work;
                    }
                    if(lining!=null && item.Document==lining.Document)
                    {
                        var reverse=LiningSample(sample,lining);
                        MultiWrapGeometry.PreparedPatch innerPatch=null;
                        if(wrap)
                        {
                            var prepared=new MultiStampPatch();
                            foreach(int work in PrepareMultiStampPatch(multiGpuBook.WrapGeometry,reverse,shape,maximumBend,fitStamp,stampAspect,prepared)) yield return work;
                            if(prepared.Cancelled) yield break;
                            innerPatch=prepared.Patch;
                        }
                        var innerPackets=multiGpuBook.Dab(item.Document,reverse.Hit,reverse.Radius,reverse.Right,reverse.Up,shape,reverse.View,innerPatch,lining.Inner);
                        uint flags=128u | (primary ? TexturePaintGpuNative.LiningSharesPrimaryFlag : 0u);
                        foreach (int work in SubmitGpuPacket(item,innerPackets,reverse,color,bits,flow,opacity,softness,erase,false,shape,
                            wrap,item.Repeat,originalColors,flags,innerPatch==null?null:innerPatch.Patch)) yield return work;
                    }
                }
            }
        }

        private IEnumerable<int> SubmitSmearLookup(PaintSample sample, MultiWrapGeometry geometry, bool joined,
            Color color, int channels, float flow, float opacity, float softness, TextureBrushShape shape,
            bool originalColors, bool wrap, float maximumBend, bool fitStamp, float stampAspect)
        {
            if (!wrap && !multiSmearBlockers.Matches(multiBlockers))
                throw new NotSupportedException("An occluding mesh changed visibility during the Smear stroke.");
            var donor = SmearDonorPatch(geometry,sample,joined,wrap,shape,maximumBend);
            MultiWrapGeometry.PreparedPatch receiver = null;
            if (wrap && joined)
            {
                if (donor == null) yield break;
                receiver = donor;
            }
            else if (wrap)
            {
                var prepared = new MultiStampPatch();
                foreach (int work in PrepareMultiStampPatch(geometry,sample,shape,maximumBend,fitStamp,stampAspect,prepared))
                    yield return work;
                if (prepared.Cancelled) yield break;
                receiver = prepared.Patch;
            }
            bool changesOwner = sample.PreviousSmearSurface != null && !HasMultiSmearDelta(sample.PreviousSmearSurface,sample.OwnerSurface);
            bool allowLocal = !changesOwner && !(joined && wrap);
            Vector2 previous = Vector2.zero;
            if (donor == null || !donor.TrySmearPosition(sample.PreviousSmearSurface,sample.PreviousSmearHit,out previous))
            {
                if (!allowLocal) yield break;
                donor = null;
            }
            if (multiSmearLookup == null)
            {
                multiSmearLookup = new GpuSmearLookup(multiGpuBook,multiGpuStrokeTargets,smearLookupHeadroom);
                foreach (int wait in multiSmearLookup.Prepare()) yield return wait;
            }
            multiSmearLookup.BeginDab(donor,previous,allowLocal);
            foreach (var item in multiGpuStrokeTargets)
            {
                var faces = multiGpuBook.Dab(item.Document,sample.Hit,sample.Radius,sample.Right,sample.Up,
                    shape,sample.View,receiver,null,true);
                if (faces.Length == 0) continue;
                foreach (int wait in PrepareGpuShape(item,shape)) yield return wait;
                var brush = GpuBrushParameters(item,faces.Length,sample,color,channels,flow,opacity,softness,
                    false,true,shape,wrap,item.Repeat,originalColors,128u,receiver == null ? null : receiver.Patch,sample.Delta);
                multiSmearLookup.Add(item,faces,brush);
            }
            if (!multiSmearLookup.Any) yield break;
            foreach (int wait in multiSmearLookup.Submit()) yield return wait;
            gpuSubmitted = true;
            yield return 1;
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
            ClearMultiCloneSource();
            groupedSmearDab = null;
            multiSmearPackets = null;
            multiSmearLookup = null;
            multiSmearBlockers = null;
            useSmearLookup = false;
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
