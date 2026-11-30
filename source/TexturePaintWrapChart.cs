using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintWrapPatch
    {
        private readonly Dictionary<int,Vector2> chartCoordinates=new Dictionary<int,Vector2>();
        private readonly Dictionary<long,List<int>> chartCells=new Dictionary<long,List<int>>();
        private readonly HashSet<int> overlapChecked=new HashSet<int>();
        private float chartCellSize,chartOrientation,chartEpsilon,chartReach;
        internal float SmearChartCellSize { get { return chartCellSize; } }
        internal float SmearChartReach { get { return chartReach; } }

        // Grow one shared chart in surface-distance order. A candidate cannot
        // damage an already usable part of the impression. Closure faces that
        // cannot fit without a fold are retried after their neighbours arrive.
        // Unlike independent face unfolding, accepted edges share coordinates.
        private void BuildIncrementalChart(TexturePaintWrapTopology graph,MappedFace seed,Vector3 seedPoint,float radius,HashSet<int> eligible=null)
        {
            if(eligible==null)eligible=BuildSurfaceReach(graph,new TexturePaintSurface.Hit{Face=seed.Face,Point=seedPoint},radius);
            chartReach=radius*1.414214f;
            chartCellSize=Math.Max(Math.Max(radius/24f,(seed.B-seed.A).magnitude/8f),1e-7f);chartOrientation=Cross(seed.B-seed.A,seed.C-seed.A)<0?-1:1;chartEpsilon=radius*radius*1e-8f;
            for(int c=0;c<3;c++)chartCoordinates[CornerId(seed.Face,c)]=Corner(seed,c);
            Add(seed);IndexChartFace(seed);
            var queue=new BendQueue();var queued=new HashSet<int>();
            QueueNeighbours(graph,seed.Face,eligible,queue,queued);
            while(queue.Count>0)
            {
                int face=queue.Pop().Face;queued.Remove(face);if(mapped.ContainsKey(face))continue;
                MappedFace child;bool accepted=false;
                for(int edge=0;edge<3;edge++)
                {
                    int parent=graph.Next(face,edge);MappedFace previous;
                    if(parent<0||!mapped.TryGetValue(parent,out previous))continue;
                    if(!TryGrowFace(graph,previous,graph.MatchingEdges[face,edge],face,out child))continue;
                    Add(child);for(int c=0;c<3;c++)chartCoordinates[CornerId(face,c)]=Corner(child,c);
                    IndexChartFace(child);accepted=true;break;
                }
                if(accepted)QueueNeighbours(graph,face,eligible,queue,queued);
            }
            UsedAdaptiveChart=true;
        }

        private void QueueNeighbours(TexturePaintWrapTopology graph,int face,HashSet<int> eligible,BendQueue queue,HashSet<int> queued)
        {
            for(int edge=0;edge<3;edge++)
            {
                int next=graph.Next(face,edge);
                if(next>=0&&eligible.Contains(next)&&!mapped.ContainsKey(next)&&queued.Add(next))queue.Push(next,FaceSurfaceDistance(graph,next));
            }
        }

        private bool TryGrowFace(TexturePaintWrapTopology graph,MappedFace parent,int edge,int next,out MappedFace child)
        {
            child=new MappedFace{Face=next};
            Vector2 a=Corner(parent,edge),b=Corner(parent,(edge+1)%3),c=Corner(parent,(edge+2)%3);
            int nextEdge=graph.MatchingEdges[parent.Face,edge],n=next*3;
            Vector3 pa=source.Positions[source.Triangles[parent.Face*3+edge]],pb=source.Positions[source.Triangles[parent.Face*3+(edge+1)%3]];
            Vector3 na=source.Positions[source.Triangles[n+nextEdge]],nb=source.Positions[source.Triangles[n+(nextEdge+1)%3]],nc=source.Positions[source.Triangles[n+(nextEdge+2)%3]];
            bool same=(na-pa).sqrMagnitude<=(na-pb).sqrMagnitude;
            Vector2 u=same?a:b,v=same?b:a,d=v-u;float length=d.magnitude;if(length<1e-10f)return false;
            float du=(nc-na).magnitude,dv=(nc-nb).magnitude;
            float along=(du*du-dv*dv+length*length)/(2*length),height=(float)Math.Sqrt(Math.Max(0,du*du-along*along));
            Vector2 direction=d/length,perpendicular=new Vector2(-direction.y,direction.x);
            Vector2 third=u+direction*along+perpendicular*(height*(Cross(d,c-u)>=0?-1:1));
            SetCorner(ref child,nextEdge,u);SetCorner(ref child,(nextEdge+1)%3,v);SetCorner(ref child,(nextEdge+2)%3,third);
            for(int corner=0;corner<3;corner++)
            {
                Vector2 point;if(chartCoordinates.TryGetValue(CornerId(next,corner),out point))SetCorner(ref child,corner,point);
            }
            if(!ChartTriangleUsable(child))return false;
            return !OverlapsChart(child);
        }

        private bool ChartTriangleUsable(MappedFace face)
        {
            float area=Cross(face.B-face.A,face.C-face.A)*chartOrientation;
            int t=face.Face*3;
            float worldArea=Vector3.Cross(source.Positions[source.Triangles[t+1]]-source.Positions[source.Triangles[t]],source.Positions[source.Triangles[t+2]]-source.Positions[source.Triangles[t]]).magnitude;
            if(float.IsNaN(area)||float.IsInfinity(area)||area<=Math.Max(1e-20f,worldArea*.01f))return false;
            for(int c=0;c<3;c++)
            {
                float length=(source.Positions[source.Triangles[t+c]]-source.Positions[source.Triangles[t+(c+1)%3]]).magnitude;
                float flat=(Corner(face,c)-Corner(face,(c+1)%3)).magnitude;
                if(flat<length*.25f||flat>length*4f)return false;
            }
            return true;
        }

        private static long ChartKey(int x,int y) { return ((long)x<<32)^(uint)y; }

        internal bool TryFindChartFace(Vector2 point, out int face, out Vector3 bary)
        {
            face = -1;
            bary = Vector3.zero;
            if (chartCellSize <= 0 || Mathf.Abs(point.x) > chartReach || Mathf.Abs(point.y) > chartReach) return false;
            int x = Mathf.FloorToInt(point.x / chartCellSize), y = Mathf.FloorToInt(point.y / chartCellSize);
            List<int> candidates;
            if (!chartCells.TryGetValue(ChartKey(x, y), out candidates)) return false;
            float best = -.00001f;
            foreach (int id in candidates)
            {
                MappedFace triangle = mapped[id];
                Vector2 ab = triangle.B - triangle.A, ac = triangle.C - triangle.A, d = point - triangle.A;
                float area = Cross(ab, ac);
                if (Mathf.Abs(area) < 1e-20f) continue;
                float v = Cross(d, ac) / area, w = Cross(ab, d) / area, u = 1f - v - w;
                float inside = Mathf.Min(u, Mathf.Min(v, w));
                if (inside <= best) continue;
                best = inside;
                face = id;
                bary = new Vector3(u, v, w);
            }
            return face >= 0;
        }
        private void CellBounds(MappedFace face,out int x0,out int y0,out int x1,out int y1)
        {
            // Clamp grid coordinates, not artwork. Outlying bounds share the
            // outer cells, so overlapping outlying faces are still compared.
            // A tiny brush on one coarse triangle cannot allocate huge grids.
            x0=(int)Math.Floor(Mathf.Clamp(Math.Min(face.A.x,Math.Min(face.B.x,face.C.x)),-chartReach,chartReach)/chartCellSize);
            y0=(int)Math.Floor(Mathf.Clamp(Math.Min(face.A.y,Math.Min(face.B.y,face.C.y)),-chartReach,chartReach)/chartCellSize);
            x1=(int)Math.Floor(Mathf.Clamp(Math.Max(face.A.x,Math.Max(face.B.x,face.C.x)),-chartReach,chartReach)/chartCellSize);
            y1=(int)Math.Floor(Mathf.Clamp(Math.Max(face.A.y,Math.Max(face.B.y,face.C.y)),-chartReach,chartReach)/chartCellSize);
        }
        private void IndexChartFace(MappedFace face)
        {
            int x0,y0,x1,y1;CellBounds(face,out x0,out y0,out x1,out y1);
            if(((long)x1-x0+1)*((long)y1-y0+1)>65536)throw new TexturePaintWrapException("This surface has an unusually large triangle for the brush size. No paint was applied.");
            for(int y=y0;y<=y1;y++)for(int x=x0;x<=x1;x++)
            {
                long key=ChartKey(x,y);List<int> list;
                if(!chartCells.TryGetValue(key,out list)){list=new List<int>();chartCells[key]=list;}
                list.Add(face.Face);
            }
        }
        private bool OverlapsChart(MappedFace candidate)
        {
            int x0,y0,x1,y1;CellBounds(candidate,out x0,out y0,out x1,out y1);
            if(((long)x1-x0+1)*((long)y1-y0+1)>65536)return true;
            overlapChecked.Clear();
            for(int y=y0;y<=y1;y++)for(int x=x0;x<=x1;x++)
            {
                List<int> list;if(!chartCells.TryGetValue(ChartKey(x,y),out list))continue;
                foreach(int id in list)
                {
                    if(!overlapChecked.Add(id))continue;
                    MappedFace other=mapped[id];
                    if(Math.Max(candidate.A.x,Math.Max(candidate.B.x,candidate.C.x))<=Math.Min(other.A.x,Math.Min(other.B.x,other.C.x))||
                       Math.Max(other.A.x,Math.Max(other.B.x,other.C.x))<=Math.Min(candidate.A.x,Math.Min(candidate.B.x,candidate.C.x))||
                       Math.Max(candidate.A.y,Math.Max(candidate.B.y,candidate.C.y))<=Math.Min(other.A.y,Math.Min(other.B.y,other.C.y))||
                       Math.Max(other.A.y,Math.Max(other.B.y,other.C.y))<=Math.Min(candidate.A.y,Math.Min(candidate.B.y,candidate.C.y)))continue;
                    if(TrianglesOverlap(candidate,other))return true;
                }
            }
            return false;
        }
        private bool TrianglesOverlap(MappedFace a,MappedFace b)
        {
            for(int i=0;i<3;i++)for(int j=0;j<3;j++)
            {
                Vector2 p=Corner(a,i),q=Corner(a,(i+1)%3),r=Corner(b,j),s=Corner(b,(j+1)%3);
                float x=Cross(q-p,r-p),y=Cross(q-p,s-p),u=Cross(s-r,p-r),v=Cross(s-r,q-r);
                if(((x>chartEpsilon&&y< -chartEpsilon)||(y>chartEpsilon&&x< -chartEpsilon))&&
                   ((u>chartEpsilon&&v< -chartEpsilon)||(v>chartEpsilon&&u< -chartEpsilon)))return true;
            }
            for(int i=0;i<3;i++)if(InsideChart(Corner(a,i),b)||InsideChart(Corner(b,i),a))return true;
            return InsideChart((a.A+a.B+a.C)/3,b)||InsideChart((b.A+b.B+b.C)/3,a);
        }
        private bool InsideChart(Vector2 point,MappedFace face)
        {
            return Cross(face.B-face.A,point-face.A)*chartOrientation>chartEpsilon&&
                Cross(face.C-face.B,point-face.B)*chartOrientation>chartEpsilon&&
                Cross(face.A-face.C,point-face.C)*chartOrientation>chartEpsilon;
        }
    }
}
