using System;
using UnityEngine;

namespace ClothingFitPreview
{
    internal enum CutoutChannels { DarkOnly, Red, Green, RedAndGreenPoint, RedAndGreenLinear, Alpha }

    internal static class PaintCutoutCoverage
    {
        // MainAlphaPlus FORWARD: option 0 bypasses mask clipping. Option 2
        // also multiplies output alpha by (red - cutoff + .0001)/(1.0001 - cutoff).
        // The other Koikatsu mask shaders use the two ordinary gates.
        internal static bool TryGates(float cutoff,float alphaA,float alphaB,int option,bool point,
            out CutoutChannels channels,out float threshold)
        {
            threshold=cutoff;
            channels=CutoutChannels.DarkOnly;
            if(option==0 || !(cutoff>0f))return false;
            bool red=1f-alphaA<cutoff, green=1f-alphaB<cutoff;
            if(option==2 && !red && cutoff>.0001f)
            {
                red=true;
                // A single coverage channel drives CPU and GPU picking. If
                // green is also gated, the looser threshold leaves only its
                // narrow boundary conservative instead of overshooting red.
                threshold=cutoff-.0001f;
            }
            if(!red && !green)return false;
            channels=red&&green?(point?CutoutChannels.RedAndGreenPoint:CutoutChannels.RedAndGreenLinear):
                red?CutoutChannels.Red:CutoutChannels.Green;
            return true;
        }

        internal static byte[] Extract(byte[] rgba,int width,int height,CutoutChannels channels,out byte minimum)
        {
            if(width<=0 || height<=0 || rgba==null || (long)width*height*4!=rgba.Length)
                throw new ArgumentException("Invalid visibility mask pixels.");
            var values=new byte[width*height];minimum=255;
            bool lowerRed=false,lowerGreen=false;
            for(int i=0;i<values.Length;i++)
            {
                int j=i*4;byte r=rgba[j],g=rgba[j+1];
                byte value;
                switch(channels)
                {
                    case CutoutChannels.Red: value=r;break;
                    case CutoutChannels.Green: value=g;break;
                    case CutoutChannels.DarkOnly: value=Math.Max(Math.Max(r,g),rgba[j+2]);break;
                    case CutoutChannels.Alpha: value=rgba[j+3];break;
                    default:
                        value=Math.Min(r,g);
                        lowerRed|=r<g;lowerGreen|=g<r;
                        break;
                }
                values[i]=value;if(value<minimum)minimum=value;
            }
            // min(filtered R, filtered G) is exactly filtered min(R,G) unless
            // the weaker channel switches within this 2x2 sampling footprint.
            // In just those footprints keep an upper bound. A narrow uncertain
            // border remains solid without hiding either colored region's holes.
            if(channels==CutoutChannels.RedAndGreenLinear && lowerRed && lowerGreen)
            {
                for(int y=0;y<height;y++)
                {
                    int row=y*width, nextRow=(y+1==height?0:y+1)*width;
                    for(int x=0;x<width;x++)
                    {
                        int nx=x+1==width?0:x+1;
                        int a=row+x,b=row+nx,c=nextRow+x,d=nextRow+nx;
                        int sa=Difference(rgba,a),sb=Difference(rgba,b),sc=Difference(rgba,c),sd=Difference(rgba,d);
                        if((sa<0||sb<0||sc<0||sd<0) && (sa>0||sb>0||sc>0||sd>0))
                        {
                            values[a]=Maximum(rgba,a);values[b]=Maximum(rgba,b);
                            values[c]=Maximum(rgba,c);values[d]=Maximum(rgba,d);
                        }
                    }
                }
            }
            return minimum==255?null:values;
        }

        private static int Difference(byte[] rgba,int pixel){int i=pixel*4;return rgba[i]-rgba[i+1];}
        private static byte Maximum(byte[] rgba,int pixel){int i=pixel*4;return Math.Max(rgba[i],rgba[i+1]);}
    }

    // A snapshot of the material's separate visibility mask in its own UV space.
    // The same UVs, eight-bit coverage and filtering rules feed CPU and GPU picking.
    internal sealed class PaintCutout
    {
        internal readonly Vector2[] UV;
        internal readonly byte[] Coverage;
        internal readonly int Width, Height;
        internal readonly bool Repeat, PointFilter;
        internal readonly float Threshold;

        internal PaintCutout(Vector2[] uv,byte[] coverage,int width,int height,bool repeat,bool pointFilter,float threshold)
        {
            if(uv==null || coverage==null || width<=0 || height<=0 || (long)width*height!=coverage.Length)
                throw new ArgumentException("Invalid visibility mask dimensions or coordinates.");
            UV=uv; Coverage=coverage; Width=width; Height=height;
            Repeat=repeat; PointFilter=pointFilter; Threshold=threshold;
        }

        internal bool IsVisible(int a,int b,int c,float weightB,float weightC)
        {
            if((uint)a>=(uint)UV.Length || (uint)b>=(uint)UV.Length || (uint)c>=(uint)UV.Length)return true;
            Vector2 start=UV[a], endB=UV[b], endC=UV[c];
            float u=start.x+(endB.x-start.x)*weightB+(endC.x-start.x)*weightC;
            float v=start.y+(endB.y-start.y)*weightB+(endC.y-start.y)*weightC;
            return VisibleAt(u,v);
        }

        // Visibility at one coordinate in this mask's own UV space.
        internal bool VisibleAt(float u,float v)
        {
            if(float.IsNaN(u)||float.IsInfinity(u)||float.IsNaN(v)||float.IsInfinity(v))return true;
            return Level(u,v)/255f>=Threshold;
        }

        // By Claude (0.50.282): how visible a point of a face is, 0 to 1.
        internal float Value(int a,int b,int c,float weightB,float weightC)
        {
            if((uint)a>=(uint)UV.Length || (uint)b>=(uint)UV.Length || (uint)c>=(uint)UV.Length)return 1f;
            Vector2 at=UV[a]+(UV[b]-UV[a])*weightB+(UV[c]-UV[a])*weightC;
            return float.IsNaN(at.x)||float.IsInfinity(at.x)||float.IsNaN(at.y)||float.IsInfinity(at.y)?1f:Level(at.x,at.y)/255f;
        }

        private float Level(float u,float v)
        {
            u=Repeat?u-Mathf.Floor(u):Mathf.Clamp01(u);
            v=Repeat?v-Mathf.Floor(v):Mathf.Clamp01(v);
            if(PointFilter)
            {
                int x=Math.Min((int)(u*Width),Width-1), y=Math.Min((int)(v*Height),Height-1);
                return Coverage[y*Width+x];
            }
            float px=u*Width-.5f, py=v*Height-.5f;
            int x0=Mathf.FloorToInt(px),y0=Mathf.FloorToInt(py);
            float dx=px-x0,dy=py-y0;
            int x1=Address(x0+1,Width), row1=Address(y0+1,Height)*Width;
            x0=Address(x0,Width);int row0=Address(y0,Height)*Width;
            float lo=Coverage[row0+x0]+(Coverage[row0+x1]-Coverage[row0+x0])*dx;
            float hi=Coverage[row1+x0]+(Coverage[row1+x1]-Coverage[row1+x0])*dx;
            return lo+(hi-lo)*dy;
        }

        // Normalized UVs above only permit an overrun of one texel at each edge.
        private int Address(int index,int length)
        {
            if(index<0)return Repeat?length-1:0;
            if(index>=length)return Repeat?0:length-1;
            return index;
        }
    }
}
