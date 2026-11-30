using System;
using System.Collections.Generic;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class GroupedReliefOutput
        {
            internal TexturePaintDocument Document;
            internal long Revision;
            internal Dictionary<int,byte[]> Tiles;
            internal string Name;
        }

        private void InstallGroupedReliefPreview(BakePreview previous, List<GroupedReliefOutput> outputs, string label)
        {
            if (document == null || !MultiMeshPainting || bakePreview != previous || multiHistory.IsOpen ||
                (previous != null && (previous.Effect != LayerReliefEffect || !previous.Multi || previous.ViewedDocument != document)))
                throw new InvalidOperationException("The current preview changed during the bake. Preview relief again.");

            if (previous != null)
                for (int i = 0; i < previous.Documents.Count; i++)
                    if (!BakeDocumentOpen(previous.Documents[i]) || !previous.Documents[i].CanReplaceBakeLayer(previous.Tokens[i]))
                        throw new InvalidOperationException("A relief layer changed during the bake. The previous preview was kept.");

            var result = new BakePreview { Effect = LayerReliefEffect, Name = label, ViewedDocument = document, Multi = true };
            var installs = new List<Action>();
            var seen = new HashSet<TexturePaintDocument>();
            long totalBytes = 0;
            foreach (var output in outputs)
            {
                var dst = output.Document;
                if (dst == null || !seen.Add(dst) || !BakeDocumentOpen(dst) || dst.InStroke ||
                    dst.HasPendingOpacity || dst.GpuRevision != output.Revision)
                    throw new InvalidOperationException("A normal map changed during the bake. Preview relief again.");
                if (output.Tiles.Count == 0) continue;
                long bytes;
                installs.Add(dst.PrepareBakeLayerChange(BakeLayerToken(previous, dst), output.Name, output.Tiles, 0, out bytes));
                totalBytes += bytes;
                result.Documents.Add(dst);
            }
            if (installs.Count == 0)
                throw new InvalidOperationException("No visible bevel at this resolution. Try a larger shape or a stronger bevel.");
            EnsureWorkspaceGrowth(totalBytes);
            var removals = PrepareBakePreviewRemovals(previous, result.Documents);

            // All destination layers and their Undo snapshots are ready. An update replaces the
            // original preview step, so one Undo returns every normal map to its pre-bake state.
            // A viewed normal map whose bevel vanished is observed by the new group.
            // Remove its old preview first so the observer records its final Undo token.
            foreach (var remove in removals) remove();
            multiHistory.ApplyPreparedResizes(result.Documents, installs, HistoryDocument);
            ForgetBakePreviewGroup(previous);
            foreach (var dst in result.Documents) result.Tokens.Add(dst.UndoToken);
            bakePreview = result;
            rename = document.Active.Name;
            nextUpload = nextMultiUpload = 0;
            int count = result.Documents.Count;
            ReportBakeStatus(BakeReliefTile, "Previewing relief on " + count + (count == 1 ? " texture." : " textures.") +
                " Keep as layer to keep the bake, or discard the preview.");
        }
    }
}
