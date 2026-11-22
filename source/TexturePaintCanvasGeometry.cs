using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // Present the existing dab renderer with a flat surface in image space.
    // Width is expressed in image-height units so the brush stays circular
    // on non-square images. UVs sent to the renderer are destination texels.
    internal sealed partial class TexturePaintSurface
    {
        internal static TexturePaintSurface CanvasPage(float aspect)
        {
            var page=new TexturePaintSurface { Repeat=false, UV=new[] { Vector2.zero,Vector2.right,Vector2.one,Vector2.up },
                Positions=new[]{Vector3.zero,new Vector3(aspect,0,0),new Vector3(aspect,1,0),Vector3.up}, Triangles=new[]{0,1,2,0,2,3} };
            page.Surface=new BrushSurface(page.Positions,page.Triangles);
            return page;
        }

        internal static TexturePaintSurface CanvasIslands(TexturePaintSurface main, TexturePaintSurface destination,float aspect)
        {
            var positions=new List<Vector3>(); var texcoords=new List<Vector2>(); var sources=new List<int>();
            for(int f=0;f<destination.Triangles.Length/3;f++)
            {
                int source=destination.SourceFaces==null?f:destination.SourceFaces[f];
                int at=source*3, a=main.Triangles[at], b=main.Triangles[at+1], c=main.Triangles[at+2];
                int j=f*3, da=destination.Triangles[j],db=destination.Triangles[j+1],dc=destination.Triangles[j+2];
                Vector2 ma=main.Transform(main.UV[a]),mb=main.Transform(main.UV[b]),mc=main.Transform(main.UV[c]);
                if(destination!=main)
                {
                    Vector2 A=ma,B=mb,C=mc;
                    ma=CanvasPosition(main,a,b,c,destination.Positions[da],A,B,C);
                    mb=CanvasPosition(main,a,b,c,destination.Positions[db],A,B,C);
                    mc=CanvasPosition(main,a,b,c,destination.Positions[dc],A,B,C);
                }
                if(Mathf.Abs(Cross(mb-ma,mc-ma))<1e-12f) continue;
                int x0=0,x1=0,y0=0,y1=0;
                if(main.Repeat)
                {
                    x0=Mathf.FloorToInt(Mathf.Min(ma.x,mb.x,mc.x));x1=Mathf.CeilToInt(Mathf.Max(ma.x,mb.x,mc.x))-1;
                    y0=Mathf.FloorToInt(Mathf.Min(ma.y,mb.y,mc.y));y1=Mathf.CeilToInt(Mathf.Max(ma.y,mb.y,mc.y))-1;
                }
                if((long)x1-x0>64 || (long)y1-y0>64 || sources.Count+(1L+x1-x0)*(1L+y1-y0)>300000)
                    throw new InvalidOperationException("This UV layout repeats too many times for preview face tools. Use the brush on the mesh instead.");
                for(int y=y0;y<=y1;y++)for(int x=x0;x<=x1;x++)
                {
                    Vector2 shift=new Vector2(x,y);
                    AddCanvasCorner(positions,texcoords,ma-shift,destination.UV[da],aspect);
                    AddCanvasCorner(positions,texcoords,mb-shift,destination.UV[db],aspect);
                    AddCanvasCorner(positions,texcoords,mc-shift,destination.UV[dc],aspect);
                    sources.Add(source);
                }
            }
            if(sources.Count==0)return null;
            int[] indices=new int[positions.Count];for(int i=0;i<indices.Length;i++)indices[i]=i;
            var page=new TexturePaintSurface { Positions=positions.ToArray(),UV=texcoords.ToArray(),Triangles=indices,SourceFaces=sources.ToArray(),
                Scale=destination.Scale,Offset=destination.Offset,Repeat=destination.Repeat };
            page.Surface=new BrushSurface(page.Positions,page.Triangles);
            return page;
        }

        private static Vector2 CanvasPosition(TexturePaintSurface main,int a,int b,int c,Vector3 point,Vector2 ma,Vector2 mb,Vector2 mc)
        {
            Vector3 bary=Barycentric(point,main.Positions[a],main.Positions[b],main.Positions[c]);
            return ma*bary.x+mb*bary.y+mc*bary.z;
        }

        private static void AddCanvasCorner(List<Vector3> positions,List<Vector2> uvs,Vector2 page,Vector2 texture,float aspect)
        { positions.Add(new Vector3(page.x*aspect,page.y,0));uvs.Add(texture); }

        internal void SelectCanvasFaces(Rect rect,Vector2 point,float radius,bool box,bool remove,HashSet<int> result)
        {
            // Use the same overlap rule as a screen box on the mesh. A point or
            // brush also selects coincident faces, since they share the pixel.
            var found=new List<int>();
            float diagonal=box?rect.size.magnitude*.5f:radius;
            Vector2 center=box?rect.center:point;
            Surface.QuerySphere(new Vector3(center.x,center.y,0),diagonal,found);
            var poly=new List<Vector2>(8);var scratch=new List<Vector2>(8);
            foreach(int f in found)
            {
                int at=f*3;Vector3 a=Positions[Triangles[at]],b=Positions[Triangles[at+1]],c=Positions[Triangles[at+2]];
                if(box)
                {
                    // Clipper's area epsilon is in screen pixels; keep these
                    // tests scale-independent at heavily zoomed-in UV sizes.
                    const float k=16384;
                    Rect scaled=new Rect(rect.x*k,rect.y*k,rect.width*k,rect.height*k);
                    if(!TexturePaintSelectionGeometry.ClipTriangle(scaled,(Vector2)a*k,(Vector2)b*k,(Vector2)c*k,poly,scratch))continue;
                }
                else if((Closest(point,a,b,c)-(Vector3)point).sqrMagnitude>Mathf.Max(1e-14f,radius*radius))continue;
                if(remove)result.Remove(SourceFaces[f]);else result.Add(SourceFaces[f]);
            }
        }

        private readonly List<int> canvasCoincidentFaces=new List<int>();
        internal bool MirrorCanvasSample(TexturePaintSurface live,Vector3 point,float radius,Vector3 origin,Vector3 normal,float aspect,
            out Vector3 reflected,out float size,out Vector3 right,out Vector3 up,Vector3 sourceRight,Vector3 sourceUp)
        {
            reflected=Vector3.zero;right=Vector3.right;up=Vector3.up;size=radius;
            Hit from;if(!Raycast(new Ray(point+Vector3.forward,Vector3.back),out from))return false;
            int face=SourceFaces[from.Face], at=face*3;
            Vector3 a=Positions[Triangles[from.Face*3]],b=Positions[Triangles[from.Face*3+1]],c=Positions[Triangles[from.Face*3+2]];
            Vector3 A=live.Positions[live.Triangles[at]],B=live.Positions[live.Triangles[at+1]],C=live.Positions[live.Triangles[at+2]];
            Vector3 bary=Barycentric(point,a,b,c), offR=Barycentric(point+sourceRight*radius,a,b,c)-bary,offU=Barycentric(point+sourceUp*radius,a,b,c)-bary;
            Vector3 r=A*offR.x+B*offR.y+C*offR.z,u=A*offU.x+B*offU.y+C*offU.z;
            var h=new Hit{Face=face,Point=A*bary.x+B*bary.y+C*bary.z,Normal=TexturePaintGeometryNormals.Unit(Vector3.Cross(B-A,C-A))};
            // A shared texel can represent two distant parts of the garment.
            // Paint that texel once, but never pick an arbitrary part as the
            // origin for a second mirrored stroke.
            canvasCoincidentFaces.Clear();
            Surface.QuerySphere(point,.000001f,canvasCoincidentFaces);
            foreach(int other in canvasCoincidentFaces)
            {
                if(other==from.Face)continue;
                int i=other*3;
                Vector3 p0=Positions[Triangles[i]],p1=Positions[Triangles[i+1]],p2=Positions[Triangles[i+2]];
                Vector3 weights=Barycentric(point,p0,p1,p2);
                if(weights.x<-.000001f||weights.y<-.000001f||weights.z<-.000001f)continue;
                i=SourceFaces[other]*3;
                Vector3 otherPoint=live.Positions[live.Triangles[i]]*weights.x+live.Positions[live.Triangles[i+1]]*weights.y+live.Positions[live.Triangles[i+2]]*weights.z;
                if((otherPoint-h.Point).sqrMagnitude>1e-10f)return false;
            }
            Hit mirror;if(!live.MirrorHit(h,origin,normal,Mathf.Max(r.magnitude,u.magnitude),out mirror))return false;
            if((mirror.Point-h.Point).sqrMagnitude<1e-10f)return false;
            at=mirror.Face*3; int ia=live.Triangles[at], ib=live.Triangles[at+1], ic=live.Triangles[at+2];
            A=live.Positions[ia];B=live.Positions[ib];C=live.Positions[ic];
            bary=Barycentric(mirror.Point,A,B,C);
            offR=Barycentric(mirror.Point+ReflectDirection(r,normal),A,B,C)-bary;
            offU=Barycentric(mirror.Point+ReflectDirection(u,normal),A,B,C)-bary;
            Vector2 ta=live.Transform(live.UV[ia]),tb=live.Transform(live.UV[ib]),tc=live.Transform(live.UV[ic]);
            Vector2 q=ta*bary.x+tb*bary.y+tc*bary.z;
            if(live.Repeat)q=new Vector2(Mathf.Repeat(q.x,1),Mathf.Repeat(q.y,1));
            if(q.x<0||q.y<0||q.x>1||q.y>1)return false;
            reflected=new Vector3(q.x*aspect,q.y,0);
            Vector2 rr=ta*offR.x+tb*offR.y+tc*offR.z,uu=ta*offU.x+tb*offU.y+tc*offU.z;
            rr.x*=aspect;uu.x*=aspect;
            size=Mathf.Sqrt(rr.magnitude*uu.magnitude);
            if(size<1e-7f||float.IsNaN(size)||float.IsInfinity(size))return false;
            right=TexturePaintGeometryNormals.Unit(rr);up=new Vector3(-right.y,right.x,0)*Mathf.Sign(rr.x*uu.y-rr.y*uu.x);
            return true;
        }
    }
}
