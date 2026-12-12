using System;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class BrushWarpEditor
    {
        internal Rect SelectArea(Vector2 a,Vector2 b)
        {
            int x0=Mathf.Clamp(Mathf.FloorToInt(Mathf.Min(a.x,b.x)),0,Size);
            int y0=Mathf.Clamp(Mathf.FloorToInt(Mathf.Min(a.y,b.y)),0,Size);
            int x1=Mathf.Clamp(Mathf.CeilToInt(Mathf.Max(a.x,b.x)),0,Size);
            int y1=Mathf.Clamp(Mathf.CeilToInt(Mathf.Max(a.y,b.y)),0,Size);
            return new Rect(x0,y0,x1-x0,y1-y0);
        }

        internal Rect TransformArea(Rect box,Vector2 offset,float scale,bool quarterTurn,bool flipX,bool flipY,bool copy)
        {
            int sx=(int)box.x, sy=(int)box.y, w=(int)box.width, h=(int)box.height;
            if (w<1 || h<1 || sx<0 || sy<0 || sx+w>Size || sy+h>Size) return new Rect();
            float limit=Size/(float)Math.Max(w,h);
            scale=Mathf.Clamp(scale,.01f,limit);
            int dw=Mathf.Max(1,Mathf.RoundToInt((quarterTurn?h:w)*scale));
            int dh=Mathf.Max(1,Mathf.RoundToInt((quarterTurn?w:h)*scale));
            int dx=Mathf.Clamp(Mathf.RoundToInt(box.center.x+offset.x-dw*.5f),0,Size-dw);
            int dy=Mathf.Clamp(Mathf.RoundToInt(box.center.y+offset.y-dh*.5f),0,Size-dh);
            Rect dest=new Rect(dx,dy,dw,dh);
            if (!quarterTurn && !flipX && !flipY && dest==box && !copy) return box;
            Checkpoint();
            FlattenDrawing();
            byte[] pixels=new byte[w*h*4];
            for (int y=0;y<h;y++)
            {
                int row=((sy+y)*Size+sx)*4;
                Buffer.BlockCopy(source,row,pixels,y*w*4,w*4);
                if (!copy) Array.Clear(source,row,w*4);
            }
            for (int y=0;y<dh;y++)
            for (int x=0;x<dw;x++)
            {
                float u=(x+.5f)/dw,v=(y+.5f)/dh;
                if (flipX) u=1-u;
                if (flipY) v=1-v;
                float px=(quarterTurn?1-v:u)*w, py=(quarterTurn?u:v)*h;
                int at=((dy+y)*Size+dx+x)*4;
                if (dw==(quarterTurn?h:w) && dh==(quarterTurn?w:h))
                {
                    int src=(Mathf.Min(h-1,(int)py)*w+Mathf.Min(w-1,(int)px))*4;
                    CompositePixel(at,pixels[src],pixels[src+1],pixels[src+2],pixels[src+3]);
                }
                else ResampleSelection(at,pixels,w,h,px-.5f,py-.5f);
            }
            if (!copy) MarkDirty(sx,sy,sx+w-1,sy+h-1);
            MarkDirty(dx,dy,dx+dw-1,dy+dh-1);
            return dest;
        }

        private void CompositePixel(int at,int red,int green,int blue,int alpha)
        {
            if (alpha==0) return;
            int keep=source[at+3]*(255-alpha), ink=alpha*255, sum=ink+keep;
            source[at]=(byte)((red*ink+source[at]*keep+sum/2)/sum);
            source[at+1]=(byte)((green*ink+source[at+1]*keep+sum/2)/sum);
            source[at+2]=(byte)((blue*ink+source[at+2]*keep+sum/2)/sum);
            source[at+3]=(byte)((sum+127)/255);
        }

        private void ResampleSelection(int at,byte[] pixels,int w,int h,float x,float y)
        {
            x=Mathf.Clamp(x,0,w-1); y=Mathf.Clamp(y,0,h-1);
            int left=(int)x,bottom=(int)y;
            float fx=x-left,fy=y-bottom,alpha=0,red=0,green=0,blue=0;
            for (int iy=0;iy<=1;iy++)
            for (int ix=0;ix<=1;ix++)
            {
                int sample=(Math.Min(h-1,bottom+iy)*w+Math.Min(w-1,left+ix))*4;
                float weight=(ix==0?1-fx:fx)*(iy==0?1-fy:fy)*pixels[sample+3];
                alpha+=weight; red+=weight*pixels[sample]; green+=weight*pixels[sample+1]; blue+=weight*pixels[sample+2];
            }
            if (alpha>=.5f)
                CompositePixel(at,Mathf.RoundToInt(red/alpha),Mathf.RoundToInt(green/alpha),Mathf.RoundToInt(blue/alpha),Mathf.RoundToInt(alpha));
        }
    }
}
