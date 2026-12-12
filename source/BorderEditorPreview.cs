using System;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class BorderEditor
    {
        private Texture2D canvasTexture,strip,checks;
        private int uploaded=-1,stripRevision=-1,stripMode,stripPlacement,stripBack,stripWidth,stripHeight;
        private Color stripColor;
        private Color32[] stripPixels;

        private static Texture2D Texture(int w,int h)
        {
            return new Texture2D(w,h,TextureFormat.RGBA32,false,false)
            {hideFlags=HideFlags.HideAndDontSave,filterMode=FilterMode.Bilinear,wrapMode=TextureWrapMode.Repeat};
        }
        private void Upload()
        {
            if(uploaded==Canvas.Revision && canvasTexture)return;
            if(!canvasTexture || canvasTexture.width!=Canvas.Width || canvasTexture.height!=Canvas.Height)
            {
                if(canvasTexture)UnityEngine.Object.Destroy(canvasTexture);
                canvasTexture=Texture(Canvas.Width,Canvas.Height);
            }
            canvasTexture.LoadRawTextureData(Canvas.Pixels);canvasTexture.Apply(false,false);
            uploaded=Canvas.Revision;
        }
        private static void Box(Rect r,Color color)
        {
            Color old=GUI.color;GUI.color=color;GUI.DrawTexture(r,Texture2D.whiteTexture);GUI.color=old;
        }
        private Rect handleClip;
        private void Line(Vector2 a,Vector2 b,Color color)
        {
            if(!CanvasPreviewGeometry.ClipLine(handleClip,ref a,ref b))return;
            Matrix4x4 old=GUI.matrix;
            try
            {
                Vector2 v=b-a;PreviewGuiGeometry.Rotate(Mathf.Atan2(v.y,v.x)*Mathf.Rad2Deg,a);
                Box(new Rect(a.x,a.y-.65f,v.magnitude,1.3f),color);
            }
            finally{GUI.matrix=old;}
        }
        private static void Handle(Vector2 p,bool corner)
        {
            Box(new Rect(p.x-5,p.y-5,10,10),new Color32(33,14,30,255));
            Box(new Rect(p.x-4,p.y-4,8,8),corner?Pink:Color.white);
        }
        private void DrawHandles()
        {
            if(Canvas.Placing)
            {
                BorderPlacement p=Canvas.Pose;
                for(int i=Canvas.Wrap?-1:0;i<=(Canvas.Wrap?2:0);i++)
                {
                    if(!FrameVisible(p,i))continue;
                    for(int n=0;n<8;n+=2)
                    {
                        int j=(n+2)%8;
                        Line(ScreenPoint(p.Point(U[n],V[n]),i),ScreenPoint(p.Point(U[j],V[j]),i),Pink);
                    }
                    for(int n=0;n<8;n++)Handle(ScreenPoint(p.Point(U[n],V[n]),i),(n%2)==0);
                }
            }
            else if(curveBase!=null || selection.width>0)
            {
                for(int i=-1;i<=2;i++)
                {
                    if(curveBase!=null)
                    {
                        Vector2 p=ScreenPoint(control,i);
                        Line(ScreenPoint(start,i),p,Pink);Line(p,ScreenPoint(end,i),Pink);Handle(p,true);
                    }
                    else
                    {
                        Vector2 a=ScreenPoint(new Vector2(selection.x,selection.y),i),b=ScreenPoint(new Vector2(selection.xMax,selection.yMax),i);
                        Vector2 c=new Vector2(a.x,b.y),d=new Vector2(b.x,a.y);
                        Line(a,c,Pink);Line(c,b,Pink);Line(b,d,Pink);Line(d,a,Pink);
                    }
                }
            }
        }
        private Color Back
        {
            get{return background==3?customColor:(Color)(background==1?new Color32(234,223,216,255):new Color32(20,32,51,255));}
        }
        private void Backdrop(Rect r)
        {
            if(background!=2){Box(r,Back);return;}
            if(!checks)
            {
                checks=Texture(2,2);checks.filterMode=FilterMode.Point;
                Color32 a=new Color32(65,73,87,255),b=new Color32(46,52,65,255);
                checks.SetPixels32(new[]{a,b,b,a});checks.Apply(false,false);
            }
            GUI.DrawTextureWithTexCoords(r,checks,new Rect(0,0,r.width/22,r.height/22));
        }
        private void Template(Rect area,Rect band,float y)
        {
            Color shade=guide;shade.a=guideOpacity*.12f;
            Box(new Rect(area.x,band.y,area.width,y-band.y),shade);
            shade.a=guideOpacity;
            for(float x=area.x;x<area.xMax;x+=11)Box(new Rect(x,y,7,1.3f),shade);
        }
        // Measure the actual controls, including wrapped rows and the optional brush
        // picker. Only the image and the live preview share any spare vertical room.
        private float canvasRoom,previewHeight=104f,canvasHeight;
        private void MeasureCanvasSpace(float end,float preview,float viewport)
        {
            if(viewport>0 && end>0)
                canvasRoom=Mathf.Max(0,Mathf.Floor(viewport-end+preview+canvasHeight-8));
        }
        private void DrawCanvas(UiTheme theme)
        {
            float aspect=(float)Canvas.Width/Canvas.Height;
            if(Event.current.type==EventType.Layout && (mouse==0 || canvasHeight<=0))
            {
                // Reserve the scroll bar's space even when it disappears. Otherwise
                // opening a shorter toolbar makes the image jump twice in a row.
                float span=window.width-67f;
                float minHeight=Mathf.Clamp(span*.7f/aspect,72f,Mathf.Max(180f,window.height*.4f));
                // Keep a sliver of each neighbouring repeat for the join. Once the
                // artwork fits at full width, give the rest to the preview below it.
                float fit=Mathf.Max(1,Mathf.Floor((span-128f)/aspect));
                canvasHeight=Mathf.Min(fit,Mathf.Max(minHeight,canvasRoom-104f));
                previewHeight=Mathf.Max(104f,canvasRoom-canvasHeight);
            }
            Rect r=GUILayoutUtility.GetRect(1,canvasHeight+60,GUILayout.ExpandWidth(true));
            if(Event.current.type==EventType.Layout)
            {
                // Layout gives us a placeholder rectangle. Preserve the last real
                // geometry until Unity supplies the next input or repaint rect.
                GUIUtility.GetControlID(0x424341,FocusType.Passive);
                return;
            }
            float height=canvasHeight;
            float width=Mathf.Max(1f,Mathf.Min(height*aspect,r.width-2));
            // At most one neighbouring tile is interactive on each side.
            if(r.width>width*3){r.x+=(r.width-width*3)*.5f;r.width=width*3;}
            imageArea=new Rect(r.center.x-width*.5f,r.y+41,width,height);
            Rect band=new Rect(r.x,imageArea.y,r.width,height);
            // Consume a wheel notch here, before the enclosing scroll view can
            // move. Only the visible drawing surface owns an unmodified wheel.
            Event e=Event.current;
            if(e.type==EventType.ScrollWheel && !e.shift && (Canvas.Wrap?band:imageArea).Contains(e.mousePosition)
                && (!host.HasBounds || host.Screen.Contains(GUIUtility.GUIToScreenPoint(e.mousePosition))))
                BrushWheel(e);
            HandleCanvas(r);
            if(Event.current.type!=EventType.Repaint)return;
            Upload();
            Box(r,new Color32(9,18,29,255));
            float side=imageArea.x-r.x;
            Box(new Rect(imageArea.x,r.y,imageArea.width,22),new Color32(27,51,71,255));
            GUI.Label(new Rect(r.x,r.y,side,22),"Previous",iconName);
            GUI.Label(new Rect(imageArea.x,r.y,imageArea.width,22),seam?"Seam centred":"One repeat",caption);
            GUI.Label(new Rect(imageArea.xMax,r.y,side,22),"Next",iconName);
            Backdrop(band);
            float edge=Placement==0?band.yMax:Placement==1?band.center.y:band.y;
            if(guideMode==0)Template(r,band,edge);
            Rect uv=new Rect((seam?.5f:0)-side/imageArea.width,Placement==2?1:0,band.width/imageArea.width,Placement==2?-1:1);
            GUI.DrawTextureWithTexCoords(band,canvasTexture,uv,true);
            Color dim=new Color32(6,12,22,150);
            Box(new Rect(r.x,band.y,side,height),dim);Box(new Rect(imageArea.xMax,band.y,side,height),dim);
            if(guideMode==1)Template(r,band,edge);
            if(grid)
            {
                Color faint=new Color32(190,220,255,56);
                for(int i=1;i<16;i++)Box(new Rect(imageArea.x+i*imageArea.width/16,band.y,1,height),faint);
                for(int i=1;i<4;i++)Box(new Rect(imageArea.x,band.y+height*i/4,imageArea.width,1),faint);
            }
            for(float y=r.y+23;y<r.yMax;y+=7)
            {
                Box(new Rect(imageArea.x,y,1,4),Blue);Box(new Rect(imageArea.xMax,y,1,4),Blue);
                if(seam)Box(new Rect(imageArea.center.x,y,1.5f,4),Pink);
            }
            if(guideMode!=2 && guideOpacity>0)
            {
                Color old=GUI.color;GUI.color=new Color(1,1,1,Mathf.Clamp01(guideOpacity*1.6f));
                if(Placement!=2)GUI.Label(new Rect(r.x+1,band.y-19,61,19),"Inside",caption);
                if(Placement!=0)GUI.Label(new Rect(r.x+1,band.yMax,61,19),"Outside",caption);
                Rect tag=new Rect(r.x+3,edge-9,48,18);
                Box(tag,new Color32(9,18,29,230));GUI.Label(tag,"Edge",caption);GUI.color=old;
            }
            // Clip the controls separately so an off-tile corner never draws on the UI.
            Rect clip=new Rect(r.x,r.y+22,r.width,r.height-22);
            Rect saved=imageArea;
            GUI.BeginClip(clip);
            try
            {
                imageArea.x-=clip.x;imageArea.y-=clip.y;
                handleClip=new Rect(0,0,clip.width,clip.height);
                DrawHandles();
            }
            finally{imageArea=saved;GUI.EndClip();}
            DrawBorderCursor(band,Event.current.mousePosition);
        }

        // The small hem preview reads the same unadorned RGBA repeat as Place
        // and Save. Interpolate over the backdrop in premultiplied space.
        private static void Mix(byte[] src,int k,float f,ref float r,ref float g,ref float b,ref float a)
        {
            float weight=src[k+3]*(f/255f);
            r+=src[k]*weight;g+=src[k+1]*weight;b+=src[k+2]*weight;a+=weight;
        }
        private void DrawStrip(Rect area)
        {
            const int w=720,h=108;
            if(!strip){strip=Texture(w,h);stripPixels=new Color32[w*h];}
            if(stripRevision!=Canvas.Revision || stripMode!=viewMode || stripPlacement!=Placement || stripBack!=background || stripColor!=Back || stripWidth!=(int)area.width || stripHeight!=(int)area.height)
            {
                stripWidth=(int)area.width;stripHeight=(int)area.height;
                byte[] src=Canvas.Pixels;int sw=Canvas.Width,sh=Canvas.Height;
                Color32 bg=QualitySettings.activeColorSpace==ColorSpace.Linear?Back.gamma:Back;
                float amplitude=viewMode==0?0:viewMode==1?14:22,band=h-12-2*amplitude;
                float scale=Mathf.Max(.01f,area.height/area.width*w/h),repeat=Mathf.Max(1f,band*sw/sh*scale);
                for(int x=0;x<w;x++)
                {
                    float t=(x+.5f)/w-.5f;
                    float centre=h*.5f+amplitude*(viewMode==1?Mathf.Cos(t*Mathf.PI*2):1-4*Mathf.Abs(t));
                    float edge=centre+band*.5f*(1-Placement);
                    float u=(.5f+t*w/repeat)*sw-.5f;
                    int col=Mathf.FloorToInt(u);u-=col;col=(col%sw+sw)%sw;
                    int nextCol=(col+1)%sw;
                    float fold=.98f+.13f*Mathf.Cos(12*Mathf.PI*t);
                    for(int y=0;y<h;y++)
                    {
                        float offset=y+.5f-centre;
                        float shade=y<edge?fold:.58f;
                        if(Mathf.Abs(y-edge)<.65f || (Mathf.Abs(y+5-edge)<.5f && x%8<4))shade=background==1?.68f:2.6f;
                        float r=0,g=0,b=0,a=0;
                        if(Mathf.Abs(offset)<band*.5f)
                        {
                            float v=(.5f+(Placement==2?offset:-offset)/band)*sh-.5f;
                            int row=Mathf.FloorToInt(v);v-=row;
                            int y0=Mathf.Clamp(row,0,sh-1)*sw,y1=Mathf.Clamp(row+1,0,sh-1)*sw;
                            Mix(src,(y0+col)*4,(1-u)*(1-v),ref r,ref g,ref b,ref a);
                            Mix(src,(y0+nextCol)*4,u*(1-v),ref r,ref g,ref b,ref a);
                            Mix(src,(y1+col)*4,(1-u)*v,ref r,ref g,ref b,ref a);
                            Mix(src,(y1+nextCol)*4,u*v,ref r,ref g,ref b,ref a);
                        }
                        if(background==2)bg=((x/11+y/11)%2==0)?new Color32(65,73,87,255):new Color32(46,52,65,255);
                        float k=(1-a)*shade;
                        stripPixels[(h-y-1)*w+x]=new Color32((byte)Mathf.Clamp(r+bg.r*k,0,255),(byte)Mathf.Clamp(g+bg.g*k,0,255),(byte)Mathf.Clamp(b+bg.b*k,0,255),255);
                    }
                }
                strip.SetPixels32(stripPixels);strip.Apply(false,false);
                stripRevision=Canvas.Revision;stripPlacement=Placement;stripMode=viewMode;stripBack=background;stripColor=Back;
            }
            GUI.DrawTexture(area,strip,ScaleMode.StretchToFill,false);
        }
    }
}
