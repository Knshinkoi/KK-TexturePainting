using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private const int BodyNormalsEffect = -3;

        // A map switch can open a saved-texture choice. Bind the request to the
        // original garment before navigating, and resume only on its chosen map.
        private sealed class BodyNormalsContext
        {
            internal TextureProject Project;
            internal Renderer Piece;
            internal Material Material;
            internal int Slot, StartMode, DestinationMode, SourceMode;
            internal TexturePaintDocument StartDocument, Destination;
            internal byte[] Selection;
            internal SelectionTransferMapping Mapping;
            internal bool Waiting;
        }

        private Action bodyNormalsRequest;
        private BodyNormalsContext bodyNormalsBake;
        private long bodyNormalsScratch;
        private Renderer bodyAvailabilityRenderer;
        private int bodyAvailabilityMode;
        private float bodyAvailabilityExpires;
        private bool bodySourceAvailable;

        private bool BodyNormalsPreview { get { return bakePreview != null && bakePreview.Effect == BodyNormalsEffect; } }
        private bool BodyNormalsPending { get { return bodyNormalsRequest != null || bodyNormalsBake != null && (bodyNormalsBake.Waiting || Busy); } }
        private long BodyNormalsWorkspaceBytes
        {
            get
            {
                return bodyNormalsScratch + (bodyNormalsBake == null ? 0 :
                    (bodyNormalsBake.Selection == null ? 0 : bodyNormalsBake.Selection.LongLength) +
                    (bodyNormalsBake.Mapping == null ? 0 : bodyNormalsBake.Mapping.RetainedBytes));
            }
        }

        private string BodyNormalsUnavailableReason()
        {
            if (!character || studioItem != null || document == null || !target || !IsClothingPaintTarget)
                return "Select a garment and material in Painting targets.";
            if (MultiMeshPainting && !WorkChecklistChecked(target,slot))
                return "Check the garment material shown in 2D first.";
            if (!SupportsPaintMode(LookupOriginalMaskMaterial(target,slot),target,slot,bodyDestinationMode))
                return "This garment material has no " + Modes[bodyDestinationMode].ToLowerInvariant() + " slot.";
            if (BodyNormalsPreview && (bodyNormalsBake == null || !AtBodyNormalsDestination(bodyNormalsBake)))
                return "Return to the garment map used for this preview to update it.";
            if (bodyAvailabilityRenderer != target || bodyAvailabilityMode != bodySourceMode || Time.realtimeSinceStartup >= bodyAvailabilityExpires)
            {
                bodySourceAvailable = BodyProjectionHasSource(bodySourceMode);
                bodyAvailabilityRenderer = target;
                bodyAvailabilityMode = bodySourceMode;
                bodyAvailabilityExpires = Time.realtimeSinceStartup + .4f;
            }
            return bodySourceAvailable ? null : "The character's body has no " + Modes[bodySourceMode].ToLowerInvariant() + " to project.";
        }

        private void RequestBodyNormalsPreview()
        {
            if (BodyNormalsPending || !CanStartBakeTile(BakeBodyNormalsTile)) return;
            var shown = document;
            var piece = target;
            int index = slot;
            bodyNormalsRequest = delegate {
                if (!CanStartBakeTile(BakeBodyNormalsTile)) return;
                if (!piece || piece != target || index != slot || shown != document)
                    throw new InvalidOperationException("The selected garment changed. Preview again.");
                if (bakeJob != null || Placing || finishStroke || gesture || multiHistory.IsOpen)
                    throw new InvalidOperationException("Finish the current painting action first.");
                string reason = BodyNormalsUnavailableReason();
                if (reason != null) throw new InvalidOperationException(reason);
                if (bakePreview != null)
                {
                    if (!BodyNormalsPreview || !BakePreviewReplaceable())
                        throw new InvalidOperationException("Keep or discard the current bake first.");
                    QueueBodyNormalsProjection(bodyNormalsBake, bakePreview);
                    return;
                }
                var source = new BodyNormalsContext {
                    Project = activeProject, Piece = target, Slot = slot, Material = LookupOriginalMaskMaterial(target,slot),
                    StartDocument = document, StartMode = mode, SourceMode = bodySourceMode, DestinationMode = bodyDestinationMode
                };
                if (HasViewedEffectSelection())
                {
                    var item = MultiMeshPainting ? FindMultiTarget(target,slot) : null;
                    var viewedSurface = item != null && item.Document == document && item.Surface != null ? item.Surface : surface;
                    long pixels = (long)document.Width * document.Height;
                    EnsureWorkspaceGrowth(pixels * 2);
                    source.Selection = CaptureViewedEffectSelection();
                    if (source.Selection == null)
                        throw new InvalidOperationException("The selected area could not be read on this garment.");
                    if (source.Selection != null && mode != source.DestinationMode)
                    {
                        source.Mapping = CaptureSelectionTransferMapping(viewedSurface);
                        if (source.Mapping == null || !source.Mapping.HasUvs)
                            throw new InvalidOperationException("The selected area has no usable UV mapping to the garment's destination map.");
                    }
                }
                if (mode != source.DestinationMode)
                {
                    ChangeViewedTexture(target, slot, source.DestinationMode, false);
                    bodyNormalsBake = source;
                    source.Waiting = true;
                    ReportBakeStatus(BakeBodyNormalsTile, HasPendingConfirmation ?
                        "Choose which saved garment normal map to open." : "Opening the garment's " + Modes[source.DestinationMode].ToLowerInvariant() + "...");
                }
                else
                {
                    bodyNormalsBake = source;
                    QueueBodyNormalsProjection(source, null);
                }
            };
        }

        private bool AtBodyNormalsDestination(BodyNormalsContext source)
        {
            return active && InProjectWork && activeProject == source.Project && source.Piece && target == source.Piece &&
                slot == source.Slot && source.Material == LookupOriginalMaskMaterial(target,slot) && mode == source.DestinationMode &&
                document != null && document.Property == Properties[source.DestinationMode] &&
                (source.Destination == null || source.Destination == document);
        }

        private void QueueBodyNormalsProjection(BodyNormalsContext source, BakePreview previous)
        {
            if (!AtBodyNormalsDestination(source) || source.SourceMode != bodySourceMode || bakePreview != previous)
                throw new InvalidOperationException("The garment map changed. Start a new projection.");
            var dst = document;
            if (dst.InStroke || !BakeLayerAvailable(previous,dst))
                throw new InvalidOperationException("Finish the stroke and make room for a new layer on the garment map.");
            source.Destination = dst;
            long pixels = (long)dst.Width * dst.Height;
            if (source.Mapping != null)
            {
                EnsureWorkspaceGrowth(pixels * 3);
                var mapped = TransferAreaPixels(source.Selection, source.StartDocument.Width, source.StartDocument.Height,
                    source.Mapping,surface,dst.Width,dst.Height,true);
                if (mapped == null) throw new InvalidOperationException("The selection could not be mapped to this garment texture.");
                source.Mapping = null;
                source.Selection = mapped;
            }
            if (source.Selection != null && source.Selection.LongLength != pixels)
                throw new InvalidOperationException("The garment map was resized. Start a new projection.");
            EnsureWorkspaceGrowth(pixels * 4);
            var below = ReadBelowBakePreview(previous,dst,buf => (byte[])buf.Clone());
            bodyNormalsScratch = below.LongLength;
            jobs.Enqueue(RunBodyNormalsProjection(source, previous, dst.GpuRevision, below).GetEnumerator());
            ReportBakeStatus(BakeBodyNormalsTile, "Projecting the body map onto the garment...");
        }

        private IEnumerable<int> RunBodyNormalsProjection(BodyNormalsContext source, BakePreview previous, long revision, byte[] below)
        {
            var tiles = new Dictionary<int,byte[]>();
            int reservedTiles = 0;
            Action reserve = delegate {
                if (tiles.Count < reservedTiles) return;
                int count = 16;
                while (count > 1 && !AllowWorkspaceGrowth((long)count * TexturePaintDocument.TileBytes)) count /= 2;
                long bytes = (long)count * TexturePaintDocument.TileBytes;
                EnsureWorkspaceGrowth(bytes);
                reservedTiles += count;
                bodyNormalsScratch += bytes;
            };
            IEnumerator<int> work = null;
            string failure = null;
            try
            {
                try { work = BuildBodyNormalProjection(below,source.Selection,tiles,reserve).GetEnumerator(); }
                catch (Exception ex) { failure = ex.Message; yield break; }
                int checkedFrame = -1;
                while (bodyNormalsBake == source && bakePreview == previous)
                {
                    if (checkedFrame != Time.frameCount)
                    {
                        if (!AtBodyNormalsDestination(source)) break;
                        checkedFrame = Time.frameCount;
                    }
                    bool more;
                    try { more = work.MoveNext(); }
                    catch (Exception ex) { failure = ex.Message; yield break; }
                    if (!more)
                    {
                        bodyNormalsScratch -= (long)(reservedTiles - tiles.Count) * TexturePaintDocument.TileBytes;
                        try { InstallBodyNormalsLayer(source, previous, revision, tiles); }
                        catch (Exception ex) { failure = ex.Message; }
                        yield break;
                    }
                    yield return work.Current;
                }
                failure = "The selected garment changed. Start a new projection.";
            }
            finally
            {
                if (work != null) work.Dispose();
                bodyNormalsScratch = 0;
                if (failure != null && bodyNormalsBake == source)
                {
                    ReportBakeStatus(BakeBodyNormalsTile,failure);
                    if (previous == null)
                    {
                        bodyNormalsBake = null;
                        bodyNormalsRequest = delegate { ReturnFromBodyNormals(source); ReportBakeStatus(BakeBodyNormalsTile,failure); };
                    }
                }
            }
        }

        private void InstallBodyNormalsLayer(BodyNormalsContext source, BakePreview previous, long revision, Dictionary<int,byte[]> tiles)
        {
            var dst = source.Destination;
            if (!AtBodyNormalsDestination(source) || dst.GpuRevision != revision || dst.InStroke || dst.HasPendingOpacity ||
                bakePreview != previous || (previous != null && !dst.CanReplaceBakeLayer(BakeLayerToken(previous,dst))))
                throw new InvalidOperationException("The garment normal map changed. Preview again.");
            if (tiles.Count == 0)
                throw new InvalidOperationException("No body detail reached this area. Check the source map, reach and strength.");
            string name = "Body " + Modes[source.SourceMode].ToLowerInvariant() + " projection";
            long bytes;
            bodyNormalsScratch -= (long)tiles.Count * TexturePaintDocument.TileBytes;
            var install = dst.PrepareBakeLayerChange(BakeLayerToken(previous,dst),name,tiles,0,out bytes);
            var result = new BakePreview { Effect = BodyNormalsEffect, ViewedDocument = dst, Name = name, Multi = MultiMeshPainting };
            result.Documents.Add(dst);
            if (result.Multi) multiHistory.ApplyPreparedResizes(result.Documents,new[] { install },HistoryDocument);
            else install();
            ForgetBakePreviewGroup(previous);
            result.Tokens.Add(dst.UndoToken);
            bakePreview = result;
            rename = dst.Active.Name;
            nextUpload = nextMultiUpload = 0;
            ReportBakeStatus(BakeBodyNormalsTile,"Previewing body detail on the garment's " + Modes[source.DestinationMode].ToLowerInvariant() + ".");
        }

        private void ReturnFromBodyNormals(BodyNormalsContext source)
        {
            if (source == null || Busy || HasPendingConfirmation || !active || !InProjectWork || activeProject != source.Project ||
                !source.Piece || source.Piece != target || source.Slot != slot || mode != source.DestinationMode ||
                source.Material != LookupOriginalMaskMaterial(target,slot) ||
                document == source.StartDocument || !BakeDocumentOpen(source.StartDocument)) return;
            ChangeViewedTexture(source.Piece, source.Slot, source.StartMode, false);
        }

        private void FinishBodyNormalsPreview(bool keep)
        {
            if (!BodyNormalsPreview || BodyNormalsPending) return;
            var original = bakePreview;
            bodyNormalsRequest = delegate {
                if (bakePreview != original) return;
                var source = bodyNormalsBake;
                if (keep) KeepBakePreview();
                else DiscardBakePreview();
                bodyNormalsBake = null;
                nextUpload = nextMultiUpload = 0;
                if (document != null) rename = document.Active.Name;
                if (!keep)
                {
                    string outcome = bakeStatusText;
                    ReturnFromBodyNormals(source);
                    ReportBakeStatus(BakeBodyNormalsTile,outcome);
                }
            };
        }

        private void ClearBodyNormalsBake()
        {
            bodyNormalsRequest = null;
            bodyNormalsBake = null;
            bodyNormalsScratch = 0;
            bodyAvailabilityRenderer = null;
        }

        private void TickBodyNormalsBake()
        {
            if (!active || !InProjectWork) { ClearBodyNormalsBake(); return; }
            if (Busy || uniformHeld || gesture || HasPendingConfirmation) return;
            if (!BodyNormalsPreview && bodyNormalsBake != null && !bodyNormalsBake.Waiting)
                bodyNormalsBake = null;
            try
            {
                if (bodyNormalsBake != null && bodyNormalsBake.Waiting)
                {
                    if (finishStroke && document != null) return;
                    bodyNormalsBake.Waiting = false;
                    QueueBodyNormalsProjection(bodyNormalsBake,null);
                }
                else if (bodyNormalsRequest != null)
                {
                    var request = bodyNormalsRequest;
                    bodyNormalsRequest = null;
                    request();
                }
            }
            catch (Exception ex)
            {
                if (!BodyNormalsPreview)
                {
                    var source = bodyNormalsBake;
                    bodyNormalsBake = null;
                    bodyNormalsScratch = 0;
                    ReturnFromBodyNormals(source);
                }
                ReportBakeStatus(BakeBodyNormalsTile,ex.Message);
            }
        }
    }
}
