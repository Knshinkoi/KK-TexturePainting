using System;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private RenderTexture uvOverlay;
        private Material uvOverlayMaterial;
        private Rect uvOverlayView;
        private bool uvOverlayDirty;
        private int uvOverlayHover = -1;
        private TexturePaintUvOverlaps.Result uvDrawnOverlaps;
        private bool uvDrewEdges;
        private static readonly Color UvIslandHoverColor = new Color(.45f, 1f, .84f, 1f);
        private void ReleaseUvEditorOverlay()
        {
            uvDrawnOverlaps = null;
            if(uvOverlay){uvOverlay.Release();UnityEngine.Object.Destroy(uvOverlay);uvOverlay=null;}
            if(uvOverlayMaterial){UnityEngine.Object.Destroy(uvOverlayMaterial);uvOverlayMaterial=null;}
        }

        private void DrawUvEditorOverlay(Rect viewport,Rect image)
        {
            if (!uvEditActive || Event.current.type!=EventType.Repaint || !UvTargetCurrent()) return;
            try
            {
                var overlaps = CurrentUvOverlaps();
                if (!inspectionShowUvs && (overlaps == null || overlaps.Triangles.Count == 0))
                {
                    DrawUvSpreadBox(viewport,image); DrawUvGizmo(viewport,image); DrawUvBox(viewport);
                    return;
                }
                int w=Math.Max(1,(int)Math.Ceiling(viewport.width)),h=Math.Max(1,(int)Math.Ceiling(viewport.height));
                if(!uvOverlay || uvOverlay.width!=w || uvOverlay.height!=h)
                {
                    ReleaseUvEditorOverlay();
                    uvOverlay=new RenderTexture(w,h,0,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);
                    uvOverlay.name="CF UV selection";uvOverlay.hideFlags=HideFlags.HideAndDontSave;
                    uvOverlay.filterMode=FilterMode.Point;
                }
                if(!uvOverlay.IsCreated())
                {
                    if(!uvOverlay.Create())throw new InvalidOperationException("Could not display the UV selection.");
                    uvOverlayDirty=true;
                }
                if(!uvOverlayMaterial)
                {
                    var shader=Shader.Find("Hidden/Internal-Colored");
                    if(!shader)throw new InvalidOperationException("The UV editor display shader is unavailable.");
                    uvOverlayMaterial=new Material(shader);uvOverlayMaterial.hideFlags=HideFlags.HideAndDontSave;
                    uvOverlayMaterial.SetInt("_SrcBlend",1);uvOverlayMaterial.SetInt("_DstBlend",0);
                    uvOverlayMaterial.SetInt("_Cull",0);uvOverlayMaterial.SetInt("_ZWrite",0);uvOverlayMaterial.SetInt("_ZTest",8);
                }
                Rect view=new Rect((viewport.x-image.x)/image.width,1f-(viewport.yMax-image.y)/image.height,viewport.width/image.width,viewport.height/image.height);
                int hover = uvPickIsland ? uvModelHoverIsland : -1;
                if(uvOverlayDirty || view!=uvOverlayView || hover!=uvOverlayHover || overlaps!=uvDrawnOverlaps || inspectionShowUvs!=uvDrewEdges)
                {
                    RenderUvEditorOverlay(view,w,h);
                    uvDrawnOverlaps=overlaps; uvDrewEdges=inspectionShowUvs;
                    uvOverlayView=view; uvOverlayHover=hover; uvOverlayDirty=false;
                }
                Color previous=GUI.color;
                try{GUI.color=Color.white;StoredColorPictures.Begin(true);GUI.DrawTexture(viewport,uvOverlay,ScaleMode.StretchToFill,true);}
                finally{GUI.color=previous;StoredColorPictures.End();}
                DrawUvSpreadBox(viewport,image); DrawUvGizmo(viewport,image); DrawUvBox(viewport);
            }
            catch(Exception ex){EndUvEditing();Message("UV editing: "+ex.Message);}
        }

        private void RenderUvEditorOverlay(Rect view,int width,int height)
        {
            var uv=uvSpreadPositions??uvDragPositions??uvPositions;
            bool solo=uvIsland>=0 && uvSolo && !UvSpreadActive;
            bool highlightIsland=(uvPickIsland || uvFocus) && uvIsland>=0;
            int[] triangles=solo?uvIslands.Faces[uvIsland]:uvMainTriangles;
            var previous=RenderTexture.active;bool oldSrgb=GL.sRGBWrite;
            try
            {
                RenderTexture.active=uvOverlay;GL.sRGBWrite=false;GL.Clear(false,true,Color.clear);GL.PushMatrix();
                try
                {
                    GL.LoadOrtho();
                    if(!uvOverlayMaterial.SetPass(0))throw new InvalidOperationException("Could not draw the UV editor.");
                    DrawUvOverlapFill(view, CurrentUvOverlaps());
                    if (!inspectionShowUvs) return;
                    var lines=TexturePaintUvGuideMath.BuildUvLines(uv,triangles,uvScale,uvOffset,uvRepeat);
                    // Other meshes (Show other meshes) use their own line color. In solo
                    // mode only the chosen island is drawn, in the color of its mesh.
                    bool soloOther=solo && uvIslands.Vertices[uvIsland].Length!=0 && !UvIsMain(uvIslands.Vertices[uvIsland][0]);
                    var otherLines=!solo && uvOtherTriangles!=null && uvOtherTriangles.Length!=0 ?
                        TexturePaintUvGuideMath.BuildUvLines(uv,uvOtherTriangles,uvScale,uvOffset,uvRepeat) : null;
                    GL.Begin(GL.LINES);
                    try
                    {
                        Color ink=soloOther?uvOtherLineColor:uvLineColor,otherInk=uvOtherLineColor;
                        if(highlightIsland&&!solo){ink.a*=.62f;otherInk.a*=.62f;}
                        if(otherLines!=null)DrawUvLines(otherLines,view,otherInk);
                        DrawUvLines(lines,view,ink);
                        if(highlightIsland)
                        {
                            var chosen=solo?lines:TexturePaintUvGuideMath.BuildUvLines(uv,uvIslands.Faces[uvIsland],uvScale,uvOffset,uvRepeat);
                            DrawUvLines(chosen,view,uvHighlightColor);
                        }
                    }
                    finally{GL.End();}
                    GL.Begin(GL.QUADS);
                    try
                    {
                        int begin=solo?uvIsland:0,end=solo?uvIsland+1:uvIslands.Vertices.Length;
                        // Selected handles are drawn last so a coincident corner cannot cover them.
                        // Pass 0: other meshes, 1: selected mesh, 2: selection on top.
                        for(int pass=0;pass<3;pass++)
                        {
                            bool selected=pass==2;GL.Color(selected?uvHighlightColor:pass==0?uvOtherPointColor:uvPointColor);
                            for(int island=begin;island<end;island++)foreach(int i in uvIslands.Vertices[island])
                            {
                                if(uvSelected.Contains(i)!=selected)continue;
                                if(!selected && UvIsMain(i)!=(pass==1))continue;
                                Vector2 point=VisiblePoint(uv[i],Vector2.zero);
                                DrawUvPoint(point,view,width,height,selected);
                                if(uvRepeat && point.x==0)DrawUvPoint(new Vector2(1,point.y),view,width,height,selected);
                                if(uvRepeat && point.y==0)DrawUvPoint(new Vector2(point.x,1),view,width,height,selected);
                                if(uvRepeat && point.x==0 && point.y==0)DrawUvPoint(Vector2.one,view,width,height,selected);
                            }
                        }
                    }
                    finally{GL.End();}
                    if (uvPickIsland && uvModelHoverIsland >= 0 && uvModelHoverIsland < uvIslands.Faces.Length &&
                        uvModelHoverIsland != uvIsland && !solo)
                    {
                        var hovered = TexturePaintUvGuideMath.BuildUvLines(uv, uvIslands.Faces[uvModelHoverIsland], uvScale, uvOffset, uvRepeat);
                        GL.Begin(GL.LINES);
                        try { DrawUvLines(hovered, view, UvIslandHoverColor); }
                        finally { GL.End(); }
                    }
                    DrawUvSpreadWarnings(view);
                }
                finally{GL.PopMatrix();}
            }
            finally{RenderTexture.active=previous;GL.sRGBWrite=oldSrgb;}
        }

        private static void DrawUvLines(TexturePaintUvGuideMath.UvLine[] lines,Rect view,Color ink)
        {
            GL.Color(ink);
            foreach(var line in lines)
            {
                GL.Vertex3((line.A.x-view.x)/view.width,(line.A.y-view.y)/view.height,0);
                GL.Vertex3((line.B.x-view.x)/view.width,(line.B.y-view.y)/view.height,0);
            }
        }

        private static void DrawUvPoint(Vector2 point,Rect view,int width,int height,bool selected)
        {
            if(point.x<0||point.x>1||point.y<0||point.y>1)return;
            float x=(point.x-view.x)/view.width,y=(point.y-view.y)/view.height;
            if(x<0||x>1||y<0||y>1)return;
            float dx=(selected?3f:2f)/width,dy=(selected?3f:2f)/height;
            GL.Vertex3(x-dx,y-dy,0);GL.Vertex3(x+dx,y-dy,0);GL.Vertex3(x+dx,y+dy,0);GL.Vertex3(x-dx,y+dy,0);
        }
    }
}
