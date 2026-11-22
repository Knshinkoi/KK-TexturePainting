using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintWrapPatch
    {
        // A round impression needs surface travel, not an artwork chart. Images
        // need one continuous chart; never paste a different map into its holes.
        private void BuildCoverageChart(TexturePaintWrapTopology graph,MappedFace seed,Vector3 center,
            float radius,Vector3 right,Vector3 up,TexturePaintWrapMode requested,Func<int,Vector3,bool> receiver)
        {
            DiskRotation=new Vector2(1,0);
            if(requested==TexturePaintWrapMode.Legacy)
            { BuildIncrementalChart(graph,seed,center,radius);return; }
            HashSet<int> eligible=BuildSurfaceReach(graph,new TexturePaintSurface.Hit{Face=seed.Face,Point=center},radius);
            if(requested==TexturePaintWrapMode.DistanceRound)
            {
                Mode=requested;
                var ordered=new List<int>(eligible);ordered.Sort();
                foreach(int face in ordered)
                {
                    // These coordinates are only a compatibility carrier. The
                    // round raster and outline use the surface metric directly.
                    int t=face*3;
                    Add(new MappedFace{Face=face,A=Project(source.Positions[source.Triangles[t]]-center,right,up),
                        B=Project(source.Positions[source.Triangles[t+1]]-center,right,up),
                        C=Project(source.Positions[source.Triangles[t+2]]-center,right,up)});
                }
                UsedAdaptiveChart=true;return;
            }
            if(requested==TexturePaintWrapMode.AutoImage)
            {
                BuildIncrementalChart(graph,seed,center,radius,eligible);
                MissingCoverage=MeasureMissingCoverage(eligible,center,radius,receiver);
                if(MissingCoverage<=.01f)return;
            }
            Dictionary<int,MappedFace> replacement;Vector2 diskCenter,diskRotation;
            if(TryBuildFlexibleChart(graph,eligible,seed,center,radius,out replacement,out diskCenter,out diskRotation))
            {
                mapped.Clear();faces.Clear();
                var ordered=new List<int>(replacement.Keys);ordered.Sort();
                foreach(int face in ordered)Add(replacement[face]);
                Mode=TexturePaintWrapMode.FlexibleImage;DiskCenter=diskCenter;DiskRotation=diskRotation;UsedAdaptiveChart=true;
            }
            else if(requested==TexturePaintWrapMode.FlexibleImage)
            {
                // A forced mode belongs to an already running stroke. Do not
                // jump to a different layout or cancel earlier painted dabs.
                Mode=requested;FlexibleChartFailed=true;mapped.Clear();faces.Clear();
            }
        }

        private float MeasureMissingCoverage(HashSet<int> eligible,Vector3 center,float radius,Func<int,Vector3,bool> receiver)
        {
            double supported=0,missing=0;float radiusSquared=radius*radius;
            foreach(int face in eligible)
            {
                int t=face*3;Vector3 a=source.Positions[source.Triangles[t]],b=source.Positions[source.Triangles[t+1]],c=source.Positions[source.Triangles[t+2]];
                float area=Vector3.Cross(b-a,c-a).magnitude;
                Vector3 distances=SquaredArrivals(face),edges=new Vector3((a-b).sqrMagnitude,(b-c).sqrMagnitude,(c-a).sqrMagnitude);
                MappedFace old;bool present=mapped.TryGetValue(face,out old);
                // Equal-area interior samples; this is a geometry estimator,
                // independent of brush artwork; excluded receiving samples do not count.
                for(int i=0;i<6;i++)for(int j=0;j<6-i;j++)for(int k=0;k<(i+j<5?2:1);k++)
                {
                    float offset=k==0?1f/3:2f/3,v=(i+offset)/6,w=(j+offset)/6,u=1-v-w;
                    float distance=TexturePaintWrapMetric.DistanceSquared(u,v,w,distances,edges,(a*u+b*v+c*w-center).sqrMagnitude);
                    if(distance>radiusSquared||(receiver!=null&&!receiver(face,new Vector3(u,v,w))))continue;
                    supported+=area;
                    if(!present||(old.A*u+old.B*v+old.C*w).sqrMagnitude>radiusSquared)missing+=area;
                }
            }
            return supported>0?(float)(missing/supported):0;
        }

        private Vector3 SquaredArrivals(int face)
        {
            float a=surfaceDistances[CornerId(face,0)],b=surfaceDistances[CornerId(face,1)],c=surfaceDistances[CornerId(face,2)];
            return new Vector3(a*a,b*b,c*c);
        }

        // Minimum of the quadratic squared-arrival interpolant over a triangle.
        // Prune only faces that cannot contain a receiving sample. World-distance
        // and the exact per-pixel metric remain authoritative after this bound.
        private float MinimumArrivalSquared(int face)
        {
            int at=face*3;Vector3 a=source.Positions[source.Triangles[at]],b=source.Positions[source.Triangles[at+1]],c=source.Positions[source.Triangles[at+2]];
            Vector3 d=SquaredArrivals(face);double ab=(a-b).sqrMagnitude,bc=(b-c).sqrMagnitude,ca=(c-a).sqrMagnitude;
            double best=Math.Min(d.x,Math.Min(d.y,d.z));
            best=Math.Min(best,EdgeArrivalMinimum(d.x,d.y,ab));best=Math.Min(best,EdgeArrivalMinimum(d.y,d.z,bc));best=Math.Min(best,EdgeArrivalMinimum(d.z,d.x,ca));
            double cross=(ab+ca-bc)*.5,det=ab*ca-cross*cross;
            if(det>1e-30)
            {
                double x=d.y-d.x-ab,y=d.z-d.x-ca;
                double v=(-x*ca+y*cross)*.5/det,w=(-y*ab+x*cross)*.5/det;
                if(v>=0&&w>=0&&v+w<=1)best=Math.Min(best,d.x+x*v+y*w+ab*v*v+2*cross*v*w+ca*w*w);
            }
            // Include a bound for the rasterizer's active-term float roundoff.
            return (float)(best-2e-6*(Math.Abs(d.x)+Math.Abs(d.y)+Math.Abs(d.z)+ab+bc+ca));
        }
        private static double EdgeArrivalMinimum(double a,double b,double edge)
        {
            double t=Math.Max(0,Math.Min(1,(a+edge-b)/(2*Math.Max(edge,1e-30))));
            return (1-t)*a+t*b-t*(1-t)*edge;
        }

        private sealed class CoverageEdge
        {
            internal int A,B,Count;
        }
        private static long CoverageEdgeKey(int a,int b) { return ((long)Math.Min(a,b)<<32)|(uint)Math.Max(a,b); }
        private static int CoverageRoot(int[] parents,int value)
        {
            int root=value;while(parents[root]!=root)root=parents[root];
            while(parents[value]!=value){int next=parents[value];parents[value]=root;value=next;}return root;
        }

        private bool TryBuildFlexibleChart(TexturePaintWrapTopology graph,HashSet<int> eligible,MappedFace seed,
            Vector3 center,float radius,out Dictionary<int,MappedFace> result,out Vector2 diskCenter,out Vector2 diskRotation)
        {
            result=null;diskCenter=Vector2.zero;diskRotation=new Vector2(1,0);
            var candidates=new HashSet<int>();float cutoff=2*radius*radius;
            foreach(int face in eligible)if(MinimumArrivalSquared(face)<=cutoff)candidates.Add(face);
            candidates.Add(seed.Face);
            var connected=new HashSet<int>();var pending=new Stack<int>();pending.Push(seed.Face);connected.Add(seed.Face);
            while(pending.Count>0)
            {
                int face=pending.Pop();for(int e=0;e<3;e++)
                {int next=graph.Next(face,e);if(next>=0&&candidates.Contains(next)&&connected.Add(next))pending.Push(next);}
            }
            var order=new List<int>(connected);order.Sort();int faceCount=order.Count;
            if(faceCount<1)return false;
            var faceIndex=new Dictionary<int,int>();for(int i=0;i<faceCount;i++)faceIndex[order[i]]=i;
            var parents=new int[faceCount*3];for(int i=0;i<parents.Length;i++)parents[i]=i;
            // Re-form corner fans after pruning. A point-only touch is not an
            // edge connection and must not join two chart sectors.
            for(int i=0;i<faceCount;i++)for(int e=0;e<3;e++)
            {
                int next=graph.Next(order[i],e),j;if(next<0||!faceIndex.TryGetValue(next,out j))continue;
                for(int k=0;k<2;k++)for(int d=0;d<3;d++)
                {
                    int c=(e+k)%3;if(CornerId(order[i],c)!=CornerId(next,d))continue;
                    int a=CoverageRoot(parents,i*3+c),b=CoverageRoot(parents,j*3+d);
                    if(a!=b)parents[Math.Max(a,b)]=Math.Min(a,b);
                }
            }
            var vertexIndex=new Dictionary<int,int>();var positions=new List<Vector3>();var triangles=new int[faceCount*3];
            for(int i=0;i<triangles.Length;i++)
            {
                int root=CoverageRoot(parents,i),id;
                if(!vertexIndex.TryGetValue(root,out id))
                { id=positions.Count;vertexIndex[root]=id;positions.Add(source.Positions[source.Triangles[order[i/3]*3+i%3]]); }
                triangles[i]=id;
            }
            int realVertices=positions.Count;
            var edges=new Dictionary<long,CoverageEdge>();var neighbours=new List<HashSet<int>>();
            for(int i=0;i<realVertices;i++)neighbours.Add(new HashSet<int>());
            for(int i=0;i<faceCount;i++)for(int e=0;e<3;e++)
            {
                int a=triangles[i*3+e],b=triangles[i*3+(e+1)%3];if(a==b)return false;
                long key=CoverageEdgeKey(a,b);CoverageEdge edge;
                if(!edges.TryGetValue(key,out edge)){edge=new CoverageEdge{A=a,B=b};edges.Add(key,edge);}
                else if(edge.A==a&&edge.B==b)return false; // inconsistent face orientation
                if(++edge.Count>2)return false;
                neighbours[a].Add(b);neighbours[b].Add(a);
            }
            var boundary=new Dictionary<int,List<int>>();
            foreach(CoverageEdge edge in edges.Values)if(edge.Count==1)
            {
                List<int> list;if(!boundary.TryGetValue(edge.A,out list))boundary[edge.A]=list=new List<int>();list.Add(edge.B);
                if(!boundary.TryGetValue(edge.B,out list))boundary[edge.B]=list=new List<int>();list.Add(edge.A);
            }
            if(boundary.Count<3)return false;foreach(List<int> adjacent in boundary.Values)if(adjacent.Count!=2)return false;
            var unseen=new HashSet<int>(boundary.Keys);var loops=new List<List<int>>();var loopLengths=new List<double>();
            while(unseen.Count>0)
            {
                int start=int.MaxValue;foreach(int v in unseen)start=Math.Min(start,v);int at=start,previous=-1;var loop=new List<int>();double length=0;
                do
                {
                    if(!unseen.Remove(at))return false;loop.Add(at);List<int> adjacent=boundary[at];
                    int next=adjacent[0]!=previous?adjacent[0]:adjacent[1];length+=(positions[next]-positions[at]).magnitude;
                    previous=at;at=next;
                }while(at!=start);
                if(loop.Count<3||length<1e-12)return false;loops.Add(loop);loopLengths.Add(length);
            }
            if(realVertices-edges.Count+faceCount!=2-loops.Count)return false;
            int outer=0;for(int i=1;i<loops.Count;i++)if(loopLengths[i]>loopLengths[outer])outer=i;
            var capTriangles=new List<int>();
            for(int i=0;i<loops.Count;i++)if(i!=outer)
            {
                List<int> loop=loops[i];int cap=neighbours.Count;neighbours.Add(new HashSet<int>());
                foreach(int v in loop){neighbours[v].Add(cap);neighbours[cap].Add(v);}
                for(int j=0;j<loop.Count;j++)
                {
                    CoverageEdge edge=edges[CoverageEdgeKey(loop[j],loop[(j+1)%loop.Count])];
                    capTriangles.Add(edge.B);capTriangles.Add(edge.A);capTriangles.Add(cap);
                }
            }
            int count=neighbours.Count;var fixedVertices=new bool[count];var x=new double[count];var y=new double[count];
            List<int> rim=loops[outer];double travelled=0;
            for(int i=0;i<rim.Count;i++)
            {
                int v=rim[i];double angle=travelled/loopLengths[outer]*Math.PI*2;
                fixedVertices[v]=true;x[v]=Math.Cos(angle);y[v]=Math.Sin(angle);
                travelled+=(positions[rim[(i+1)%rim.Count]]-positions[v]).magnitude;
            }
            if(!SolveCoverageHarmonic(neighbours,fixedVertices,x)||!SolveCoverageHarmonic(neighbours,fixedVertices,y))return false;
            int seedAt=faceIndex[seed.Face]*3;int ia=triangles[seedAt],ib=triangles[seedAt+1],ic=triangles[seedAt+2];
            double signed=(x[ib]-x[ia])*(y[ic]-y[ia])-(y[ib]-y[ia])*(x[ic]-x[ia]);
            double desired=Cross(seed.B-seed.A,seed.C-seed.A)<0?-1:1;
            if(signed*desired<0)for(int i=0;i<count;i++)y[i]=-y[i];
            // Positive real AND virtual triangles plus the convex outer rim
            // prevent image reversals and repeated artwork. Virtual caps only
            // help solve the coordinates; they never become receiving faces.
            for(int i=0;i<triangles.Length;i+=3)if(!CoverageTriangleValid(triangles[i],triangles[i+1],triangles[i+2],x,y,desired))return false;
            for(int i=0;i<capTriangles.Count;i+=3)if(!CoverageTriangleValid(capTriangles[i],capTriangles[i+1],capTriangles[i+2],x,y,desired))return false;
            for(int i=0;i<count;i++)if(double.IsNaN(x[i])||double.IsInfinity(x[i])||double.IsNaN(y[i])||double.IsInfinity(y[i])||x[i]*x[i]+y[i]*y[i]>1.00001)return false;
            Vector2 ab=seed.B-seed.A,ac=seed.C-seed.A;double determinant=Cross(ab,ac);if(Math.Abs(determinant)<1e-25)return false;
            double seedV=Cross(-seed.A,ac)/determinant,seedW=Cross(ab,-seed.A)/determinant,seedU=1-seedV-seedW;
            diskCenter=new Vector2((float)(x[ia]*seedU+x[ib]*seedV+x[ic]*seedW),(float)(y[ia]*seedU+y[ib]*seedV+y[ic]*seedW));
            if(diskCenter.sqrMagnitude>=.9999f)return false;
            // Align the seed's positive brush-X direction, then analytically
            // move the hit to disk centre with a conformal disk automorphism.
            double dx=(ac.y*(x[ib]-x[ia])-ab.y*(x[ic]-x[ia]))/determinant;
            double dy=(ac.y*(y[ib]-y[ia])-ab.y*(y[ic]-y[ia]))/determinant;
            double norm=Math.Sqrt(dx*dx+dy*dy);if(norm<1e-20)return false;
            diskRotation=new Vector2((float)(dx/norm),(float)(-dy/norm));
            result=new Dictionary<int,MappedFace>(faceCount);
            var floatPoints=new Vector2[realVertices];
            for(int i=0;i<realVertices;i++)floatPoints[i]=new Vector2((float)x[i]*radius,(float)y[i]*radius);
            for(int i=0;i<faceCount;i++)
            {
                Vector2 a=floatPoints[triangles[i*3]],b=floatPoints[triangles[i*3+1]],c=floatPoints[triangles[i*3+2]];
                if(Cross(b-a,c-a)*desired<=1e-16*radius*radius)return false;
                result.Add(order[i],new MappedFace{Face=order[i],A=a,B=b,C=c});
            }
            if (fitCapture != null)
                CaptureStampDomain(graph, order, faceIndex, triangles, floatPoints, seed, radius);
            return true;
        }

        private static bool CoverageTriangleValid(int a,int b,int c,double[] x,double[] y,double sign)
        { return ((x[b]-x[a])*(y[c]-y[a])-(y[b]-y[a])*(x[c]-x[a]))*sign>1e-13; }

        // Jacobi-preconditioned conjugate gradients on a symmetric positive
        // graph Laplacian. Work is bounded; a failure retains the safe layout
        // for a new stroke or skips this impression in an adaptive stroke.
        private static bool SolveCoverageHarmonic(List<HashSet<int>> graph,bool[] fixedVertices,double[] result)
        {
            int count=graph.Count;var index=new int[count];var free=new List<int>();
            for(int i=0;i<count;i++){index[i]=-1;if(!fixedVertices[i]){index[i]=free.Count;free.Add(i);}}
            int n=free.Count;if(n==0)return true;
            var adjacent=new int[n][];var diagonal=new double[n];var rhs=new double[n];
            for(int i=0;i<n;i++)
            {
                int v=free[i];diagonal[i]=graph[v].Count;var list=new List<int>();
                foreach(int other in graph[v])if(fixedVertices[other])rhs[i]+=result[other];else list.Add(index[other]);
                adjacent[i]=list.ToArray();if(diagonal[i]<=0)return false;
            }
            var solution=new double[n];var residual=(double[])rhs.Clone();var direction=new double[n];var action=new double[n];double rz=0,norm=0;
            for(int i=0;i<n;i++){direction[i]=residual[i]/diagonal[i];rz+=residual[i]*direction[i];norm+=rhs[i]*rhs[i];}
            double tolerance=Math.Max(1e-22,norm*1e-16);bool converged=norm<=tolerance;
            int limit=Math.Min(700,Math.Max(64,n));
            for(int iteration=0;iteration<limit&&!converged;iteration++)
            {
                double product=0;
                for(int i=0;i<n;i++){double value=diagonal[i]*direction[i];foreach(int j in adjacent[i])value-=direction[j];action[i]=value;product+=direction[i]*value;}
                if(product<=0||double.IsNaN(product))return false;
                double alpha=rz/product,next=0,error=0;
                for(int i=0;i<n;i++){solution[i]+=alpha*direction[i];residual[i]-=alpha*action[i];next+=residual[i]*residual[i]/diagonal[i];error+=residual[i]*residual[i];}
                converged=error<=tolerance;if(converged)break;
                double beta=next/rz;for(int i=0;i<n;i++)direction[i]=residual[i]/diagonal[i]+beta*direction[i];rz=next;
            }
            if(!converged)return false;for(int i=0;i<n;i++)result[free[i]]=solution[i];return true;
        }
    }
}
