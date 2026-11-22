using System;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private static Vector2 UndoFlexibleChart(Vector2 point,ITexturePaintWrapMap map,float radius)
        {
            Vector2 q=point/radius;float length=q.magnitude;
            if(length>1e-12f)q*=Math.Max(Math.Abs(q.x),Math.Abs(q.y))/length;
            Vector2 turn=map.DiskRotation;
            q=new Vector2(q.x*turn.x+q.y*turn.y,q.y*turn.x-q.x*turn.y);
            Vector2 c=map.DiskCenter,n=q+c,d=new Vector2(1+Vector2.Dot(c,q),c.x*q.y-c.y*q.x);
            float divisor=d.sqrMagnitude;
            return divisor>1e-16f?new Vector2(n.x*d.x+n.y*d.y,n.y*d.x-n.x*d.y)*(radius/divisor):Vector2.zero;
        }
        private static bool PreviewInsideReach(ITexturePaintWrapMap map,int face,Vector3 weights,
            Vector3 a,Vector3 b,Vector3 c,Vector3 center,float reach)
        {
            float da,db,dc;if(!map.TryGetSurfaceDistances(face,out da,out db,out dc))return false;
            float value=TexturePaintWrapMetric.DistanceSquared(weights.x,weights.y,weights.z,new Vector3(da*da,db*db,dc*dc),
                new Vector3((a-b).sqrMagnitude,(b-c).sqrMagnitude,(c-a).sqrMagnitude),(a*weights.x+b*weights.y+c*weights.z-center).sqrMagnitude);
            return value<=reach*reach*1.0001f;
        }
        private void BuildMetricPreview(WrapPreviewState state,ITexturePaintWrapMap map,float radius,
            TexturePaintSurface geometry,bool shared,bool imageBoundary)
        {
            float reach=radius*(imageBoundary?1.414214f:1f);
            foreach(int face in map.Faces)
            {
                bool restricted=shared?geometry.Restrict:restrict;
                if(restricted&&!geometry.SelectedFaces.Contains(geometry.SourceFaces==null?face:geometry.SourceFaces[face]))continue;
                int at=face*3;Vector3 a=geometry.Positions[geometry.Triangles[at]],b=geometry.Positions[geometry.Triangles[at+1]],c=geometry.Positions[geometry.Triangles[at+2]];
                Vector3 ab=b-a,ac=c-a;float length=ab.magnitude;if(length<1e-12f)continue;
                Vector3 x=ab/length,normal=TexturePaintGeometryNormals.Unit(Vector3.Cross(ab,ac)),y=Vector3.Cross(normal,x);
                float cx=Vector3.Dot(ac,x),cy=Vector3.Dot(ac,y);if(Math.Abs(cy)<1e-12f)continue;
                float da,db,dc;if(!map.TryGetSurfaceDistances(face,out da,out db,out dc))continue;
                double sx=((double)da*da+(double)length*length-(double)db*db)/(2*length);
                double sy=((double)da*da+ac.sqrMagnitude-(double)dc*dc-2*sx*cx)/(2*cy);
                double offset=(double)da*da-sx*sx-sy*sy;
                double r2=reach*reach-offset;if(r2<0)continue;
                Vector2 metricCenter=new Vector2((float)sx,(float)sy);
                Vector3 delta=state.Point-a;Vector2 worldCenter=new Vector2(Vector3.Dot(delta,x),Vector3.Dot(delta,y));
                float height=Vector3.Dot(delta,normal),worldR2=reach*reach-height*height;if(worldR2<0)continue;
                Vector2 ta=Vector2.zero,tb=new Vector2(length,0),tc=new Vector2(cx,cy);
                AddMetricCircle(state,map,face,radius,a,b,c,ta,tb,tc,metricCenter,(float)Math.Sqrt(r2),worldCenter,worldR2,imageBoundary);
                if((metricCenter-worldCenter).sqrMagnitude>reach*reach*1e-10f||Math.Abs(r2-worldR2)>reach*reach*1e-6)
                    AddMetricCircle(state,map,face,radius,a,b,c,ta,tb,tc,worldCenter,Mathf.Sqrt(worldR2),metricCenter,(float)r2,imageBoundary);
                if(state.Lines.Count>=4096)return;
            }
        }
        private void AddMetricCircle(WrapPreviewState state,ITexturePaintWrapMap map,int face,float brushRadius,
            Vector3 wa,Vector3 wb,Vector3 wc,Vector2 a,Vector2 b,Vector2 c,Vector2 center,float radius,
            Vector2 otherCenter,float otherRadiusSquared,bool imageBoundary)
        {
            // The metric is a quadratic on each triangle: its level contour is
            // a circle in that face's plane. This also works when a tiny brush
            // sits inside a triangle too coarse for a fixed sampling grid.
            const int segments=40;Vector2 previous=center+new Vector2(radius,0);
            for(int i=1;i<=segments;i++)
            {
                float angle=i*(Mathf.PI*2/segments);Vector2 next=center+new Vector2(Mathf.Cos(angle),Mathf.Sin(angle))*radius;
                Vector3 p,q;
                if(TexturePaintWrapGeometry.ClipLineToTriangle(previous,next,a,b,c,out p,out q))
                {
                    Vector2 from=a*p.x+b*p.y+c*p.z,to=a*q.x+b*q.y+c*q.z,d=to-from,o=from-otherCenter;
                    float dd=d.sqrMagnitude;
                    if(dd>1e-20f)
                    {
                        float half=Vector2.Dot(o,d),disc=half*half-dd*(o.sqrMagnitude-otherRadiusSquared*1.0001f);
                        if(disc>=0)
                        {
                            float root=Mathf.Sqrt(disc),lo=Mathf.Max(0,(-half-root)/dd),hi=Mathf.Min(1,(-half+root)/dd);
                            if(hi>lo)
                            {
                                Vector3 first=Vector3.Lerp(p,q,lo),last=Vector3.Lerp(p,q,hi),middle=(first+last)*.5f;
                                bool include=true;
                                if(imageBoundary)
                                {
                                    Vector2 ca,cb,cc;map.TryGetTriangle(face,out ca,out cb,out cc);
                                    Vector2 chart=TexturePaintWrapMetric.TransformChart(ca*middle.x+cb*middle.y+cc*middle.z,map.Mode,map.DiskCenter,map.DiskRotation,brushRadius)/brushRadius;
                                    chart.x/=Mathf.Min(1f,brushAspect);chart.y/=Mathf.Min(1f,1f/brushAspect);
                                    if(brushFlipped)chart.x=-chart.x;
                                    include=brushShape==null?chart.sqrMagnitude<=1:brushShape.Sample(chart.x,chart.y)>.2f;
                                }
                                if(include)state.Lines.Add(new WrapLine{A=wa*first.x+wb*first.y+wc*first.z,B=wa*last.x+wb*last.y+wc*last.z});
                            }
                        }
                    }
                }
                if(state.Lines.Count>=4096)return;previous=next;
            }
        }
    }
}
