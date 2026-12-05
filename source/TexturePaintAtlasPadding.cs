using System;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintDocument
    {
        // Skin artwork can already color a gutter on a lower layer before the first
        // stroke. Use the same per-channel priority that protects paint on a UV atlas.
        internal bool UsesLayerPriorityPadding
        {
            get
            {
                return AtlasExpanded || Layers.Exists(layer => layer.SkinSource != SkinLayerSource.None &&
                    layer.Visible && layer.Opacity > 0 && !layer.IsMask);
            }
        }

        internal byte[] PaddedPixels(uint[] pairs)
        {
            if (!UsesLayerPriorityPadding) return TexturePaintGpuSeams.Apply(Original, Composite, pairs);
            return PaddedPixelsInto(pairs, null, 0, 0, Width, Height);
        }

        internal byte[] PaddedPixelsInto(uint[] pairs, byte[] target, int x0, int y0, int x1, int y1)
        {
            if (!UsesLayerPriorityPadding) return TexturePaintGpuSeams.ApplyInto(Original, Composite, pairs, target, Width, x0, y0, x1, y1);
            var donor = new GutterLayerRanks(this);
            var gutter = new GutterLayerRanks(this);
            return TexturePaintGpuSeams.ApplyIntoRanked(Original, Composite, pairs, target, Width,
                x0, y0, x1, y1, donor.At, gutter.At);
        }

        // Once a UV piece is copied, its filtering border can already contain paint on
        // a lower layer. Compare the highest visible contributor independently for RGBA.
        // The seam map visits nearby texels together, so keep the gathered tile per reader.
        private sealed class GutterLayerRanks
        {
            private readonly TexturePaintDocument doc;
            private readonly LayerTileReader read;
            private readonly ComposeEntry[] entries = new ComposeEntry[MaxLayers];
            private readonly float[] weights = new float[MaxLayers * 4];
            private int tile = -1, count, lastPixel = -1;
            private uint lastRanks;

            internal GutterLayerRanks(TexturePaintDocument document)
            {
                doc = document;
                read = document.ReadLayerTile;
            }

            internal uint At(int pixel)
            {
                if (pixel == lastPixel) return lastRanks;
                int x = pixel % doc.Width, y = pixel / doc.Width;
                int key = (y / TileSize) * doc.columns + x / TileSize;
                if (key != tile)
                {
                    count = GatherCompose(doc.Layers, key, read, entries, false, doc.TransformHidden);
                    tile = key;
                }
                int local = ((y % TileSize) * TileSize + x % TileSize) * 8;
                ComposeWeights(entries, count, local, weights);
                uint ranks = 0;
                for (int i = count - 1; i >= 0; i--)
                {
                    uint rank = (uint)(entries[i].Index + 1);
                    for (int c = 0; c < 4; c++)
                    {
                        int shift = c * 8;
                        if (((ranks >> shift) & 255u) == 0 && weights[i * 4 + c] > 0)
                            ranks |= rank << shift;
                    }
                }
                lastPixel = pixel;
                lastRanks = ranks;
                return ranks;
            }
        }
    }
}
