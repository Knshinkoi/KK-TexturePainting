using System;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        // The native skin shader draws between underlay and overlay. Copy its visible
        // contribution into ordinary paint tiles so masks, makeup and soft edges survive.
        // For the overlay we also have the same two renders with the underlay hidden.
        private static void FitSkinLayer(TexturePaintLayer layer, byte[] below, byte[] shown,
            byte[] alternateBelow, byte[] alternateShown, int width, int height)
        {
            const int size = TexturePaintDocument.TileSize;
            bool linear = PreferLinearSkinBlend(layer, below, shown, width, height);
            layer.LinearSkinBlend = linear;
            int key = 0, content = 0;
            for (int y0 = 0; y0 < height; y0 += size)
            for (int x0 = 0; x0 < width; x0 += size, ++key)
            {
                byte[] tile;
                layer.Tiles.TryGetValue(key, out tile);
                bool hadTile = tile != null;
                int occupied = 0, x1 = Math.Min(x0 + size, width), y1 = Math.Min(y0 + size, height);
                for (int y = y0; y < y1; ++y)
                for (int x = x0; x < x1; ++x)
                {
                    int p = (y * width + x) * 4, offset = ((y - y0) * size + x - x0) * 8;
                    int rawAlpha = hadTile ? tile[offset + 4] : 0;
                    bool changed = SkinPixelDiffers(below, shown, p);
                    bool otherChanged = alternateBelow != null && SkinPixelDiffers(alternateBelow, alternateShown, p);
                    if (!changed && !otherChanged && rawAlpha == 0) continue;

                    // Retain original coverage wherever the skin shader leaves the
                    // artwork alone. Where it covers the artwork, measure how much
                    // of the original stroke is still visible against the clean skin.
                    int coverage = rawAlpha;
                    if (hadTile && rawAlpha != 0)
                    {
                        int magnitude = 0, projection = 0;
                        for (int c = 0; c < 3; ++c)
                        {
                            int paint = tile[offset + c] - below[p + c];
                            magnitude += paint * paint;
                            projection += paint * (shown[p + c] - below[p + c]);
                        }
                        if (magnitude > 12)
                            coverage = Math.Min(rawAlpha, TexturePaintDocument.RoundByte(255f * projection / magnitude));
                    }
                    if (!changed && !otherChanged && coverage == 0)
                    {
                        if (hadTile) Array.Clear(tile, offset, 8);
                        continue;
                    }
                    if (tile == null) tile = new byte[TexturePaintDocument.TileBytes];
                    bool painted = false;
                    for (int c = 0; c < 4; ++c)
                    {
                        int start = below[p + c], end = shown[p + c];
                        bool useLinear = linear && c != 3;
                        float from = SkinValue(start, useLinear), to = SkinValue(end, useLinear);
                        int ink = hadTile ? tile[offset + c] : 0;
                        if (c != 3 && hadTile && SkinSampleMatches(start, end, ink, rawAlpha, useLinear) &&
                            (alternateBelow == null || SkinSampleMatches(alternateBelow[p + c], alternateShown[p + c], ink, rawAlpha, useLinear)))
                        {
                            tile[offset + c + 4] = (byte)rawAlpha;
                            if (rawAlpha != 0) painted = true;
                            continue;
                        }
                        int alpha = c == 3 && start == end ? 0 : coverage;
                        if (alternateBelow != null)
                        {
                            int otherStart = alternateBelow[p + c];
                            float span = from - SkinValue(otherStart, useLinear);
                            // With two distinct backgrounds, solve out the background
                            // from the two observed results of alpha compositing.
                            if (Math.Abs(start - otherStart) >= 3)
                                alpha = TexturePaintDocument.RoundByte(255f * (1f - (to - SkinValue(alternateShown[p + c], useLinear)) / span));
                        }
                        alpha = Math.Max(alpha, MinimumSkinCoverage(from, to));
                        tile[offset + c + 4] = (byte)alpha;
                        if (alpha != 0)
                        {
                            float color = Math.Max(0f, Math.Min(255f, from + (to - from) * 255f / alpha));
                            tile[offset + c] = TexturePaintDocument.RoundByte(useLinear ? TexturePaintDocument.SkinSrgbValue(color) : color);
                            painted = true;
                        }
                        else tile[offset + c] = 0;
                    }
                    if (painted) ++occupied;
                }
                if (occupied > 0) { layer.Tiles[key] = tile; content += occupied; }
                else if (hadTile) layer.Tiles.Remove(key);
            }
            layer.ContentPixels = content;
        }

        private static bool SkinPixelDiffers(byte[] a, byte[] b, int p)
        {
            return a[p] != b[p] || a[p + 1] != b[p + 1] || a[p + 2] != b[p + 2] || a[p + 3] != b[p + 3];
        }

        private static float SkinValue(int encoded, bool linear)
        {
            return linear ? TexturePaintDocument.SkinLinearValue(encoded) : encoded;
        }

        private static bool SkinSampleMatches(int below, int shown, int ink, int alpha, bool linear)
        {
            if (alpha == 0) return below == shown;
            if (alpha == 255) return ink == shown;
            float start = SkinValue(below, linear);
            float result = start + (SkinValue(ink, linear) - start) * (alpha / 255f);
            return Math.Abs((linear ? TexturePaintDocument.SkinSrgbValue(result) : result) - shown) <= 1f;
        }

        // Inspect a bounded sample. Stock KK composites skin in linear light, while
        // some custom skin pipelines blend their input texture bytes directly.
        private static bool PreferLinearSkinBlend(TexturePaintLayer layer, byte[] below, byte[] shown, int width, int height)
        {
            const int size = TexturePaintDocument.TileSize;
            int columns = (width + size - 1) / size, stride = Math.Max(1, layer.Tiles.Count * size * size / 8192);
            float linearError = 0, byteError = 0;
            int skip = 0;
            foreach (var pair in layer.Tiles)
            {
                int x0 = (pair.Key % columns) * size, y0 = (pair.Key / columns) * size;
                for (; skip < size * size; skip += stride)
                {
                    int at = skip * 8, alpha = pair.Value[at + 4];
                    if (alpha == 0 || alpha == 255) continue;
                    int x = x0 + skip % size, y = y0 + skip / size;
                    if (x >= width || y >= height) continue;
                    int p = (y * width + x) * 4;
                    float a = alpha / 255f;
                    for (int c = 0; c < 3; ++c)
                    {
                        int b = below[p + c], ink = pair.Value[at + c], expected = shown[p + c];
                        byteError += Math.Abs(b + (ink - b) * a - expected);
                        float start = TexturePaintDocument.SkinLinearValue(b);
                        float mixed = start + (TexturePaintDocument.SkinLinearValue(ink) - start) * a;
                        linearError += Math.Abs(TexturePaintDocument.SkinSrgbValue(mixed) - expected);
                    }
                }
                skip -= size * size;
            }
            return linearError <= byteError;
        }

        // Smallest 8-bit coverage capable of producing 'end' with a valid byte color.
        private static int MinimumSkinCoverage(float start, float end)
        {
            if (start == end) return 0;
            float range = end > start ? 255f - start : start;
            return Math.Min(255, (int)Math.Ceiling(Math.Abs(end - start) * 255f / range));
        }
    }
}
