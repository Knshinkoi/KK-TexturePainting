using System;
using System.Collections.Generic;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintDocument
    {
        private uint[] skinStrokeSeams;
        // Per gutter texel: low RGBA bits were propagated during this stroke; high
        // bits protect a channel that a subsequent dab deliberately edited there.
        private Dictionary<int,byte[]> skinGutterFlags;
        private long skinSeamRevision;

        internal bool HasSkinStrokeSeams { get { return skinStrokeSeams != null; } }

        internal void SetSkinStrokeSeams(uint[] pairs)
        {
            if (stroke == null || pairs == null || pairs.Length == 0) return;
            var layer = Layers[stroke.Layer];
            if (layer.SkinSource == SkinLayerSource.None || layer.IsMask || layer.Locked || !layer.Visible) return;
            if ((pairs.Length & 1) != 0) throw new ArgumentException("Incomplete skin seam pair.");
            skinStrokeSeams = pairs;
            skinSeamRevision = -1;
        }

        private void ClearSkinStrokeSeams()
        {
            skinStrokeSeams = null;
            skinGutterFlags = null;
        }

        private static int SkinInk(byte[] tile, int channelAt)
        {
            return tile == null ? 0 : tile[channelAt] | (tile[channelAt+4] << 8);
        }
        private static int SkinChannelChanges(byte[] current, byte[] prior, int at)
        {
            if (current == prior) return 0;
            int changed = 0;
            for (int c = 0; c < 4; c++)
                if (SkinInk(current,at+c) != SkinInk(prior,at+c))
                    changed |= 1 << c;
            return changed;
        }

        private void ProtectDirectSkinWrite(int key, int local, int channels)
        {
            byte[] flags;
            if (skinGutterFlags == null || !skinGutterFlags.TryGetValue(key,out flags)) return;
            int pixel = local / 8;
            int direct = flags[pixel] & channels & 15;
            flags[pixel] = (byte)((flags[pixel] & ~direct) | (direct << 4));
        }

        internal void ApplySkinStrokeSeams()
        {
            if (skinStrokeSeams == null || stroke == null || skinSeamRevision == GpuRevision) return;
            try
            {
                if (stroke.Before.Count != 0) ExtendSkinStroke();
                skinSeamRevision = GpuRevision;
            }
            catch
            {
                // A failed allocation can occur after some gutter tiles have been
                // cloned. Their pre-stroke values belong to the same undo transaction.
                CancelStroke(false);
                throw;
            }
        }

        private void ExtendSkinStroke()
        {
            var layer = Layers[stroke.Layer];
            int previousSource = -1, sourceKey = -1, sourceAt = 0, changed = 0;
            byte[] source = null, beforeSource = null;
            bool wrote = false, sourceTouched = false;
            for (int i = 0; i < skinStrokeSeams.Length; i += 2)
            {
                int donor = (int)skinStrokeSeams[i+1];
                if (donor != previousSource)
                {
                    if ((uint)donor >= (uint)(Width*Height)) throw new ArgumentException("Skin seam source outside the texture.");
                    int x = donor % Width, y = donor / Width;
                    int key = (y / TileSize) * columns + x / TileSize;
                    if (sourceKey != key)
                    {
                        sourceKey = key;
                        sourceTouched = stroke.Before.TryGetValue(key,out beforeSource);
                        if (sourceTouched) layer.Tiles.TryGetValue(key,out source);
                        else source = null;
                    }
                    sourceAt = ((y % TileSize) * TileSize + x % TileSize) * 8;
                    changed = SkinChannelChanges(source, beforeSource, sourceAt);
                    previousSource = donor;
                }
                if (!sourceTouched || (changed == 0 && skinGutterFlags == null)) continue;

                int dst = (int)skinStrokeSeams[i];
                if ((uint)dst >= (uint)(Width*Height)) throw new ArgumentException("Skin seam destination outside the texture.");
                int gx = dst % Width, gy = dst / Width;
                int gutterKey = (gy / TileSize) * columns + gx / TileSize;
                int pixel = (gy % TileSize) * TileSize + gx % TileSize;
                byte[] flags = null;
                if (skinGutterFlags != null) skinGutterFlags.TryGetValue(gutterKey,out flags);
                int ownership = flags == null ? 0 : flags[pixel];
                if ((changed | (ownership & 15)) == 0) continue;

                int at = pixel * 8;
                byte[] gutter, beforeGutter;
                layer.Tiles.TryGetValue(gutterKey,out gutter);
                bool recorded = stroke.Before.TryGetValue(gutterKey,out beforeGutter);
                if (!recorded) beforeGutter = gutter;
                int nextOwnership = ownership;
                bool modified = false, had = HasCoverage(gutter, at);
                for (int c = 0; c < 4; c++)
                {
                    int bit = 1 << c;
                    if ((ownership & (bit << 4)) != 0 || ((ownership | changed) & bit) == 0) continue;
                    int present = SkinInk(gutter,at+c), previous = SkinInk(beforeGutter,at+c);
                    if ((ownership & bit) == 0 && present != previous) continue; // direct paint at destination wins
                    bool extend = (changed & bit) != 0;
                    int wanted = extend ? SkinInk(source,sourceAt+c) : previous;
                    if (!extend) nextOwnership &= ~bit; // donor returned to its pre-stroke value
                    if (wanted == present) continue;
                    if (!recorded)
                    {
                        if (gutter == null && LayerBytes(Layers)+TileBytes > MaxEditableBytes)
                            throw new InvalidOperationException("The editable layer limit is reached while padding the stroke.");
                        CheckOperationMemory(TileBytes);
                        byte[] copy = gutter == null ? new byte[TileBytes] : (byte[])gutter.Clone();
                        stroke.Before.Add(gutterKey,gutter);
                        gutter = layer.Tiles[gutterKey] = copy;
                        recorded = true;
                        if (!estimateDirty) estimatedBytes += TileBytes;
                        ClearStrokeTile();
                    }
                    if (flags == null)
                    {
                        CheckOperationMemory(TileSize*TileSize);
                        if (skinGutterFlags == null) skinGutterFlags = new Dictionary<int,byte[]>();
                        flags = skinGutterFlags[gutterKey] = new byte[TileSize*TileSize];
                        if (!estimateDirty) estimatedBytes += TileSize*TileSize;
                    }
                    if (!modified) EnsureContentCount(layer);
                    gutter[at+c] = (byte)wanted;
                    gutter[at+c+4] = (byte)(wanted >> 8);
                    if (extend) nextOwnership |= bit;
                    modified = true;
                }
                if (flags != null) flags[pixel] = (byte)nextOwnership;
                if (!modified) continue;
                bool has = HasCoverage(gutter, at);
                if (had != has) layer.ContentPixels += has ? 1 : -1;
                DirtyTile(gutterKey);
                wrote = true;
            }
            if (wrote) AdvanceGpuRevision(true);
        }
    }
}
