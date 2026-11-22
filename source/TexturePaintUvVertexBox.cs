using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private bool uvBoxHeld, uvBoxWide, uvBoxAdd, uvBoxRemove;
        private Vector2 uvBoxStart, uvBoxEnd;

        private void BeginUvBox(int control,Event e)
        {
            uvBoxHeld=true;
            uvBoxWide=false;
            uvBoxStart=uvBoxEnd=e.mousePosition;
            uvBoxAdd=e.control; uvBoxRemove=e.shift;
            GUIUtility.hotControl=uvMouseId=control;
        }

        private void ContinueUvBox(Rect viewport,Rect image,Event e)
        {
            bool release=e.rawType==EventType.MouseUp && e.button==0;
            if(!release && e.rawType!=EventType.MouseDrag)return;
            uvBoxEnd=e.mousePosition;
            if((uvBoxEnd-uvBoxStart).sqrMagnitude>=16)uvBoxWide=true;
            if(release)
            {
                if(!uvBoxAdd && !uvBoxRemove)uvSelected.Clear();
                if(uvBoxWide)
                {
                    Rect bounds=TextureUvVertexBox.Clipped(viewport,image,uvBoxStart,uvBoxEnd);
                    if(bounds.width>0 && bounds.height>0)
                    {
                        Vector2 lo=InspectionUv(new Vector2(bounds.xMin,bounds.yMax),image);
                        Vector2 hi=InspectionUv(new Vector2(bounds.xMax,bounds.yMin),image);
                        TextureUvVertexBox.Select(Rect.MinMaxRect(lo.x,lo.y,hi.x,hi.y),uvPositions,uvScale,uvOffset,uvRepeat,
                            uvIslands,(uvFocus||uvSolo)?uvIsland:-1,uvSelected,!uvBoxRemove);
                    }
                }
                if(!uvFocus&&!uvSolo)
                {
                    uvIsland=-1;
                    foreach(int vertex in uvSelected)
                    {
                        int island=uvIslands.IslandOf[vertex];
                        if(uvIsland<0)uvIsland=island;
                        else if(uvIsland!=island){uvIsland=-1;break;}
                    }
                }
                uvOverlaps.Clear();uvStacked.Clear();activeStackedVertex=-1;
                FinishUvDrag();
            }
            if(e.type!=EventType.Used)e.Use();
        }

        private void DrawUvBox(Rect viewport)
        {
            if(!uvBoxHeld||!uvBoxWide)return;
            GUI.BeginGroup(viewport);
            try
            {
                Vector2 lo=Vector2.Min(uvBoxStart,uvBoxEnd)-viewport.position;
                Vector2 hi=Vector2.Max(uvBoxStart,uvBoxEnd)-viewport.position;
                Color before=GUI.color;
                try
                {
                    var fill=uvHighlightColor;fill.a*=.12f;GUI.color=fill;
                    GUI.DrawTexture(Rect.MinMaxRect(lo.x,lo.y,hi.x,hi.y),Texture2D.whiteTexture);
                }
                finally {GUI.color=before;}
                OutlineCanvasRect(lo,hi,uvHighlightColor);
            }
            finally {GUI.EndGroup();}
        }
    }
}
