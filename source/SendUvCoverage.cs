using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal static class SendUvCoverage
    {
        // Count visited spans and texels rather than the bounding box of each triangle.
        private const long MaximumWork=128L*1024*1024;

        private struct Point
        {
            internal double X,Y;
            internal bool Usable { get { return Math.Abs(X)<=1048576 && Math.Abs(Y)<=1048576; } }
            internal Point Pixels(int width, int height)
            {
                // Outside this range texture-coordinate precision is inadequate.
                if (!Usable) throw new InvalidOperationException("The mesh has an invalid or excessively tiled UV coordinate.");
                return new Point { X = X * width, Y = Y * height };
            }
            internal Point(Vector2 uv,Vector2 scale,Vector2 offset)
            {
                X=(double)uv.x*scale.x+offset.x;
                Y=(double)uv.y*scale.y+offset.y;
            }
        }

        internal static BitArray Build(int width,int height,Vector2[] uv,int[] triangles,
            Vector2 scale,Vector2 offset,TextureWrapMode wrap)
        {
            return Build(width,height,uv,triangles,scale,offset,wrap,FilterMode.Point);
        }

        internal static BitArray Build(int width,int height,Vector2[] uv,int[] triangles,
            Vector2 scale,Vector2 offset,TextureWrapMode wrap,FilterMode filter)
        {
            BitArray unused;
            return Build(width,height,uv,triangles,scale,offset,wrap,filter,false,out unused);
        }

        internal static BitArray Build(int width,int height,Vector2[] uv,int[] triangles,
            Vector2 scale,Vector2 offset,TextureWrapMode wrap,FilterMode filter,bool needCenters,out BitArray centers)
        {
            if(width<1||height<1||width>4096||height>4096)
                throw new InvalidOperationException("UV merging supports images up to 4096 pixels per side.");
            if(uv==null||uv.Length==0||triangles==null||triangles.Length==0||triangles.Length%3!=0)
                throw new InvalidOperationException("The material slot has no usable UV triangles.");
            if(wrap!=TextureWrapMode.Repeat&&wrap!=TextureWrapMode.Clamp)
                throw new InvalidOperationException("UV merging requires a repeating or clamped texture.");
            bool repeat=wrap==TextureWrapMode.Repeat;
            bool linear=filter!=FilterMode.Point;
            long work=0,centerWork=0;
            var covered=new BitArray(width*height);
            // Point sampling has no filtering apron. Every sampled texel owns its value.
            centers=needCenters?(linear?new BitArray(width*height):covered):null;
            for(int i=0;i<triangles.Length;i+=3)
            {
                int ia=triangles[i],ib=triangles[i+1],ic=triangles[i+2];
                if((uint)ia>=uv.Length||(uint)ib>=uv.Length||(uint)ic>=uv.Length)
                    throw new InvalidOperationException("The slot has a triangle outside its UV array.");
                var a=new Point(uv[ia],scale,offset).Pixels(width,height);
                var b=new Point(uv[ib],scale,offset).Pixels(width,height);
                var c=new Point(uv[ic],scale,offset).Pixels(width,height);
                Rasterize(covered,a,b,c,width,height,repeat,linear,false,ref work);
                if(needCenters && linear)
                {
                    // A collapsed mapping can sample its entire patch from one location
                    // between texel centers. Protect its footprint in that case.
                    bool collapsed=(b.X-a.X)*(c.Y-a.Y)==(b.Y-a.Y)*(c.X-a.X);
                    Rasterize(centers,a,b,c,width,height,repeat,linear,!collapsed,ref centerWork);
                }
            }
            return covered;
        }

        internal static BitArray SmearIslandCenters(TexturePaintSurface surface, IList<int> faces, int width, int height)
        {
            var centers = new BitArray(checked(width * height));
            long work = 0;
            SmearIslandSpans(surface, faces, width, height, ref work, null, centers);
            return centers;
        }

        internal static void SmearIslandSpans(TexturePaintSurface surface, IList<int> faces, int width, int height,
            ref long work, Action<int,int> writeSpan, BitArray centers = null)
        {
            foreach (int face in faces)
            {
                int i = face * 3;
                var a = new Point(surface.UV[surface.Triangles[i]], surface.Scale, surface.Offset).Pixels(width, height);
                var b = new Point(surface.UV[surface.Triangles[i+1]], surface.Scale, surface.Offset).Pixels(width, height);
                var c = new Point(surface.UV[surface.Triangles[i+2]], surface.Scale, surface.Offset).Pixels(width, height);
                if (Math.Abs((b.X-a.X)*(c.Y-a.Y)-(b.Y-a.Y)*(c.X-a.X)) < 1e-12) continue;
                Rasterize(centers, a, b, c, width, height, surface.Repeat, false, true, ref work, clipCenters: true, writeSpan: writeSpan);
            }
        }

        // Examine only texels on the picked material. Many opaque garments use
        // an atlas with transparent padding outside all their UV islands.
        internal static bool HasMappedTransparency(byte[] pixels, int width, int height,
            Vector2[] uv, int[] triangles, Vector2 scale, Vector2 offset, bool repeat, int stride, int threshold)
        {
            int first = stride-1;
            while (first < pixels.Length && pixels[first] >= threshold) first += stride;
            if (first >= pixels.Length) return false;
            long work = 0;
            for (int i = 0; i < triangles.Length; i += 3)
            {
                var a = new Point(uv[triangles[i]],scale,offset);
                var b = new Point(uv[triangles[i+1]],scale,offset);
                var c = new Point(uv[triangles[i+2]],scale,offset);
                // When coverage cannot be established for an unusually tiled mapping,
                // keep a source with transparency on its own mesh.
                if (!a.Usable || !b.Usable || !c.Usable) return true;
                a = a.Pixels(width,height); b = b.Pixels(width,height); c = c.Pixels(width,height);
                bool collapsed = (b.X-a.X)*(c.Y-a.Y) == (b.Y-a.Y)*(c.X-a.X);
                if (Rasterize(null,a,b,c,width,height,repeat,false,!collapsed,ref work,pixels,stride,threshold)) return true;
            }
            return false;
        }

        private static long First(double edge,bool linear)
        {
            return (long)Math.Floor(linear?edge-.5:edge);
        }

        private static long Last(double edge,bool linear)
        {
            return linear?(long)Math.Ceiling(edge-.5):(long)Math.Floor(edge);
        }

        private static long ClampIndex(long index,int size)
        {
            return Math.Max(0L,Math.Min(size-1L,index));
        }

        private static int WrapIndex(long index,int size)
        {
            long wrapped=index%size;
            return (int)(wrapped<0?wrapped+size:wrapped);
        }

        private static bool Rasterize(BitArray covered,Point a,Point b,Point c,int width,int height,
            bool repeat,bool linear,bool centersOnly,ref long work,byte[] alphaPixels=null,int stride=0,int threshold=0,bool clipCenters=false,
            Action<int,int> writeSpan=null)
        {
            double minY=Math.Min(a.Y,Math.Min(b.Y,c.Y)),maxY=Math.Max(a.Y,Math.Max(b.Y,c.Y));
            long first=centersOnly?(long)Math.Ceiling(minY-.5):First(minY,linear);
            long last=centersOnly?(long)Math.Floor(maxY-.5):Last(maxY,linear);
            if (!repeat)
            {
                first = clipCenters ? Math.Max(0, first) : ClampIndex(first, height);
                last = clipCenters ? Math.Min(height - 1, last) : ClampIndex(last, height);
            }
            if (first > last) return false;
            // A clamped edge texel includes all UVs beyond that side of the image.
            // For Repeat, fold the *covered spans*, never the individual vertices.
            work+=last-first+1;
            if(work>MaximumWork){if(alphaPixels!=null)return true;throw TooLarge();}
            for(long row=first;row<=last;row++)
            {
                double lower=centersOnly?row+.5:row-(linear?.5:0);
                double upper=centersOnly?row+.5:row+1+(linear?.5:0);
                if(!repeat && !clipCenters && row==0)lower=double.NegativeInfinity;
                if(!repeat && !clipCenters && row==height-1)upper=double.PositiveInfinity;
                double min=double.PositiveInfinity,max=double.NegativeInfinity;
                IncludeEdge(a,b,lower,upper,ref min,ref max);
                IncludeEdge(b,c,lower,upper,ref min,ref max);
                IncludeEdge(c,a,lower,upper,ref min,ref max);
                if(max<min)continue;
                long left=centersOnly?(long)Math.Ceiling(min-.5):First(min,linear);
                long right=centersOnly?(long)Math.Floor(max-.5):Last(max,linear);
                if (!repeat)
                {
                    left = clipCenters ? Math.Max(0, left) : ClampIndex(left, width);
                    right = clipCenters ? Math.Min(width - 1, right) : ClampIndex(right, width);
                }
                if (left > right) continue;
                int length=(int)Math.Min(width,right-left+1);
                work+=length;
                if(work>MaximumWork){if(alphaPixels!=null)return true;throw TooLarge();}
                int start=repeat?WrapIndex(left,width):(int)left;
                int line=(repeat?WrapIndex(row,height):(int)row)*width;
                int end=Math.Min(width,start+length);
                int wrapped=length-(end-start);
                if(alphaPixels!=null)
                {
                    for(int x=start;x<end;x++)if(alphaPixels[(line+x+1)*stride-1]<threshold)return true;
                    for(int x=0;x<wrapped;x++)if(alphaPixels[(line+x+1)*stride-1]<threshold)return true;
                }
                else if(writeSpan!=null)
                {
                    writeSpan(line+start,end-start);
                    if(wrapped!=0)writeSpan(line,wrapped);
                }
                else
                {
                    for(int x=start;x<end;x++)covered[line+x]=true;
                    for(int x=0;x<wrapped;x++)covered[line+x]=true;
                }
            }
            return false;
        }

        private static void IncludeEdge(Point a,Point b,double lower,double upper,ref double min,ref double max)
        {
            IncludeEdgeInBand(a.X,a.Y,b.X,b.Y,lower,upper,ref min,ref max);
        }

        internal static void IncludeEdgeInBand(double ax,double ay,double bx,double by,double lower,double upper,ref double min,ref double max)
        {
            if (ay > by) { double x = ax, y = ay; ax = bx; ay = by; bx = x; by = y; }
            if (ay > upper || by < lower) return;
            double x0 = ay < lower ? ax + (bx - ax) * ((lower - ay) / (by - ay)) : ax;
            double x1 = by > upper ? bx + (ax - bx) * ((by - upper) / (by - ay)) : bx;
            min = Math.Min(min, Math.Min(x0, x1));
            max = Math.Max(max, Math.Max(x0, x1));
        }

        private static InvalidOperationException TooLarge()
        {
            return new InvalidOperationException("This UV layout repeats too many times to merge safely.");
        }
    }
}
