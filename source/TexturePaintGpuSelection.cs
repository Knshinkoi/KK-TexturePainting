using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.48.0): Brush selection on the graphics card (GPU helper 2026-11-18a).
    // The GPU target that paints this texture also keeps the selection, one bit per
    // texel. Each selection dab runs the paint dab's reach, visibility, alpha-cutout and
    // other-mesh tests there; the finished area is copied back without waiting and
    // only the texels that changed are written into the document. The CPU path stays
    // for the CPU engine, older helpers, repeating UVs and any GPU error. Checked meshes use
    // TexturePaintMultiGpuSelection to account for all receivers and their shared visibility.
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class GpuSelectionWork { internal List<SelectionDab> Dabs; internal int Next; internal int Count = -1; } // By Claude (0.48.2): Count = prepared triangles in gpuSelectionTriangles
        private TexturePaintGpuNative.Triangle[] gpuSelectionTriangles; // By Claude (0.48.2): reused by every selection dab (one job runs at a time)
        private byte[] gpuSelectionOwnArray; // By Claude (0.48.2): the empty array a stroke from no selection made (never in Undo)
        private bool gpuSelecting, gpuSelectionTried, gpuSelectionBroken, gpuSelectionCpuEdits;
        private byte[] gpuSelectionStartMask, gpuSelectionSyncedMask;
        private int gpuSelectionSyncedId, gpuSelectionQueued;
        private uint[] gpuSelectionWords, gpuSelectionRead; // what the GPU holds (as applied) and a copy buffer
        private float gpuSelectionLastRead;
        private readonly List<List<SelectionDab>> gpuSelectionUnconfirmed = new List<List<SelectionDab>>();
        private readonly List<List<SelectionDab>> gpuSelectionRedo = new List<List<SelectionDab>>();
        private bool preparingSelection; // PrepareGpuTarget leaves the painting limit as it is
        // By Claude (0.48.1): "deferred" = the GPU holds and shows the area during the stroke; the
        // document keeps its old array until the stroke ends and then gets one new array.
        private bool gpuSelectionDeferred, gpuSelectionHaveRead, gpuSelectionFresh;
        private int gpuSelectionLiveCount;
        private Texture2D shownGpuPicture;
        private Texture SelectionTextureShown { get { return shownGpuPicture != null ? (Texture)shownGpuPicture : colorSelectionTexture; } }

        private void ResetGpuSelectionStroke(byte[] start)
        {
            gpuSelectionStartMask = start; gpuSelectionTried = gpuSelecting = gpuSelectionCpuEdits = false;
            gpuSelectionQueued = 0; gpuSelectionUnconfirmed.Clear(); gpuSelectionRedo.Clear();
            gpuSelectionDeferred = gpuSelectionHaveRead = gpuSelectionFresh = false; gpuSelectionLiveCount = 0; gpuSelectionOwnArray = null;
        }

        private bool TryStartGpuSelection()
        {
            if (gpuSelectionBroken || !preferGpu || gpuFailed || PaintAcrossCheckedMeshes || multiHistory.IsOpen || surface == null || document == null || gpuStroke || gpuCommitting) return false;
            try
            {
                if (SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Direct3D11 || surface.Repeat) return false;
                long pixels = (long)document.Width * document.Height;
                long required = pixels * (document.IsNormalMap ? 76 : 72) + GuideAndChannelGpuBytes(document);
                if (required > PaintMemoryPreferences.Bytes) return false;
                string unsupported;
                if (!surface.CheckGpuSupport(document.Width, document.Height, out unsupported)) return false;
                LoadGpuApi();
                if (!TexturePaintGpuNative.SupportsGpuSelection) return false;
                preparingSelection = true;
                try { PrepareGpuTarget(ref gpuMain, document, surface, ref required); }
                finally { preparingSelection = false; }
                int words = (int)((pixels + 31) / 32);
                if (gpuSelectionWords == null || gpuSelectionWords.Length != words) { gpuSelectionWords = new uint[words]; gpuSelectionRead = new uint[words]; gpuSelectionSyncedMask = null; }
                byte[] start = gpuSelectionStartMask;
                // The GPU still holds the area the last GPU stroke left: nothing to send.
                bool synced = start != null && ReferenceEquals(start, gpuSelectionSyncedMask) && gpuSelectionSyncedId == gpuMain.Id;
                gpuSelectionSyncedMask = null; // until this stroke finishes cleanly
                if (!synced)
                {
                    if (start == null) Array.Clear(gpuSelectionWords, 0, words);
                    else PackSelection(start, gpuSelectionWords);
                    int sequence = TexturePaintGpuNative.SetSelectionTarget(gpuMain.Id, start == null ? null : gpuSelectionWords);
                    if (sequence == -2) return false;
                    gpuMain.SelectionSequence = TexturePaintGpuNative.Check(gpuMain.Id, sequence);
                }
                gpuSelecting = true;
                GL.IssuePluginEvent(gpuRenderCallback, 1);
                return true;
            }
            catch (Exception ex) { gpuSelecting = true; FallBackSelection(ex); return false; }
        }

        private static void PackSelection(byte[] mask, uint[] words)
        {
            Array.Clear(words, 0, words.Length);
            for (int i = 0; i < mask.Length; i++) if (mask[i] != 0) words[i >> 5] |= 1u << (i & 31);
        }

        private IEnumerable<int> GpuSelectionJob(GpuSelectionWork work)
        {
            bool counted = true, listed = false;
            try
            {
                // The helper's queue can be full for a moment; keep the remaining dabs.
                while (gpuSelecting && work.Next < work.Dabs.Count) if (!SendGpuSelectionDabs(work)) yield return 0;
                gpuSelectionQueued--; counted = false;
                if (gpuSelecting)
                {
                    gpuSelectionUnconfirmed.Add(work.Dabs); listed = true;
                    // Copy back after the last queued batch, and at most every 0.1 s while dragging.
                    if (gpuSelectionQueued > 0 && Time.realtimeSinceStartup - gpuSelectionLastRead < .1f) yield break;
                    int request = 0;
                    while (gpuSelecting && request == 0) { request = RequestGpuSelection(); if (request == 0 && gpuSelecting) yield return 0; }
                    while (gpuSelecting && !TakeGpuSelection(request)) { colorDisplayDirty = true; yield return 0; }
                    if (gpuSelecting) yield break;
                }
                // CPU: this batch, and after a GPU error every batch the GPU had not confirmed.
                var cpu = new List<SelectionDab>();
                foreach (var list in gpuSelectionRedo) cpu.AddRange(list);
                gpuSelectionRedo.Clear();
                if (!listed) cpu.AddRange(work.Dabs);
                if (cpu.Count != 0 && document == brushSelectionDocument && document != null && document.ColorSelectionMask != null)
                    foreach (int step in WaitSelectionBatch(SubmitCpuSelection(cpu))) yield return step;
            }
            finally { if (counted) gpuSelectionQueued--; }
        }

        // False when the helper's queue is full (try again next frame).
        private bool SendGpuSelectionDabs(GpuSelectionWork work)
        {
            try
            {
                if (gpuMain == null || gpuMain.Document != brushSelectionDocument || surface == null) throw new InvalidOperationException("The GPU target changed during the selection.");
                bool restrict = surface.Restrict;
                surface.Restrict = false; // like the CPU, brush selection is not limited to picked faces
                try
                {
                    TexturePaintDocument owner = gpuMain.Document;
                    while (work.Next < work.Dabs.Count)
                    {
                        SelectionDab dab = work.Dabs[work.Next];
                        if (work.Count < 0) work.Count = surface.PrepareGpuDab(dab.Hit, dab.Radius, dab.Right, dab.Up, owner.Width, owner.Height, ref gpuSelectionTriangles);
                        if (work.Count != 0)
                        {
                            var p = new TexturePaintGpuNative.Parameters {
                                Width = (uint)owner.Width, Height = (uint)owner.Height, TriangleCount = (uint)work.Count, Channels = 15,
                                Radius = dab.Radius, Flow = 1, Opacity = 1, Softness = 0, Mode = brushSelectionErasing ? 6u : 5u,
                                Flags = gpuMain.ForeignBlockers ? TexturePaintGpuNative.ForeignBlockersFlag : 0u,
                                Hit = dab.Hit.Point, Normal = dab.Hit.Normal, View = dab.View, BrushRight = dab.Right, BrushUp = dab.Up,
                                VisibilityTolerance = Mathf.Max(.000015f, dab.Radius * .001f), DepthLimit = dab.Radius * .45f };
                            int result = TexturePaintGpuNative.SelectDab(gpuMain.Id, gpuSelectionTriangles, work.Count, ref p);
                            if (result == -2) return false;
                            TexturePaintGpuNative.Check(gpuMain.Id, result);
                        }
                        work.Count = -1; work.Next++;
                    }
                }
                finally { surface.Restrict = restrict; }
                GL.IssuePluginEvent(gpuRenderCallback, 1);
                return true;
            }
            catch (Exception ex) { FallBackSelection(ex); return true; }
        }

        // The copy's number, or 0 while the queue is full or after an error.
        private int RequestGpuSelection()
        {
            try
            {
                int result = TexturePaintGpuNative.RequestSelection(gpuMain.Id);
                if (result == -2) return 0;
                TexturePaintGpuNative.Check(gpuMain.Id, result);
                GL.IssuePluginEvent(gpuRenderCallback, 1);
                return result;
            }
            catch (Exception ex) { FallBackSelection(ex); return 0; }
        }

        // True once the copy arrived and was written into the document (or after an error).
        private bool TakeGpuSelection(int request)
        {
            try
            {
                TexturePaintGpuNative.StatusInfo state = TexturePaintGpuNative.Status(gpuMain.Id);
                if (state.Failed != 0) throw new InvalidOperationException(TexturePaintGpuNative.Error(gpuMain.Id));
                if (TexturePaintGpuNative.SelectionSequence(gpuMain.Id) < request) return false;
                if (TexturePaintGpuNative.CopySelection(gpuMain.Id, gpuSelectionRead) < request) throw new InvalidOperationException("The GPU did not return the brush selection.");
                // By Claude (0.48.1): while deferred only the count is taken; the area is written at the end.
                if (gpuSelectionDeferred) { gpuSelectionHaveRead = true; gpuSelectionLiveCount = CountBits(gpuSelectionRead, brushSelectionDocument.Width * brushSelectionDocument.Height); }
                else ApplyGpuSelection(brushSelectionDocument, gpuSelectionRead);
                gpuSelectionUnconfirmed.Clear();
                gpuSelectionLastRead = Time.realtimeSinceStartup; colorDisplayDirty = true;
                return true;
            }
            catch (Exception ex) { FallBackSelection(ex); return true; }
        }

        // Writes only the texels whose bit changed since the last copy.
        private void ApplyGpuSelection(TexturePaintDocument owner, uint[] read)
        {
            ApplyGpuSelection(owner, gpuSelectionWords, read);
        }

        private static void ApplyGpuSelection(TexturePaintDocument owner, uint[] known, uint[] read)
        {
            if (owner == null || owner.ColorSelectionMask == null) throw new InvalidOperationException("The selection being edited is gone.");
            int pixels = owner.Width * owner.Height;
            for (int w = 0; w < read.Length; w++)
            {
                uint now = read[w], diff = now ^ known[w];
                if (diff == 0) continue;
                known[w] = now;
                int first = w << 5;
                for (int bit = 0; diff != 0; bit++, diff >>= 1)
                {
                    if ((diff & 1u) == 0) continue;
                    int pixel = first + bit;
                    if (pixel < pixels) owner.MarkColorSelection(pixel, ((now >> bit) & 1u) != 0);
                }
            }
        }

        private void FallBackSelection(Exception ex)
        {
            if (!gpuSelecting) return;
            gpuSelecting = false; gpuSelectionBroken = true; gpuSelectionSyncedMask = null;
            gpuSelectionRedo.AddRange(gpuSelectionUnconfirmed); gpuSelectionUnconfirmed.Clear();
            MaterializeGpuSelection(true); // By Claude (0.48.1): the CPU needs its own copy to write into
            Message("Brush selection continues on the CPU: " + ex.Message);
            // A failed GPU context is not reused; the next paint stroke prepares a new one.
            if (!gpuStroke && !gpuCommitting) ReleaseGpuTargets();
        }

        // By Claude (0.48.1): ends the deferred mode. The document gets a new array holding the old
        // area plus the GPU's last copy; the old array (Undo's "before") is never written to.
        // Without a copy and when nobody needs to write, nothing changed and the array stays.
        private void MaterializeGpuSelection(bool forWrite)
        {
            if (!gpuSelectionDeferred) return;
            gpuSelectionDeferred = false;
            TexturePaintDocument owner = brushSelectionDocument;
            if (owner == null || owner.ColorSelectionMask == null || owner.InStroke) return;
            if (!gpuSelectionHaveRead && !forWrite) { gpuSelectionFresh = true; return; }
            // By Claude (0.48.2): a stroke that started from no selection writes into its own empty array.
            if (!ReferenceEquals(owner.ColorSelectionMask, gpuSelectionOwnArray))
            {
                bool byBrush = owner.SelectionByBrush, byColor = owner.SelectionByColor;
                owner.SetColorSelection((byte[])owner.ColorSelectionMask.Clone());
                owner.SelectionByBrush = byBrush; owner.SelectionByColor = byColor;
            }
            gpuSelectionFresh = true;
            if (gpuSelectionHaveRead) ApplyGpuSelection(owner, gpuSelectionRead);
        }

        private static int CountBits(uint[] words, int pixels)
        {
            int count = 0, full = pixels >> 5;
            for (int i = 0; i < full; i++) { uint v = words[i]; v = v - ((v >> 1) & 0x55555555u); v = (v & 0x33333333u) + ((v >> 2) & 0x33333333u); count += (int)((((v + (v >> 4)) & 0x0F0F0F0Fu) * 0x01010101u) >> 24); }
            for (int p = full << 5; p < pixels; p++) if (((words[p >> 5] >> (p & 31)) & 1u) != 0) count++;
            return count;
        }

        private int BrushSelectionCountShown()
        {
            return gpuSelectionDeferred && gpuSelectionHaveRead && document == brushSelectionDocument ? gpuSelectionLiveCount : document.ColorSelectionCount;
        }

        private bool GpuSelectionPictureUsable()
        { return TexturePaintGpuNative.SupportsSelectionPictureMask && (selectionLookStyle >= 2 || Mathf.RoundToInt(selectionOutlineWidth) <= 1); } // By Claude (0.49.5): seam-aware helpers only (older ones drew the seam line)

        // Tells the helper how the picture looks (the same values SelectionLook.Build uses).
        private bool EnsureGpuSelectionLook(GpuPaintTarget target)
        {
            if (target == null || !GpuSelectionPictureUsable()) return false;
            int period = SelectionLookPeriod(target.Document.Width, target.Document.Height), signature = SelectionLookSignature(period);
            // By Claude (0.49.5): the pixels the mesh covers, so UV seams show no outline (same rule as the CPU picture).
            uint[] inside = SelectionInsideMask(target.Document);
            unchecked { signature = signature * 397 + (inside == null ? 0 : System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(inside)); }
            if (target.LookSignature == signature) return true;
            if (inside != null && !ReferenceEquals(target.TexelMask, inside))
            {
                int upload = TexturePaintGpuNative.SetTexelMask(target.Id, inside);
                if (upload == -2) return false;
                TexturePaintGpuNative.Check(target.Id, upload); target.TexelMask = inside;
            }
            Color32 o = SelectionOutlineColor, f = SelectionGridColor;
            int fillAlpha = Mathf.Clamp(Mathf.RoundToInt(colorSelectionOpacity * 255), 0, 255), tintAlpha = Mathf.Clamp(Mathf.RoundToInt(colorSelectionOpacity * 255 * .5f), 0, 255);
            int sequence = TexturePaintGpuNative.SetSelectionLookMasked(target.Id, Mathf.Clamp(selectionLookStyle, 0, 3), (uint)(o.r | o.g << 8 | o.b << 16), (uint)(f.r | f.g << 8 | f.b << 16),
                fillAlpha, tintAlpha, period, Math.Max(1, period / 10), inside != null);
            if (sequence == -2) return false;
            target.LookSequence = TexturePaintGpuNative.Check(target.Id, sequence); target.LookSignature = signature;
            GL.IssuePluginEvent(gpuRenderCallback, 1);
            return true;
        }

        // The helper's picture when it shows the current selection, otherwise null (CPU picture).
        private Texture2D GpuSelectionPicture()
        {
            try
            {
                GpuPaintTarget t = gpuMain; TexturePaintDocument doc = document;
                if (!gpuLoaded || t == null || doc == null || t.Document != doc || doc.ColorSelectionMask == null || !TexturePaintGpuNative.SupportsGpuSelectionPicture) return null;
                bool current = brushSelecting && gpuSelecting && !gpuSelectionCpuEdits && doc == brushSelectionDocument ||
                    ReferenceEquals(doc.ColorSelectionMask, gpuSelectionSyncedMask) && gpuSelectionSyncedId == t.Id;
                if (!current || !EnsureGpuSelectionLook(t)) return null;
                TexturePaintGpuNative.StatusInfo state = TexturePaintGpuNative.Status(t.Id);
                if (state.Failed != 0 || state.CompletedSequence < Math.Max(t.LookSequence, t.SelectionSequence)) return null;
                if (!t.SelectionPicture)
                {
                    IntPtr pointer = TexturePaintGpuNative.SelectionTexture(t.Id);
                    if (pointer == IntPtr.Zero) return null;
                    t.SelectionPicture = Texture2D.CreateExternalTexture(doc.Width, doc.Height, TextureFormat.RGBA32, false, false, pointer);
                    t.SelectionPicture.hideFlags = HideFlags.HideAndDontSave; t.SelectionPicture.name = "CF GPU selection picture";
                    t.SelectionPicture.filterMode = FilterMode.Point;
                }
                t.SelectionPicture.wrapMode = surface != null && surface.Repeat ? TextureWrapMode.Repeat : TextureWrapMode.Clamp;
                return t.SelectionPicture;
            }
            catch (Exception) { return null; }
        }

        // From TickBrushSelection after the stroke's last copy was applied.
        private void FinishGpuSelectionStroke(TexturePaintDocument owner)
        {
            if (gpuSelecting && !gpuSelectionCpuEdits && gpuSelectionUnconfirmed.Count == 0 && gpuSelectionRedo.Count == 0 && gpuMain != null &&
                owner != null && gpuMain.Document == owner && owner.ColorSelectionMask != null)
            { gpuSelectionSyncedMask = owner.ColorSelectionMask; gpuSelectionSyncedId = gpuMain.Id; }
            gpuSelecting = false;
        }
    }
}
