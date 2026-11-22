using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintWrapPatch
    {
        private readonly Dictionary<int,int> reachCorners=new Dictionary<int,int>();
        private readonly Dictionary<int,float> surfaceDistances=new Dictionary<int,float>();
        internal bool UsedAdaptiveChart { get; private set; }

        internal bool TryGetSurfaceDistances(int face,out float a,out float b,out float c)
        {
            a=b=c=0;
            if(!mapped.ContainsKey(face))return false;
            return surfaceDistances.TryGetValue(CornerId(face,0),out a)&&
                surfaceDistances.TryGetValue(CornerId(face,1),out b)&&
                surfaceDistances.TryGetValue(CornerId(face,2),out c);
        }

        // The chart is artwork, not a distance measurement. First collect a
        // bounded connected neighbourhood using posed world geometry. Then
        // approximate surface travel through triangle interiors. This prevents
        // an unfolded loop from admitting remote pieces of the same body.
        private HashSet<int> BuildSurfaceReach(TexturePaintWrapTopology graph,TexturePaintSurface.Hit seed,float radius)
        {
            float reach=radius*1.414214f, outer=reach;
            var region=new HashSet<int>();
            var bends=new Dictionary<int,float>();
            var queue=new BendQueue();bends[seed.Face]=0;queue.Push(seed.Face,0);
            while(queue.Count>0)
            {
                BendVisit visit=queue.Pop();float cost;
                if(!bends.TryGetValue(visit.Face,out cost)||cost!=visit.Cost||region.Contains(visit.Face))continue;
                region.Add(visit.Face);
                if(region.Count>MaximumFaces)throw new TexturePaintWrapException("This wrapped brush reaches too many faces. Reduce its size; no paint was applied for this impression.");
                for(int edge=0;edge<3;edge++)
                {
                    int next=graph.Next(visit.Face,edge);if(next<0||region.Contains(next))continue;
                    float candidate=cost+graph.EdgeBends[visit.Face,edge],old;
                    if(candidate>MaximumBend||WorldBoundsDistanceSquared(next,seed.Point)>outer*outer)continue;
                    if(bends.TryGetValue(next,out old)&&candidate>=old)continue;
                    bends[next]=candidate;queue.Push(next,candidate);
                }
            }
            var orderedRegion=new List<int>(region);orderedRegion.Sort();
            BuildCornerSectors(graph,region,orderedRegion);
            // By Claude (0.43.48): the same surface-distance pass on dense arrays. Corner
            // sectors get local numbers in first-seen order; the queue still breaks ties
            // by insertion order, so every visit, value and result is unchanged. Before,
            // each corner update did about ten dictionary lookups (~20 ms per wrapped dab).
            var local=new Dictionary<int,int>();
            var ids=new List<int>();var pointList=new List<Vector3>();
            var incidentList=new List<List<int>>();
            var faceCorners=new int[orderedRegion.Count*3];
            for(int f=0;f<orderedRegion.Count;f++)
            {
                int face=orderedRegion[f];
                for(int corner=0;corner<3;corner++)
                {
                    int vertex=source.Triangles[face*3+corner],id=CornerId(face,corner),k;
                    if(!local.TryGetValue(id,out k)){k=ids.Count;local.Add(id,k);ids.Add(id);pointList.Add(source.Positions[vertex]);incidentList.Add(new List<int>());}
                    incidentList[k].Add(f);faceCorners[f*3+corner]=k;
                }
            }
            int cornerCount=ids.Count;
            var points=pointList.ToArray();var distances=new float[cornerCount];
            for(int k=0;k<cornerCount;k++)distances[k]=float.PositiveInfinity;
            queue=new BendQueue();
            for(int corner=0;corner<3;corner++)
            {
                int vertex=source.Triangles[seed.Face*3+corner],k=local[CornerId(seed.Face,corner)];
                float distance=(source.Positions[vertex]-seed.Point).magnitude;
                distances[k]=distance;queue.Push(k,distance);
            }
            float margin=Math.Max(1e-8f,reach*1e-6f);
            int visits=0, maximumVisits=Math.Max(4096,cornerCount*64);
            while(queue.Count>0)
            {
                BendVisit visit=queue.Pop();if(visit.Cost!=distances[visit.Face])continue;
                if(++visits>maximumVisits)throw new TexturePaintWrapException("This surface needs too many distance updates for one impression. Reduce brush size; no paint was applied.");
                var faces=incidentList[visit.Face];
                for(int i=0;i<faces.Count;i++)
                {
                    int at=faces[i]*3;
                    for(int corner=0;corner<3;corner++)
                    {
                        int id=faceCorners[at+corner],a=faceCorners[at+(corner+1)%3],b=faceCorners[at+(corner+2)%3];
                        float value=TriangleArrival(points[id],points[a],points[b],distances[a],distances[b]);
                        value=Math.Max(value,(points[id]-seed.Point).magnitude);
                        if(value+margin>=distances[id])continue;
                        distances[id]=value;queue.Push(id,value);
                    }
                }
            }
            for(int k=0;k<cornerCount;k++)surfaceDistances[ids[k]]=distances[k];
            var eligible=new HashSet<int>();
            for(int f=0;f<orderedRegion.Count;f++)
            {
                int face=orderedRegion[f];
                // A triangle can cross the footprint even when its vertices
                // lie outside. The edge-length margin retains these coarse
                // boundary triangles; the brush's raster footprint clips them.
                int t=face*3;
                float edge=0;
                for(int c=0;c<3;c++)edge=Math.Max(edge,(source.Positions[source.Triangles[t+c]]-source.Positions[source.Triangles[t+(c+1)%3]]).magnitude);
                if(WorldBoundsDistanceSquared(face,seed.Point)<=reach*reach&&Math.Min(distances[faceCorners[f*3]],Math.Min(distances[faceCorners[f*3+1]],distances[faceCorners[f*3+2]]))<=reach+edge*.5f)eligible.Add(face); // By Claude (0.43.48): same minimum as FaceSurfaceDistance
            }
            eligible.Add(seed.Face);return eligible;
        }

        private float FaceSurfaceDistance(TexturePaintWrapTopology graph,int face)
        {
            float value=float.PositiveInfinity;
            for(int c=0;c<3;c++)value=Math.Min(value,surfaceDistances[CornerId(face,c)]);
            return value;
        }
        private int CornerId(int face,int corner) { return reachCorners[face*3+corner]; }
        private int CornerRoot(int id)
        {
            int root=id;while(reachCorners[root]!=root)root=reachCorners[root];
            while(id!=root){int next=reachCorners[id];reachCorners[id]=root;id=next;}
            return root;
        }
        private void BuildCornerSectors(TexturePaintWrapTopology graph,HashSet<int> region,List<int> orderedRegion)
        {
            foreach(int face in orderedRegion)for(int c=0;c<3;c++)reachCorners[face*3+c]=face*3+c;
            foreach(int face in orderedRegion)for(int edge=0;edge<3;edge++)
            {
                int next=graph.Next(face,edge);if(next<0||!region.Contains(next))continue;
                for(int k=0;k<2;k++)
                {
                    int c=(edge+k)%3,vertex=graph.VertexIds[source.Triangles[face*3+c]];
                    for(int d=0;d<3;d++)if(graph.VertexIds[source.Triangles[next*3+d]]==vertex)
                    {
                        int a=CornerRoot(face*3+c),b=CornerRoot(next*3+d);
                        if(a!=b)reachCorners[Math.Max(a,b)]=Math.Min(a,b);
                    }
                }
            }
            var keys=new List<int>(reachCorners.Keys);foreach(int key in keys)reachCorners[key]=CornerRoot(key);
        }
        private float WorldBoundsDistanceSquared(int face,Vector3 point)
        {
            int t=face*3;Vector3 a=source.Positions[source.Triangles[t]],b=source.Positions[source.Triangles[t+1]],c=source.Positions[source.Triangles[t+2]];
            float x=Math.Max(0,Math.Max(Math.Min(a.x,Math.Min(b.x,c.x))-point.x,point.x-Math.Max(a.x,Math.Max(b.x,c.x))));
            float y=Math.Max(0,Math.Max(Math.Min(a.y,Math.Min(b.y,c.y))-point.y,point.y-Math.Max(a.y,Math.Max(b.y,c.y))));
            float z=Math.Max(0,Math.Max(Math.Min(a.z,Math.Min(b.z,c.z))-point.z,point.z-Math.Max(a.z,Math.Max(b.z,c.z))));
            return x*x+y*y+z*z;
        }
        private static float TriangleArrival(Vector3 p,Vector3 a,Vector3 b,float da,float db)
        {
            float best=Math.Min(da+(p-a).magnitude,db+(p-b).magnitude);
            float length=(b-a).magnitude;
            if(float.IsInfinity(da)||float.IsInfinity(db)||length<1e-10f)return best;
            // Distances are radii of a local unfolded wavefront, not a linear
            // ramp along the edge. Linear interpolation systematically shrinks
            // even a brush on a flat mesh. Reconstruct the virtual source from
            // the two radii, on the opposite side of this crossed edge.
            double l=length,sa=da,sb=db;
            double tolerance=1e-6*Math.Max(l,Math.Max(sa,sb));
            if(sa+sb<l-tolerance||Math.Abs(sa-sb)>l+tolerance)return best;
            double sourceX=(sa*sa-sb*sb+l*l)/(2*l),heightSquared=sa*sa-sourceX*sourceX;
            double squaredTolerance=1e-6*Math.Max(l*l,Math.Max(sa*sa,sb*sb));
            if(heightSquared< -squaredTolerance)return best;
            double sourceHeight=Math.Sqrt(Math.Max(0,heightSquared));
            Vector3 direction=(b-a)/length;double x=Vector3.Dot(p-a,direction);
            double height=(p-a-direction*(float)x).magnitude;
            double sumHeight=sourceHeight+height;
            double crossing=sumHeight>1e-12?(sourceX*height+x*sourceHeight)/sumHeight:sourceX;
            if(crossing< -tolerance||crossing>l+tolerance)return best;
            double candidate=Math.Sqrt((x-sourceX)*(x-sourceX)+sumHeight*sumHeight);
            return Math.Min(best,(float)candidate);
        }

    }
}
