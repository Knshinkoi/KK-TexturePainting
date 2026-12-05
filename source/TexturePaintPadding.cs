using System;
using System.Collections.Generic;
#if !TEXTURE_PAINT_PADDING_TEST
using UnityEngine;
using BodyNormalBaker;
#endif

namespace ClothingFitPreview
{
    // Export-only padding. The original and editable layer buffers are never
    // written. Coverage is deliberately conservative: skipping an uncertain
    // gutter is preferable to replacing another UV island's pixels.
    internal static class TexturePaintPadding
    {
        private const int MaximumSeeds=250000;
        private const long MaximumRasterWork=64000000;
        private struct Offset
        {internal int X,Y,Distance;internal Offset(int x,int y){X=x;Y=y;Distance=x*x+y*y;}}

        internal static byte[] Extend(byte[] original,byte[] composite,bool[] occupied,int width,int height,int pixels,bool repeat,out int changed)
        {
            int count=ValidateImage(width,height);changed=0;
            if(original==null||composite==null||original.Length!=count*4||composite.Length!=count*4||occupied==null||occupied.Length!=count)
                throw new ArgumentException("Padding buffers do not match the image.");
            if(pixels<0||pixels>4)throw new ArgumentOutOfRangeException("pixels");
            if(pixels==0)return composite;
            var offsets=new List<Offset>();
            for(int y=-pixels;y<=pixels;y++)for(int x=-pixels;x<=pixels;x++)
                if(x!=0||y!=0)offsets.Add(new Offset(x,y));
            offsets.Sort(delegate(Offset a,Offset b){int d=a.Distance.CompareTo(b.Distance);return d!=0?d:a.Y!=b.Y?a.Y.CompareTo(b.Y):a.X.CompareTo(b.X);});
            var seeds=new List<int>();
            for(int pixel=0;pixel<count;pixel++)
            {
                if(!occupied[pixel]||!Different(original,composite,pixel))continue;
                int x=pixel%width,y=pixel/width;bool boundary=false;
                foreach(Offset offset in offsets)
                {
                    int destination=Neighbor(x+offset.X,y+offset.Y,width,height,repeat);
                    if(destination>=0&&!occupied[destination]){boundary=true;break;}
                }
                if(!boundary)continue;
                if(seeds.Count>=MaximumSeeds)throw new InvalidOperationException("Too many painted UV boundaries for safe padding.");
                seeds.Add(pixel);
            }
            if(seeds.Count==0)return composite;
            byte[] output=null;var written=new uint[(count+31)/32];
            // Process each distance before the next, independent of seed order.
            // One chosen source owns all changed channels of a gutter pixel.
            foreach(Offset offset in offsets)foreach(int source in seeds)
            {
                int destination=Neighbor(source%width+offset.X,source/width+offset.Y,width,height,repeat);
                if(destination<0||occupied[destination]||Different(original,composite,destination))continue;
                uint bit=1u<<(destination&31);int word=destination>>5;
                if((written[word]&bit)!=0)continue;
                // Even a source whose channel already matches the gutter owns
                // this nearest pixel; a more distant color must not replace it.
                written[word]|=bit;
                int s=source*4,d=destination*4;bool modifies=false;
                for(int channel=0;channel<4;channel++)
                    if(original[s+channel]!=composite[s+channel]&&composite[d+channel]!=composite[s+channel]){modifies=true;break;}
                if(!modifies)continue;
                if(output==null)output=(byte[])composite.Clone();
                for(int channel=0;channel<4;channel++)
                    if(original[s+channel]!=composite[s+channel])output[d+channel]=composite[s+channel];
                changed++;
            }
            return output??composite;
        }
        private static int ValidateImage(int width,int height)
        {if(width<1||height<1||width>4096||height>4096)throw new ArgumentException("Padding supports images up to 4096 pixels per side.");return checked(width*height);}
        private static bool Different(byte[] a,byte[] b,int pixel)
        {int p=pixel*4;return a[p]!=b[p]||a[p+1]!=b[p+1]||a[p+2]!=b[p+2]||a[p+3]!=b[p+3];}
        private static int Neighbor(int x,int y,int width,int height,bool repeat)
        {
            if(repeat){x=Modulo(x,width);y=Modulo(y,height);}
            else if(x<0||y<0||x>=width||y>=height)return -1;
            return y*width+x;
        }
        private static int Modulo(int value,int size){int result=value%size;return result<0?result+size:result;}
        private static bool Finite(double value){return !double.IsNaN(value)&&!double.IsInfinity(value);}

        // Mark every texel square touched by a triangle, not only its centre.
        // This includes skinny UV islands that centre sampling can miss.
        internal static void CoverTriangle(bool[] coverage,int width,int height,
            double ax,double ay,double bx,double by,double cx,double cy,bool repeat,ref long work)
        {
            int count=ValidateImage(width,height);if(coverage==null||coverage.Length!=count)throw new ArgumentException("Invalid UV coverage.");
            foreach(double value in new[]{ax,ay,bx,by,cx,cy})
                if(!Finite(value)||Math.Abs(value)>4096)throw new InvalidOperationException("UV coordinates are outside the supported padding range.");
            if(!repeat&&(ax<0||ax>1||ay<0||ay>1||bx<0||bx>1||by<0||by>1||cx<0||cx>1||cy<0||cy>1))
                throw new InvalidOperationException("Clamped UVs outside the image need manual padding.");
            ax*=width;bx*=width;cx*=width;ay*=height;by*=height;cy*=height;
            int x0=(int)Math.Floor(Math.Min(ax,Math.Min(bx,cx)))-1,x1=(int)Math.Floor(Math.Max(ax,Math.Max(bx,cx)));
            int y0=(int)Math.Floor(Math.Min(ay,Math.Min(by,cy)))-1,y1=(int)Math.Floor(Math.Max(ay,Math.Max(by,cy)));
            if(!repeat){x0=Math.Max(0,x0);y0=Math.Max(0,y0);x1=Math.Min(width-1,x1);y1=Math.Min(height-1,y1);}
            long area=(long)(x1-x0+1)*(y1-y0+1);
            if(area<0||area>MaximumRasterWork-work)throw new InvalidOperationException("UV coverage is too large for bounded export padding.");
            work+=area;
            double orientation=(bx-ax)*(cy-ay)-(by-ay)*(cx-ax),sign=orientation<0?-1:1;
            bool degenerate=Math.Abs(orientation)<1e-12;
            for(int y=y0;y<=y1;y++)for(int x=x0;x<=x1;x++)
            {
                double px=x+.5,py=y+.5;
                if(!degenerate&&(!TouchesEdge(ax,ay,bx,by,px,py,sign)||!TouchesEdge(bx,by,cx,cy,px,py,sign)||!TouchesEdge(cx,cy,ax,ay,px,py,sign)))continue;
                coverage[Neighbor(x,y,width,height,repeat)]=true;
            }
        }
        private static bool TouchesEdge(double ax,double ay,double bx,double by,double px,double py,double sign)
        {double dx=bx-ax,dy=by-ay;return sign*(dx*(py-ay)-dy*(px-ax))>=-.5*(Math.Abs(dx)+Math.Abs(dy))-1e-7;}

#if !TEXTURE_PAINT_PADDING_TEST
        internal static byte[] ForExport(TexturePaintDocument document,Renderer target,int slot,Material sourceMaterial,
            ChaControl character,int uvChannel,int pixels,out string note)
        {
            note="";if(document==null)throw new ArgumentNullException("document");
            if(pixels==0)return document.Composite;
            bool edited=false;
            for(int i=0;i<document.Composite.Length;i++)if(document.Composite[i]!=document.Original[i]){edited=true;break;}
            if(!edited){note=" No painted pixels needed padding.";return document.Composite;}
            try
            {
                if(!target||!character||!sourceMaterial||uvChannel<0||uvChannel>1||!target.transform.IsChildOf(character.transform)||!sourceMaterial.HasProperty(document.Property))
                    throw new InvalidOperationException("The material and character could not be verified.");
                Texture sourceTexture=sourceMaterial.GetTexture(document.Property);
                bool repeat=Repeat(sourceTexture);
                var occupied=new bool[ValidateImage(document.Width,document.Height)];long work=0;
                string key=MaterialKey(sourceMaterial);int users=0;bool foundTarget=false;
                // Once per explicit export, also inspect hidden and inactive
                // users, including shared material instances outside this body.
                Renderer[] renderers=Resources.FindObjectsOfTypeAll<Renderer>();
                if(renderers.Length>12000)throw new InvalidOperationException("Too many loaded renderers to verify UV coverage.");
                foreach(Renderer renderer in renderers)
                {
                    if(!renderer)continue;Material[] materials=renderer.sharedMaterials;
                    for(int index=0;index<materials.Length;index++)
                    {
                        bool selected=renderer==target&&index==slot;
                        Material material=selected?sourceMaterial:materials[index];if(!material)continue;
                        bool sameTexture=sourceTexture&&material.HasProperty(document.Property)&&material.GetTexture(document.Property)==sourceTexture;
                        if(!selected&&!sameTexture&&MaterialKey(material)!=key)continue;
                        if(!material.HasProperty(document.Property))throw new InvalidOperationException("A shared material has no matching texture property.");
                        var skin=renderer as SkinnedMeshRenderer;var filter=renderer.GetComponent<MeshFilter>();
                        Mesh mesh=skin?skin.sharedMesh:filter?filter.sharedMesh:null;
                        if(!mesh||mesh.subMeshCount<1||mesh.vertexCount<1)throw new InvalidOperationException("A shared material user has no readable mesh.");
                        // Unity can repeat the last submesh for extra materials.
                        int submesh=PaintingMeshIdentity.SubmeshForMaterial(mesh,index);
                        if(mesh.GetTopology(submesh)!=MeshTopology.Triangles)throw new InvalidOperationException("A shared material uses non-triangle geometry.");
                        int[] triangles=mesh.GetTriangles(submesh);
                        if(triangles.Length%3!=0)throw new InvalidOperationException("A shared material has incomplete triangles.");
                        Vector2[][] uvSets={mesh.uv,mesh.uv2,mesh.uv3,mesh.uv4};bool hasUv=false;
                        if(selected&&(uvSets[0]==null||uvSets[0].Length!=mesh.vertexCount))throw new InvalidOperationException("The selected mesh UVs changed.");
                        Vector2 scale=material.GetTextureScale(document.Property),offset=material.GetTextureOffset(document.Property);
                        bool userRepeat=Repeat(material.GetTexture(document.Property));
                        // Do not guess another shader's UV channel. All available
                        // mesh UV sets protect their islands from gutter writes.
                        for(int channel=0;channel<uvSets.Length;channel++)
                        {
                            Vector2[] uvs=uvSets[channel];
                            if(uvs==null||uvs.Length==0)continue;
                            if(uvs.Length!=mesh.vertexCount)throw new InvalidOperationException("A shared material has incomplete UV coordinates.");
                            hasUv=true;
                            bool duplicate=false;for(int prior=0;prior<channel;prior++)if(SameUv(uvSets[prior],uvs)){duplicate=true;break;}
                            if(duplicate)continue;
                            for(int t=0;t<triangles.Length;t+=3)
                            {
                                int a=triangles[t],b=triangles[t+1],c=triangles[t+2];
                                if(a<0||b<0||c<0||a>=uvs.Length||b>=uvs.Length||c>=uvs.Length)throw new InvalidOperationException("A shared material has invalid UV indices.");
                                CoverTriangle(occupied,document.Width,document.Height,
                                    (double)uvs[a].x*scale.x+offset.x,(double)uvs[a].y*scale.y+offset.y,
                                    (double)uvs[b].x*scale.x+offset.x,(double)uvs[b].y*scale.y+offset.y,
                                    (double)uvs[c].x*scale.x+offset.x,(double)uvs[c].y*scale.y+offset.y,userRepeat,ref work);
                            }
                        }
                        if(!hasUv)throw new InvalidOperationException("A shared material user has no readable UVs.");
                        foundTarget|=selected;users++;
                    }
                }
                if(!foundTarget)throw new InvalidOperationException("The selected material was not found during coverage verification.");
                int changed;byte[] result=Extend(document.Original,document.Composite,occupied,document.Width,document.Height,pixels,repeat,out changed);
                note=changed==0?" No empty UV gutters needed padding.":" Added "+pixels+"-pixel padding to "+changed+" empty gutter pixels; "+users+" material uses were protected.";
                return result;
            }
            catch(Exception ex)
            {
                note=" Padding skipped: "+ex.Message+" The painted image was exported unchanged.";
                return document.Composite;
            }
        }
        private static string MaterialKey(Material material)
        {return PaintingMaterialIdentity.MaterialKey(material.GetInstanceID(),material.name,material.shader?material.shader.name:null);}
        private static bool SameUv(Vector2[] a,Vector2[] b)
        {
            if(a==null||b==null||a.Length!=b.Length)return false;
            for(int i=0;i<a.Length;i++)if(a[i].x!=b[i].x||a[i].y!=b[i].y)return false;
            return true;
        }
        private static bool Repeat(Texture texture)
        {
            if(!texture||texture.wrapMode==TextureWrapMode.Repeat)return true;
            if(texture.wrapMode==TextureWrapMode.Clamp)return false;
            throw new InvalidOperationException("This texture wrap mode needs manual padding.");
        }
#endif
    }
}
