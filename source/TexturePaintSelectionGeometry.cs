using System;
using System.Collections.Generic;
using UnityEngine;
namespace ClothingFitPreview
{
    internal static class TexturePaintSelectionGeometry
    {
        // Clip in screen space so a box also catches the visible corner of a
        // large face. Hit tests are then performed inside this polygon.
        internal static bool ClipTriangle(Rect rect,Vector2 a,Vector2 b,Vector2 c,List<Vector2> result,List<Vector2> scratch)
        {
            result.Clear();result.Add(a);result.Add(b);result.Add(c);
            for(int edge=0;edge<4;edge++)
            {
                scratch.Clear();if(result.Count==0)return false;
                Vector2 prior=result[result.Count-1];float pd=Distance(rect,prior,edge);
                foreach(Vector2 current in result)
                {
                    float cd=Distance(rect,current,edge);
                    if((pd>=0)!=(cd>=0))scratch.Add(Vector2.Lerp(prior,current,pd/(pd-cd)));
                    if(cd>=0)scratch.Add(current);prior=current;pd=cd;
                }
                result.Clear();result.AddRange(scratch);
            }
            if(result.Count<3)return false;
            float area=0;for(int i=0;i<result.Count;i++){Vector2 p=result[i],q=result[(i+1)%result.Count];area+=p.x*q.y-q.x*p.y;}
            return Mathf.Abs(area)>.01f;
        }
        private static float Distance(Rect r,Vector2 p,int edge){return edge==0?p.x-r.xMin:edge==1?r.xMax-p.x:edge==2?p.y-r.yMin:r.yMax-p.y;}
        // By Claude (0.47.2): whether a screen point lies inside a triangle (either winding).
        internal static bool PointInTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
        {
            float d1 = (p.x - b.x) * (a.y - b.y) - (a.x - b.x) * (p.y - b.y);
            float d2 = (p.x - c.x) * (b.y - c.y) - (b.x - c.x) * (p.y - c.y);
            float d3 = (p.x - a.x) * (c.y - a.y) - (c.x - a.x) * (p.y - a.y);
            bool negative = d1 < 0 || d2 < 0 || d3 < 0, positive = d1 > 0 || d2 > 0 || d3 > 0;
            return !(negative && positive);
        }
    }
}
