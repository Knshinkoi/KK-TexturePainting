using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed class GroupedSmearDab
    {
        internal delegate void GpuPixelCollector(TexturePaintDocument destination, TexturePaintDocument source,
            int destinationPixel, float sourceX, float sourceY, int tapMask, bool repeat, int channels, float strength);
        internal GpuPixelCollector CollectGpuPixel { get; set; }
        private readonly Dictionary<TexturePaintSurface,TexturePaintDocument> documents;
        private readonly Dictionary<TexturePaintDocument,TexturePaintDocument.SmearSnapshot> snapshots =
            new Dictionary<TexturePaintDocument,TexturePaintDocument.SmearSnapshot>();
        private readonly Dictionary<IList<int>,BitArray> islandCenters = new Dictionary<IList<int>,BitArray>();
        private const int MaxCachedCenters = 8 * 1024 * 1024 * 8;
        private int cachedCenters, lastFace = -1;
        private TexturePaintSurface lastSurface;
        private BitArray lastCenters;
        private MultiWrapGeometry.PreparedPatch wrap;
        private Vector2 previousChartPoint;
        private bool allowLocalDonor;

        internal GroupedSmearDab(Dictionary<TexturePaintSurface,TexturePaintDocument> documents)
        {
            this.documents = documents;
        }

        internal bool Begin(MultiWrapGeometry.PreparedPatch patch, TexturePaintSurface previousSurface, TexturePaintSurface.Hit previousHit,
            bool allowLocalDonor)
        {
            snapshots.Clear();
            this.allowLocalDonor = allowLocalDonor;
            bool mapped = patch != null && previousSurface != null &&
                patch.TrySmearPosition(previousSurface, previousHit, out previousChartPoint);
            wrap = mapped ? patch : null;
            return mapped;
        }

        internal ITexturePaintWrapMap DonorChart(TexturePaintSurface surface)
        {
            return wrap == null ? null : wrap.ForSurface(surface);
        }

        private TexturePaintDocument.SmearSnapshot Snapshot(TexturePaintDocument document)
        {
            TexturePaintDocument.SmearSnapshot snapshot;
            if (!snapshots.TryGetValue(document, out snapshot))
            {
                // Every donor read and every destination write goes through here.
                // The first entry therefore holds that document's pre-dab tile data.
                snapshot = document.CaptureSmear();
                snapshots.Add(document, snapshot);
            }
            return snapshot;
        }

        private BitArray IslandCenters(TexturePaintSurface surface, TexturePaintDocument document, int face)
        {
            if (surface == lastSurface && face == lastFace) return lastCenters;
            var island = surface.GetUvIslandFaces(face);
            if (island == null) return null;
            BitArray centers;
            if (!islandCenters.TryGetValue(island, out centers))
            {
                int count = checked(document.Width * document.Height);
                if (count > MaxCachedCenters) return null;
                if (cachedCenters + count > MaxCachedCenters) { islandCenters.Clear(); cachedCenters = 0; }
                centers = SendUvCoverage.SmearIslandCenters(surface, island, document.Width, document.Height);
                islandCenters.Add(island, centers);
                cachedCenters += count;
            }
            lastSurface = surface;
            lastFace = face;
            lastCenters = centers;
            return centers;
        }

        internal bool Apply(TexturePaintSurface receiver, TexturePaintDocument destination, int x, int y, Vector3 point,
            bool chartFace, Vector2 chartPoint, Vector3 movement, Vector3 normal, float radius, int channels, float strength)
        {
            TexturePaintSurface donorSurface = receiver;
            Vector2 uv;
            int donorFace;
            if (chartFace)
            {
                Vector3 bary;
                if (!wrap.TrySmearDonor(chartPoint + previousChartPoint, out donorSurface, out donorFace, out bary) ||
                    !TexturePaintingPanel.WrapReceiverVisible(donorSurface, donorFace, bary)) return false;
                int t = donorFace * 3;
                var indices = donorSurface.Triangles;
                var coordinates = donorSurface.UV;
                uv = coordinates[indices[t]] * bary.x + coordinates[indices[t+1]] * bary.y + coordinates[indices[t+2]] * bary.z;
            }
            else
            {
                if (!allowLocalDonor) return false;
                Vector3 expected = point - movement;
                float tolerance = Mathf.Max(.0005f, radius * .5f);
                TexturePaintSurface.Hit donor;
                if (!receiver.RaycastWithin(new Ray(expected + normal * tolerance, -normal), tolerance * 2f, out donor) ||
                    (donor.Point - expected).sqrMagnitude > tolerance * tolerance) return false;
                donorFace = donor.Face;
                if (receiver.Restrict && !receiver.SelectedFaces.Contains(receiver.SourceFaces == null ? donorFace : receiver.SourceFaces[donorFace]))
                    return false;
                uv = donor.UV;
            }

            TexturePaintDocument source;
            if (!documents.TryGetValue(donorSurface, out source)) return false;
            BitArray centers = IslandCenters(donorSurface, source, donorFace);
            if (centers == null) return false;
            uv = donorSurface.Transform(uv);
            float sx = uv.x * source.Width - .5f;
            float sy = uv.y * source.Height - .5f;
            if (CollectGpuPixel != null)
            {
                int mask;
                if (!destination.CanMapSmearPixel(x, y, sx, sy, channels, strength, source, donorSurface.Repeat, centers, out mask))
                    return false;
                CollectGpuPixel(destination, source, y * destination.Width + x, sx, sy, mask, donorSurface.Repeat,
                    channels, Mathf.Clamp01(strength));
                return true;
            }
            return destination.SmearPixelFrom(x, y, sx, sy,
                channels, strength, donorSurface.Repeat, Snapshot(destination), source, Snapshot(source), centers);
        }
    }
}
