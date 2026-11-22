using System;
using System.Collections;
using System.Collections.Generic;

namespace ClothingFitPreview
{
    // Temporary, full-resolution material handoff. Owner zero marks pixels outside every UV footprint.
    internal sealed class SharedSendImage
    {
        private readonly int width;
        private readonly ushort[] owners;
        private readonly bool allowColorSeams;
        private readonly BitArray settled;
        private readonly List<string> labels = new List<string>();
        internal byte[] Pixels { get; private set; }

        internal SharedSendImage(int width, int height, byte[] background, bool allowColorSeams = false)
        {
            if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException("width", "Image dimensions must be positive.");
            int count = checked(width * height);
            if (background == null || background.Length != checked(count * 4))
                throw new ArgumentException("The starting texture has an unexpected size.", "background");
            this.width = width;
            this.allowColorSeams = allowColorSeams;
            Pixels = (byte[])background.Clone();
            owners = new ushort[count];
            if (allowColorSeams) settled = new BitArray(count);
        }

        internal void Add(byte[] pixels, BitArray coverage, string meshLabel, BitArray centers = null)
        {
            if (pixels == null || pixels.Length != Pixels.Length || coverage == null || coverage.Length != owners.Length)
                throw new ArgumentException("The mesh image and its UV coverage must match the output size.");
            if (centers != null && centers.Length != owners.Length)
                throw new ArgumentException("The UV centers must match the output size.");
            if (String.IsNullOrEmpty(meshLabel)) throw new ArgumentException("A mesh label is required.", "meshLabel");
            if (labels.Count == UInt16.MaxValue)
                throw new InvalidOperationException("Too many mesh slots share this texture.");

            // Validate the entire incoming mesh before writing any of its pixels.
            if (labels.Count > 0)
            {
                for (int i = 0; i < owners.Length; i++)
                {
                    ushort owner = owners[i];
                    if (owner != 0 && coverage[i] && !PixelsAgree(pixels, i, coverage, owner))
                        throw new InvalidOperationException(labels[owner - 1] + " and " + meshLabel +
                            " need different values at the same texture pixel (" + i % width + ", " + i / width + ").");
                }
            }

            labels.Add(meshLabel);
            ushort newOwner = (ushort)labels.Count;
            for (int i = 0; i < owners.Length; i++)
            {
                if (!coverage[i]) continue;
                bool claimed = owners[i] != 0;
                bool center = centers != null && centers[i];
                if (claimed && (settled == null || settled[i] || !center))
                {
                    // Once multiple slots agree on a value, keep it stable for later comparisons.
                    if (settled != null) settled[i] = true;
                    continue;
                }
                // A true UV center takes precedence over the first mesh's filtering margin.
                if (settled != null) settled[i] = center || claimed;
                int p = i * 4;
                Pixels[p] = pixels[p];
                Pixels[p + 1] = pixels[p + 1];
                Pixels[p + 2] = pixels[p + 2];
                Pixels[p + 3] = pixels[p + 3];
                owners[i] = newOwner;
            }
        }

        private struct SamplePair
        {
            internal int First, Second;
            internal float Fraction;
        }

        private static int EdgeIndex(int i, int size, bool repeat)
        {
            if (i < 0) return repeat ? size - 1 : 0;
            if (i >= size) return repeat ? 0 : size - 1;
            return i;
        }

        private static SamplePair[] AxisSamples(int sourceSize, int targetSize, bool point, bool repeat)
        {
            var result = new SamplePair[targetSize];
            for (int i = 0; i < targetSize; i++)
            {
                double center = (i + 0.5) * sourceSize / targetSize;
                if (point)
                {
                    result[i].First = (int)center;
                    continue;
                }
                double position = center - 0.5;
                int first = (int)Math.Floor(position);
                result[i].First = EdgeIndex(first, sourceSize, repeat);
                result[i].Second = EdgeIndex(first + 1, sourceSize, repeat);
                result[i].Fraction = (float)(position - first);
            }
            return result;
        }

        // Sample at output texel centers. Channel values remain independent, including mask alpha.
        internal static byte[] Resize(byte[] rgba, int oldWidth, int oldHeight, int width, int height,
            bool point, bool repeat)
        {
            if (oldWidth <= 0 || oldHeight <= 0 || width <= 0 || height <= 0)
                throw new ArgumentOutOfRangeException("width", "Image dimensions must be positive.");
            if (rgba == null || rgba.Length != checked(oldWidth * oldHeight * 4))
                throw new ArgumentException("The source texture has an unexpected size.", "rgba");
            if (oldWidth == width && oldHeight == height) return rgba;

            var resized = new byte[checked(width * height * 4)];
            var horizontal = AxisSamples(oldWidth, width, point, repeat);
            var vertical = AxisSamples(oldHeight, height, point, repeat);
            int dest = 0;
            for (int y = 0; y < height; y++)
            {
                int top = vertical[y].First * oldWidth * 4;
                int bottom = vertical[y].Second * oldWidth * 4;
                float fy = vertical[y].Fraction;
                for (int x = 0; x < width; x++, dest += 4)
                {
                    int left = horizontal[x].First * 4, right = horizontal[x].Second * 4;
                    if (point)
                    {
                        for (int c = 0; c < 4; c++) resized[dest+c] = rgba[top+left+c];
                        continue;
                    }
                    float fx = horizontal[x].Fraction;
                    for (int c = 0; c < 4; c++)
                    {
                        float a = rgba[top+left+c], b = rgba[bottom+left+c];
                        a += (rgba[top+right+c] - a) * fx;
                        b += (rgba[bottom+right+c] - b) * fx;
                        resized[dest+c] = (byte)(a + (b-a) * fy + 0.5f);
                    }
                }
            }
            return resized;
        }

        private bool PixelsAgree(byte[] pixels, int index, BitArray coverage, ushort owner)
        {
            int p = index * 4;
            if (Pixels[p + 3] != pixels[p + 3]) return false;
            if (Pixels[p] == pixels[p] && Pixels[p + 1] == pixels[p + 1] && Pixels[p + 2] == pixels[p + 2]) return true;
            const int seamTolerance = 12;
            if (!allowColorSeams || Math.Abs(Pixels[p] - pixels[p]) > seamTolerance ||
                Math.Abs(Pixels[p + 1] - pixels[p + 1]) > seamTolerance ||
                Math.Abs(Pixels[p + 2] - pixels[p + 2]) > seamTolerance) return false;

            // Accept slightly different stroke falloff only where the two UV footprints
            // part company. Alpha has already been compared exactly.
            int x = index % width, y = index / width;
            int height = owners.Length / width;
            for (int row = Math.Max(0, y - 2); row <= Math.Min(height - 1, y + 2); row++)
            for (int col = Math.Max(0, x - 2); col <= Math.Min(width - 1, x + 2); col++)
            {
                int neighbor = row * width + col;
                if ((owners[neighbor] == owner) != coverage[neighbor]) return true;
            }
            return false;
        }
    }
}
