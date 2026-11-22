using System;

namespace ClothingFitPreview
{
    // Bottom row first, as in the paint document and Unity texture readbacks.
    internal sealed class MotifBrushImage
    {
        internal readonly int Size;
        internal readonly byte[] Pixels;
        internal readonly bool OriginalColors;
        internal bool SavedInLibrary = false;

        private MotifBrushImage(int size, bool originalColors)
        {
            Size = size;
            OriginalColors = originalColors;
            Pixels = new byte[size * size * 4];
        }

        internal static MotifBrushImage Capture(byte[] rgba, int width, int height, byte[] mask,
            int x0, int y0, int x1, int y1, bool originalColors, bool useTextureAlpha = true)
        {
            if (width < 1 || height < 1 || width > 4096 || height > 4096 || rgba == null ||
                rgba.Length != width * height * 4 || mask == null || mask.Length != width * height)
                throw new ArgumentException("Choose a texture with a color selection first.");
            x0 = Math.Max(0, x0); x1 = Math.Min(width, x1);
            y0 = Math.Max(0, y0); y1 = Math.Min(height, y1);
            int left = x1, right = x0, bottom = y1, top = y0;
            bool sourceAlpha = originalColors && useTextureAlpha;
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    int i = y * width + x;
                    if (mask[i] == 0 || (sourceAlpha && rgba[i*4+3] == 0)) continue;
                    left = Math.Min(left,x); right = Math.Max(right,x+1);
                    bottom = Math.Min(bottom,y); top = Math.Max(top,y+1);
                }
            if (left >= right || bottom >= top)
                throw new InvalidOperationException(sourceAlpha ? "No visible selected pixels in this area. Adjust the frame or choose Use paint color for the silhouette." : "No selected pixels in this area. Adjust the frame or selection.");
            int side = Math.Max(right-left, top-bottom);
            int size = Math.Min(side,2048);
            var image = new MotifBrushImage(size,originalColors);
            int originX = left - (side-(right-left))/2;
            int originY = bottom - (side-(top-bottom))/2;
            if (size == side)
            {
                for (int y = bottom; y < top; y++)
                    for (int x = left; x < right; x++)
                    {
                        int i = x + y * width, dest = 4 * (x-originX + (y-originY)*size);
                        if (mask[i] == 0) continue;
                        int a = sourceAlpha ? (mask[i]*rgba[i*4+3]+127)/255 : mask[i];
                        if (a == 0) continue;
                        if (originalColors)
                        {
                            int src=i*4;
                            image.Pixels[dest]=rgba[src];
                            image.Pixels[dest+1]=rgba[src+1];
                            image.Pixels[dest+2]=rgba[src+2];
                        }
                        image.Pixels[dest+3] = (byte)a;
                    }
                return image;
            }

            // Average coverage across the exact pixel footprint, weighting RGB by coverage.
            // A transparent neighbor cannot bleed its background color into the pattern.
            double step = (double)side / size;
            for (int y = 0; y < size; y++)
            {
                double lowY = originY+y*step, highY = originY+(y+1)*step;
                int startY = Math.Max(bottom,(int)Math.Floor(lowY)), endY = Math.Min(top,(int)Math.Ceiling(highY));
                if (startY >= endY) continue;
                for (int x = 0; x < size; x++)
                {
                    double lowX = originX+x*step, highX = originX+(x+1)*step;
                    int startX = Math.Max(left,(int)Math.Floor(lowX)), endX = Math.Min(right,(int)Math.Ceiling(highX));
                    double total=0, red=0, green=0, blue=0;
                    for (int sy=startY; sy<endY; sy++)
                    {
                        double weightY = Math.Min(sy+1,highY)-Math.Max(sy,lowY);
                        for (int sx=startX; sx<endX; sx++)
                        {
                            int i=sy*width+sx;
                            double weight=weightY*(Math.Min(sx+1,highX)-Math.Max(sx,lowX))*mask[i];
                            if (sourceAlpha) weight *= rgba[i*4+3]/255.0;
                            total+=weight;
                            if (originalColors)
                            {
                                red+=weight*rgba[i*4]; green+=weight*rgba[i*4+1]; blue+=weight*rgba[i*4+2];
                            }
                        }
                    }
                    if (total<=0) continue;
                    int dest=(x+y*size)*4;
                    image.Pixels[dest+3]=(byte)Math.Min(255,Math.Round(total/(step*step)));
                    if (originalColors)
                    {
                        image.Pixels[dest]=(byte)Math.Round(red/total);
                        image.Pixels[dest+1]=(byte)Math.Round(green/total);
                        image.Pixels[dest+2]=(byte)Math.Round(blue/total);
                    }
                }
            }
            return image;
        }
    }
}
