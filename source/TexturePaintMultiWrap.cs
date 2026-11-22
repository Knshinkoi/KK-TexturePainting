using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private MultiWrapGeometry multiWrapGeometry;

        private List<TexturePaintSurface> VisibleWrapSurfaces()
        {
            var surfaces = new List<TexturePaintSurface>(multiViewTargets.Count);
            foreach (var item in multiViewTargets) if (item.Visible) surfaces.Add(item.Surface);
            return surfaces;
        }

        private MultiWrapGeometry PrepareMultiWrapGeometry()
        {
            var surfaces = VisibleWrapSurfaces();
            if (multiWrapGeometry == null || !multiWrapGeometry.Matches(surfaces))
                multiWrapGeometry = new MultiWrapGeometry(surfaces);
            return multiWrapGeometry;
        }

        private bool TryBuildSharedWrap(Camera camera, TexturePaintSurface hitOwner, TexturePaintSurface.Hit hit,
            float radius, Vector3 right, Vector3 up, float maximumBend,
            out TexturePaintSurface geometry, out TexturePaintWrapPatch patch)
        {
            geometry = null; patch = null;
            if (camera == null || hitOwner == null || !PaintAcrossCheckedMeshes || !wrapSurface) return false;
            CollectMultiBlockers(camera);
            var shared = PrepareMultiWrapGeometry();
            var prepared = shared.CreatePatch(hitOwner, hit, radius, right, up, maximumBend,ResolveWrapPreviewMode(),WrapReceiverVisible);
            geometry = shared.Geometry; patch = prepared.Patch;
            return true;
        }

        // Both engines fit one chart for all receivers of this impression. The
        // usual wrap mode is consulted only when the fit cannot be used.
        private sealed class MultiStampPatch
        {
            internal MultiWrapGeometry.PreparedPatch Patch;
            internal bool Cancelled;
        }

        private IEnumerable<int> PrepareMultiStampPatch(MultiWrapGeometry shared, PaintSample sample,
            TextureBrushShape shape, float maximumBend, bool fitStamp, float aspect, MultiStampPatch result)
        {
            if (shared == null) yield break;
            if (fitStamp)
            {
                var fitted = new StampFitOutcome();
                foreach (int work in PrepareImageStampFit(sample.OwnerSurface, sample, shape, aspect, maximumBend, fitted, shared))
                    yield return work;
                if (fitted.Cancelled || !PaintAcrossCheckedMeshes || !multiHistory.IsOpen || !shared.Matches(VisibleWrapSurfaces()))
                {
                    result.Cancelled = true;
                    yield break;
                }
                if (fitted.Patch != null)
                {
                    result.Patch = shared.PartitionPatch(sample.OwnerSurface, sample.Hit, fitted.Patch);
                    yield break;
                }
            }
            result.Patch = shared.CreatePatch(sample.OwnerSurface, sample.Hit, sample.Radius, sample.Right,
                sample.Up, maximumBend, ResolveWrapModeRequest(shape), WrapReceiverVisible);
            RememberWrapMode(result.Patch.Patch);
        }
    }
}
