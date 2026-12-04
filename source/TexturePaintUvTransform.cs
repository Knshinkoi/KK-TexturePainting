using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private Vector2 UvScreenPoint(Vector2 uv,Rect image)
        {return new Vector2(image.x+uv.x*image.width,image.yMax-uv.y*image.height);}

        private Vector2 UvCenterOnScreen(Rect image,Vector2 raw)
        {return UvScreenPoint(VisiblePoint(raw,InspectionUv(image.center,image)),image);}

        private bool HitUvHandle(Rect image,Vector2 mouse)
        {
            if(uvHandleTool==UvHandleTool.Move || uvSelected.Count<2)return false;
            Vector2 center=UvCenterOnScreen(image,TextureUvTransform.Center(uvPositions,uvSelected));
            if(uvHandleTool==UvHandleTool.Rotate)return Mathf.Abs((mouse-center).magnitude-30f)<=7f;
            return (mouse-(center+new Vector2(24f,-24f))).sqrMagnitude<=10f*10f;
        }

        private void BeginUvTransform(int control,Rect image,Vector2 pointer)
        {
            uvMouseId=control;GUIUtility.hotControl=control;uvDragStart=InspectionUv(pointer,image);
            uvPointerStart=pointer;
            if(uvHandleTool!=UvHandleTool.Move)
            {
                uvPivot=TextureUvTransform.Center(uvPositions,uvSelected);
                uvPivotScreen=UvCenterOnScreen(image,uvPivot);
            }
        }

        private void UpdateUvTransform(Rect image,Vector2 pointer)
        {
            if(uvDragPositions==null)uvDragPositions=(Vector2[])uvPositions.Clone();
            if(uvHandleTool==UvHandleTool.Move)
            {
                Vector2 delta=InspectionUv(pointer,image)-uvDragStart;
                delta=new Vector2(delta.x/uvScale.x,delta.y/uvScale.y);
                foreach(int id in uvSelected)uvDragPositions[id]=uvPositions[id]+delta;
            }
            else
            {
                Vector2 a=uvPointerStart-uvPivotScreen,b=pointer-uvPivotScreen;
                if(a.sqrMagnitude<1)return;
                float angle=uvHandleTool==UvHandleTool.Rotate?Mathf.Atan2(-b.y,b.x)-Mathf.Atan2(-a.y,a.x):0f;
                float factor=uvHandleTool==UvHandleTool.Scale?Mathf.Clamp(b.magnitude/a.magnitude,.001f,1000f):1f;
                TextureUvTransform.Apply(uvPositions,uvDragPositions,uvSelected,uvPivot,
                    new Vector2(uvScale.x*image.width,uvScale.y*image.height),angle,factor);
            }
            MirrorUvTransform(uvDragPositions);
        }

        private void QuarterTurn(int direction)
        {
            var next=(Vector2[])uvPositions.Clone();
            TextureUvTransform.Apply(uvPositions,next,uvSelected,TextureUvTransform.Center(uvPositions,uvSelected),
                new Vector2(uvScale.x*document.Width,uvScale.y*document.Height),direction*Mathf.PI*.5f,1);
            MirrorUvTransform(next);ApplyUvEdit(next);
        }

        private static Rect UvCornerRect(Rect viewport)
        {
            float w=Mathf.Min(154f,viewport.width-8f);
            return new Rect(viewport.xMax-w-4,viewport.yMax-32,w,28);
        }

        private bool UvCornerContains(Rect viewport,Vector2 point)
        {return uvEditActive && UvCornerRect(viewport).Contains(point);}

        private static readonly GUIContent[] uvToolTips={
            new GUIContent("","Move. Drag selected vertices or an island in the preview. A four-way arrow beside the pointer marks a move target or an active move."),
            new GUIContent("","Rotate. Drag the ring to turn the selection around its center. The curved pointer arrow identifies rotation. Use the quarter-turn buttons for exact angles."),
            new GUIContent("","Scale. Drag the corner handle to resize the selection around its center, keeping its proportions. The diagonal pointer arrows identify resizing."),
            new GUIContent("","UV colors. Choose the colors of UV lines, vertices and the selection. The colors are kept between sessions."),
            new GUIContent("","Reset UVs to loaded layout. Review the confirmation before restoring this mesh and UV set for the current outfit, or for the character when editing the body, face or hair.")
        };
        private void DrawUvCornerToolbar(Rect viewport,UiTheme theme)
        {
            if(!uvEditActive)return;
            Rect tray=UvCornerRect(viewport);if(tray.width<=0)return;
            bool before=GUI.enabled;
            float step=(tray.width-6f)/5f;
            for(int i=0;i<5;i++)
            {
                Rect box=new Rect(tray.x+i*step+(i==4?6f:0),tray.y,step-1f,tray.height);
                GUI.enabled=before && (i!=4 || (!UvSpreadActive && CanResetLoadedUvs()));
                bool lit=i==(int)uvHandleTool || (i==3&&uvColorsOpen);
                bool pressed=GUI.Button(box,UiExplanations.Content(uvToolTips[i]),
                    i==4?theme.DangerWrappedButton:lit?theme.PendingWrappedButton:theme.WrappedButton);
                if(Event.current.type==EventType.Repaint)
                    DrawUvToolIcon(box.center,i,GUI.enabled?Color.white:Color.gray);
                if(pressed)
                {
                    GUIUtility.keyboardControl=0;
                    if(i<3){CancelUvSpread();FinishUvDrag();uvHandleTool=(UvHandleTool)i;uvOverlayDirty=true;}
                    else if(i==3){uvColorsOpen=!uvColorsOpen;if(!uvColorsOpen)picker.Close();}
                    else AskResetLoadedUvs();
                }
            }
            GUI.enabled=before;
            if(Event.current.type==EventType.MouseDown && Event.current.button==0 && tray.Contains(Event.current.mousePosition))Event.current.Use();
        }

        private static void DrawUvToolIcon(Vector2 c,int id,Color ink)
        {
            if(id==0)
            {
                for(int i=0;i<4;i++)
                {
                    Vector2 dir=i==0?Vector2.right:i==1?Vector2.left:i==2?Vector2.up:Vector2.down;
                    Vector2 tip=c+dir*8f,basePoint=tip-dir*3f,side=new Vector2(-dir.y,dir.x)*3f;
                    RawLine(c,tip,ink,1.5f);RawLine(basePoint+side,tip,ink,1.5f);RawLine(basePoint-side,tip,ink,1.5f);
                }
            }
            else if(id==1 || id==4)
            {
                float sign=id==4?-1:1;Vector2 prev=c+Vector2.down*7f;
                for(int i=1;i<=24;i++)
                {
                    float angle=i*(Mathf.PI*1.7f/24f);
                    Vector2 next=c+new Vector2(sign*Mathf.Sin(angle),-Mathf.Cos(angle))*7f;
                    RawLine(prev,next,ink,1.6f);prev=next;
                }
                RawLine(prev,prev+new Vector2(-sign*4,0),ink,1.6f);RawLine(prev,prev+new Vector2(0,4),ink,1.6f);
            }
            else if(id==2)
            {
                Vector2 a=c+new Vector2(-7,7),b=c+new Vector2(7,-7);
                RawLine(a,b,ink,1.7f);RawLine(a,a+Vector2.right*5,ink,1.6f);RawLine(a,a+Vector2.down*5,ink,1.6f);
                RawLine(b,b+Vector2.left*5,ink,1.6f);RawLine(b,b+Vector2.up*5,ink,1.6f);
            }
            else
            {
                RawLine(c+new Vector2(-7,-5),c+new Vector2(7,-5),new Color(1,.65f,.13f),3);
                RawLine(c+new Vector2(-7,0),c+new Vector2(7,0),new Color(.1f,.9f,1f),3);
                RawLine(c+new Vector2(-7,5),c+new Vector2(7,5),Color.white,3);
            }
        }

        private void DrawUvGizmo(Rect viewport,Rect image)
        {
            if(UvSpreadActive || uvHandleTool==UvHandleTool.Move || uvSelected.Count<2)return;
            Vector2 c=uvMouseId!=0?uvPivotScreen:UvCenterOnScreen(image,TextureUvTransform.Center(uvPositions,uvSelected));
            GUI.BeginGroup(viewport);
            try
            {
                c-=viewport.position;
                Color ink=uvHighlightColor;
                RawLine(c-Vector2.right*4f,c+Vector2.right*4f,ink,1);
                RawLine(c-Vector2.up*4f,c+Vector2.up*4f,ink,1);
                if(uvHandleTool==UvHandleTool.Scale)
                {
                    Vector2 corner=c+new Vector2(24,-24);
                    RawLine(c,corner,ink,1.5f);DrawUvSquare(corner,ink);
                }
                else
                {
                    Vector2 last=c+Vector2.right*30f;
                    for(int i=1;i<=48;i++)
                    {
                        float a=i*Mathf.PI/24f; Vector2 next=c+new Vector2(Mathf.Cos(a),Mathf.Sin(a))*30f;
                        RawLine(last,next,ink,1.5f);last=next;
                    }
                    DrawUvSquare(c+Vector2.right*30f,ink);
                }
            }
            finally { GUI.EndGroup(); }
        }

        private static void DrawUvSquare(Vector2 center,Color tint)
        {
            var prior=GUI.color;
            try { GUI.color=Color.black;GUI.DrawTexture(new Rect(center.x-4,center.y-4,8,8),Texture2D.whiteTexture);
                GUI.color=tint;GUI.DrawTexture(new Rect(center.x-3,center.y-3,6,6),Texture2D.whiteTexture); }
            finally { GUI.color=prior; }
        }
    }
}
