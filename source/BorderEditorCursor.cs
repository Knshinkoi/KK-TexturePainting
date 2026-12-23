using System;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class BorderEditor
    {
        // A screen overlay only. No draft, history entry, artwork upload or
        // live border bake is needed when the pointer or brush size changes.
        private Texture2D cursorTexture;
        private int cursorTip=-2, maskTip=-1;
        private int cursorSize;
        private float cursorAngle;
        private bool cursorFlipX,cursorFlipY;
        private byte[] cursorMask;
        private const int CursorPad=3;
        private static readonly Color32 CursorShadow=new Color32(9,15,23,245);

        private bool ShowsFootprint()
        {
            if(Canvas.Placing || tab==2 || picker.IsOpen || movingControl || !GUI.enabled)return false;
            if(GUIUtility.hotControl!=0 && GUIUtility.hotControl!=mouse)return false;
            if(tab==1)return true;
            if(tool>=7 || (filled && (tool==4 || tool==5)))return false;
            // While pulling a shape, the actual impression is already visible.
            return tool!=6 || mouse==0;
        }

        private void DrawBorderCursor(Rect band,Vector2 pointer)
        {
            if(!ShowsFootprint() || !band.Contains(pointer))return;
            if(host.HasBounds && !host.Screen.Contains(GUIUtility.GUIToScreenPoint(pointer)))return;
            if(!Canvas.Wrap && !imageArea.Contains(pointer))return;
            if(curveBase!=null && tool==3 && tab==0)
                for(int n=-1;n<=2;n++)if((ScreenPoint(control,n)-pointer).sqrMagnitude<110)return;

            // Work in the same repeat and bottom-up coordinates as BeginGesture.
            // One texture pixel may span different distances in X and Y.
            Vector2 point=Native(pointer);
            int shape=tab==0 && tool==6 && (tip!=3 || equipped!=null)?tip:-1;
            float size=tab==1?Mathf.Max(2,diameter):diameter;
            float w=size*imageArea.width/Canvas.Width,h=size*imageArea.height/Canvas.Height;
            PrepareCursor(shape,Mathf.Clamp(Mathf.CeilToInt(Mathf.Max(w,h)),8,512));
            Rect clip=Canvas.Wrap?band:imageArea;
            Color old=GUI.color;
            try
            {
                for(int y=mirrorY?1:0;y>=0;y--)
                for(int x=mirrorX?1:0;x>=0;x--)
                {
                    Vector2 q=point;
                    if(x!=0)q.x=Canvas.Width-q.x;
                    if(y!=0)q.y=Canvas.Height-q.y;
                    Vector2 centre=ScreenPoint(q,0);
                    if(Canvas.Wrap)centre.x+=Mathf.Round((pointer.x-centre.x)/imageArea.width)*imageArea.width;
                    bool mirrored=x!=0 || y!=0;
                    if(mirrored && (centre-pointer).sqrMagnitude<.25f && shape<0)continue;
                    int count=Canvas.Wrap?2:0;
                    for(int i=-count;i<=count;i++)
                    {
                        Vector2 at=new Vector2(centre.x+i*imageArea.width,centre.y);
                        bool main=!mirrored && i==0;
                        GUI.color=main?Color.white:new Color(.65f,.91f,1f,.72f);
                        DrawCursorCopy(clip,at,w,h,x!=0,(y!=0)^(Placement==2));
                    }
                }
                // A one-texel tip can be smaller than a screen pixel. Bracket
                // the hotspot without suggesting that its painted area is larger.
                if(Mathf.Max(w,h)<7)
                {
                    GUI.color=Color.white;
                    for(int i=0;i<4;i++)
                    {
                        float x=i<2?(i==0?-7:3):-.5f,y=i<2?-.5f:(i==2?-7:3);
                        Rect tick=new Rect(pointer.x+x,pointer.y+y,i<2?4:1,i<2?1:4);
                        if(clip.Contains(tick.min) && clip.Contains(tick.max))Box(tick,Color.white);
                    }
                }
            }
            finally{GUI.color=old;}
        }

        private void DrawCursorCopy(Rect clip,Vector2 c,float w,float h,bool flipX,bool flipY)
        {
            float scale=(float)cursorTexture.width/cursorSize;
            w*=scale;h*=scale;
            float x=c.x-.5f*w,y=c.y-.5f*h;
            Rect r=Rect.MinMaxRect(Math.Max(x,clip.xMin),Math.Max(y,clip.yMin),
                                   Math.Min(x+w,clip.xMax),Math.Min(y+h,clip.yMax));
            if(r.width<=0 || r.height<=0)return;
            float u=(r.x-x)/w,v=1-(r.yMax-y)/h;
            Rect uv=new Rect(flipX?1-u:u,flipY?1-v:v,(flipX?-1:1)*r.width/w,(flipY?-1:1)*r.height/h);
            GUI.DrawTextureWithTexCoords(r,cursorTexture,uv,true);
        }

        private void PrepareCursor(int shape,int size)
        {
            float angle=shape<0?0f:StampRotation;
            bool fx=shape>=0 && stampFlipX,fy=shape>=0 && stampFlipY;
            if(cursorTexture && cursorSize==size && cursorTip==shape && cursorAngle==angle
                && cursorFlipX==fx && cursorFlipY==fy)return;
            float c,s;
            new BorderPlacement{Angle=angle}.Rotation(out c,out s);
            // Include the rotated corners while keeping the on-canvas diameter unchanged.
            int side=Mathf.CeilToInt((Mathf.Abs(c)+Mathf.Abs(s))*size)+2*CursorPad;
            if(!cursorTexture || cursorTexture.width!=side)
            {
                if(cursorTexture)UnityEngine.Object.Destroy(cursorTexture);
                cursorTexture=new Texture2D(side,side,TextureFormat.RGBA32,false,PaintGameTarget.LinearUiTextures)
                {hideFlags=HideFlags.HideAndDontSave,filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Clamp};
            }
            var pixels=new Color32[side*side];
            if(shape<0)
            {
                float radius=.5f*size;
                for(int y=0;y<side;y++)for(int x=0;x<side;x++)
                {
                    float dx=x+.5f-side*.5f,dy=y+.5f-side*.5f;
                    float distance=Mathf.Abs(Mathf.Sqrt(dx*dx+dy*dy)-radius);
                    if(distance>2.2f)continue;
                    byte light=(byte)(12+243*Mathf.Clamp01(1.25f-distance));
                    pixels[y*side+x]=new Color32(light,light,light,(byte)(255*Mathf.Clamp01(2.2f-distance)));
                }
            }
            else
            {
                // Use the alpha of the actual tip. Preserve holes and asymmetry,
                // including when the canvas is flipped or mirrored.
                if(maskTip!=shape)
                {
                    cursorMask=shape==3?equipped.Coverage:BuiltInShapes.Rgba(StampIndex(shape));
                    maskTip=shape;
                }
                int sw=shape==3?equipped.Width:BuiltInShapes.Size,sh=shape==3?equipped.Height:BuiltInShapes.Size;
                for(int y=CursorPad;y<side-CursorPad;y++)for(int x=CursorPad;x<side-CursorPad;x++)
                {
                    float dx=(x+.5f-side*.5f)/size,dy=(y+.5f-side*.5f)/size;
                    float u=c*dx-s*dy,v=s*dx+c*dy;
                    if(u<-.5f || u>=.5f || v<-.5f || v>=.5f)continue;
                    int sx=Mathf.Min(sw-1,(int)((.5f+(fx?-u:u))*sw));
                    int sy=Mathf.Min(sh-1,(int)((.5f+(fy?-v:v))*sh));
                    int sample=sy*sw+sx;
                    byte a=cursorMask[shape==3?sample:sample*4+3];
                    if(a!=0)pixels[y*side+x]=new Color32(255,255,255,(byte)(a*.36f));
                }
                for(int y=1;y<side-1;y++)for(int x=1;x<side-1;x++)
                {
                    int k=y*side+x;
                    if(pixels[k].a==0)continue;
                    if(pixels[k-1].a==0 || pixels[k+1].a==0 || pixels[k-side].a==0 || pixels[k+side].a==0)
                        pixels[k].a=255;
                }
                for(int i=side+1;i<pixels.Length-side-1;i++)
                    if(pixels[i].a==0 && (pixels[i-1].a==255 || pixels[i+1].a==255 || pixels[i-side].a==255 || pixels[i+side].a==255))
                        pixels[i]=CursorShadow;
            }
            cursorTexture.SetPixels32(pixels);cursorTexture.Apply(false,false);
            cursorTip=shape;cursorSize=size;cursorAngle=angle;cursorFlipX=fx;cursorFlipY=fy;
        }
    }
}
