using System;

namespace ClothingFitPreview
{
    // By Claude (0.43.68): turning a normal-map image (or a grayscale height image)
    // into a relief brush. Pure math, no Unity objects, so it can run on a worker
    // thread and be checked outside the game.
    //
    // Images are straight RGBA, bottom row first (Unity's order), read as raw data.
    // Directions: +X to the right, +Y up the image (OpenGL/Unity "green up").
    internal enum NormalImageFormat { Unknown, Rgb, UnityAG, TwoChannel, Height }

    internal sealed class NormalImageInfo
    {
        internal NormalImageFormat Format;
        internal bool FlipGreen;       // best guess: green points down (DirectX)
        internal bool Certain;         // the green guess is clear
        internal bool GreenEncoded;    // Unity layout saved with brightness-corrected green
        internal string Description = "";
    }

    internal static class NormalImageImport
    {
        private static float Signed(int value)
        {
            float s = value / 255f * 2f - 1f;
            return Math.Abs(s) <= 1f / 255f + 1e-7f ? 0f : s;
        }

        private static float FromSrgb(float g)
        {
            return g <= .04045f ? g / 12.92f : (float)Math.Pow((g + .055f) / 1.055f, 2.4);
        }

        // Which kind of image this is, from its channel statistics.
        internal static NormalImageInfo Detect(byte[] rgba, int width, int height)
        {
            var info = new NormalImageInfo();
            long count = (long)width * height;
            int step = Math.Max(1, (int)(count / 262144));
            double sumR = 0, sumG = 0, sumB = 0, sumA = 0, sumA2 = 0, sumR2 = 0, sumG2 = 0; int seen = 0, gray = 0, all = 0;
            var greens = new int[256];
            int kkDetailChannels = 0, alphaThreshold = 128;
            // Translucent decals can have no pixel above half opacity.
            bool anyStrong = false;
            for (long i = 0; i < count; i += step) if (rgba[(int)i * 4 + 3] >= 128) { anyStrong = true; break; }
            if (!anyStrong) alphaThreshold = 1;
            for (long i = 0; i < count; i += step)
            {
                int at = (int)i * 4, r = rgba[at], g = rgba[at + 1], b = rgba[at + 2], a = rgba[at + 3];
                all++; sumA += a; sumA2 += a * a;
                if (a < alphaThreshold) continue;
                if (r >= 250 && Math.Abs(g - b) <= 28) kkDetailChannels++;
                seen++; sumR += r; sumG += g; sumB += b; sumR2 += r * r; sumG2 += g * g; greens[g]++;
                if (Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) <= 6) gray++;
            }
            double alphaSpread = all == 0 ? 0 : Math.Sqrt(Math.Max(0, sumA2 / all - (sumA / all) * (sumA / all)));
            if (seen == 0 && alphaSpread < 3) { info.Description = "The image is empty."; return info; }
            double mR = seen == 0 ? 255 : sumR / seen, mG = seen == 0 ? 128 : sumG / seen, mB = seen == 0 ? 255 : sumB / seen;
            double spreadR = seen == 0 ? 0 : Math.Sqrt(Math.Max(0, sumR2 / seen - mR * mR)), spreadG = seen == 0 ? 0 : Math.Sqrt(Math.Max(0, sumG2 / seen - mG * mG));
            if (seen > 0 && gray >= seen * .97)
            { info.Format = NormalImageFormat.Height; info.Description = "Grayscale height image: white is high, black is low."; return info; }
            // Some KK detail-map exports keep auxiliary data in blue, near green,
            // with a constant white red channel. They use the same alpha/green normals.
            double meanAlpha = all == 0 ? 0 : sumA / all;
            bool kkDetail = seen > 0 && kkDetailChannels >= seen * .98 && mR >= 250 &&
                mG >= 90 && mG <= 215 && meanAlpha >= 80 && meanAlpha <= 176 &&
                (alphaSpread > 3 || Math.Abs(meanAlpha - 127.5) <= 1.5);
            if (kkDetail || (mR > 235 && mB > 235 && (alphaSpread > 3 || (seen > 0 && meanAlpha > 4 && meanAlpha < 251))))
            {
                info.Format = NormalImageFormat.UnityAG;
                // The most common green is the flat value: 128 when stored raw, about 188 when brightness-corrected.
                int peak = 0; for (int g = 1; g < 256; g++) if (greens[g] > greens[peak]) peak = g;
                info.GreenEncoded = Math.Abs(peak - 188) < Math.Abs(peak - 128);
                info.Description = "Unity / Koikatsu normal map (red-looking: X in alpha, Y in green).";
                info.Certain = true; // Unity's layout is always green up
                return info;
            }
            const string notNormal = "This does not look like a tangent-space normal map or a grayscale height image (object-space and color images cannot be used).";
            if (mB < 10 && Math.Abs(mR - 128) < 40 && Math.Abs(mG - 128) < 40 && (spreadR > 3 || spreadG > 3 || (Math.Abs(mR - 128) <= 1 && Math.Abs(mG - 128) <= 1)))
            { info.Format = NormalImageFormat.TwoChannel; info.Description = "Two-channel normal map (X in red, Y in green)."; }
            else if (mB > 150 && Math.Abs(mR - 128) < 50 && Math.Abs(mG - 128) < 50)
            { info.Format = NormalImageFormat.Rgb; info.Description = "Blue-purple normal map (X in red, Y in green, Z in blue)."; }
            else { info.Description = notNormal; return info; }
            // Real normals have length 1 (two-channel: X and Y stay inside the unit circle).
            int plausible = 0, tested = 0;
            for (long i = 0; i < count; i += step)
            {
                int at = (int)i * 4; if (rgba[at + 3] < alphaThreshold) continue;
                float x = Signed(rgba[at]), y = Signed(rgba[at + 1]), z = Signed(rgba[at + 2]);
                tested++;
                if (info.Format == NormalImageFormat.TwoChannel ? x * x + y * y <= 1.05f : Math.Abs(Math.Sqrt(x * x + y * y + z * z) - 1) < .15) plausible++;
            }
            if (tested > 0 && plausible < tested * .9) { info.Format = NormalImageFormat.Unknown; info.Description = notNormal; return info; }
            float[] gx, gy, cover;
            Slopes(rgba, width, height, info.Format, false, false, out gx, out gy, out cover);
            double ratio = CurlRatio(gx, gy, cover, width, height);
            info.FlipGreen = ratio < 1;
            info.Certain = ratio < .7 || ratio > 1.43;
            return info;
        }

        // Slope (height change per pixel) of the surface each pixel describes, and how
        // much of the pixel belongs to the image (its alpha; Unity layout: always 1).
        internal static void Slopes(byte[] rgba, int width, int height, NormalImageFormat format, bool flipGreen, bool greenEncoded,
            out float[] gx, out float[] gy, out float[] cover)
        {
            int n = width * height;
            gx = new float[n]; gy = new float[n]; cover = new float[n];
            for (int i = 0; i < n; i++)
            {
                int at = i * 4;
                float x, y, z;
                if (format == NormalImageFormat.UnityAG)
                {
                    x = Signed(rgba[at + 3]);
                    float green = rgba[at + 1] / 255f;
                    if (greenEncoded) green = FromSrgb(green);
                    y = Math.Abs(green * 2f - 1f) <= 1f / 255f ? 0f : green * 2f - 1f;
                    cover[i] = 1f;
                }
                else
                {
                    x = Signed(rgba[at]); y = Signed(rgba[at + 1]);
                    cover[i] = rgba[at + 3] / 255f;
                }
                if (flipGreen) y = -y;
                z = (float)Math.Sqrt(Math.Max(.0001f, 1f - x * x - y * y));
                // A surface tilted toward +X falls toward +X: slope = -x / z.
                gx[i] = Clamp(-x / z, -8f, 8f) * cover[i];
                gy[i] = Clamp(-y / z, -8f, 8f) * cover[i];
            }
        }

        // A real surface has matching cross-slopes (d slopeX / dy == d slopeY / dx). The
        // ratio compares the mismatch as read with the mismatch if green were flipped:
        // below 1 means flipping green fits better.
        internal static double CurlRatio(float[] gx, float[] gy, float[] cover, int width, int height)
        {
            double same = 0, flipped = 0;
            for (int y = 0; y + 1 < height; y++)
                for (int x = 0; x + 1 < width; x++)
                {
                    int p = y * width + x;
                    if (cover[p] < .5f || cover[p + 1] < .5f || cover[p + width] < .5f) continue;
                    double a = gx[p + width] - gx[p], b = gy[p + 1] - gy[p];
                    same += (a - b) * (a - b); flipped += (a + b) * (a + b);
                }
            if (same + flipped < 1e-12) return 1;
            return flipped / Math.Max(1e-12, same);
        }

        // Heights whose slopes best match gx, gy (least squares), in "pixel" units.
        // Coarse-to-fine: solved on a small copy first, then refined at each size.
        internal static float[] Integrate(float[] gx, float[] gy, int width, int height, Func<bool> cancelled)
        { return Integrate(gx, gy, width, height, cancelled, false); }

        // By Claude (0.43.69): wrap = the image repeats (all-over textures): the left edge
        // continues the right edge and the top the bottom, so the result tiles seamlessly.
        internal static float[] Integrate(float[] gx, float[] gy, int width, int height, Func<bool> cancelled, bool wrap)
        {
            if (width <= 24 && height <= 24)
            {
                var small = new float[width * height];
                Relax(small, gx, gy, width, height, 600, cancelled, wrap);
                return small;
            }
            int cw = (width + 1) / 2, ch = (height + 1) / 2;
            var cgx = new float[cw * ch]; var cgy = new float[cw * ch];
            for (int y = 0; y < ch; y++)
                for (int x = 0; x < cw; x++)
                {
                    float sx = 0, sy = 0; int k = 0;
                    for (int iy = y * 2; iy < Math.Min(height, y * 2 + 2); iy++)
                        for (int ix = x * 2; ix < Math.Min(width, x * 2 + 2); ix++) { sx += gx[iy * width + ix]; sy += gy[iy * width + ix]; k++; }
                    // One coarse pixel spans two fine pixels: twice the height change.
                    cgx[y * cw + x] = 2f * sx / k; cgy[y * cw + x] = 2f * sy / k;
                }
            float[] coarse = Integrate(cgx, cgy, cw, ch, cancelled, wrap);
            var h = new float[width * height];
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    float fx = Math.Min(cw - 1, Math.Max(0, (x - .5f) / 2f)), fy = Math.Min(ch - 1, Math.Max(0, (y - .5f) / 2f));
                    int x0 = (int)fx, y0 = (int)fy, x1 = Math.Min(cw - 1, x0 + 1), y1 = Math.Min(ch - 1, y0 + 1);
                    float tx = fx - x0, ty = fy - y0;
                    float top = coarse[y0 * cw + x0] * (1 - tx) + coarse[y0 * cw + x1] * tx, bottom = coarse[y1 * cw + x0] * (1 - tx) + coarse[y1 * cw + x1] * tx;
                    h[y * width + x] = top * (1 - ty) + bottom * ty;
                }
            Relax(h, gx, gy, width, height, 40, cancelled, wrap);
            return h;
        }

        // Over-relaxed Gauss-Seidel sweeps: each height moves toward the average its
        // neighbours and the slopes between them call for. Edges use the neighbours they have.
        private static void Relax(float[] h, float[] gx, float[] gy, int width, int height, int sweeps, Func<bool> cancelled, bool wrap)
        {
            const float over = 1.7f;
            for (int s = 0; s < sweeps; s++)
            {
                if (cancelled != null && cancelled()) throw new OperationCanceledException();
                if (wrap && width > 2 && height > 2)
                {
                    // Every pixel has four neighbours; the edges join up.
                    for (int y = 0; y < height; y++)
                    {
                        int up = (y + 1) % height, down = (y + height - 1) % height;
                        for (int x = 0; x < width; x++)
                        {
                            int p = y * width + x, r = y * width + (x + 1) % width, l = y * width + (x + width - 1) % width, u = up * width + x, d = down * width + x;
                            float sum = h[r] - (gx[p] + gx[r]) * .5f + h[l] + (gx[p] + gx[l]) * .5f + h[u] - (gy[p] + gy[u]) * .5f + h[d] + (gy[p] + gy[d]) * .5f;
                            h[p] += over * (sum * .25f - h[p]);
                        }
                    }
                    continue;
                }
                for (int y = 0; y < height; y++)
                    for (int x = 0; x < width; x++)
                    {
                        int p = y * width + x; float sum = 0; int k = 0;
                        if (x + 1 < width) { sum += h[p + 1] - (gx[p] + gx[p + 1]) * .5f; k++; }
                        if (x > 0) { sum += h[p - 1] + (gx[p] + gx[p - 1]) * .5f; k++; }
                        if (y + 1 < height) { sum += h[p + width] - (gy[p] + gy[p + width]) * .5f; k++; }
                        if (y > 0) { sum += h[p - width] + (gy[p] + gy[p - width]) * .5f; k++; }
                        if (k > 0) h[p] += over * (sum / k - h[p]);
                    }
            }
        }

        internal sealed class HeightResult
        {
            internal float[] Height;   // 0..1
            internal bool Recessed;    // the design is mostly pushed in: paint it with Recess
            internal float Dropped;    // share of relief (0..1) that went the other way and was left out
            internal bool Signed;      // By Claude (0.43.69): 0.5 is the average level; up and down from there
            internal float Peak;       // the tallest relief in source pixels (its real depth)
        }

        // By Claude (0.43.69): many textures lean slightly overall (their average color is
        // not exactly flat). That lean is not detail: left in, it becomes a huge ramp that
        // hides the real bumps. The average slope of the covered pixels is removed.
        internal static void RemoveTilt(float[] gx, float[] gy, float[] cover)
        {
            double sx = 0, sy = 0, w = 0;
            for (int i = 0; i < gx.Length; i++) { float c = cover == null ? 1f : cover[i]; if (c <= 0) continue; sx += gx[i]; sy += gy[i]; w += c; }
            if (w <= 0) return;
            float mx = (float)(sx / w), my = (float)(sy / w);
            for (int i = 0; i < gx.Length; i++) { float c = cover == null ? 1f : cover[i]; if (c <= 0) continue; gx[i] -= mx * c; gy[i] -= my * c; }
        }

        // By Claude (0.43.69): a single design sits on flat surroundings (the image edge is
        // flat); an all-over texture (fabric, knit, leather) has detail right up to its edges.
        internal static bool IsAllOver(float[] gx, float[] gy, int width, int height)
        {
            double all = 0, edge = 0; int n = 0, e = 0;
            int band = Math.Max(1, Math.Min(width, height) / 64);
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    int p = y * width + x; double m = Math.Abs(gx[p]) + Math.Abs(gy[p]);
                    all += m; n++;
                    if (x < band || y < band || x >= width - band || y >= height - band) { edge += m; e++; }
                }
            if (n == 0 || e == 0 || all / n < 1e-4) return false;
            return edge / e > .35 * (all / n);
        }

        // By Claude (0.43.69): all-over textures go up and down around their average level:
        // 0.5 is the average, 1 the highest point, 0 the deepest (same scale both ways).
        internal static HeightResult NormalizeSigned(float[] h)
        {
            double sum = 0; for (int i = 0; i < h.Length; i++) sum += h[i];
            float mean = h.Length == 0 ? 0 : (float)(sum / h.Length), peak = 0;
            for (int i = 0; i < h.Length; i++) peak = Math.Max(peak, Math.Abs(h[i] - mean));
            var result = new HeightResult { Height = new float[h.Length], Signed = true, Peak = peak };
            for (int i = 0; i < h.Length; i++) result.Height[i] = peak <= 1e-6f ? .5f : Clamp(.5f + .5f * (h[i] - mean) / peak, 0, 1);
            return result;
        }

        // Height 0 is the level of the image's border (normally flat surroundings). The
        // design's main direction becomes 0..1; the opposite direction is left out.
        internal static HeightResult Normalize(float[] h, int width, int height)
        {
            double border = 0; int k = 0;
            for (int x = 0; x < width; x++) { border += h[x] + h[(height - 1) * width + x]; k += 2; }
            for (int y = 1; y + 1 < height; y++) { border += h[y * width] + h[y * width + width - 1]; k += 2; }
            float level = k == 0 ? 0 : (float)(border / k);
            double up = 0, down = 0; float top = 0, bottom = 0;
            for (int i = 0; i < h.Length; i++)
            {
                float v = h[i] - level;
                if (v > 0) { up += v; top = Math.Max(top, v); } else { down -= v; bottom = Math.Max(bottom, -v); }
            }
            var result = new HeightResult { Height = new float[h.Length] };
            result.Recessed = down > up;
            float peak = result.Recessed ? bottom : top;
            result.Peak = peak;
            double total = up + down;
            result.Dropped = total <= 0 ? 0 : (float)((result.Recessed ? up : down) / total);
            for (int i = 0; i < h.Length; i++)
            {
                float v = (h[i] - level) * (result.Recessed ? -1 : 1);
                result.Height[i] = peak <= 1e-6f ? 0 : Clamp(v / peak, 0, 1);
            }
            return result;
        }

        // A color brush whose brightness is the height, as "Use image shading" reads it
        // (.2126 R + .7152 G + .0722 B). Green carries the value and red/blue (kept within
        // 2 of green, so it stays gray) add steps of .2848, for finer heights than plain gray.
        internal static byte[] HeightBrush(float[] height, float[] cover, int count)
        {
            var rgba = new byte[count * 4];
            for (int i = 0; i < count; i++)
            {
                float target = Clamp(height[i], 0, 1) * 255f;
                // The closest gray-ish pair (green g, red/blue k within 2 of g).
                int g = 0, k = 0; float best = float.MaxValue;
                int around = (int)Math.Round(target);
                for (int cg = Math.Max(0, around - 1); cg <= Math.Min(255, around + 1); cg++)
                    for (int ck = Math.Max(0, cg - 2); ck <= Math.Min(255, cg + 2); ck++)
                    {
                        float error = Math.Abs(cg * .7152f + ck * .2848f - target);
                        if (error < best) { best = error; g = cg; k = ck; }
                    }
                rgba[i * 4] = (byte)k; rgba[i * 4 + 1] = (byte)g; rgba[i * 4 + 2] = (byte)k;
                rgba[i * 4 + 3] = (byte)(cover == null ? 255 : Math.Max(0, Math.Min(255, (int)Math.Round(cover[i] * 255f))));
            }
            return rgba;
        }

        // Shading of the normals with light from the top left, for the preview.
        internal static byte Shade(float sx, float sy)
        {
            // Normal from slopes: (-sx, -sy, 1).
            float nx = -sx, ny = -sy, nz = 1f, length = (float)Math.Sqrt(nx * nx + ny * ny + nz * nz);
            float lx = -.5f, ly = .5f, lz = .707f, l = (float)Math.Sqrt(lx * lx + ly * ly + lz * lz);
            float d = (nx * lx + ny * ly + nz * lz) / (length * l);
            return (byte)Math.Round(Clamp(.15f + .85f * d, 0, 1) * 255f);
        }

        // Halves an RGBA image (box filter) until it fits maximum per side.
        internal static byte[] Shrink(byte[] rgba, ref int width, ref int height, int maximum)
        {
            while (width > maximum || height > maximum)
            {
                int w = Math.Max(1, (width + 1) / 2), h = Math.Max(1, (height + 1) / 2);
                var next = new byte[w * h * 4];
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                        for (int c = 0; c < 4; c++)
                        {
                            int sum = 0, k = 0;
                            for (int iy = y * 2; iy < Math.Min(height, y * 2 + 2); iy++)
                                for (int ix = x * 2; ix < Math.Min(width, x * 2 + 2); ix++) { sum += rgba[(iy * width + ix) * 4 + c]; k++; }
                            next[(y * w + x) * 4 + c] = (byte)((sum + k / 2) / k);
                        }
                rgba = next; width = w; height = h;
            }
            return rgba;
        }

        private static float Clamp(float v, float lo, float hi) { return v < lo ? lo : v > hi ? hi : v; }
    }
}
