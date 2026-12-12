using System;
using System.Collections.Generic;
using BodyNormalBaker;

namespace ClothingFitPreview
{
    // Geometry and maps are independent snapshots. Each worker owns a strip of
    // output rows, so overlapping triangles never race over a texel.
    internal sealed partial class BodyNormalProjection
    {
        internal sealed class Source
        {
            internal MeshData Mesh;
            internal NormalMapInput Map;
            internal BodyIndex Index;
        }

        internal MeshData Garment;
        internal Source[] Body;
        internal V2[] DestinationUv;
        internal int Width, Height;
        internal bool Repeat, Linear, Fade;
        internal float Strength, Reach, Full, End, Softness;
        internal byte[] Below, Selection;
        internal PaintCutout Cutout;
        private int[] owners;
        private short[] normalX, normalY;
        private float[] weights;
        private const float ContactTolerance = .0005f;

        internal void Compute(Func<bool> cancelled)
        {
            int count = checked(Width * Height);
            if (Below.Length != checked(4 * count) || (Selection != null && Selection.Length != count))
                throw new InvalidOperationException("The garment texture dimensions changed.");
            foreach (var source in Body) source.Index = new BodyIndex(source.Mesh, cancelled);
            bool[] skip = FindReverseFaces(cancelled);
            owners = new int[count];
            weights = new float[count];
            normalX = new short[count];
            normalY = new short[count];
            int strip = BakeParallel.Strip(Height);
            BakeParallel.For((Height + strip - 1) / strip, 1, delegate(int part) {
                int[] stack = new int[64]; // balanced median-split BVH, maximum depth < 32
                for (int face = 0; face < Garment.Triangles.Length / 3; face++)
                {
                    if ((face & 63) == 0) CheckCancel(cancelled);
                    if (skip == null || !skip[face])
                        RasterizeFace(face, part * strip, Math.Min((part+1)*strip, Height), stack, cancelled);
                }
            }, cancelled);
            if (Fade && Softness > 0) SoftenEdges(cancelled);
        }

        private void RasterizeFace(int face, int startRow, int endRow, int[] stack, Func<bool> cancelled)
        {
            int index=3*face, a=Garment.Triangles[index], b=Garment.Triangles[index+1], c=Garment.Triangles[index+2];
            V2 p=DestinationUv[a], q=DestinationUv[b], r=DestinationUv[c];
            if (Repeat)
            {
                var shift=new V2((float)Math.Floor(p.X),(float)Math.Floor(p.Y));
                p=p-shift; q=q-shift; r=r-shift;
            }
            float area=Cross(q-p,r-p);
            if (Math.Abs(area)<1e-14f) return;
            float left=Math.Min(p.X,Math.Min(q.X,r.X)), right=Math.Max(p.X,Math.Max(q.X,r.X));
            float low=Math.Min(p.Y,Math.Min(q.Y,r.Y)), high=Math.Max(p.Y,Math.Max(q.Y,r.Y));
            if (!NormalMath.Finite(left)||!NormalMath.Finite(right)||!NormalMath.Finite(low)||!NormalMath.Finite(high))
                throw new InvalidOperationException("The garment has invalid texture coordinates.");
            if (Repeat && (Math.Ceiling(right)-Math.Floor(left))*(Math.Ceiling(high)-Math.Floor(low))>4096)
                throw new InvalidOperationException("This garment repeats its normal map too many times to project safely.");
            int tx0=Repeat?(int)Math.Floor(left):0, tx1=Repeat?(int)Math.Floor(right):0;
            int ty0=Repeat?(int)Math.Floor(low):0, ty1=Repeat?(int)Math.Floor(high):0;
            for (int ty=ty0;ty<=ty1;ty++)
            {
                int y0=(int)Math.Max(startRow,Math.Min(endRow,Math.Floor((low-ty)*Height)));
                int y1=(int)Math.Max(startRow,Math.Min(endRow,Math.Ceiling((high-ty)*Height)));
                for (int tx=tx0;tx<=tx1;tx++)
                {
                    int x0=(int)Math.Max(0,Math.Min(Width,Math.Floor((left-tx)*Width)));
                    int x1=(int)Math.Max(0,Math.Min(Width,Math.Ceiling((right-tx)*Width)));
                    for (int y=y0;y<y1;y++)
                    {
                        CheckCancel(cancelled);
                        for (int x=x0;x<x1;x++)
                        {
                            int pixel=y*Width+x;
                            if (owners[pixel]<0 || (Selection!=null && Selection[pixel]==0)) continue;
                            V2 point=new V2((x+.5f)/Width+tx,(y+.5f)/Height+ty);
                            float v=Cross(point-p,r-p)/area, w=Cross(q-p,point-p)/area;
                            V3 bary=new V3(1-v-w,v,w);
                            if (Math.Min(bary.X, Math.Min(v,w)) < -1e-6f || (Cutout!=null && !Cutout.IsVisible(a,b,c,v,w))) continue;
                            float influence;
                            V3 tilt=Project(a,b,c,bary,stack,out influence);
                            short sx=(short)Math.Round(tilt.X*32767f), sy=(short)Math.Round(tilt.Y*32767f);
                            // Stacked UVs are safe if both surfaces produce the same detail.
                            // Leave conflicting texels to the existing garment map.
                            if (owners[pixel]>0)
                            {
                                if (Math.Abs(normalX[pixel]-sx)>128 || Math.Abs(normalY[pixel]-sy)>128 ||
                                    Math.Abs(weights[pixel]-influence)>.008f) owners[pixel]=-1;
                                continue;
                            }
                            owners[pixel]=face+1; normalX[pixel]=sx; normalY[pixel]=sy; weights[pixel]=influence;
                        }
                    }
                }
            }
        }

        // Use the very same nearest surface and alignment rules for choosing
        // between two sides of one sheet and for sampling the actual map.
        private Source Contact(V3 position, V3 normal, int[] stack, out RayHit best, out Frame src)
        {
            src = new Frame();
            V3 origin=position+normal*ContactTolerance;
            best=new RayHit { Distance=Reach+ContactTolerance };
            Source nearest=null;
            foreach (Source source in Body)
            {
                RayHit hit;
                if (source.Index.TriangleCount!=0 && source.Index.Raycast(origin,-normal,best.Distance,stack,out hit))
                { best=hit; nearest=source; }
            }
            if (nearest==null) return null;
            int i=best.Triangle*3;
            var triangles=nearest.Mesh.Triangles;
            src=GetFrame(nearest.Mesh,triangles[i],triangles[i+1],triangles[i+2],best.Barycentric,0);
            return V3.Dot(src.Normal,normal)<.2f ? null : nearest;
        }

        private V3 Project(int a,int b,int c,V3 bary,int[] stack,out float influence)
        {
            influence=0;
            Frame dest=GetFrame(Garment,a,b,c,bary,0);
            if (dest.Tangent.LengthSquared==0) return NormalMath.Flat;
            V3 position=Interpolate(Garment.Positions,a,b,c,bary);
            RayHit best;
            Frame src;
            Source nearest=Contact(position,dest.Normal,stack,out best,out src);
            if (nearest==null || nearest.Map==null || src.Tangent.LengthSquared==0) return NormalMath.Flat;
            var mesh=nearest.Mesh;
            int at=best.Triangle*3, sa=mesh.Triangles[at], sb=mesh.Triangles[at+1], sc=mesh.Triangles[at+2];
            var coords=nearest.Map.UvChannel==1?mesh.UV1:mesh.UV0;
            V2 uv=coords[sa]*best.Barycentric.X+coords[sb]*best.Barycentric.Y+coords[sc]*best.Barycentric.Z;
            V3 sampled=NormalMath.Sample(nearest.Map,uv);
            if (Strength!=1f) sampled=new V3(sampled.X*Strength,sampled.Y*Strength,sampled.Z).Normalized;
            float distance=Math.Max(0f,best.Distance-ContactTolerance);
            influence=Fade ? 1f-Math.Max(0f,Math.Min(1f,(distance-Full)/Math.Max(.000001f,End-Full))) : 1f;
            return NormalMath.Transfer(sampled,src.Normal,src.Tangent,src.Handedness,dest.Normal,dest.Tangent,dest.Handedness);
        }

        private void SoftenEdges(Func<bool> cancel)
        {
            float step=1f/(Softness*Math.Max(2f, Math.Min(Width,Height)/32f));
            for (int pass=0;pass<2;pass++)
            {
                int d=pass==0?1:-1;
                for (int iy=0;iy<Height;iy++)
                {
                    CheckCancel(cancel);
                    int y=d==1?iy:Height-1-iy;
                    for (int ix=0;ix<Width;ix++)
                    {
                        int x=d==1?ix:Width-1-ix, p=y*Width+x;
                        if (owners[p]<=0 || weights[p]<=0) continue;
                        if (ix>0) LimitWeight(p,p-d,step);
                        if (iy==0) continue;
                        int up=p-d*Width;
                        LimitWeight(p,up,step);
                        if (ix>0) LimitWeight(p,up-d,step*1.414214f);
                        if (ix+1<Width) LimitWeight(p,up+d,step*1.414214f);
                    }
                }
            }
        }

        private void LimitWeight(int p,int q,float step)
        {
            if (owners[q]<=0) return;
            float cap=weights[q]+step;
            if (cap>=weights[p]) return;
            if (owners[p]!=owners[q])
            {
                int a=(owners[p]-1)*3,b=(owners[q]-1)*3,shared=0;
                var tris=Garment.Triangles;
                for(int k=a;k<a+3;k++)
                    if(tris[k]==tris[b] || tris[k]==tris[b+1] || tris[k]==tris[b+2]) shared++;
                if(shared<2) return;
            }
            weights[p]=cap;
        }

        internal IEnumerable<int> WriteTiles(Dictionary<int,byte[]> tiles, Action reserveTile)
        {
            const int size=TexturePaintDocument.TileSize;
            int columns=(Width+size-1)/size;
            byte[] toLinear=new byte[256],toEncoded=new byte[256];
            for(int i=0;i<256;i++)
            {
                double v=i/255.0;
                toLinear[i]=(byte)Math.Round(255*(Linear?(v<=.04045?v/12.92:Math.Pow((v+.055)/1.055,2.4)):v));
                toEncoded[i]=(byte)Math.Round(255*(Linear?(v<=.0031308?v*12.92:1.055*Math.Pow(v,1/2.4)-.055):v));
            }
            for(int y=0;y<Height;y++)
            {
                for(int x=0;x<Width;x++)
                {
                    int p=y*Width+x, k=p*4;
                    if(owners[p]<=0 || weights[p]<=0 || (normalX[p]==0 && normalY[p]==0)) continue;
                    float dx=normalX[p]/32767f,dy=normalY[p]/32767f;
                    float f=weights[p]; f=f*f*(3-2*f);
                    var detail=new V3(dx*f,dy*f,1f-f+f*(float)Math.Sqrt(Math.Max(0f,1f-dx*dx-dy*dy))).Normalized;
                    float rx=toLinear[Below[k]]/255f*(Below[k+3]/255f);
                    var current=NormalMath.Decode(new Rgba(rx,toLinear[Below[k+1]]/255f,1f,1f),NormalEncoding.UnityRG,1,false);
                    var result=NormalMath.Blend(current,detail);
                    if (result.Z<0f) result=new V3(result.X,result.Y,0f).Normalized;
                    byte a=(byte)Math.Round((result.X*.5f+.5f)*255),g=toEncoded[(byte)Math.Round((result.Y*.5f+.5f)*255)];
                    if (Math.Abs(rx*255f-a)<.51f && g==Below[k+1]) continue;
                    int key=y/size*columns+x/size;
                    byte[] tile;
                    if(!tiles.TryGetValue(key,out tile))
                    {
                        if(reserveTile!=null) reserveTile();
                        tiles.Add(key,tile=new byte[TexturePaintDocument.TileBytes]);
                    }
                    int at=((y%size)*size+x%size)*8;
                    byte cov=Selection==null?(byte)255:Selection[p];
                    // Unity unpacks X as red times alpha. White red also handles
                    // untouched RGB-packed source pixels underneath this layer.
                    tile[at]=255; tile[at+1]=g; tile[at+3]=a;
                    tile[at+4]=tile[at+5]=tile[at+7]=cov;
                }
                yield return 1;
            }
        }
    }
}
