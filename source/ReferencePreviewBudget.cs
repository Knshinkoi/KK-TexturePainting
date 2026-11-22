using System;

namespace ClothingFitPreview
{
    internal static class ReferencePreviewBudget
    {
        private const int SmallestPreviewEdge = 64;

        internal static bool TryFit(int width, int height, long available, out int previewWidth, out int previewHeight)
        {
            int outputWidth, outputHeight;
            return TryFit(width, height, 0, 0, available, out previewWidth, out previewHeight, out outputWidth, out outputHeight);
        }

        internal static bool TryFit(int width, int height, int outputWidth, int outputHeight, long available,
            out int previewWidth, out int previewHeight, out int displayWidth, out int displayHeight)
        {
            previewWidth = width;
            previewHeight = height;
            displayWidth = outputWidth;
            displayHeight = outputHeight;
            if (width <= 0 || height <= 0 || available < 0) return false;
            while (Bytes(previewWidth, previewHeight, displayWidth, displayHeight, previewWidth != width || previewHeight != height) > available)
            {
                bool shrinkImage = Math.Max(previewWidth, previewHeight) > SmallestPreviewEdge;
                bool shrinkDisplay = Math.Max(displayWidth, displayHeight) > SmallestPreviewEdge;
                if (!shrinkImage && !shrinkDisplay) return false;
                if (shrinkImage)
                {
                    previewWidth = (previewWidth + 1) / 2;
                    previewHeight = (previewHeight + 1) / 2;
                }
                if (shrinkDisplay)
                {
                    displayWidth = (displayWidth + 1) / 2;
                    displayHeight = (displayHeight + 1) / 2;
                }
            }
            return true;
        }

        internal static long Bytes(int width, int height, int outputWidth, int outputHeight, bool reduced)
        {
            // CPU and graphics copies, plus a reusable RGBA upload buffer when reduced.
            return (long)width * height * (reduced ? 12 : 8) + (long)outputWidth * outputHeight * 8;
        }

        internal static void Downsample(byte[] pixels, int width, int height, int previewWidth, int previewHeight, byte[] output)
        {
            // The usual reductions divide both edges exactly. Treat RGBA channels
            // alike because a mask can use color even in its transparent pixels.
            if (width == previewWidth && height == previewHeight)
            {
                Array.Copy(pixels, output, width * height * 4);
                return;
            }

            int columns = width / previewWidth, rows = height / previewHeight;
            if (columns * previewWidth == width && rows * previewHeight == height)
            {
                int area = columns * rows;
                int destination = 0;
                for (int y = 0; y < height; y += rows)
                for (int x = 0; x < width; x += columns)
                {
                    long red = 0, green = 0, blue = 0, alpha = 0;
                    for (int row = 0; row < rows; row++)
                    {
                        int start = ((y + row) * width + x) * 4;
                        int end = start + columns * 4;
                        for (int source = start; source < end; source += 4)
                        {
                            red += pixels[source];
                            green += pixels[source + 1];
                            blue += pixels[source + 2];
                            alpha += pixels[source + 3];
                        }
                    }
                    output[destination++] = (byte)((red + area / 2) / area);
                    output[destination++] = (byte)((green + area / 2) / area);
                    output[destination++] = (byte)((blue + area / 2) / area);
                    output[destination++] = (byte)((alpha + area / 2) / area);
                }
                return;
            }

            // For odd sizes, weight the fractional edge texels by their exact
            // overlap using integer units of 1/previewWidth and 1/previewHeight.
            int divisor = width * height;
            int dest = 0;
            for (int y = 0; y < previewHeight; y++)
            {
                int top = y * height, bottom = top + height;
                int firstRow = top / previewHeight, lastRow = (bottom - 1) / previewHeight;
                for (int x = 0; x < previewWidth; x++)
                {
                    int left = x * width, right = left + width;
                    int firstColumn = left / previewWidth, lastColumn = (right - 1) / previewWidth;
                    long red = 0, green = 0, blue = 0, alpha = 0;
                    for (int row = firstRow; row <= lastRow; row++)
                    {
                        int yWeight = Math.Min(bottom, (row + 1) * previewHeight) - Math.Max(top, row * previewHeight);
                        int source = (row * width + firstColumn) * 4;
                        for (int column = firstColumn; column <= lastColumn; column++, source += 4)
                        {
                            int xWeight = Math.Min(right, (column + 1) * previewWidth) - Math.Max(left, column * previewWidth);
                            long weight = (long)xWeight * yWeight;
                            red += pixels[source] * weight;
                            green += pixels[source + 1] * weight;
                            blue += pixels[source + 2] * weight;
                            alpha += pixels[source + 3] * weight;
                        }
                    }
                    output[dest++] = (byte)((red + divisor / 2) / divisor);
                    output[dest++] = (byte)((green + divisor / 2) / divisor);
                    output[dest++] = (byte)((blue + divisor / 2) / divisor);
                    output[dest++] = (byte)((alpha + divisor / 2) / divisor);
                }
            }
        }
    }
}
