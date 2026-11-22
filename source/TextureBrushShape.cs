using System;
namespace ClothingFitPreview
{
    internal sealed class TextureBrushShape
    {
        internal readonly int Width, Height;
        internal readonly byte[] Coverage;
        // Straight RGBA, bottom row first. Alpha is the brush shape, never the
        // target layer's alpha value. The supplied buffer is owned by this shape.
        internal readonly byte[] ColorRgba;
        internal bool HasColors { get { return ColorRgba != null; } }
        private readonly float scaleX = 1, scaleY = 1;
        // By Claude (0.43.74): the brush footprint's side in image pixels (the longer side).
        internal int Side { get { return Math.Max(Width, Height); } }
        private byte[] squareCoverage, squareColors;
        // The image centered on a transparent square (for the GPU, which samples a square).
        internal byte[] SquareCoverage()
        {
            if (Width == Height) return Coverage;
            if (squareCoverage != null) return squareCoverage;
            int side = Side, ox = (side - Width) / 2, oy = (side - Height) / 2; var square = new byte[side * side];
            for (int y = 0; y < Height; y++) Buffer.BlockCopy(Coverage, y * Width, square, (y + oy) * side + ox, Width);
            return squareCoverage = square;
        }
        internal byte[] SquareColorRgba()
        {
            if (Width == Height || ColorRgba == null) return ColorRgba;
            if (squareColors != null) return squareColors;
            int side = Side, ox = (side - Width) / 2, oy = (side - Height) / 2; var square = new byte[side * side * 4];
            for (int y = 0; y < Height; y++) Buffer.BlockCopy(ColorRgba, y * Width * 4, square, ((y + oy) * side + ox) * 4, Width * 4);
            return squareColors = square;
        }
        // By Claude (0.43.69): relief brushes made from normal maps. Signed: brightness 0.5 is
        // the surface level, lighter is raised and darker is sunken. ReliefDepth: the original
        // relief height in the source image's pixels (0 = unknown).
        internal bool IsRelief, SignedRelief;
        internal float ReliefDepth;
        private readonly System.Collections.Generic.List<byte[]> colorLevels;
        private readonly System.Collections.Generic.List<byte[]> levels = new System.Collections.Generic.List<byte[]>();
        private readonly System.Collections.Generic.List<int> widths = new System.Collections.Generic.List<int>(), heights = new System.Collections.Generic.List<int>();
        internal TextureBrushShape(int width,int height,byte[] rgba,bool keepColors=false)
        {
            if(width<1||height<1||width>2048||height>2048||rgba==null||rgba.Length!=width*height*4)throw new ArgumentException("Choose a black-and-white PNG up to 2048 pixels per side.");
            Width=width;Height=height;Coverage=new byte[width*height];
            // By Claude (0.43.74): a non-square image keeps its proportions inside the square brush
            // footprint (centered, empty around it) instead of being stretched to fill it.
            if(width>height)scaleY=width/(float)height;else if(height>width)scaleX=height/(float)width;
            if(keepColors)
            {
                ColorRgba=rgba;
                colorLevels=new System.Collections.Generic.List<byte[]> { rgba };
            }
            for(int i=0;i<Coverage.Length;i++)
            {
                int at=i*4,r=rgba[at],g=rgba[at+1],b=rgba[at+2];
                if(keepColors) { Coverage[i]=rgba[at+3]; continue; }
                if(rgba[at+3]!=0 && Math.Max(r,Math.Max(g,b))-Math.Min(r,Math.Min(g,b))>8)throw new ArgumentException("Brush images must be black and white or shades of gray. Black paints; white and transparent parts leave the texture alone.");
                Coverage[i]=(byte)(((255-(r+g+b)/3)*rgba[at+3]+127)/255);
            }
            levels.Add(Coverage); widths.Add(width); heights.Add(height);
            while(width>1 || height>1)
            {
                int nextWidth=Math.Max(1,(width+1)/2), nextHeight=Math.Max(1,(height+1)/2);
                byte[] prior=levels[levels.Count-1], next=new byte[nextWidth*nextHeight];
                byte[] priorColor=keepColors?colorLevels[colorLevels.Count-1]:null;
                byte[] nextColor=keepColors?new byte[next.Length*4]:null;
                for(int y=0;y<nextHeight;y++)for(int x=0;x<nextWidth;x++)
                {
                    int sum=0,count=0,red=0,green=0,blue=0;
                    for(int iy=y*2;iy<Math.Min(height,y*2+2);iy++)for(int ix=x*2;ix<Math.Min(width,x*2+2);ix++)
                    {
                        int src=iy*width+ix,alpha=prior[src];sum+=alpha;count++;
                        if(keepColors)
                        {
                            red+=priorColor[src*4]*alpha;
                            green+=priorColor[src*4+1]*alpha;
                            blue+=priorColor[src*4+2]*alpha;
                        }
                    }
                    int dst=y*nextWidth+x;
                    next[dst]=(byte)((sum+count/2)/count);
                    if(keepColors && sum>0)
                    {
                        nextColor[dst*4]=(byte)((red+sum/2)/sum);
                        nextColor[dst*4+1]=(byte)((green+sum/2)/sum);
                        nextColor[dst*4+2]=(byte)((blue+sum/2)/sum);
                        nextColor[dst*4+3]=next[dst];
                    }
                }
                if(keepColors)colorLevels.Add(nextColor);
                levels.Add(next); widths.Add(nextWidth); heights.Add(nextHeight); width=nextWidth;height=nextHeight;
            }
        }
        internal static void ValidatePng(byte[] data)
        {
            byte[] signature={137,80,78,71,13,10,26,10};
            if(data==null||data.Length<33)throw new ArgumentException("Choose a complete PNG brush image.");
            for(int i=0;i<signature.Length;i++)if(data[i]!=signature[i])throw new ArgumentException("Brush shapes must be PNG images.");
            if(data[12]!=73||data[13]!=72||data[14]!=68||data[15]!=82)throw new ArgumentException("The PNG brush header is invalid.");
            uint width=(uint)data[16]<<24|(uint)data[17]<<16|(uint)data[18]<<8|data[19];
            uint height=(uint)data[20]<<24|(uint)data[21]<<16|(uint)data[22]<<8|data[23];
            if(width<1||height<1||width>2048||height>2048)throw new ArgumentException("Choose a PNG brush up to 2048 pixels per side.");
        }
        internal float Sample(float x,float y) { return SampleLevel(x,y,0); }
        // Filter the source at the footprint of one destination texel. This
        // preserves thin details while shrinking or rotating a large PNG.
        internal float SampleFiltered(float x,float y,float sourcePixelsPerTexel)
        {return PrepareFilter(sourcePixelsPerTexel).Sample(x,y);}
        internal struct Filter
        {
            internal TextureBrushShape Shape;internal int Lower,Upper;internal float Mix;
            internal float Sample(float x,float y)
            {
                if(Lower==0&&Upper==0)return Shape.SampleLevel(x,y,0);
                return Shape.SampleLevel(x,y,Lower)*(1-Mix)+Shape.SampleLevel(x,y,Upper)*Mix;
            }
            internal float SampleColor(float x,float y,out byte r,out byte g,out byte b)
            {
                r=g=b=0;
                if(x < -1 || x > 1 || y < -1 || y > 1 || !Shape.HasColors)return 0;
                ColorSum sum=new ColorSum();
                Shape.SampleColorLevel(x,y,Lower,1-Mix,ref sum);
                if(Mix>0)Shape.SampleColorLevel(x,y,Upper,Mix,ref sum);
                if(sum.Alpha<=0)return 0;
                r=RoundedByte(sum.R/sum.Alpha);
                g=RoundedByte(sum.G/sum.Alpha);
                b=RoundedByte(sum.B/sum.Alpha);
                return sum.Alpha/255f;
            }
        }
        private static byte RoundedByte(float value) {return (byte)Math.Min(255,(int)(value+.5f));}
        private struct ColorSum
        {
            internal float R,G,B,Alpha;
            internal void Add(byte[] pixels,int pixel,float weight)
            {
                int at=pixel*4;
                float alpha=pixels[at+3]*weight;
                Alpha+=alpha;R+=pixels[at]*alpha;G+=pixels[at+1]*alpha;B+=pixels[at+2]*alpha;
            }
        }
        private void SampleColorLevel(float x,float y,int level,float weight,ref ColorSum sum)
        {
            x*=scaleX;y*=scaleY; // By Claude (0.43.74): keep proportions
            if(x < -1||x>1||y < -1||y>1)return;
            int width=widths[level],height=heights[level];
            float px=Math.Max(0,Math.Min(width-1,(x*.5f+.5f)*width-.5f)),py=Math.Max(0,Math.Min(height-1,(y*.5f+.5f)*height-.5f));
            int ix=(int)px,iy=(int)py,nx=Math.Min(width-1,ix+1),ny=Math.Min(height-1,iy+1);
            float fx=px-ix,fy=py-iy;
            byte[] data=colorLevels[level];
            sum.Add(data,iy*width+ix,weight*(1-fx)*(1-fy));
            sum.Add(data,iy*width+nx,weight*fx*(1-fy));
            sum.Add(data,ny*width+ix,weight*(1-fx)*fy);
            sum.Add(data,ny*width+nx,weight*fx*fy);
        }
        // A triangle has a constant UV derivative. Choose its mip levels once,
        // rather than taking a logarithm for every painted destination texel.
        internal Filter PrepareFilter(float sourcePixelsPerTexel)
        {
            if(sourcePixelsPerTexel<=1)return new Filter{Shape=this};
            float level=(float)(Math.Log(sourcePixelsPerTexel)/Math.Log(2));
            int lower=Math.Min(levels.Count-1,(int)level),upper=Math.Min(levels.Count-1,lower+1);
            float mix=Math.Min(1,level-lower);
            return new Filter{Shape=this,Lower=lower,Upper=upper,Mix=mix};
        }
        private float SampleLevel(float x,float y,int level)
        {
            x*=scaleX;y*=scaleY; // By Claude (0.43.74): keep proportions
            if(x < -1||x>1||y < -1||y>1)return 0;
            int width=widths[level],height=heights[level];byte[] data=levels[level];
            float px=Math.Max(0,Math.Min(width-1,(x*.5f+.5f)*width-.5f)),py=Math.Max(0,Math.Min(height-1,(y*.5f+.5f)*height-.5f));
            int ix=(int)px,iy=(int)py,nx=Math.Min(width-1,ix+1),ny=Math.Min(height-1,iy+1);
            float fx=px-ix,fy=py-iy;
            return ((data[iy*width+ix]*(1-fx)+data[iy*width+nx]*fx)*(1-fy)+(data[ny*width+ix]*(1-fx)+data[ny*width+nx]*fx)*fy)/255f;
        }

        // By Claude (0.43.54): the image as an endlessly repeating pattern. u and v are
        // in tiles (1 = one image width/height) and wrap around, so a tileable image has
        // no seam between repeats. pixelsPerTexel (image pixels covered by one painted
        // texel) picks the pre-shrunk copies, so small or distant patterns do not
        // shimmer. Returns the pattern's coverage; colors only for color images.
        internal float SampleTiled(float u,float v,float pixelsPerTexel,out byte r,out byte g,out byte b)
        {
            int lower=0,upper=0;float mix=0;
            if(pixelsPerTexel>1)
            {
                float level=(float)(Math.Log(pixelsPerTexel)/Math.Log(2));
                lower=Math.Min(levels.Count-1,(int)level);upper=Math.Min(levels.Count-1,lower+1);mix=Math.Min(1,level-lower);
            }
            float coverage=TiledLevel(u,v,lower,1-mix,out r,out g,out b);
            if(mix>0)
            {
                byte r2,g2,b2;float upperCoverage=TiledLevel(u,v,upper,mix,out r2,out g2,out b2);
                float total=coverage+upperCoverage;
                if(HasColors && total>0)
                {
                    r=(byte)Math.Min(255,(int)((r*coverage+r2*upperCoverage)/total+.5f));
                    g=(byte)Math.Min(255,(int)((g*coverage+g2*upperCoverage)/total+.5f));
                    b=(byte)Math.Min(255,(int)((b*coverage+b2*upperCoverage)/total+.5f));
                }
                coverage=total;
            }
            return Math.Min(1f,coverage);
        }
        // Coverage of one level times weight; color weighted by coverage (straight RGB).
        private float TiledLevel(float u,float v,int level,float weight,out byte r,out byte g,out byte b)
        {
            r=g=b=0;
            int width=widths[level],height=heights[level];
            double fu=u-Math.Floor(u),fv=v-Math.Floor(v);
            float px=(float)(fu*width-.5),py=(float)(fv*height-.5);
            int ix=(int)Math.Floor(px),iy=(int)Math.Floor(py);
            float fx=px-ix,fy=py-iy;
            int x0=Wrap(ix,width),x1=Wrap(ix+1,width),y0=Wrap(iy,height),y1=Wrap(iy+1,height);
            float w00=(1-fx)*(1-fy),w10=fx*(1-fy),w01=(1-fx)*fy,w11=fx*fy;
            byte[] data=levels[level];
            int a00=y0*width+x0,a10=y0*width+x1,a01=y1*width+x0,a11=y1*width+x1;
            float coverage=(data[a00]*w00+data[a10]*w10+data[a01]*w01+data[a11]*w11)/255f;
            if(HasColors)
            {
                byte[] color=colorLevels[level];
                // Weight each sample's color by its own coverage, like the brush.
                float c00=data[a00]*w00,c10=data[a10]*w10,c01=data[a01]*w01,c11=data[a11]*w11,sum=c00+c10+c01+c11;
                if(sum>0)
                {
                    r=(byte)Math.Min(255,(int)((color[a00*4]*c00+color[a10*4]*c10+color[a01*4]*c01+color[a11*4]*c11)/sum+.5f));
                    g=(byte)Math.Min(255,(int)((color[a00*4+1]*c00+color[a10*4+1]*c10+color[a01*4+1]*c01+color[a11*4+1]*c11)/sum+.5f));
                    b=(byte)Math.Min(255,(int)((color[a00*4+2]*c00+color[a10*4+2]*c10+color[a01*4+2]*c01+color[a11*4+2]*c11)/sum+.5f));
                }
            }
            return coverage*weight;
        }
        private static int Wrap(int value,int size){int m=value%size;return m<0?m+size:m;}
    }
    // Distance accumulation is independent of mouse-event frequency. A held
    // image does not repaint, and partial movement carries into the next event.
    internal sealed class TextureBrushSpacing
    {
        private bool started;
        private float remainder,previousSpacing;
        internal void Reset(){started=false;remainder=previousSpacing=0;}
        internal void Positions(float distance,float spacing,System.Collections.Generic.List<float> fractions)
        {
            fractions.Clear();spacing=Math.Max(1,spacing);distance=Math.Max(0,distance);
            // Wheel resizing can change spacing during a held stroke. Keep the
            // fraction already travelled; never emit a point behind this segment.
            if(previousSpacing>0 && previousSpacing!=spacing)remainder=remainder/previousSpacing*spacing;
            previousSpacing=spacing;
            if(!started){fractions.Add(0);started=true;}
            if(distance<=.000001f)return;
            float first=spacing-remainder;
            for(float at=first;at<=distance+.0001f;at+=spacing)
            {
                fractions.Add(Math.Min(1,at/distance));
                if(fractions.Count>4096)throw new InvalidOperationException("This stroke is too long. Use a shorter drag.");
            }
            remainder=(remainder+distance)%spacing;
            if(remainder<.0001f || spacing-remainder<.0001f)remainder=0;
        }
    }
}
