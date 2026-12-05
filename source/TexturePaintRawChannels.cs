using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class RawChannelCopy
        {
            internal Texture2D Texture;
            internal long Revision;
            internal int Channel, Pass;
            internal bool Limited, Pending;
            internal float NextPresent;
        }

        private readonly Dictionary<TexturePaintDocument, RawChannelCopy> rawChannels = new Dictionary<TexturePaintDocument, RawChannelCopy>();
        private readonly List<TexturePaintDocument> staleRawChannels = new List<TexturePaintDocument>();
        private bool focusedRawPending;
        private float focusedRawNextPresent;

        private Texture RawInspectionChannel(RawTextureSource source)
        {
            TexturePaintDocument working = source.Document;
            if (working == null || !source.Image) return null;
            bool normalPlacement = working == document && Placing && !UvEditing && placement.NormalImage;
            if (!normalPlacement)
            {
                Texture live = LiveRawInspection(working);
                if (live) return live;
            }

            Texture2D image;
            if (working == document)
            {
                bool normalReady = normalPlacement && (normalDraftVisible || (normalPreviewRows == null && normalPreviewTiles != null));
                image = FocusedInspectionChannel(normalPlacement, normalReady);
                if (normalPlacement && normalDraftVisible) return RawNormalDraftChannel(image, inspect);
                if (!normalPlacement)
                {
                    if (!ChannelSizeMatches(image, working, inspectionDetailLimited))
                    {
                        // A channel can first be selected while a CPU stroke is in progress.
                        BuildInspectionChannel(ref inspectionTexture, working, working.Composite, inspect, ref inspectionDetailLimited);
                        focusedBuiltChannel = lastInspect = inspect;
                        image = inspectionTexture;
                        focusedRawPending = false;
                    }
                    PresentRawCpuChannel(image, ref focusedRawPending, ref focusedRawNextPresent, !gesture && !Busy && !composing && !working.HasDirty);
                }
            }
            else
            {
                RawChannelCopy copy;
                if (!rawChannels.TryGetValue(working, out copy)) rawChannels.Add(working, copy = new RawChannelCopy());
                copy.Pass = rawPass;
                MultiPaintImage pending;
                bool uploading = multiImages.TryGetValue(working, out pending) && pending.NextTile < pending.Tiles.Count;
                bool settled = !working.HasDirty && !uploading && !gesture && !Busy;
                if (copy.Channel != inspect || !ChannelSizeMatches(copy.Texture, working, copy.Limited) ||
                    (settled && copy.Revision != working.GpuRevision))
                {
                    BuildInspectionChannel(ref copy.Texture, working, working.Composite, inspect, ref copy.Limited);
                    copy.Revision = working.GpuRevision;
                    copy.Channel = inspect;
                    copy.Pending = false;
                }
                image = copy.Texture;
                PresentRawCpuChannel(image, ref copy.Pending, ref copy.NextPresent, settled);
            }
            if (image && image.wrapMode != source.Image.wrapMode) image.wrapMode = source.Image.wrapMode;
            return image;
        }

        private static bool ChannelSizeMatches(Texture2D image, TexturePaintDocument working, bool limited)
        {
            return image && image.width == (limited ? System.Math.Min(256, working.Width) : working.Width) &&
                image.height == (limited ? System.Math.Min(256, working.Height) : working.Height);
        }

        private static void PresentRawCpuChannel(Texture2D image, ref bool pending, ref float nextPresent, bool settled)
        {
            if (!pending || (!settled && Time.realtimeSinceStartup < nextPresent)) return;
            image.Apply(false, false);
            pending = false;
            nextPresent = Time.realtimeSinceStartup + 1f / 30f;
        }

        // The CPU painter already knows exactly which tiles were recomposed. Update just
        // those samples, sharing the focused 2D image and one channel per checked document.
        private void UpdateRawCpuChannelRegion(TexturePaintDocument working, int x0, int y0, int x1, int y1)
        {
            if (!rawTextureOn3D || rawTextureOpacity <= 0f || inspect < 1 || inspect > 4) return;
            if (working == document)
            {
                if (focusedChannelDocument != working || focusedBuiltChannel != inspect ||
                    !ChannelSizeMatches(inspectionTexture, working, inspectionDetailLimited) ||
                    (Placing && placement.NormalImage && !UvEditing)) return;
                focusedRawPending |= SetInspectionRegion(inspectionTexture, working, working.Composite, inspect, x0, y0, x1, y1);
            }
            else
            {
                RawChannelCopy copy;
                if (!rawChannels.TryGetValue(working, out copy) || copy.Channel != inspect ||
                    !ChannelSizeMatches(copy.Texture, working, copy.Limited)) return;
                copy.Pending |= SetInspectionRegion(copy.Texture, working, working.Composite, inspect, x0, y0, x1, y1);
                copy.Revision = working.GpuRevision;
            }
        }

        private long RawChannelBytes()
        {
            long bytes = 0;
            foreach (var copy in rawChannels.Values)
                if (copy.Texture) bytes += 8L * copy.Texture.width * copy.Texture.height;
            return bytes;
        }

        private void ExpireRawChannels()
        {
            if (!normalDraftVisible || !rawTextureOn3D || rawTextureOpacity <= 0f || inspect < 1 || inspect > 4)
                ReleaseRawNormalDraftChannel();
            staleRawChannels.Clear();
            foreach (var entry in rawChannels)
                if (entry.Value.Pass != rawPass) staleRawChannels.Add(entry.Key);
            foreach (var key in staleRawChannels)
            {
                if (rawChannels[key].Texture) UnityEngine.Object.Destroy(rawChannels[key].Texture);
                rawChannels.Remove(key);
            }
            staleRawChannels.Clear();
        }

        private void ClearRawChannels()
        {
            ReleaseRawNormalDraftChannel();
            foreach (var entry in rawChannels.Values)
                if (entry.Texture) UnityEngine.Object.Destroy(entry.Texture);
            rawChannels.Clear();
            staleRawChannels.Clear();
        }
    }
}
