using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal static class TextureUvVertexBox
    {
        internal static Rect Clipped(Rect viewport,Rect image,Vector2 start,Vector2 end)
        {
            Vector2 lo=Vector2.Max(Vector2.Min(start,end),Vector2.Max(viewport.min,image.min));
            Vector2 hi=Vector2.Min(Vector2.Max(start,end),Vector2.Min(viewport.max,image.max));
            return Rect.MinMaxRect(lo.x,lo.y,hi.x,hi.y);
        }

        internal static void Select(Rect bounds,Vector2[] positions,Vector2 scale,Vector2 offset,bool repeat,
            TextureUvIslands islands,int scope,HashSet<int> selection,bool add)
        {
            int begin=scope<0?0:scope, end=scope<0?islands.Vertices.Length:scope+1;
            for(int i=begin;i<end;i++)foreach(int vertex in islands.Vertices[i])
            {
                Vector2 point=Vector2.Scale(positions[vertex],scale)+offset;
                if(OnDisplayedAxis(point.x,bounds.xMin,bounds.xMax,repeat) && OnDisplayedAxis(point.y,bounds.yMin,bounds.yMax,repeat))
                    islands.SelectCorner(selection,vertex,add);
            }
        }

        private static bool OnDisplayedAxis(float value,float low,float high,bool repeat)
        {
            if(repeat)value-=Mathf.Floor(value);
            // A repeated UV at an exact tile edge also has a handle on the opposite edge.
            return (value>=low && value<=high) || (repeat && value==0 && low<=1 && high>=1);
        }
    }
}
