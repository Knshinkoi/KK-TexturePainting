using System;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintWrapPatch
    {
        // A whole jacket can be connected above a vent even when a small
        // impression below it touches only one panel. Keep that broad chart
        // for the whole drag, but cross edges only inside the current stamp.
        private TexturePaintWrapTopology stampGraph;
        private int stampSeed, stampCount;
        private int[] stampQueue;
        private byte[] stampExits;
        private const byte StampReached = 8, StampBlocked = 16;
        private Vector2 stampSize;
        private float stampAngle;
        private bool stampRound;

        private void PrepareStampWalk(TexturePaintWrapTopology graph,int seed,float[] side,
            Vector3 view,Vector3 forward,float depth)
        {
            stampGraph=graph;
            stampSeed=seed;
            stampQueue=new int[Count];
            stampExits=new byte[side.Length];
            var first=mapped[seed];
            float orientation=Cross(first.B-first.A,first.C-first.A);
            foreach (int face in faces)
            {
                var t=mapped[face];
                float area=Cross(t.B-t.A,t.C-t.A);
                // A grazing face can legitimately turn over at the silhouette.
                // Reject only a fold that also expands beyond the area of the
                // cloth, allowing for perspective on panels nearer the camera.
                if (area*orientation<0)
                {
                    Vector3 a=DrawingVertex(face,0),b=DrawingVertex(face,1),c=DrawingVertex(face,2);
                    float scale=1;
                    if (depth>0)
                    {
                        float z=Math.Min(Vector3.Dot(a-view,forward),
                            Math.Min(Vector3.Dot(b-view,forward),Vector3.Dot(c-view,forward)));
                        scale=depth/Mathf.Clamp(z,.00001f,depth);
                    }
                    float limit=Vector3.Cross(b-a,c-a).magnitude*scale*scale;
                    if (Math.Abs(area)>limit*1.001f)
                    {
                        stampExits[face]=StampBlocked;
                        continue;
                    }
                }
                for (int e=0;e<3;e++)
                {
                    int n=graph.Next(face,e);
                    if (n>=0 && CanContinueDrawing(side[face],side[n]) && mapped.ContainsKey(n))
                        stampExits[face]|=(byte)(1<<e);
                }
            }
        }

        // Match DrawingCoverage in paint_compute.hlsl. Image stamps use the
        // rotated bounds of the artwork, including transparent gaps between
        // motifs. A round tip instead fits the ellipse inside those bounds.
        internal void ReachStamp(Vector2 end,float units,float angle,bool round)
        {
            Vector2 size=new Vector2(Math.Max(.5f,Math.Abs(end.x))*units,Math.Max(.5f,Math.Abs(end.y))*units);
            if (stampCount>0 && stampSize.Equals(size) && stampAngle==angle && stampRound==round) return;
            stampSize=size; stampAngle=angle; stampRound=round;
            for (int i=0;i<stampCount;i++) stampExits[stampQueue[i]]&=7;
            stampExits[stampSeed]|=StampReached;
            stampQueue[0]=stampSeed;
            stampCount=1;
            float cos=Mathf.Cos(angle),sin=Mathf.Sin(angle);
            Vector2 x=new Vector2(cos,sin)/size.x, y=new Vector2(-sin,cos)/size.y;
            for (int i=0;i<stampCount;i++)
            {
                int f=stampQueue[i];
                var t=mapped[f];
                for (int e=0;e<3;e++)
                {
                    if ((stampExits[f] & (1<<e))==0) continue;
                    int n=stampGraph.Neighbours[f,e];
                    if ((stampExits[n] & (StampReached|StampBlocked))!=0) continue;
                    Vector2 a=Corner(t,e),b=Corner(t,(e+1)%3);
                    a=new Vector2(Vector2.Dot(a,x),Vector2.Dot(a,y));
                    b=new Vector2(Vector2.Dot(b,x),Vector2.Dot(b,y));
                    if (round ? SegmentDistanceSquared(a,b)>1 : !CrossesStampBox(a,b)) continue;
                    stampExits[n]|=StampReached;
                    stampQueue[stampCount++]=n;
                }
            }
        }

        // Separating axes for the segment and the unit box. A long edge
        // can cross the stamp even when both its endpoints are outside.
        private static bool CrossesStampBox(Vector2 a,Vector2 b)
        {
            if ((a.x>1 && b.x>1) || (a.x< -1 && b.x< -1) ||
                (a.y>1 && b.y>1) || (a.y< -1 && b.y< -1)) return false;
            return Math.Abs(Cross(a,b))<=Math.Abs(a.x-b.x)+Math.Abs(a.y-b.y);
        }

        internal bool StampReachedFace(int face)
        {
            return (stampExits[face] & StampReached)!=0;
        }
    }
}
