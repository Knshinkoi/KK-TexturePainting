using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class BucketBounds
        {
            internal int Left=int.MaxValue, Top=int.MaxValue, Right=-1, Bottom=-1;
            internal void Include(int x,int y,int end)
            {
                Left=Math.Min(Left,x); Right=Math.Max(Right,end);
                Top=Math.Min(Top,y); Bottom=Math.Max(Bottom,y);
            }
        }

        private struct BucketPoint
        {
            internal BucketPart Part;
            internal int Pixel, Last;
        }

        // Separate reachability per checked surface, even when two surfaces
        // write to the same texture. Only complete paired edges connect them.
        private sealed class BucketPart
        {
            internal TexturePaintSurface Mesh;
            internal TexturePaintDocument Doc;
            internal int W,H,First;
            internal byte[] Output;
            internal BucketBounds Bounds;
            internal uint[] Allowed, Seam;
            internal byte[] Selection, Pixels;
            internal Queue<int> Border;
            internal Dictionary<int,List<BucketPoint>> Links = new Dictionary<int,List<BucketPoint>>();
            internal int Pixel(Vector2 uv)
            {
                int x=Mathf.FloorToInt(uv.x*W), y=Mathf.FloorToInt(uv.y*H);
                if (Mesh.Repeat) return ((y%H+H)%H)*W+(x%W+W)%W;
                return Mathf.Clamp(y,0,H-1)*W+Mathf.Clamp(x,0,W-1);
            }
            internal bool Contains(int pixel)
            {
                return (Allowed[pixel>>5] & (1u<<(pixel&31)))!=0;
            }
            internal void Link(int pixel, BucketPart other, int dest)
            {
                if (Seam==null) Seam=new uint[Allowed.Length];
                Seam[pixel>>5]|=1u<<(pixel&31);
                List<BucketPoint> list;
                if (!Links.TryGetValue(pixel,out list)) Links.Add(pixel,list=new List<BucketPoint>());
                list.Add(new BucketPoint { Part=other, Pixel=dest });
            }
            private bool Take(int p,byte[] color,int tolerance,int channels)
            {
                int word=p>>5;
                uint bit=1u<<(p&31);
                if ((Allowed[word]&bit)==0 || (Selection!=null && Selection[p]==0)) return false;
                var rgba=Pixels;
                int i=p*4;
                if (((channels&1)!=0 && Math.Abs(rgba[i]-color[0])>tolerance) ||
                    ((channels&2)!=0 && Math.Abs(rgba[i+1]-color[1])>tolerance) ||
                    ((channels&4)!=0 && Math.Abs(rgba[i+2]-color[2])>tolerance) ||
                    ((channels&8)!=0 && Math.Abs(rgba[i+3]-color[3])>tolerance))
                {
                    if (Border!=null) Border.Enqueue(p);
                    return false;
                }
                Allowed[word]&=~bit;
                Output[p]=255;
                return true;
            }

            // Enqueue one horizontal run at a time. Only seam texels need
            // a dictionary lookup, even on a fully wrapped garment.
            internal int Visit(Queue<BucketPoint> queue,int p,byte[] color,int tolerance,int channels)
            {
                if (!Take(p,color,tolerance,channels)) return p;
                int row=p-p%W,left=p,right=p;
                while (left>row && Take(left-1,color,tolerance,channels)) --left;
                while (right+1<row+W && Take(right+1,color,tolerance,channels)) ++right;
                Bounds.Include(left-row,row/W,right-row);
                queue.Enqueue(new BucketPoint { Part=this,Pixel=left,Last=right });
                return right;
            }
            internal void Scan(Queue<BucketPoint> queue,int start,int last,byte[] color,int tolerance,int channels)
            {
                for (int p=start;p<=last;p++)
                    if (Contains(p)) p=Visit(queue,p,color,tolerance,channels);
            }

            // The first ring was recorded where the color test stopped.
            // Expand only after every seed has finished so padding cannot
            // flood across a line, selection boundary or cutout.
            internal IEnumerable<int> Pad(int padding)
            {
                int work=0;
                for (int depth=1;depth<=padding && Border.Count!=0;depth++)
                {
                    int count=Border.Count;
                    while (count-->0)
                    {
                        if (++work>=32768) { work=0; yield return 1; }
                        int p=Border.Dequeue();
                        if (!Contains(p) || (Selection!=null && Selection[p]==0)) continue;
                        Allowed[p>>5]&=~(1u<<(p&31));
                        Output[p]=255;
                        int x=p%W;
                        Bounds.Include(x,p/W,x);
                        if (depth==padding) continue;
                        if (x>0 && Contains(p-1)) Border.Enqueue(p-1);
                        if (x+1<W && Contains(p+1)) Border.Enqueue(p+1);
                        if (p>=W && Contains(p-W)) Border.Enqueue(p-W);
                        if (p+W<Output.Length && Contains(p+W)) Border.Enqueue(p+W);
                    }
                }
            }
            internal Vector2 Corner(int at,int edge)
            {
                return Mesh.Transform(Mesh.UV[Mesh.Triangles[at+edge%3]]);
            }
            internal int EdgePixel(Vector2 p,Vector2 inside)
            {
                Vector2 step = Vector2.Scale(inside-p,new Vector2(W,H)).normalized;
                step.x/=W; step.y/=H;
                for (int i=0;i<4;i++)
                {
                    int pix=Pixel(p+step*(.25f+i*.5f));
                    if (Contains(pix)) return pix;
                }
                return -1;
            }
            internal void Join(int face,int edge,BucketPart b,int other,int side)
            {
                int i=3*(face-First),j=3*(other-b.First);
                Vector2 a0=Corner(i,edge), a1=Corner(i,edge+1);
                Vector2 b0=b.Corner(j,side), b1=b.Corner(j,side+1);
                Vector3 v=Mesh.Positions[Mesh.Triangles[i+edge]];
                if ((v-b.Mesh.Positions[b.Mesh.Triangles[j+side]]).sqrMagnitude >
                    (v-b.Mesh.Positions[b.Mesh.Triangles[j+(side+1)%3]]).sqrMagnitude)
                { var t=b0; b0=b1; b1=t; }
                if (b==this && a0==b0 && a1==b1) return;
                Vector2 ac=Corner(i,edge+2), bc=b.Corner(j,side+2);
                int count=Mathf.Max(1,Mathf.CeilToInt(Mathf.Max(Vector2.Scale(a1-a0,new Vector2(W,H)).magnitude,
                    Vector2.Scale(b1-b0,new Vector2(b.W,b.H)).magnitude)));
                for (int n=0;n<count;n++)
                {
                    float t=(n+.5f)/count;
                    int source=EdgePixel(Vector2.Lerp(a0,a1,t),ac), dest=b.EdgePixel(Vector2.Lerp(b0,b1,t),bc);
                    if (source<0 || dest<0) continue;
                    Link(source,b,dest); b.Link(dest,this,source);
                }
            }

            private static bool Clip(double value,double slope,ref double left,ref double right)
            {
                if (slope>0) left=Math.Max(left,(-.00001-value)/slope);
                else if (slope<0) right=Math.Min(right,(-.00001-value)/slope);
                else if (value<-.00001) return false;
                return left<=right;
            }
            private void AllowRun(int p,int last)
            {
                int i=p>>5,j=last>>5;
                uint low=uint.MaxValue<<(p&31),high=uint.MaxValue>>(31-(last&31));
                if (i==j) { Allowed[i]|=low&high; return; }
                Allowed[i++]|=low;
                while (i<j) Allowed[i++]=uint.MaxValue;
                Allowed[j]|=high;
            }
            internal IEnumerable<int> Raster(BucketPart source)
            {
                // Clip each scanline against all three barycentric half-planes.
                // Solid interiors need only a few word writes per row.
                var faces=Mesh.PrepareGpuFill(W,H);
                int work=0;
                var cutout=Mesh.Surface.Cutout;
                var limit=Doc.PaintPixelMask;
                foreach (var tri in faces)
                {
                    if (source!=null)
                    {
                        // Skip linked faces outside the painted part of the source.
                        // A face straddling a repeat seam can sample both borders.
                        var bounds=source.Bounds;
                        float x0=Math.Min(tri.A.x,Math.Min(tri.B.x,tri.C.x));
                        float x1=Math.Max(tri.A.x,Math.Max(tri.B.x,tri.C.x));
                        float y0=Math.Min(tri.A.y,Math.Min(tri.B.y,tri.C.y));
                        float y1=Math.Max(tri.A.y,Math.Max(tri.B.y,tri.C.y));
                        if (x0>=0 && x1<1 && (x1*source.W<bounds.Left-1 || x0*source.W>bounds.Right+2)) continue;
                        if (y0>=0 && y1<1 && (y1*source.H<bounds.Top-1 || y0*source.H>bounds.Bottom+2)) continue;
                    }
                    int at=((int)tri.Pad0-1)*3;
                    double ux=tri.Ub.x-tri.Ua.x,uy=tri.Ub.y-tri.Ua.y;
                    double vx=tri.Uc.x-tri.Ua.x,vy=tri.Uc.y-tri.Ua.y;
                    double det=ux*vy-uy*vx;
                    if (Math.Abs(det)<1e-12) continue;
                    double da=vy/(W*det),db=-uy/(W*det);
                    double u=(tri.X0+.5)/W-tri.Ua.x;
                    for (int y=tri.Y0;y<=tri.Y1;y++)
                    {
                        if ((work+=16)>=32768) { work=0; yield return 1; }
                        double v=(y+.5)/H-tri.Ua.y;
                        double a=(u*vy-v*vx)/det,b=(v*ux-u*uy)/det;
                        double left=0,right=tri.X1-tri.X0;
                        if (!Clip(a,da,ref left,ref right) || !Clip(b,db,ref left,ref right) ||
                            !Clip(1-a-b,-da-db,ref left,ref right)) continue;
                        int first=(int)Math.Ceiling(left),last=(int)Math.Floor(right);
                        if (first>last) continue;
                        int row=((y%H+H)%H)*W, start=((tri.X0+first)%W+W)%W;
                        if (source==null && cutout==null)
                        {
                            int end=start+last-first;
                            AllowRun(row+start,row+Math.Min(W-1,end));
                            if (end>=W) AllowRun(row,row+end-W);
                            continue;
                        }
                        work+=last-first+1;
                        int pixel=row+start;
                        for (int dx=first;dx<=last;dx++,pixel++)
                        {
                            if (pixel==row+W) pixel=row;
                            float wa=(float)(a+dx*da),wb=(float)(b+dx*db);
                            if (cutout!=null && !cutout.IsVisible(Mesh.Triangles[at],Mesh.Triangles[at+1],Mesh.Triangles[at+2],wa,wb)) continue;
                            if (source==null) Allowed[pixel>>5]|=1u<<(pixel&31);
                            else
                            {
                                float x=tri.A.x+(tri.B.x-tri.A.x)*wa+(tri.C.x-tri.A.x)*wb;
                                float sy=tri.A.y+(tri.B.y-tri.A.y)*wa+(tri.C.y-tri.A.y)*wb;
                                if (source.Output[source.Pixel(new Vector2(x,sy))]!=0 && (limit==null || limit[pixel]!=0))
                                {
                                    Output[pixel]=255;
                                    Bounds.Include(pixel-row,row/W,pixel-row);
                                }
                            }
                        }
                    }
                }
            }
        }

        private IEnumerable<int> PrepareBucket(DrawingSession state)
        {
            int padding=bucketPadding;
            var masks=new Dictionary<TexturePaintDocument,byte[]>();
            state.FillBounds=new Dictionary<TexturePaintDocument,BucketBounds>();
            foreach (var item in state.Targets) state.FillBounds.Add(item.Document,new BucketBounds());
            foreach (var item in state.Targets) item.Document.RecomposeDirty();
            foreach (var item in state.Targets) masks.Add(item.Document,new byte[item.Document.Width*item.Document.Height]);
            var parts=new Dictionary<TexturePaintSurface,BucketPart>();
            var joined=state.Group && state.Wrap ? multiGpuBook.WrapGeometry : null;
            Action<TexturePaintSurface,TexturePaintDocument> add=delegate(TexturePaintSurface mesh,TexturePaintDocument doc)
            {
                if (parts.ContainsKey(mesh)) return;
                var mask=masks[doc];
                parts.Add(mesh,new BucketPart { Mesh=mesh, Doc=doc, W=doc.Width,H=doc.Height,Output=mask, Bounds=state.FillBounds[doc], Pixels=doc.Composite,
                    Selection=doc.PaintPixelMask, Border=padding==0 ? null : new Queue<int>(),
                    First=joined==null ? 0 : joined.FirstFace(mesh), Allowed=new uint[(mask.Length+31)/32] });
            };
            if (!state.Group) add(state.Main,document);
            else foreach (var targetPart in multiViewTargets)
                if (targetPart.Visible && targetPart.Document!=null && targetPart.Surface!=null &&
                    targetPart.Surface.Surface!=null && masks.ContainsKey(targetPart.Document)) add(targetPart.Surface,targetPart.Document);
            foreach (var part in parts.Values)
            {
                if (state.Canvas && part.Mesh==canvasPage)
                    for (int i=0;i<part.Allowed.Length;i++) part.Allowed[i]=uint.MaxValue;
                else foreach (int wait in part.Raster(null)) yield return wait;
            }
            if (state.Wrap)
            {
                var graph=joined==null ? state.Main.GetWrapTopology() : joined.Topology;
                var owners=new BucketPart[graph.Normals.Length];
                foreach (var part in parts.Values)
                    for (int i=0;i<part.Mesh.Triangles.Length/3;i++) owners[part.First+i]=part;
                for (int i=0;i<owners.Length;i++)
                {
                    if (owners[i]==null) continue;
                    for (int e=0;e<3;e++)
                    {
                        int next=graph.Next(i,e);
                        if (next>i && owners[next]!=null && graph.EdgeBends[i,e]<=EffectiveWrapMaximumBend)
                            owners[i].Join(i,e,owners[next],next,graph.MatchingEdges[i,e]);
                    }
                    if ((i&511)==511) yield return 1;
                }
            }
            var queue=new Queue<BucketPoint>();
            int tolerance=Mathf.RoundToInt(bucketTolerance*255), channels=SelectionChannelBits;
            foreach (var sample in state.Samples)
            {
                BucketPart initial;
                if (!parts.TryGetValue(sample.OwnerSurface,out initial)) continue;
                var uv=state.Canvas ? new Vector2(sample.Hit.Point.x*state.Image.height/state.Image.width,sample.Hit.Point.y)
                                    : initial.Mesh.Transform(sample.Hit.UV);
                int seed=initial.Pixel(uv);
                var color=new byte[4];
                Buffer.BlockCopy(initial.Doc.Composite,seed*4,color,0,4);
                initial.Visit(queue,seed,color,tolerance,channels);
                int work=0;
                while (queue.Count>0)
                {
                    var point=queue.Dequeue();
                    var part=point.Part;
                    int lo=point.Pixel,hi=point.Last,w=part.W;
                    if (lo>=w) part.Scan(queue,lo-w,hi-w,color,tolerance,channels);
                    if (hi+w<part.Output.Length) part.Scan(queue,lo+w,hi+w,color,tolerance,channels);
                    if (part.Seam!=null)
                        for (int p=lo;p<=hi;p++)
                            if ((part.Seam[p>>5]&(1u<<(p&31)))!=0)
                                foreach (var n in part.Links[p]) n.Part.Visit(queue,n.Pixel,color,tolerance,channels);
                    work+=hi-lo+1;
                    if (work>=32768) { work=0; yield return 1; }
                }
            }
            if (padding>0)
                foreach (var part in parts.Values)
                    foreach (int wait in part.Pad(padding)) yield return wait;
            if (state.Linked)
            {
                var doc=gpuLinked.Document;
                var other=new BucketPart { Doc=doc,W=doc.Width,H=doc.Height,Output=masks[doc],
                    Bounds=state.FillBounds[doc], Mesh=linkedCanvasLayout.Get(surface,companionSurface,1) };
                if (other.Mesh!=null && surface.Restrict)
                {
                    other.Mesh.Restrict=true;
                    other.Mesh.SelectedFaces.UnionWith(surface.SelectedFaces);
                }
                if (other.Mesh!=null) foreach (int wait in other.Raster(parts[state.Main])) yield return wait;
            }
            foreach (var item in state.Targets)
            {
                var mask=masks[item.Document];
                int result;
                while ((result=TexturePaintGpuNative.SetPixelSelection(item.Id,mask))==-2) yield return 0;
                item.ReadySequence=TexturePaintGpuNative.Check(item.Id,result);
                item.Ready=false;
                item.PixelSelection=mask;
            }
            GL.IssuePluginEvent(gpuRenderCallback,1);
        }

        private IEnumerable<int> DrawBucket(DrawingSession state)
        {
            foreach (int wait in PrepareDrawing(state)) yield return wait;
            foreach (var item in state.Targets)
            {
                var faces=TexturePaintSurface.CanvasPage(1).PrepareGpuFill(item.Document.Width,item.Document.Height);
                var bounds=state.FillBounds[item.Document];
                if (bounds.Right>=0)
                    for (int i=0;i<faces.Length;i++)
                    {
                        faces[i].X0=bounds.Left; faces[i].X1=bounds.Right;
                        faces[i].Y0=bounds.Top; faces[i].Y1=bounds.Bottom;
                    }
                var p=GpuBrushParameters(item,faces.Length,state.Samples[0],state.Group ? WorldBrushColor : paintColor,
                    DrawingChannels(state,item),1,opacity,0,false,false,null,false,false,false,16u,null,Vector3.zero);
                p.Mode=3;
                p.Flags=16u|(p.Flags&TexturePaintGpuNative.LockTransparencyFlag) |
                    (StrokeErases ? TexturePaintGpuNative.BucketEraseFlag : 0u);
                p.Reserved=0;
                int result;
                while ((result=TexturePaintGpuNative.Dab(item.Id,faces,faces.Length,ref p))==-2) yield return 0;
                TexturePaintGpuNative.Check(item.Id,result);
                gpuSubmitted=true;
            }
        }
    }
}


