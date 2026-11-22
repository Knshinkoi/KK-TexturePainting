using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // All proposed positions remain separate from the live mesh until Apply.
    internal sealed class TextureUvSpread
    {
        internal readonly Vector2[] Positions, Display;
        internal readonly int[] Faces;
        internal readonly bool[] Warnings;
        internal int Folded, External, EdgeOn;
        internal bool CheckLimited;
        private readonly Vector2 low, high;
        private readonly int dimension;
        private readonly List<int>[] cells;
        private readonly int[] lastQuery;
        private int visits, comparisons, query, tileChecks;

        private TextureUvSpread(Vector2[] positions, Vector2[] display, int[] faces, Rect box)
        {
            Positions=positions; Display=display; Faces=faces;
            int count=faces.Length/3;
            Warnings=new bool[count]; lastQuery=new int[count];
            low=box.min; high=box.max;
            dimension=Math.Max(1,Math.Min(48,(int)Math.Sqrt(count/5f)));
            cells=new List<int>[dimension*dimension];
        }

        internal static TextureUvSpread Create(Vector3[] mesh, Vector2[] current, int[] vertices, int[][] islands,
            int island, Rect box, float imageAspect, Vector2 scale, Vector2 offset, bool repeat)
        {
            if (island<0 || island>=islands.Length || vertices.Length<3 || mesh.Length!=current.Length ||
                box.width<=0 || box.height<=0 || !(imageAspect>0) || scale.x==0 || scale.y==0)
                throw new ArgumentException("Choose an island and drag a box with usable width and height.");
            int[] faces=islands[island];
            Vector3 origin=mesh[vertices[0]], min=origin, max=origin;
            foreach(int i in vertices)
            {
                if(!Finite(mesh[i].x)||!Finite(mesh[i].y)||!Finite(mesh[i].z))throw new ArgumentException("The mesh contains invalid vertex positions.");
                min=Vector3.Min(min,mesh[i]); max=Vector3.Max(max,mesh[i]);
            }
            Vector3 span=max-min;
            float length=Math.Max(span.x,Math.Max(span.y,span.z));
            if(!(length>0)||!Finite(length))throw new ArgumentException("These vertices have no usable surface in 3D.");
            // Pick the plane with the greatest area-weighted squared alignment to the face normals.
            // Both orientations contribute, including a surface folded back on itself.
            double[,] axes=new double[3,3];
            for(int i=0;i<faces.Length;i+=3)
            {
                Vector3 a=mesh[faces[i]], n=Vector3.Cross((mesh[faces[i+1]]-a)/length,(mesh[faces[i+2]]-a)/length);
                double area=n.magnitude;
                if(area<=1e-18)continue;
                for(int row=0;row<3;row++)for(int col=0;col<3;col++)axes[row,col]+=(double)n[row]*n[col]/area;
            }
            Vector3 normal=Principal(axes);
            Vector3 up=Math.Abs(normal.y)<.92f ? Vector3.up : Vector3.forward;
            Vector3 right=Vector3.Cross(up,normal).normalized;
            up=Vector3.Cross(normal,right);
            Vector2[] display=new Vector2[current.Length];
            Vector2 pmin=new Vector2(float.MaxValue,float.MaxValue), pmax=new Vector2(float.MinValue,float.MinValue);
            foreach(int i in vertices)
            {
                Vector3 v=(mesh[i]-origin)/length;
                Vector2 p=new Vector2(Vector3.Dot(v,right),Vector3.Dot(v,up)); display[i]=p;
                pmin=Vector2.Min(pmin,p); pmax=Vector2.Max(pmax,p);
            }
            Vector2 extent=pmax-pmin, mid=(pmin+pmax)*.5f;
            if(Math.Min(extent.x,extent.y)<=1e-9f)throw new ArgumentException("This island has no two-dimensional surface to spread.");
            float fit=Math.Min(box.width*imageAspect/extent.x,box.height/extent.y);
            Vector2[] proposed=(Vector2[])current.Clone();
            // Keep the original repeat tile, including material offset or flipped tiling.
            Vector2 tile=Vector2.zero;
            if(repeat)
            {
                Vector2 old=Vector2.Scale(current[vertices[0]],scale)+offset;
                tile=new Vector2(Mathf.Floor(old.x),Mathf.Floor(old.y));
            }
            foreach(int i in vertices)
            {
                Vector2 p=(display[i]-mid)*fit;
                p.x/=imageAspect;
                display[i]=box.center+p;
                Vector2 raw=display[i]+tile-offset;
                proposed[i]=new Vector2(raw.x/scale.x,raw.y/scale.y);
                if(!Finite(proposed[i].x)||!Finite(proposed[i].y))throw new ArgumentException("This material's UV transform cannot represent the new positions.");
            }
            var chart=new TextureUvSpread(proposed,display,faces,box);
            chart.Check(islands,island,scale,offset,repeat);
            return chart;
        }

        private static bool Finite(float x){return !float.IsNaN(x)&&!float.IsInfinity(x);}
        private static Vector3 Principal(double[,] matrix)
        {
            Vector3 best=Vector3.zero; double bestScore=0;
            for(int axis=0;axis<3;axis++)
            {
                double x=axis==0?1:0,y=axis==1?1:0,z=axis==2?1:0;
                double size=0;
                for(int pass=0;pass<32;pass++)
                {
                    double a=matrix[0,0]*x+matrix[0,1]*y+matrix[0,2]*z;
                    double b=matrix[1,0]*x+matrix[1,1]*y+matrix[1,2]*z;
                    double c=matrix[2,0]*x+matrix[2,1]*y+matrix[2,2]*z;
                    size=Math.Sqrt(a*a+b*b+c*c); if(size<=0)break;
                    x=a/size;y=b/size;z=c/size;
                }
                if(size>bestScore){bestScore=size;best=new Vector3((float)x,(float)y,(float)z);}
            }
            if(bestScore<=0)throw new ArgumentException("The island's 3D faces have no area. There is no surface to spread.");
            int signAxis=Math.Abs(best.x)>Math.Abs(best.y)?0:1;
            if(Math.Abs(best.z)>Math.Abs(best[signAxis]))signAxis=2;
            return best[signAxis]<0?-best:best;
        }

        private struct Triangle
        {
            internal readonly Vector2 A,B,C,Min,Max;
            internal Triangle(Vector2 a,Vector2 b,Vector2 c)
            {A=a;B=b;C=c;Min=Vector2.Min(a,Vector2.Min(b,c));Max=Vector2.Max(a,Vector2.Max(b,c));}
            internal bool Thin
            {
                get {
                    double area=Math.Abs(Side(B-A,C-A));
                    return area<=1e-8*Math.Max((B-A).sqrMagnitude,Math.Max((C-B).sqrMagnitude,(A-C).sqrMagnitude));
                }
            }
            private static double Side(Vector2 a,Vector2 b){return (double)a.x*b.y-(double)a.y*b.x;}
            private bool Apart(Vector2 from,Vector2 to,Vector2 self,Triangle other)
            {
                Vector2 edge=to-from; double side=Side(edge,self-from), sign=side>=0?1:-1;
                double tolerance=Math.Abs(side)*1e-7;
                return sign*Side(edge,other.A-from)<=tolerance && sign*Side(edge,other.B-from)<=tolerance && sign*Side(edge,other.C-from)<=tolerance;
            }
            private bool HasSeparatingEdge(Triangle other)
            {return Apart(A,B,C,other)||Apart(B,C,A,other)||Apart(C,A,B,other);}
            internal bool Intersects(Triangle other)
            {
                return Min.x<other.Max.x && Max.x>other.Min.x && Min.y<other.Max.y && Max.y>other.Min.y &&
                    !HasSeparatingEdge(other) && !other.HasSeparatingEdge(this);
            }
        }

        private Triangle Selected(int face)
        {
            int i=face*3;
            return new Triangle(Display[Faces[i]],Display[Faces[i+1]],Display[Faces[i+2]]);
        }
        private int Cell(float value,int axis)
        {
            if(value<=low[axis])return 0;
            if(value>=high[axis])return dimension-1;
            return Math.Min(dimension-1,(int)((value-low[axis])/(high[axis]-low[axis])*dimension));
        }
        private void Scan(Triangle t,int selectedFace,bool[] marked)
        {
            if(t.Min.x>=high.x||t.Max.x<=low.x||t.Min.y>=high.y||t.Max.y<=low.y)return;
            int left=Cell(t.Min.x,0),right=Cell(t.Max.x,0),bottom=Cell(t.Min.y,1),top=Cell(t.Max.y,1);
            query++;
            for(int y=bottom;y<=top;y++)for(int x=left;x<=right;x++)
            {
                int cell=x+dimension*y;
                var list=cells[cell];
                if(list!=null)foreach(int face in list)
                {
                    if(++visits>1600000){CheckLimited=true;return;}
                    if(lastQuery[face]==query || (marked[face] && (selectedFace<0 || marked[selectedFace])))continue;
                    lastQuery[face]=query;
                    if(++comparisons>350000){CheckLimited=true;return;}
                    if(!t.Intersects(Selected(face)))continue;
                    marked[face]=true;
                    if(selectedFace>=0)marked[selectedFace]=true;
                }
                if(selectedFace>=0)
                {
                    if(list==null)cells[cell]=list=new List<int>();
                    list.Add(selectedFace);
                }
            }
        }
        private void Check(int[][] islands,int island,Vector2 scale,Vector2 offset,bool repeat)
        {
            int count=Faces.Length/3;
            var folded=new bool[count];var external=new bool[count];
            for(int i=0;i<count;i++)
            {
                var t=Selected(i);
                if(t.Thin){Warnings[i]=true;EdgeOn++;}
                else if(!CheckLimited)Scan(t,i,folded);
            }
            for(int group=0;group<islands.Length&&!CheckLimited;group++)
            {
                if(group==island)continue;
                int[] others=islands[group];
                for(int i=0;i<others.Length&&!CheckLimited;i+=3)
                {
                    Vector2 a=Vector2.Scale(Positions[others[i]],scale)+offset;
                    Vector2 b=Vector2.Scale(Positions[others[i+1]],scale)+offset;
                    Vector2 c=Vector2.Scale(Positions[others[i+2]],scale)+offset;
                    var t=new Triangle(a,b,c);
                    if(t.Thin)continue;
                    int lx=0,rx=0,by=0,ty=0;
                    if(repeat)
                    {
                        if(t.Max.x-t.Min.x>64||t.Max.y-t.Min.y>64||Math.Abs(t.Max.x)>1e7||Math.Abs(t.Max.y)>1e7||
                            Math.Abs(t.Min.x)>1e7||Math.Abs(t.Min.y)>1e7){CheckLimited=true;break;}
                        lx=Mathf.CeilToInt(t.Min.x-high.x);rx=Mathf.FloorToInt(t.Max.x-low.x);
                        by=Mathf.CeilToInt(t.Min.y-high.y);ty=Mathf.FloorToInt(t.Max.y-low.y);
                    }
                    for(int y=by;y<=ty&&!CheckLimited;y++)for(int x=lx;x<=rx&&!CheckLimited;x++)
                    {
                        if(++tileChecks>150000){CheckLimited=true;break;}
                        Vector2 shift=new Vector2(x,y);
                        Scan(new Triangle(a-shift,b-shift,c-shift),-1,external);
                    }
                }
            }
            for(int i=0;i<count;i++)
            {
                if(folded[i])Folded++;
                if(external[i])External++;
                Warnings[i]|=folded[i]||external[i];
            }
        }
    }
}
