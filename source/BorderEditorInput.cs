using System;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class BorderEditor
    {
        private Rect imageArea, selection;
        private int mouse, handleU, handleV;
        private Vector2 start,previousPoint,end,control;
        private bool movingControl, selectionDrag;
        private BorderPlacement dragPose;
        private byte[] curveBase,stamp,strokeCoverage;
        private int stampW,stampH;
        private static readonly int[] U={-1,0,1,1,1,0,-1,-1},V={1,1,1,0,-1,-1,-1,0};

        // Use the unwrapped coordinate throughout a drag. A segment that crosses
        // the join should only be a few pixels long, never an entire tile wide.
        private Vector2 Native(Vector2 p)
        {
            float u=(p.x-imageArea.x)/imageArea.width+(seam?.5f:0);
            float v=(p.y-imageArea.y)/imageArea.height;
            return new Vector2(u*Canvas.Width,(Placement==2?v:1-v)*Canvas.Height);
        }
        private Vector2 ScreenPoint(Vector2 p,int repeat)
        {
            float u=p.x/Canvas.Width+repeat-(seam?.5f:0),v=p.y/Canvas.Height;
            return new Vector2(imageArea.x+imageArea.width*u,imageArea.y+imageArea.height*(Placement==2?v:1-v));
        }
        private void ForgetShape(){selection=new Rect();curveBase=null;movingControl=false;}
        private void SelectImage()
        {
            if(selection.width<1||selection.height<1)return;
            Canvas.Select((int)selection.x,(int)selection.y,(int)selection.width,(int)selection.height,duplicate);
            ForgetShape();picker.Close();
        }
        private void SelectionChange(int action)
        {
            SelectImage();if(!Canvas.Placing)return;
            BorderPlacement p=Canvas.Pose;
            if(action==0)p.FlipX=true;
            else if(action==1)p.FlipY=true;
            else p.Angle=Placement==2?-90:90;
            Canvas.Pose=p;Canvas.EndImage(true);
        }
        private bool FindHandle(Vector2 cursor)
        {
            handleU=handleV=0;
            BorderPlacement p=Canvas.Pose;float nearest=9;
            for(int i=Canvas.Wrap?-1:0;i<=(Canvas.Wrap?2:0);i++)
            {
                if(!FrameVisible(p,i))continue;
                Vector2 centre=ScreenPoint(new Vector2(p.X,p.Y),i);
                if((cursor-centre).sqrMagnitude<16){handleU=handleV=0;return true;}
                for(int n=0;n<8;n++)
                {
                    float d=Vector2.Distance(cursor,ScreenPoint(p.Point(U[n],V[n]),i));
                    if(d<nearest){nearest=d;handleU=U[n];handleV=V[n];}
                }
            }
            return nearest<9;
        }
        private bool FrameVisible(BorderPlacement p,int i)
        {
            float left=float.MaxValue,right=float.MinValue;
            for(int n=0;n<8;n+=2)
            {
                float x=ScreenPoint(p.Point(U[n],V[n]),i).x;
                left=Math.Min(x,left);right=Math.Max(x,right);
            }
            return left<=imageArea.xMax+1 && right>=imageArea.xMin-1;
        }
        private static int StampIndex(int shape){return shape==0?12:shape==1?7:3;}
        private void PrepareStamp()
        {
            stampW=stampH=BuiltInShapes.Size;
            if(tip==3 && equipped!=null)
            {
                stampW=equipped.Width;stampH=equipped.Height;
                if(equipped.HasColors){stamp=equipped.ColorRgba;return;}
                stamp=new byte[stampW*stampH*4];
                for(int i=0;i<equipped.Coverage.Length;i++)stamp[i*4+3]=equipped.Coverage[i];
            }
            else if(tip==3)
            {
                stamp=new byte[stampW*stampH*4];
                for(int y=0;y<stampH;y++)for(int x=0;x<stampW;x++)
                {
                    float d=new Vector2(x+.5f-stampW*.5f,y+.5f-stampH*.5f).magnitude;
                    stamp[(y*stampW+x)*4+3]=(byte)(255*Mathf.Clamp01(stampW*.5f-d));
                }
            }
            else stamp=BuiltInShapes.Rgba(StampIndex(tip));
            Color32 tint=ink;
            for(int i=0;i<stamp.Length;i+=4)
            {stamp[i]=tint.r;stamp[i+1]=tint.g;stamp[i+2]=tint.b;stamp[i+3]=(byte)(stamp[i+3]*tint.a/255);}
        }
        private void StampShape(byte[] pixels,Vector2 point)
        {
            int W=Canvas.Width,H=Canvas.Height;
            // A click can deliver a few MouseDrag pixels. At fit-to-window
            // scale that can be many texels. Keep the hover footprint centred
            // on the press until the user pulls each axis deliberately.
            const float dragPixels=6f;
            Vector2 delta=point-start;
            float w=Mathf.Abs(delta.x),h=Mathf.Abs(delta.y);
            BorderPlacement p=new BorderPlacement{X=start.x,Y=start.y,W=diameter,H=diameter,Opacity=strength,
                Angle=StampRotation,FlipX=stampFlipX,FlipY=stampFlipY};
            if(w>=1 && w*imageArea.width>=dragPixels*W){p.W=w;p.X+=delta.x*.5f;}
            if(h>=1 && h*imageArea.height>=dragPixels*H){p.H=h;p.Y+=delta.y*.5f;}
            for(int j=0;j<=(mirrorY?1:0);j++)for(int i=0;i<=(mirrorX?1:0);i++)
            {
                BorderPlacement b=p;
                if(i==1){b.X=W-p.X;b.FlipX=!p.FlipX;}
                if(j==1){b.Y=H-p.Y;b.FlipY=!p.FlipY;}
                // A single canvas reflection reverses the direction of rotation.
                if(i!=j)b.Angle=-p.Angle;
                b.Blit(pixels,W,H,stamp,stampW,stampH,Canvas.Wrap);
            }
        }
        private bool BeginGesture(Vector2 cursor,Vector2 p)
        {
            if(Canvas.Placing)
            {
                bool handle=FindHandle(cursor);
                if(!handle && (p.y<0||p.y>Canvas.Height))return false;
                dragPose=Canvas.Pose;start=p;return true;
            }
            if(tab==2)return false;
            if(curveBase!=null && tool==3)
            {
                for(int i=-1;i<=2;i++)
                    if((ScreenPoint(control,i)-cursor).sqrMagnitude<110)
                    {movingControl=true;previousPoint=control-p;return true;}
            }
            if(p.y<0||p.y>=Canvas.Height||(!Canvas.Wrap && (p.x<0||p.x>=Canvas.Width)))return false;
            if(tab==0 && tool==8 && selection.width>0)
            {
                for(int i=-1;i<=2;i++)if(selection.Contains(p-Vector2.right*(Canvas.Width*i)))
                {
                    // Keep the marquee on click. Only lift its contents on a drag.
                    selectionDrag=true;start=p;handleU=handleV=0;return true;
                }
            }
            ForgetShape();start=previousPoint=end=p;
            if(tab==0 && tool==8)return true;
            if(tab==0 && tool==6)PrepareStamp();
            if(tab==0 && tool==3)curveBase=Canvas.Original;
            if(tab==1 || tool<2 || tool==7)Canvas.Draft(Canvas.Original);
            if(tab==0 && tool<2)strokeCoverage=BorderArtwork.BeginStroke(strokeCoverage,Canvas.Width,Canvas.Height);
            if(tab==0 && tool==7)
            {
                BorderArtwork.Fill(Canvas.Pixels,Canvas.Width,Canvas.Height,p,ink,strength,Canvas.Wrap,mirrorX,mirrorY);
                Canvas.Changed();
            }
            else UpdateGesture(p);
            return true;
        }
        private void UpdateGesture(Vector2 p)
        {
            int w=Canvas.Width,h=Canvas.Height;
            if(selectionDrag && !Canvas.Placing)
            {
                SelectImage();
                if(!Canvas.Placing)return;
                dragPose=Canvas.Pose;
            }
            if(Canvas.Placing){Canvas.Pose=dragPose.Drag(p-start,handleU,handleV);return;}
            p.x=Mathf.Clamp(p.x,Canvas.Wrap?-w:0,Canvas.Wrap?2*w:w);p.y=Mathf.Clamp(p.y,-h,2*h);
            if(tab==1)
            {
                BorderArtwork.Warp(Canvas.Pixels,w,h,previousPoint,p,warpMode,diameter,strength,Canvas.Wrap,mirrorX,mirrorY);
                Canvas.Changed();previousPoint=p;
            }
            else if(tool<2)
            {
                BorderArtwork.Stroke(Canvas.Pixels,w,h,previousPoint,p,ink,diameter,strength,softness,tool==1,Canvas.Wrap,mirrorX,mirrorY,
                    Canvas.Original,strokeCoverage);
                Canvas.Changed();previousPoint=p;
            }
            else if(tool==8)
            {
                int left=Mathf.FloorToInt(Mathf.Min(start.x,p.x)),bottom=Mathf.Max(0,Mathf.FloorToInt(Mathf.Min(start.y,p.y)));
                int right=Mathf.CeilToInt(Mathf.Max(start.x,p.x)),top=Mathf.Min(h,Mathf.CeilToInt(Mathf.Max(start.y,p.y)));
                selection=new Rect(left,bottom,Mathf.Min(w,right-left),top-bottom);
            }
            else if(tool==6)StampShape(Canvas.Draft(Canvas.Original),p);
            else if(tool!=7)
            {
                if(movingControl)control=p+previousPoint;
                else
                {
                    end=p;control=(start+end)*.5f;
                    if(tool==3)control.y=Mathf.Clamp(control.y+Mathf.Abs(p.x-start.x)*.22f,0,h);
                }
                BorderArtwork.Shape(Canvas.Draft(tool==3?curveBase:Canvas.Original),w,h,start,end,control,tool,ink,
                    diameter,strength,softness,filled,Canvas.Wrap,mirrorX,mirrorY);
            }
        }
        private void EndGesture(bool accept)
        {
            if(mouse==0)return;
            if(Canvas.Placing)
            {
                if(accept)Canvas.RememberPose(dragPose);
                else if(selectionDrag)Canvas.EndImage(false);
                else Canvas.Pose=dragPose;
            }
            else if(!accept){Canvas.CancelDraft();ForgetShape();}
            else if(tab!=0 || tool!=8)Canvas.Commit(movingControl);
            stamp=null;movingControl=selectionDrag=false;
            if(GUIUtility.hotControl==mouse)GUIUtility.hotControl=0;
            mouse=0;
        }
        private void BrushWheel(Event e)
        {
            if(e.type!=EventType.ScrollWheel || e.alt || e.control || e.command || !GUI.enabled ||
                Canvas.Placing || picker.IsOpen || tab==2 || (tab==0 && tool>=7))return;
            float delta=e.delta.y!=0?e.delta.y:(e.shift?e.delta.x:0);
            if(delta==0)return;
            diameter=Mathf.Clamp(Mathf.Round(diameter)-Math.Sign(delta)*12f,1f,512f);
            e.Use();
        }
        private void HandleCanvas(Rect area)
        {
            Event e=Event.current;
            int id=GUIUtility.GetControlID(0x424341,FocusType.Passive);
            if(mouse!=0 && GUIUtility.hotControl!=mouse){EndGesture(false);return;}
            try
            {
                if(e.type==EventType.MouseDown && e.button==0 && mouse==0 && area.Contains(e.mousePosition) && !picker.IsOpen && GUI.enabled)
                {
                    if(!BeginGesture(e.mousePosition,Native(e.mousePosition)))return;
                    GUIUtility.keyboardControl=0;GUIUtility.hotControl=mouse=id;e.Use();
                }
                else if(mouse!=0 && e.type==EventType.MouseDrag && e.button==0)
                {UpdateGesture(Native(e.mousePosition));e.Use();}
                else if(mouse!=0 && e.rawType==EventType.MouseUp && e.button==0)
                {EndGesture(true);if(e.type!=EventType.Used)e.Use();}
                else if(mouse!=0 && e.type==EventType.Ignore)EndGesture(false);
            }
            catch(Exception ex)
            {
                EndGesture(false);if(!Canvas.Placing)Canvas.CancelDraft();ForgetShape();
                string msg=ex.Message;Later(delegate{Error=msg;});
            }
        }
    }
}
