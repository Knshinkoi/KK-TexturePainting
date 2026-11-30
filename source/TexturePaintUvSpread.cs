using System;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private int uvSpreadIsland=-1,uvSpreadMouse;
        private Vector2 uvSpreadStart,uvSpreadEnd;
        private bool uvSpreadHasBox;
        private TextureUvSpread uvSpreadChart;
        private string uvSpreadStatus="";
        private bool UvSpreadActive {get{return uvSpreadIsland>=0;}}
        private Vector2[] uvSpreadPositions {get{return uvSpreadChart!=null?uvSpreadChart.Positions:null;}}

        private void CancelUvSpread()
        {
            if(uvSpreadMouse!=0 && Event.current!=null && GUIUtility.hotControl==uvSpreadMouse)GUIUtility.hotControl=0;
            uvSpreadIsland=-1;uvSpreadMouse=0;uvSpreadChart=null;uvSpreadHasBox=false;uvSpreadStatus="";uvOverlayDirty=true;
        }
        private void DrawUvSpreadOptions(UiTheme theme)
        {
            bool enabledBefore=GUI.enabled;
            if(UvSpreadActive && (uvSpreadIsland!=uvIsland||!uvPickIsland))CancelUvSpread();
            if(!UvSpreadActive)
            {
                bool ready=uvPickIsland && uvIsland>=0 && uvMouseId==0;
                GUI.enabled=enabledBefore && ready;
                theme.PrepareCardStyles(); // By Claude (0.50.142): card button with an icon
                if(GUILayout.Button(new GUIContent("Spread collapsed UVs",theme.CardSpreadIcon,ready?
                    "Drag a box in 2D view to lay this island out from its 3D shape. Inspect the proposal, then apply or cancel.":
                    "Choose Islands and click a vertex of the island you want to spread."),theme.CardButton))
                {uvSpreadIsland=uvIsland;uvOverlayDirty=true;}
                GUI.enabled=enabledBefore;
                return;
            }
            GUILayout.Label("Drag a box in the 2D view to position the new island layout.",theme.MeshDetail);
            if(uvSpreadStatus.Length!=0)GUILayout.Label(uvSpreadStatus,theme.MeshDetail);
            GUILayout.BeginHorizontal();
            GUI.enabled=enabledBefore && uvSpreadChart!=null && uvSpreadMouse==0;
            if(GUILayout.Button(new GUIContent("Apply spread","Use the proposed UV positions on this island. Undo restores its previous layout."),theme.PendingWrappedButton))
            {
                Vector2[] next=uvSpreadChart.Positions;
                CancelUvSpread();
                ApplyUvEdit(next);
            }
            GUI.enabled=enabledBefore;
            if(GUILayout.Button(new GUIContent("Cancel","Discard this proposal and keep the island's current UV coordinates.")))CancelUvSpread();
            GUILayout.EndHorizontal();
        }

        private bool HandleUvSpreadInput(Rect viewport,Rect image,Event e)
        {
            if(!UvSpreadActive)return false;
            int control=GUIUtility.GetControlID(0x43555350,FocusType.Passive,viewport);
            if(CancelKey.Pressed(e)) // By Claude (0.43.68): Backspace, not Escape
            {CancelUvSpread();e.Use();return true;}
            if(e.type==EventType.Ignore||uvSpreadMouse!=0 && GUIUtility.hotControl!=uvSpreadMouse)
            {CancelUvSpread();return true;}
            if(!UvTargetCurrent()||uvIsland!=uvSpreadIsland){CancelUvSpread();return false;}
            if(e.type==EventType.MouseDown && e.button==0 && GUI.enabled && GUIUtility.hotControl==0 && viewport.Contains(e.mousePosition) && image.Contains(e.mousePosition))
            {
                uvSpreadMouse=control;GUIUtility.hotControl=control;
                uvSpreadStart=uvSpreadEnd=InspectionUv(e.mousePosition,image);
                uvSpreadHasBox=true;uvSpreadChart=null;uvSpreadStatus="";uvOverlayDirty=true;e.Use();
                return true;
            }
            bool released=e.rawType==EventType.MouseUp&&e.button==0;
            if(uvSpreadMouse!=0 && (e.type==EventType.MouseDrag || released))
            {
                Vector2 p=e.mousePosition;
                p.x=Mathf.Clamp(p.x,viewport.xMin,viewport.xMax);p.y=Mathf.Clamp(p.y,viewport.yMin,viewport.yMax);
                p=InspectionUv(p,image);uvSpreadEnd=new Vector2(Mathf.Clamp01(p.x),Mathf.Clamp01(p.y));
                if(released)
                {
                    GUIUtility.hotControl=0;uvSpreadMouse=0;
                    var min=Vector2.Min(uvSpreadStart,uvSpreadEnd); var max=Vector2.Max(uvSpreadStart,uvSpreadEnd);
                    Rect box=Rect.MinMaxRect(min.x,min.y,max.x,max.y);
                    try
                    {
                        if(box.width*image.width<3 || box.height*image.height<3 || box.width*document.Width<1 || box.height*document.Height<1)
                            throw new ArgumentException("Draw a larger box to give the island room.");
                        EnsureWorkspaceGrowth(48L*uvPositions.Length+112L*uvIslands.Faces[uvIsland].Length);
                        uvSpreadChart=TextureUvSpread.Create(uvVertices,uvPositions,uvIslands.Vertices[uvIsland],
                            uvIslands.Faces,uvIsland,box,(float)document.Width/document.Height,uvScale,uvOffset,uvRepeat);
                        uvSpreadStatus="Preview · "+uvIslands.Vertices[uvIsland].Length+" vertices";
                        if(uvSpreadChart.Folded+uvSpreadChart.External+uvSpreadChart.EdgeOn!=0)
                        {
                            uvSpreadStatus+=" · Red outlines mark problem faces.";
                            if(uvSpreadChart.Folded!=0)uvSpreadStatus+=" "+uvSpreadChart.Folded+" overlap within this island.";
                            if(uvSpreadChart.External!=0)uvSpreadStatus+=" "+uvSpreadChart.External+" overlap another island on this material.";
                            if(uvSpreadChart.EdgeOn!=0)uvSpreadStatus+=" "+uvSpreadChart.EdgeOn+" flatten to a line.";
                        }
                        if(uvSpreadChart.CheckLimited)uvSpreadStatus+=" Overlap checks reached their limit. Inspect the layout before applying.";
                    }
                    catch(Exception ex){uvSpreadChart=null;uvSpreadStatus=ex.Message;}
                    uvOverlayDirty=true;
                }
                if(e.type!=EventType.Used)e.Use();
            }
            // While a plan is open, normal vertex input and UV Undo should be suspended.
            // The outer preview still receives middle-button navigation and scrolling.
            return true;
        }

        private void DrawUvSpreadWarnings(Rect view)
        {
            if(uvSpreadChart==null)return;
            GL.Begin(GL.LINES);
            try
            {
                GL.Color(new Color(1f,.22f,.15f,1f));
                for(int f=0;f<uvSpreadChart.Warnings.Length;f++)
                {
                    if(!uvSpreadChart.Warnings[f])continue;
                    for(int k=0;k<3;k++)
                    {
                        int corner=f*3;
                        Vector2 a=uvSpreadChart.Display[uvSpreadChart.Faces[corner+k]],b=uvSpreadChart.Display[uvSpreadChart.Faces[corner+(k+1)%3]];
                        GL.Vertex3((a.x-view.x)/view.width,(a.y-view.y)/view.height,0);
                        GL.Vertex3((b.x-view.x)/view.width,(b.y-view.y)/view.height,0);
                    }
                }
            }
            finally{GL.End();}
        }
        private void DrawUvSpreadBox(Rect viewport,Rect image)
        {
            if(!UvSpreadActive||!uvSpreadHasBox||Event.current.type!=EventType.Repaint)return;
            Vector2 a=Vector2.Min(uvSpreadStart,uvSpreadEnd),b=Vector2.Max(uvSpreadStart,uvSpreadEnd);
            Vector2 min=new Vector2(image.x+a.x*image.width,image.y+(1-b.y)*image.height)-viewport.position;
            Vector2 max=new Vector2(image.x+b.x*image.width,image.y+(1-a.y)*image.height)-viewport.position;
            GUI.BeginGroup(viewport);
            try{OutlineCanvasRect(min,max,new Color(1f,.72f,.28f,.95f));}
            finally{GUI.EndGroup();}
        }
    }
}
