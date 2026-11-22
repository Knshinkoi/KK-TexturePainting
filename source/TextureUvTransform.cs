using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // Work in texture pixels so a quarter turn on a rectangular image preserves
    // the visible shape, even with nonuniform or negative material tiling.
    internal static class TextureUvTransform
    {
        internal static Vector2 Center(Vector2[] uv,IEnumerable<int> selection)
        {
            Vector2 low=Vector2.zero,high=Vector2.zero;bool first=true;
            foreach(int i in selection)
            {
                if(first){low=high=uv[i];first=false;}
                else{low=Vector2.Min(low,uv[i]);high=Vector2.Max(high,uv[i]);}
            }
            return (low+high)*.5f;
        }

        internal static void Apply(Vector2[] source,Vector2[] result,IEnumerable<int> selection,
            Vector2 center,Vector2 pixelsPerUv,float angle,float factor)
        {
            float a=Mathf.Cos(angle),b=Mathf.Sin(angle);
            foreach(int id in selection)
            {
                Vector2 local=Vector2.Scale(source[id]-center,pixelsPerUv);
                result[id]=center+new Vector2((a*local.x-b*local.y)/pixelsPerUv.x,
                    (b*local.x+a*local.y)/pixelsPerUv.y)*factor;
            }
        }
    }
}
