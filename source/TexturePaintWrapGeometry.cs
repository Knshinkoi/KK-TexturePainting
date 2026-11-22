using System;
using System.Collections.Generic;
using UnityEngine;
namespace ClothingFitPreview
{
    internal static class TexturePaintWrapGeometry
    {
        // Return barycentric endpoints of the part of a contour inside a face.
        internal static bool ClipLineToTriangle(Vector2 from,Vector2 to,Vector2 a,Vector2 b,Vector2 c,out Vector3 p,out Vector3 q)
        {
            p=q=Vector3.zero;
            if(Mathf.Max(from.x,to.x)<Mathf.Min(a.x,Mathf.Min(b.x,c.x))||Mathf.Min(from.x,to.x)>Mathf.Max(a.x,Mathf.Max(b.x,c.x))||
                Mathf.Max(from.y,to.y)<Mathf.Min(a.y,Mathf.Min(b.y,c.y))||Mathf.Min(from.y,to.y)>Mathf.Max(a.y,Mathf.Max(b.y,c.y)))return false;
            Vector2 ab=b-a,ac=c-a;float det=ab.x*ac.y-ab.y*ac.x;if(Mathf.Abs(det)<1e-14f)return false;
            Vector3 start=Barycentric(from-a,ab,ac,det),end=Barycentric(to-a,ab,ac,det);float low=0,high=1;
            for(int i=0;i<3;i++)
            {float x=start[i],d=end[i]-x;if(Mathf.Abs(d)<1e-12f){if(x<0)return false;continue;}float t=-x/d;if(d>0)low=Mathf.Max(low,t);else high=Mathf.Min(high,t);if(high<=low)return false;}
            p=Vector3.Lerp(start,end,low);q=Vector3.Lerp(start,end,high);return true;
        }
        private static Vector3 Barycentric(Vector2 d,Vector2 ab,Vector2 ac,float determinant)
        {float v=(d.x*ac.y-d.y*ac.x)/determinant,w=(ab.x*d.y-ab.y*d.x)/determinant;return new Vector3(1-v-w,v,w);}
    }
}
