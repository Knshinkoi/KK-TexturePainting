using System;
using UnityEngine;

namespace ClothingFitPreview
{
    // Raster glyphs use the same 28-unit canvas and dark edge as the original
    // cursor family. Geometry/pixel work runs once when each cached icon is made.
    internal static partial class ToolCursorBadge
    {
        private static readonly Color AddColor = new Color(.18f,.78f,.45f,1);
        private static readonly Color RemoveColor = new Color(.93f,.36f,.44f,1);
        private static readonly Color Gold = new Color(.94f,.75f,.25f,1);
        private static readonly Vector2[] Shield = Points(4,4,14,2,24,4,23,16,19,22,14,26,9,22,5,16);
        private static readonly Vector2[] ShieldInside = Points(7,7,14,5,21,7,20,15,17,20,14,23,11,20,8,15);
        private static readonly Vector2[] Shape = Points(14,4,18,7,23,8,23,13,20,17,20,22,14,21,8,22,8,17,5,13,5,8,10,7);
        private static readonly string[] visibilityValues = CreateVisibilityValues();
        private static GUIStyle visibilityStyle;
        private static readonly Vector2[] WarningSign = Points(14,3,26,25,2,25);

        private static string[] CreateVisibilityValues()
        {
            var values=new string[101];
            for(int i=0;i<values.Length;i++)values[i]=i.ToString(System.Globalization.CultureInfo.InvariantCulture)+"%";
            return values;
        }
        private static void DrawVisibilityValue(Rect icon,int percentage)
        {
            if(visibilityStyle==null)
            {
                visibilityStyle=new GUIStyle { alignment=TextAnchor.MiddleCenter,fontSize=10 };
                visibilityStyle.normal.textColor=Light;
            }
            var box=new Rect(icon.x-2,icon.yMax+1,32,14);
            GUI.color=Dark;GUI.DrawTexture(box,Texture2D.whiteTexture);
            GUI.color=Color.white;
            GUI.Label(box,visibilityValues[Math.Max(0,Math.Min(100,percentage))],visibilityStyle);
        }
        private static float Ellipse(Vector2 p,float x,float y,float rx,float ry)
        {
            float dx=(p.x-x)/rx,dy=(p.y-y)/ry;
            return ((float)Math.Sqrt(dx*dx+dy*dy)-1)*Math.Min(rx,ry);
        }
        private static float ArrowLine(Vector2 p,float ax,float ay,float bx,float by,float width)
        {
            float dx=bx-ax,dy=by-ay,len=(float)Math.Sqrt(dx*dx+dy*dy);
            if(len<.001f)return 100;
            dx/=len;dy/=len;
            return Min(Segment(p,ax,ay,bx,by)-width,Min(
                Segment(p,bx,by,bx-dx*3-dy*3,by-dy*3+dx*3),
                Segment(p,bx,by,bx-dx*3+dy*3,by-dy*3-dx*3))-width);
        }
        private static float CurveLine(Vector2 p,float y,float bend)
        {
            float distance=100;
            for(int i=0;i<12;i++)
            {
                float a=3+i*22f/12,b=3+(i+1)*22f/12;
                float ya=y+bend*(1-(a-14)*(a-14)/121);
                float yb=y+bend*(1-(b-14)*(b-14)/121);
                distance=Min(distance,Segment(p,a,ya,b,yb)-1.25f);
            }
            return distance;
        }
        private static float Eye(Vector2 p)
        {
            float outer=Ellipse(p,14,16,11,6);
            return Min(Math.Abs(outer)-1.4f,Circle(p,14,16,3.5f));
        }
        private static float Relief(Vector2 p,bool recess)
        {
            float y=recess?16:22;
            float bend=recess?6:-6;
            float d=CurveLine(p,y,bend);
            d=Min(d,Segment(p,3,y,3,25)-1);
            d=Min(d,Segment(p,25,y,25,25)-1);
            d=Min(d,Segment(p,3,25,25,25)-1);
            // Solid pale surface below its profile, bounded by the side walls.
            float profile=y+bend*(1-(p.x-14)*(p.x-14)/121);
            if(p.x>=3&&p.x<=25&&p.y>=profile&&p.y<=25)d=Min(d,-1);
            return Min(d,recess?ArrowLine(p,14,3,14,12,1.35f):ArrowLine(p,14,12,14,3,1.35f));
        }
        private static float GrowShrink(Vector2 p,bool grow)
        {
            // Small central artwork with four diagonally opposed arrows.
            float d=Polygon((p-new Vector2(14,14))*1.55f+new Vector2(14,14),Shape)/1.55f;
            for(int sx=-1;sx<=1;sx+=2)for(int sy=-1;sy<=1;sy+=2)
            {
                float innerX=14+sx*8,innerY=14+sy*8,outerX=14+sx*12,outerY=14+sy*12;
                d=Min(d,grow?ArrowLine(p,innerX,innerY,outerX,outerY,.95f):ArrowLine(p,outerX,outerY,innerX,innerY,.95f));
            }
            return d;
        }
        private static float ContextDistance(ToolCursorKind kind,Vector2 p)
        {
            switch(kind)
            {
                case ToolCursorKind.PaintDisabled:return Distance(ToolCursorKind.Paint,p);
                case ToolCursorKind.MirrorPosition:
                    float mirror=100;
                    for(int i=0;i<4;i++)mirror=Min(mirror,Segment(p,14,2+i*6,14,5+i*6)-1);
                    return Min(mirror,Min(ArrowLine(p,10,13,3,13,1.4f),ArrowLine(p,18,13,25,13,1.4f)));
                case ToolCursorKind.RaiseRelief:return Relief(p,false);
                case ToolCursorKind.RecessRelief:return Relief(p,true);
                case ToolCursorKind.StrengthenDetail:
                case ToolCursorKind.WeakenDetail:
                    float ridges=100;
                    for(int i=0;i<3;i++)ridges=Min(ridges,CurveLine(p,7+i*6,kind==ToolCursorKind.StrengthenDetail?-3.5f:-1.2f));
                    return ridges;
                case ToolCursorKind.TargetVisibility:
                    return Min(Eye(p),Box(p,15,2,25,11,0));
                case ToolCursorKind.LayerHidden:
                    return Min(Eye(p),Segment(p,4,26,24,4)-1.45f);
                case ToolCursorKind.LayerLocked:
                    float shackle=Math.Max(Math.Abs(Ellipse(p,14,10,6,7))-1.5f, p.y-13);
                    return Min(Box(p,5,12,23,26,1.5f),shackle);
                case ToolCursorKind.Processing:
                    float glass=Min(Segment(p,5,3,23,3)-1.5f,Segment(p,5,25,23,25)-1.5f);
                    glass=Min(glass,Segment(p,7,4,7,7)-1);
                    glass=Min(glass,Segment(p,21,4,21,7)-1);
                    glass=Min(glass,Segment(p,7,21,7,24)-1);
                    glass=Min(glass,Segment(p,21,21,21,24)-1);
                    glass=Min(glass,Segment(p,7,7,21,21)-1);
                    glass=Min(glass,Segment(p,21,7,7,21)-1);
                    float sand=Math.Abs(p.x-14)-(p.y<11?11-p.y:p.y>18?p.y-18:-10);
                    if((p.y>=6&&p.y<=11)||(p.y>=18&&p.y<=23))glass=Min(glass,sand);
                    return glass;
                case ToolCursorKind.TiledBlocked:return Box(p,3,3,25,25,0);
                case ToolCursorKind.OutsideSelection: // a dashed selection; the "no" mark sits outside its corner
                    float dashes=100;
                    for(int i=0;i<3;i++)
                    {
                        float from=3+i*6,to=from+3;
                        dashes=Min(dashes,Min(Segment(p,from,3,to,3)-1.1f,Segment(p,from,18,to,18)-1.1f));
                        dashes=Min(dashes,Min(Segment(p,3,from,3,to)-1.1f,Segment(p,18,from,18,to)-1.1f));
                    }
                    return dashes;
                case ToolCursorKind.Warning:return Polygon(p,WarningSign);
                case ToolCursorKind.Scale:
                    return Min(Box(p,11,11,17,17,0),Min(ArrowLine(p,18,10,25,3,1.3f),ArrowLine(p,10,18,3,25,1.3f)));
                case ToolCursorKind.SelectColor:
                case ToolCursorKind.SelectColorAdd:
                case ToolCursorKind.SelectColorRemove:return Distance(ToolCursorKind.Eyedropper,p);
                case ToolCursorKind.ProtectMesh:
                case ToolCursorKind.AllowFitting:
                    float shield=Math.Max(Polygon(p,Shield),-Polygon(p,ShieldInside));
                    if(kind==ToolCursorKind.AllowFitting&&p.x>20&&p.y>12&&p.y<16)shield=100;
                    float sign=Segment(p,10,14,18,14)-1.5f;
                    if(kind==ToolCursorKind.ProtectMesh)sign=Min(sign,Segment(p,14,10,14,18)-1.5f);
                    return Min(shield,sign);
                case ToolCursorKind.ExtraStretching:
                    float grid=Min(CurveLine(p,7,2),CurveLine(p,21,-2));
                    grid=Min(grid,Segment(p,7,8,7,20)-.8f);
                    grid=Min(grid,Segment(p,14,9,14,19)-.8f);
                    grid=Min(grid,Segment(p,21,8,21,20)-.8f);
                    grid=Min(grid,Segment(p,6,14,22,14)-.8f);
                    return Min(grid,Min(ArrowLine(p,6,14,1,14,1),ArrowLine(p,22,14,27,14,1)));
                case ToolCursorKind.GrowShape:return GrowShrink(p,true);
                case ToolCursorKind.ShrinkShape:return GrowShrink(p,false);
                default:return 100;
            }
        }
        private static Color ContextColor(ToolCursorKind kind,Vector2 p,Color color)
        {
            switch(kind)
            {
                case ToolCursorKind.RaiseRelief:
                case ToolCursorKind.RecessRelief:if(p.y<14)return Accent;break;
                case ToolCursorKind.LayerLocked:
                    if(p.y>=12)
                    {
                        if(Circle(p,14,18,1.6f)<0||Box(p,13.2f,18,14.8f,22,0)<0)return Dark;
                        return RemoveColor;
                    }
                    break;
                case ToolCursorKind.OutsideSelection:return Accent;
                case ToolCursorKind.Warning:
                    return Segment(p,14,11,14,17)<1.5f||Circle(p,14,21.5f,1.6f)<0?Dark:Gold;
                case ToolCursorKind.LayerHidden:
                    if(Segment(p,4,26,24,4)<1.5f)return RemoveColor;break;
                case ToolCursorKind.TargetVisibility:
                    if(p.y<11&&p.x>=15)return (((int)((p.x-15)/3)+(int)((p.y-2)/3))&1)==0?Light:new Color(.35f,.42f,.5f,1);
                    break;
                case ToolCursorKind.TiledBlocked:
                    return (((int)((p.x-3)/5.5f)+(int)((p.y-3)/5.5f))&1)==0?Light:new Color(.35f,.42f,.5f,1);
                case ToolCursorKind.Processing:
                    if(p.x>8&&p.x<20&&p.y>5&&p.y<24)return Gold;break;
                case ToolCursorKind.SelectColor:
                case ToolCursorKind.SelectColorAdd:
                case ToolCursorKind.SelectColorRemove:
                    if(p.y>14&&Segment(p,6,22,18,10)<1)return Accent;break;
                case ToolCursorKind.ProtectMesh:
                case ToolCursorKind.AllowFitting:
                    if(p.x>8&&p.x<20&&p.y>8&&p.y<20)return kind==ToolCursorKind.ProtectMesh?AddColor:RemoveColor;break;
                case ToolCursorKind.ExtraStretching:
                    if(p.x<6||p.x>22)return Accent;break;
                case ToolCursorKind.GrowShape:
                case ToolCursorKind.ShrinkShape:
                    if(Math.Abs(p.x-14)>7||Math.Abs(p.y-14)>7)return kind==ToolCursorKind.GrowShape?AddColor:RemoveColor;break;
            }
            return color;
        }
    }
}
