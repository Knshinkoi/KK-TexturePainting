using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintWrapPatch
    {
        // Build once per drag. Front panels follow the view, while side
        // panels extend the shape by distance travelled over the cloth.
        internal static TexturePaintWrapPatch CreateDrawing(TexturePaintSurface mesh,TexturePaintSurface.Hit hit,
            Vector3 right,Vector3 up,Vector3 forward,Vector3 view,float depth,float bend,TexturePaintWrapTopology graph,bool stretch)
        {
            if ((uint)hit.Face>=(uint)graph.Normals.Length)
                throw new TexturePaintWrapException("Start the shape on a checked surface.");
            var patch=new TexturePaintWrapPatch(mesh,bend);
            patch.Mode=TexturePaintWrapMode.Drawing;
            // Test the side of the cloth BEFORE walking the surface. Otherwise
            // the chart can go around the hem and use the lining as another
            // set of anchors, or unfold the back over the front of the design.
            float sign=Vector3.Dot(graph.Normals[hit.Face],depth>0 ? hit.Point-view : forward)>0 ? 1 : -1;
            var side=patch.DrawingSide(graph,sign,forward,view,depth);
            var region=patch.DrawingRegion(graph,hit.Face,side);
            patch.MapDrawingSides(graph,region,side,sign,hit,right,up,forward,view,depth);
            if (stretch) patch.PrepareStampWalk(graph,hit.Face,side,view,forward,depth);
            patch.OriginalFaceCount=patch.Count;
            return patch;
        }

        // Use the camera ray at the hit, including for mirrored views. The
        // seed determines the winding, so an inside-out garment also works.
        // Steep faces can unfold slightly past the silhouette.
        private float[] DrawingSide(TexturePaintWrapTopology graph,float sign,
            Vector3 forward,Vector3 view,float depth)
        {
            var side=new float[graph.Normals.Length];
            for (int face=0;face<side.Length;face++)
            {
                Vector3 ray=forward;
                if (depth>0)
                {
                    Vector3 center=(DrawingVertex(face,0)+DrawingVertex(face,1)+DrawingVertex(face,2))/3;
                    ray=(center-view).normalized;
                    if (Vector3.Dot(ray,forward)<=0) { side[face]=-1; continue; }
                }
                side[face]=sign*Vector3.Dot(graph.Normals[face],ray);
            }
            return side;
        }

        // Allow a shallow shoulder beyond the silhouette (18 degrees).
        // Once the walk crosses it, never let it turn back toward the
        // camera and start another projected patch on the lining.
        private static bool CanContinueDrawing(float from,float to)
        {
            const float tangent=-1e-5f;
            return to>=-.309017f && (from>=tangent || to<tangent);
        }

        private HashSet<int> DrawingRegion(TexturePaintWrapTopology graph,int seed,float[] side)
        {
            var region=new HashSet<int>();
            if (float.IsPositiveInfinity(MaximumBend))
            {
                var open=new Queue<int>();
                open.Enqueue(seed); region.Add(seed);
                while (open.Count!=0)
                {
                    int f=open.Dequeue();
                    for (int e=0;e<3;e++)
                    {
                        int n=graph.Next(f,e);
                        if (n>=0 && CanContinueDrawing(side[f],side[n]) && region.Add(n)) open.Enqueue(n);
                    }
                }
                return region;
            }
            var queue=new BendQueue();
            var cost=new Dictionary<int,float>();
            queue.Push(seed,0); cost.Add(seed,0);
            while (queue.Count!=0)
            {
                var step=queue.Pop();
                if (!region.Add(step.Face)) continue;
                for (int e=0;e<3;e++)
                {
                    int n=graph.Next(step.Face,e);
                    if (n<0 || !CanContinueDrawing(side[step.Face],side[n]) || region.Contains(n)) continue;
                    float next=step.Cost+graph.EdgeBends[step.Face,e],old;
                    if (next>MaximumBend || (cost.TryGetValue(n,out old) && next>=old)) continue;
                    queue.Push(n,next); cost[n]=next;
                }
            }
            return region;
        }

        private Vector3 DrawingVertex(int f,int c) { return source.Positions[source.Triangles[3*f+c%3]]; }

        // Integrate the foreshortening lost as the cloth turns sideways.
        // Each welded vertex has ONE coordinate, including across UV seams.
        private struct SideEdge
        {
            internal int From, To;
            internal Vector2 Delta;
            internal float Weight;
        }

        private void MapDrawingSides(TexturePaintWrapTopology graph,HashSet<int> region,float[] side,float sign,
            TexturePaintSurface.Hit hit,Vector3 right,Vector3 up,Vector3 forward,Vector3 view,float depth)
        {
            var indices=source.Triangles;
            var positions=source.Positions;
            var ids=graph.VertexIds;
            int count=positions.Length;
            var fixedUv=new bool[count];
            var points=new Vector2[count];
            var distances=new float[count];
            var offset=Project(hit.Point-view,right,up);
            for (int i=0;i<count;i++)
            {
                if (ids[i]!=i) continue;
                var p=positions[i];
                float z=Vector3.Dot(p-view,forward);
                distances[i]=z;
                points[i]=depth>0 ? Project(p-view,right,up)*(depth/Mathf.Max(.00001f,z))-offset
                                   : Project(p-hit.Point,right,up);
            }
            var slopes=new List<int>();
            foreach (int face in region)
            {
                int at=face*3;
                if (face==hit.Face || side[face]>=.55f)
                {
                    for (int c=0;c<3;c++) fixedUv[ids[indices[at+c]]]=true;
                }
                else slopes.Add(face);
            }

            // A rotation of the tangent plane onto the view plane adds
            // normal.xy * dz / (1 + facing) to the projected edge. Integrate
            // from the front towards the silhouette, favouring edges that
            // travel in depth over edges running along the contour.
            var edges=new List<SideEdge>(slopes.Count*3);
            foreach (int f in slopes)
            {
                var normal=-sign*graph.Normals[f];
                var slope=Project(normal,right,up)/(1+side[f]);
                for (int c=0;c<3;c++)
                {
                    int a=ids[indices[f*3+c]],b=ids[indices[f*3+(c+1)%3]];
                    if (distances[b]<distances[a]) { int swap=a; a=b; b=swap; }
                    if (fixedUv[b] || a==b) continue;
                    float dz=distances[b]-distances[a];
                    float length=(positions[b]-positions[a]).magnitude;
                    if (length<1e-8f || dz<=length*.001f) continue;
                    float w=dz/length;
                    edges.Add(new SideEdge { From=a,To=b,Delta=slope*dz,Weight=w*w });
                }
            }
            if (edges.Count!=0)
            {
                edges.Sort(delegate(SideEdge a,SideEdge b){ return distances[a.To].CompareTo(distances[b.To]); });
                var delta=new Vector2[count];
                var weight=new float[count];
                foreach (var edge in edges)
                {
                    int a=edge.From,b=edge.To;
                    var value=weight[a]>0 ? delta[a]/weight[a] : Vector2.zero;
                    delta[b]+=(value+edge.Delta)*edge.Weight;
                    weight[b]+=edge.Weight;
                }
                for (int i=0;i<count;i++)
                {
                    if (weight[i]<=0) continue;
                    // Unfold away from the hit. A different branch (e.g. a
                    // raised sleeve viewed end-on) can accumulate a large
                    // correction from the cuff back towards the torso. It
                    // must not pull a distant panel into the drawing. Check
                    // each axis separately for wide or tall shapes.
                    Vector2 extra=delta[i]/weight[i];
                    if (points[i].x*extra.x>=0) points[i].x+=extra.x;
                    if (points[i].y*extra.y>=0) points[i].y+=extra.y;
                }
            }

            foreach (int face in region)
            {
                int at=3*face;
                Add(new MappedFace { Face=face,A=points[ids[indices[at]]],B=points[ids[indices[at+1]]],
                    C=points[ids[indices[at+2]]] });
            }
        }
    }
}
