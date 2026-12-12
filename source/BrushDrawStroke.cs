using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal enum ArtworkTool { Pen, Eraser, Line, Curve, Ellipse, Rectangle, Fill, Select }

    internal sealed partial class BrushWarpEditor
    {
        private byte[] coverage, baseline;
        private int baselineSize, baselineOffset;
        private int clearLeft, clearBottom, clearRight, clearTop;
        private Color32 pigment;
        private bool rubbing;
        private float opacity;

        internal void BeginInk(Color color, float strength, bool erase)
        {
            Checkpoint();
            State state = undo[undo.Count - 1];
            FlattenDrawing();
            baseline = state.Values == null ? state.Source : (byte[])source.Clone();
            baselineSize = state.Values == null ? state.SourceSize : Size;
            baselineOffset = state.Values == null ? state.Origin : 0;
            if (coverage == null || coverage.Length != Size * Size)
                coverage = new byte[Size * Size];
            else if (clearRight >= clearLeft)
                for (int y = clearBottom; y <= clearTop; y++)
                    Array.Clear(coverage,y * Size + clearLeft,clearRight-clearLeft+1);
            clearLeft = clearBottom = Size;
            clearRight = clearTop = -1;
            pigment = Colors ? color : Color.black;
            opacity = Mathf.Clamp01(strength) * (erase || !Colors ? 1f : color.a);
            rubbing = erase;
        }

        internal void RestoreInk()
        {
            if (baseline == null || clearRight<clearLeft) return;
            int left=Math.Max(clearLeft,baselineOffset), right=Math.Min(clearRight,baselineOffset+baselineSize-1);
            for (int y=clearBottom;y<=clearTop;y++)
            {
                int row=y*Size+clearLeft, count=clearRight-clearLeft+1;
                Array.Clear(coverage,row,count);
                Array.Clear(source,row*4,count*4);
                if (right>=left && y>=baselineOffset && y<baselineOffset+baselineSize)
                    Buffer.BlockCopy(baseline,((y-baselineOffset)*baselineSize+left-baselineOffset)*4,
                        source,(y*Size+left)*4,(right-left+1)*4);
            }
            MarkDirty(clearLeft,clearBottom,clearRight,clearTop);
            clearLeft=clearBottom=Size; clearRight=clearTop=-1;
        }

        internal void EndInk() { baseline = null; }

        private void Changed(int x0, int y0, int x1, int y1)
        {
            if (x1 < x0 || y1 < y0) return;
            clearLeft = Math.Min(clearLeft,x0); clearRight = Math.Max(clearRight,x1);
            clearBottom = Math.Min(clearBottom,y0); clearTop = Math.Max(clearTop,y1);
            MarkDirty(x0,y0,x1,y1);
        }

        internal int RoomFor(Vector2 lo, Vector2 hi, float margin)
        {
            float outside = Mathf.Max(Mathf.Max(-lo.x,-lo.y), Mathf.Max(hi.x-Size,hi.y-Size)) + margin + 8;
            if (outside <= 0 || rubbing) return 0;
            int next = Math.Min(2048,Size + 256 * Mathf.CeilToInt(Mathf.Min(2048,outside) / 128));
            int add = (next - Size) / 2;
            if (next == Size) { Limit = true; return 0; }
            var grown = new byte[next*next*4];
            var mask = new byte[next*next];
            for (int y=0;y<Size;y++)
            {
                int offset = (y+add)*next+add;
                Buffer.BlockCopy(source,y*Size*4,grown,offset*4,Size*4);
                Buffer.BlockCopy(coverage,y*Size,mask,offset,Size);
            }
            viewZoom *= (float)next / Size;
            // Keep each artwork pixel anchored even for an odd final canvas increment.
            float halfPixel = (next-Size)*.5f-add;
            viewPan += new Vector2(halfPixel,-halfPixel) * lastCanvasScale;
            baselineOffset += add;
            clearLeft += add; clearRight += add; clearBottom += add; clearTop += add;
            coverage=mask; source=grown; Size=sourceSize=next;
            dirty=true;
            return add;
        }

        private void BlendPixel(int x, int y, int amount)
        {
            int index = y*Size+x;
            if (coverage[index] >= amount) return;
            coverage[index]=(byte)amount;
            int sx=x-baselineOffset, sy=y-baselineOffset;
            int src=(sx>=0 && sy>=0 && sx<baselineSize && sy<baselineSize) ? (sy*baselineSize+sx)*4 : -1;
            int old=src<0 ? 0 : baseline[src+3];
            int at=index*4, keep=old*(255-amount);
            if (rubbing) { source[at+3]=(byte)((keep+127)/255); return; }
            int total=amount*255+keep;
            if (keep==0) { source[at]=pigment.r; source[at+1]=pigment.g; source[at+2]=pigment.b; }
            else
            {
                source[at]=(byte)((pigment.r*amount*255+baseline[src]*keep+total/2)/total);
                source[at+1]=(byte)((pigment.g*amount*255+baseline[src+1]*keep+total/2)/total);
                source[at+2]=(byte)((pigment.b*amount*255+baseline[src+2]*keep+total/2)/total);
            }
            source[at+3]=(byte)((total+127)/255);
        }

        internal static Vector2 Reflect(Vector2 p,int size,int flip)
        {
            return new Vector2((flip&1)!=0 ? size-p.x : p.x,(flip&2)!=0 ? size-p.y : p.y);
        }

        internal void Segment(Vector2 a, Vector2 b, float diameter, float softness, int mirrors)
        {
            for (int flip=0;flip<4;flip++)
                if ((flip & mirrors)==flip)
                    SegmentOnce(Reflect(a,Size,flip),Reflect(b,Size,flip),Mathf.Max(.5f,diameter*.5f),softness);
        }

        private void SegmentOnce(Vector2 a,Vector2 b,float radius,float softness)
        {
            float dx=b.x-a.x,dy=b.y-a.y,len2=dx*dx+dy*dy;
            float outer=radius+.5f, outer2=outer*outer;
            int y0=Math.Max(0,Mathf.FloorToInt(Mathf.Min(a.y,b.y)-outer)), y1=Math.Min(Size-1,Mathf.CeilToInt(Mathf.Max(a.y,b.y)+outer));
            float inner=Mathf.Max(0,radius*(1-softness)-.5f);
            int minX=Size,maxX=-1;
            for (int y=y0;y<=y1;y++)
            {
                // A long diagonal visits only the strip reached by the pen.
                float t0=dy==0?0:Mathf.Clamp01((y+.5f-outer-a.y)/dy);
                float t1=dy==0?1:Mathf.Clamp01((y+.5f+outer-a.y)/dy);
                int x0=Math.Max(0,Mathf.FloorToInt(a.x+Mathf.Min(dx*t0,dx*t1)-outer));
                int x1=Math.Min(Size-1,Mathf.CeilToInt(a.x+Mathf.Max(dx*t0,dx*t1)+outer));
                minX=Math.Min(minX,x0); maxX=Math.Max(maxX,x1);
                for (int x=x0;x<=x1;x++)
                {
                    float px=x+.5f-a.x,py=y+.5f-a.y;
                    float t=len2==0?0:Mathf.Clamp01((px*dx+py*dy)/len2);
                    px-=dx*t; py-=dy*t;
                    float sq=px*px+py*py;
                    if (sq>=outer2) continue;
                    float fade=sq<=inner*inner ? 1 : Mathf.Clamp01((outer-Mathf.Sqrt(sq))/(outer-inner));
                    if (softness>0) fade=fade*fade*(3-2*fade);
                    BlendPixel(x,y,Mathf.RoundToInt(255*opacity*fade));
                }
            }
            Changed(minX,y0,maxX,y1);
        }

        internal void Solid(Vector2 a,Vector2 b,bool oval,int mirrors)
        {
            for (int flip=0;flip<4;flip++)
            {
                if ((flip&mirrors)!=flip) continue;
                Vector2 u=Reflect(a,Size,flip),v=Reflect(b,Size,flip);
                Vector2 center=(u+v)*.5f;
                float rx=Mathf.Max(.5f,Math.Abs(u.x-v.x)*.5f),ry=Mathf.Max(.5f,Math.Abs(u.y-v.y)*.5f);
                int y0=Math.Max(0,Mathf.CeilToInt(center.y-ry-.5f)), y1=Math.Min(Size-1,Mathf.FloorToInt(center.y+ry-.5f));
                for (int y=y0;y<=y1;y++)
                {
                    float h=(y+.5f-center.y)/ry;
                    float span=oval?rx*Mathf.Sqrt(Mathf.Max(0,1-h*h)):rx;
                    int x0=Math.Max(0,Mathf.FloorToInt(center.x-span)),x1=Math.Min(Size-1,Mathf.CeilToInt(center.x+span)-1);
                    for (int x=x0;x<=x1;x++)
                        BlendPixel(x,y,Mathf.RoundToInt(255*opacity*Mathf.Clamp01(Mathf.Min(x+1,center.x+span)-Mathf.Max(x,center.x-span))));
                    Changed(x0,y,x1,y);
                }
            }
        }

        // Scanline flood uses one seed per connected run. The same coverage mask marks
        // visited pixels, including on the symmetry axes.
        internal void Flood(Vector2 point,int mirrors)
        {
            int amount=Mathf.RoundToInt(255*opacity);
            if (amount==0) return;
            var seeds=new Stack<int>();
            for (int flip=0;flip<4;flip++)
            {
                if ((flip&mirrors)!=flip) continue;
                Vector2 p=Reflect(point,Size,flip);
                int x=Mathf.FloorToInt(p.x), y=Mathf.FloorToInt(p.y);
                if (x<0 || y<0 || x>=Size || y>=Size) continue;
                int seed=y*Size+x, rgba=seed*4;
                Color32 target=new Color32(source[rgba],source[rgba+1],source[rgba+2],source[rgba+3]);
                seeds.Push(seed);
                while (seeds.Count>0)
                {
                    int start=seeds.Pop();
                    if (!FloodMatch(start,target)) continue;
                    int row=start/Size, left=start%Size;
                    while (left>0 && FloodMatch(row*Size+left-1,target)) left--;
                    bool up=false,down=false;
                    int right=left;
                    for (;right<Size && FloodMatch(row*Size+right,target);right++)
                    {
                        int at=row*Size+right;
                        BlendPixel(right,row,amount);
                        bool nextUp=row+1<Size && FloodMatch(at+Size,target);
                        bool nextDown=row>0 && FloodMatch(at-Size,target);
                        if (nextUp && !up) seeds.Push(at+Size);
                        if (nextDown && !down) seeds.Push(at-Size);
                        up=nextUp; down=nextDown;
                    }
                    Changed(left,row,right-1,row);
                }
            }
        }
        private bool FloodMatch(int index,Color32 target)
        {
            int at=index*4;
            return coverage[index]==0 && source[at+3]==target.a &&
                (target.a==0 || (source[at]==target.r && source[at+1]==target.g && source[at+2]==target.b));
        }
    }
}
