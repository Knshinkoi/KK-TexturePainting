using System;
using UnityEngine;

namespace ClothingFitPreview
{
    // Placement pixels hold linear tangent X/Y and independent coverage. In a KK
    // texture alpha stores X, so ordinary image alpha compositing would corrupt it.
    internal static class NormalLayerImage
    {
        private static readonly byte[] rawGreen = BuildGreenTable(false);
        private static readonly byte[] packedGreen = BuildGreenTable(true);

        private static byte[] BuildGreenTable(bool encode)
        {
            var table = new byte[256];
            for (int i = 0; i < table.Length; i++)
            {
                double f = i / 255.0;
                double g = encode ? (f <= .0031308 ? 12.92 * f : 1.055 * Math.Pow(f, 1 / 2.4) - .055)
                    : (f <= .04045 ? f / 12.92 : Math.Pow((f + .055) / 1.055, 2.4));
                table[i] = (byte)Math.Round(g * 255);
            }
            return table;
        }

        internal static Color32[] Decode(byte[] rgba, int w, int h, NormalImageInfo info,
            bool flipGreen, bool allOver, Func<bool> cancelled)
        {
            var result = new Color32[checked(w * h)];
            for (int y = 0; y < h; y++)
            {
                if (cancelled != null && cancelled()) throw new OperationCanceledException();
                int down = y > 0 ? y - 1 : allOver ? h - 1 : 0;
                int up = y + 1 < h ? y + 1 : allOver ? 0 : h - 1;
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x, k = i * 4;
                    byte nx, ny, alpha = rgba[k + 3];
                    if (info.Format == NormalImageFormat.Height)
                    {
                        int left = x > 0 ? x - 1 : allOver ? w - 1 : 0;
                        int right = x + 1 < w ? x + 1 : allOver ? 0 : w - 1;
                        float dx = (Height(rgba, y * w + left, k) - Height(rgba, y * w + right, k)) * (16f / 255f);
                        float dy = (Height(rgba, down * w + x, k) - Height(rgba, up * w + x, k)) * (16f / 255f);
                        float z = 1f / (float)Math.Sqrt(1 + dx * dx + dy * dy);
                        nx = ToByte(dx * z); ny = ToByte(dy * z);
                    }
                    else
                    {
                        bool packed = info.Format == NormalImageFormat.UnityAG;
                        nx = packed ? alpha : rgba[k];
                        ny = packed && info.GreenEncoded ? rawGreen[rgba[k + 1]] : rgba[k + 1];
                        if (packed) alpha = 255;
                        if (flipGreen) ny = (byte)(255 - ny);
                    }
                    if (ny == 127) ny = 128;
                    if (nx == 127) nx = 128;
                    if (!allOver && nx == 128 && ny == 128) alpha = 0;
                    result[i] = new Color32(nx, ny, 0, alpha);
                }
            }
            return result;
        }

        private static float Height(byte[] rgba, int pixel, int center)
        {
            int k = pixel * 4;
            if (rgba[k + 3] == 0) k = center;
            return rgba[k] * .2126f + rgba[k + 1] * .7152f + rgba[k + 2] * .0722f;
        }

        private static byte ToByte(float direction)
        {
            return (byte)Math.Max(0, Math.Min(255, (int)((direction * .5f + .5f) * 255f + .5f)));
        }

        internal static void Store(byte[] tile, int at, float red, float green, byte coverage,
            float cos, float sin, bool flipX, bool flipY, bool linear)
        {
            float x = (red * 2f - 255f) / 255f, y = (green * 2f - 255f) / 255f;
            if (Math.Abs(red - 127.5f) <= .5f) x = 0;
            if (Math.Abs(green - 127.5f) <= .5f) y = 0;
            if (flipX) x = -x;
            if (flipY) y = -y;
            byte encodedY = ToByte(sin * x + cos * y);
            tile[at + 1] = linear ? packedGreen[encodedY] : encodedY;
            tile[at + 3] = ToByte(cos * x - sin * y);
            tile[at + 5] = tile[at + 7] = coverage;
        }
    }
}
