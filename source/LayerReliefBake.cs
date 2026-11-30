using System;
using System.Collections.Generic;

namespace ClothingFitPreview
{
    internal static class LayerReliefBake
    {
        internal static bool PaintedColor(TexturePaintLayer layer, int width, int pixel, out int rgb)
        {
            const int size = TexturePaintDocument.TileSize;
            int x = pixel % width, y = pixel / width;
            byte[] tile;
            rgb = 0;
            if (!layer.Tiles.TryGetValue(y / size * ((width + size - 1) / size) + x / size, out tile)) return false;
            int i = ((y % size) * size + x % size) * 8;
            return ReadPaintedColor(layer, tile, i, out rgb);
        }

        private static bool ReadPaintedColor(TexturePaintLayer layer, byte[] tile, int i, out int rgb)
        {
            rgb = 0;
            int coverage = Math.Max(tile[i+4],Math.Max(tile[i+5],tile[i+6]));
            if (coverage == 0 || layer.Opacity <= 0 || (tile[i+7] != 0 && tile[i+3] == 0)) return false;
            float r=tile[i],g=tile[i+1],b=tile[i+2];
            if (layer.Hue != 0 || layer.Saturation != 1 || layer.HasAdjustments)
                TexturePaintDocument.Adjust(tile,i,layer.Hue,layer.Saturation,layer.Brightness,layer.Contrast,out r,out g,out b);
            rgb = (int)(r * tile[i+4] / coverage + .5f) << 16 | (int)(g * tile[i+5] / coverage + .5f) << 8 | (int)(b * tile[i+6] / coverage + .5f);
            return true;
        }

        internal static byte[] ColorArea(TexturePaintLayer layer, int width, int height, int seed, int tolerance, bool connected)
        {
            int wanted;
            if (seed < 0 || seed >= checked(width * height) || !PaintedColor(layer,width,seed,out wanted))
                throw new InvalidOperationException("Pick a painted color on the active layer.");
            var match = MatchingColors(layer, width, height, wanted, tolerance);
            if(!connected) return match;
            var region=new byte[match.Length];
            if(match[seed]==0) return region;
            var queue=new Queue<int>();
            EnqueueColor(seed,match,region,queue);
            while(queue.Count!=0)
            {
                int p=queue.Dequeue(),x=p%width;
                if(x>0)EnqueueColor(p-1,match,region,queue);
                if(x+1<width)EnqueueColor(p+1,match,region,queue);
                if(p>=width)EnqueueColor(p-width,match,region,queue);
                if(p<match.Length-width)EnqueueColor(p+width,match,region,queue);
            }
            return region;
        }

        internal static byte[] MatchingColors(TexturePaintLayer layer, int width, int height, int wanted, int tolerance)
        {
            var match = Coverage(layer,width,height);
            int red=wanted>>16, green=(wanted>>8)&255, blue=wanted&255;
            int limit=(int)Math.Round(Math.Max(0,Math.Min(100,tolerance))*2.55);
            const int size=TexturePaintDocument.TileSize;
            int columns=(width+size-1)/size;
            foreach (var pair in layer.Tiles)
            {
                int left=pair.Key%columns*size, bottom=pair.Key/columns*size;
                for(int y=0; y<size && bottom+y<height; y++)
                    for(int x=0; x<size && left+x<width; x++)
                    {
                        int dest=(bottom+y)*width+left+x, color;
                        if(match[dest]==0)continue;
                        if(!ReadPaintedColor(layer,pair.Value,(y*size+x)*8,out color) ||
                            Math.Abs((color>>16)-red)>limit || Math.Abs(((color>>8)&255)-green)>limit || Math.Abs((color&255)-blue)>limit)
                            match[dest]=0;
                    }
            }
            return match;
        }

        private static void EnqueueColor(int p,byte[] match,byte[] result,Queue<int> queue)
        {
            if(match[p]==0)return;
            result[p]=match[p];match[p]=0;queue.Enqueue(p);
        }

        internal static byte[] Coverage(TexturePaintLayer layer, int width, int height)
        {
            var result = new byte[width * height];
            const int size = TexturePaintDocument.TileSize;
            int columns = (width + size - 1) / size;
            foreach (var pair in layer.Tiles)
            {
                byte[] tile = pair.Value;
                if (tile == null) continue;
                int x0 = (pair.Key % columns) * size, y0 = (pair.Key / columns) * size;
                for (int y = 0; y < size && y0 + y < height; ++y)
                    for (int x = 0; x < size && x0 + x < width; ++x)
                    {
                        int i = (y * size + x) * 8;
                        int rgb = Math.Max(tile[i+4], Math.Max(tile[i+5], tile[i+6]));
                        int alpha = tile[i+7];
                        // Over compositing can write full RGB even for a nearly invisible PNG
                        // pixel. Its alpha edit holds the actual contribution to a clear layer.
                        // A color-only stroke instead describes its shape with RGB coverage.
                        int coverage = alpha!=0 ? alpha * tile[i+3] : rgb * 255;
                        result[(y0 + y) * width + x0 + x] = (byte)Math.Round(coverage * layer.Opacity / 255.0);
                    }
            }
            return result;
        }

        private static bool OnMesh(uint[] pixels,int index)
        {
            return pixels==null || (pixels[index>>5] & (1u<<(index&31)))!=0;
        }

        private static int Bound(int i, int length, bool repeat)
        {
            if (i >= 0 && i < length) return i;
            if (!repeat) return i < 0 ? 0 : length - 1;
            i %= length;
            return i < 0 ? i + length : i;
        }

        // Area sample when reducing resolution. When enlarging, interpolate between texel centres.
        private struct Span
        {
            internal int Start, End;
            internal float First, Last, Inv;
            internal float Weight(int i) { return (i == Start ? First : i == End ? Last : 1) * Inv; }
        }

        private static Span[] Spans(int src, int dst)
        {
            var spans = new Span[dst];
            for (int i = 0; i < dst; ++i)
            {
                double a = i * (double)src / dst, b = (i + 1) * (double)src / dst;
                if (src >= dst)
                {
                    int start = (int)Math.Floor(a), end = (int)Math.Ceiling(b) - 1;
                    spans[i] = new Span { Start=start, End=end, First=(float)(Math.Min(start + 1, b) - a),
                        Last=(float)(b - end), Inv=(float)(1.0/(b-a)) };
                }
                else
                {
                    double center = .5 * (a + b) - .5;
                    int left = (int)Math.Floor(center);
                    spans[i] = new Span { Start=left, End=left+1, First=(float)(1-(center-left)),
                        Last=(float)(center-left), Inv=1 };
                }
            }
            return spans;
        }

        internal static long ScratchBytes(int w, int h, int edge, bool repeat)
        {
            int pad = repeat ? edge + 2 : 1;
            return (long)(w + 2*pad) * (h + 2*pad) * 2 + (long)w*h*2 + (w+h)*24L;
        }

        internal static IEnumerable<int> ResizeCoverage(byte[] source, int sw, int sh, byte[] coverage, int w, int h, bool repeat)
        {
            var horizontal = Spans(sw,w); var vertical = Spans(sh,h);
            for (int y = 0; y < h; ++y)
            {
                var vy = vertical[y];
                for (int x = 0; x < w; ++x)
                {
                    var vx = horizontal[x]; float sum = 0;
                    for (int j = vy.Start; j <= vy.End; ++j)
                    {
                        int row = Bound(j,sh,repeat) * sw; float sub = 0;
                        for (int i = vx.Start; i <= vx.End; ++i) sub += source[row + Bound(i,sw,repeat)] * vx.Weight(i);
                        sum += sub * vy.Weight(j);
                    }
                    coverage[y*w+x] = (byte)Math.Min(255,Math.Max(0,(int)(sum+.5f)));
                }
                yield return 1;
            }
        }

        // Work is sliced by row for the painter's existing frame-budgeted work queue.
        internal static IEnumerable<int> Build(byte[] source, int sw, int sh, byte[] below, int w, int h,
            int edge, float strength, bool repeat, bool linear, Dictionary<int,byte[]> tiles, Action reserveTile)
        {
            return BuildMappedArea(source,sw,sh,below,w,h,edge,strength,repeat,linear,tiles,reserveTile,null);
        }

        internal static IEnumerable<int> BuildMappedArea(byte[] source, int sw, int sh, byte[] below, int w, int h,
            int edge, float strength, bool repeat, bool linear, Dictionary<int,byte[]> tiles, Action reserveTile, uint[] meshPixels)
        {
            if (source.Length != sw*sh || below.Length != w*h*4 || edge < 1 || edge > 32)
                throw new ArgumentException("Invalid relief dimensions.");
            byte[] coverage;
            if (sw == w && sh == h) coverage = source;
            else
            {
                coverage = new byte[w*h];
                foreach (int step in ResizeCoverage(source,sw,sh,coverage,w,h,repeat)) yield return step;
            }
            // Truncated chamfer distance, in sixteenths of a texel. A periodic halo extends
            // by the full bevel width; clipped artwork does not acquire a rim at the image border.
            int pad = repeat ? edge+2 : 1, pitch=w+2*pad, rows=h+2*pad;
            int cap=(edge+1)*16;
            var distance = new ushort[pitch*rows];
            for (int y=0; y<rows; ++y)
            {
                int refRow = Bound(y-pad,h,repeat)*w;
                for (int x=0; x<pitch; ++x)
                {
                    int pixel = refRow + Bound(x-pad,w,repeat);
                    // An unused UV gutter has no fabric to bevel. Only empty pixels on
                    // the garment itself define an edge of the design.
                    if (coverage[pixel] == 0 && OnMesh(meshPixels,pixel)) continue;
                    int i=y*pitch+x, best=cap;
                    if (x>0) best=Math.Min(best,distance[i-1]+16);
                    if (y>0)
                    {
                        best=Math.Min(best,distance[i-pitch]+16);
                        if (x>0) best=Math.Min(best,distance[i-pitch-1]+23);
                        if (x+1<pitch) best=Math.Min(best,distance[i-pitch+1]+23);
                    }
                    distance[i]=(ushort)best;
                }
                yield return 1;
            }
            var height = new byte[w*h];
            for (int y=rows-1; y>=0; --y)
            {
                for (int x=pitch-1; x>=0; --x)
                {
                    int i=y*pitch+x, best=distance[i]; if (best==0) continue;
                    if (x+1<pitch) best=Math.Min(best,distance[i+1]+16);
                    if (y+1<rows)
                    {
                        best=Math.Min(best,distance[i+pitch]+16);
                        if (x>0) best=Math.Min(best,distance[i+pitch-1]+23);
                        if (x+1<pitch) best=Math.Min(best,distance[i+pitch+1]+23);
                    }
                    distance[i]=(ushort)best;
                    if (x<pad || x>=pad+w || y<pad || y>=pad+h) continue;
                    int p=(y-pad)*w+x-pad;
                    float t=Math.Min(1,(best/16f-.5f)/edge);
                    height[p]=(byte)(coverage[p]*t*t*(3-2*t)+.5f);
                }
                yield return 1;
            }
            // Reuse the normal brush's packed tangent-space normal math. Only store the
            // changed green and alpha channels; this leaves unrelated data and flat regions alone.
            const int size=TexturePaintDocument.TileSize;
            int columns=(w+size-1)/size;
            float factor=edge*strength/(2*255f);
            for (int y=0; y<h; ++y)
            {
                int up=Bound(y+1,h,repeat)*w, down=Bound(y-1,h,repeat)*w;
                for (int x=0; x<w; ++x)
                {
                    int p=y*w+x, k=p*4;
                    if (meshPixels!=null && coverage[p]==0) continue;
                    int right=y*w+Bound(x+1,w,repeat), left=y*w+Bound(x-1,w,repeat);
                    int gx=height[OnMesh(meshPixels,right) ? right : p]-height[OnMesh(meshPixels,left) ? left : p];
                    int gy=height[OnMesh(meshPixels,up+x) ? up+x : p]-height[OnMesh(meshPixels,down+x) ? down+x : p];
                    if ((gx|gy)==0) continue;
                    var n=NormalPaintMath.AddSlope(below,k,-gx*factor,-gy*factor,linear);
                    if (n.g==below[k+1] && n.a==below[k+3]) continue;
                    int key=y/size*columns+x/size;
                    byte[] tile;
                    if (!tiles.TryGetValue(key,out tile))
                    {
                        if (reserveTile!=null) reserveTile();
                        tiles.Add(key,tile=new byte[TexturePaintDocument.TileBytes]);
                    }
                    int at=((y%size)*size+x%size)*8;
                    tile[at+1]=n.g; tile[at+3]=n.a; tile[at+5]=tile[at+7]=255;
                }
                yield return 1;
            }
        }
    }
}
