using System;
using System.Collections.Generic;
using UnityEngine;
#if !MATERIAL_MAPPING_TEST
using BodyNormalBaker;
#endif

namespace ClothingFitPreview
{
    // Koikatsu skin overlays are sampled from UV1, not the MainTex UV0.
    // The nipple transform and vertex-colour gate happen after interpolation in
    // the pixel shader. Subdivision bounds the error of our affine UV rasterizer
    // to a fraction of a destination pixel instead of warping only mesh corners.
    internal static class TexturePaintMaterialMapping
    {
        private struct Vertex
        {
            internal Vector3 Position;
            internal Vector2 UV;
            internal float Red;
            internal int Recipe;
            internal static Vertex Between(Vertex a, Vertex b)
            { return new Vertex { Position=(a.Position+b.Position)*.5f, UV=(a.UV+b.UV)*.5f, Red=(a.Red+b.Red)*.5f }; }
        }
        private sealed class Builder
        {
            internal readonly List<Vector3> Positions=new List<Vector3>();
            internal readonly List<Vector2> UV=new List<Vector2>();
            internal readonly List<int> Triangles=new List<int>(), Sources=new List<int>();
            internal readonly List<int> PointRecipes=new List<int>();
            internal readonly List<Midpoint> Midpoints=new List<Midpoint>();
            internal int InputCount;
            internal float Nip=0, Size=.5f;
            internal Vector2 PixelScale=Vector2.one;
            internal void Add(Vertex a, Vertex b, Vertex c, int source, int depth)
            {
                Vector2 ua=Map(a), ub=Map(b), uc=Map(c);
                Vertex ab=Vertex.Between(a,b), bc=Vertex.Between(b,c), ca=Vertex.Between(c,a);
                Vertex center=new Vertex { Position=(a.Position+b.Position+c.Position)/3f, UV=(a.UV+b.UV+c.UV)/3f, Red=(a.Red+b.Red+c.Red)/3f };
                // The radial warp can sit between all four probes on a large
                // triangle. Resolve its small central domain before trusting
                // interpolation probes, including triangles crossing UV seams.
                bool intersectsWarp=Math.Abs(Nip)>.000001f&&Math.Abs(1f-1.4f*Size)>.000001f&&
                    Math.Min(a.UV.x,Math.Min(b.UV.x,c.UV.x))<.621f&&Math.Max(a.UV.x,Math.Max(b.UV.x,c.UV.x))>.379f&&
                    Math.Min(a.UV.y,Math.Min(b.UV.y,c.UV.y))<.621f&&Math.Max(a.UV.y,Math.Max(b.UV.y,c.UV.y))>.379f;
                bool unresolvedWarp=intersectsWarp&&Math.Max((a.UV-b.UV).sqrMagnitude,Math.Max((b.UV-c.UV).sqrMagnitude,(c.UV-a.UV).sqrMagnitude))>.000625f;
                bool curved=unresolvedWarp||Error(Map(ab),(ua+ub)*.5f)||Error(Map(bc),(ub+uc)*.5f)||Error(Map(ca),(uc+ua)*.5f)||Error(Map(center),(ua+ub+uc)/3f);
                if(curved)
                {
                    if(depth>=14)
                        throw new InvalidOperationException("overtex1 uses a very sharp UV warp. Reduce its tiling before painting both textures.");
                    ab.Recipe=Remember(a.Recipe,b.Recipe);bc.Recipe=Remember(b.Recipe,c.Recipe);ca.Recipe=Remember(c.Recipe,a.Recipe);
                    Add(a,ab,ca,source,depth+1); Add(ab,b,bc,source,depth+1); Add(ca,bc,c,source,depth+1); Add(ab,bc,ca,source,depth+1);
                    return;
                }
                if(Sources.Count>=300000)throw new InvalidOperationException("overtex1 needs too many mapped faces at this texture size. Use a smaller overlay texture or less tiling.");
                int index=Positions.Count;
                Positions.Add(a.Position);Positions.Add(b.Position);Positions.Add(c.Position);
                PointRecipes.Add(a.Recipe);PointRecipes.Add(b.Recipe);PointRecipes.Add(c.Recipe);
                UV.Add(ua);UV.Add(ub);UV.Add(uc);
                Triangles.Add(index);Triangles.Add(index+1);Triangles.Add(index+2);Sources.Add(source);
            }
            private Vector2 Map(Vertex vertex) { return OverlayUv(vertex.UV,vertex.Red,Nip,Size); }
            private int Remember(int a,int b) { int index=InputCount+Midpoints.Count;Midpoints.Add(new Midpoint{A=a,B=b});return index; }
            private bool Error(Vector2 actual, Vector2 linear)
            { Vector2 e=Vector2.Scale(actual-linear,PixelScale);return Math.Abs(e.x)>.2f||Math.Abs(e.y)>.2f; }
        }

        private struct Midpoint { internal int A,B; }

        // The subdivision decisions depend on texture mapping, not world pose.
        // Keep their midpoint evaluation order so refits match a fresh build
        // bit-for-bit, including float rounding at deeper subdivisions.
        internal sealed class MappingRecipe
        {
            internal Vector3[] Positions;
            internal Vector2[] UV;
            internal int[] Triangles,SourceFaces;
            private Vector3[] evaluated;
            private Midpoint[] midpoints;
            private int[] outputs;
            private int inputCount;
            internal long RetainedArrayBytes { get { return Positions.LongLength*12+UV.LongLength*8+Triangles.LongLength*4+SourceFaces.LongLength*4+
                evaluated.LongLength*12+midpoints.LongLength*8+outputs.LongLength*4; } }
            internal static MappingRecipe Build(Vector3[] world,Vector2[] uv,Color[] colors,int[] triangles,float nip,float size,Vector2 pixelScale)
            {
                if(world==null||world.Length==0||uv==null||uv.Length!=world.Length||triangles==null||triangles.Length<3||triangles.Length%3!=0)
                    throw new InvalidOperationException("overtex1 needs valid positions, secondary UVs and triangle faces.");
                if(!Finite(nip)||!Finite(size)||!Finite(pixelScale.x)||!Finite(pixelScale.y))
                    throw new InvalidOperationException("overtex1 has invalid mapping settings.");
                Builder builder=new Builder{Nip=nip,Size=size,PixelScale=pixelScale,InputCount=world.Length};
                Vertex[] vertices=new Vertex[world.Length];
                bool hasColors=colors!=null&&colors.Length==world.Length;
                for(int i=0;i<vertices.Length;i++)
                {
                    float red=hasColors?colors[i].r:1;
                    if(!Finite(red)||!Finite(uv[i].x)||!Finite(uv[i].y))throw new InvalidOperationException("overtex1 has invalid texture coordinates or vertex-color values.");
                    vertices[i]=new Vertex{Position=world[i],UV=uv[i],Red=red,Recipe=i};
                }
                ValidateWorld(world);
                for(int t=0;t<triangles.Length;t+=3)
                {
                    int a=triangles[t],b=triangles[t+1],c=triangles[t+2];
                    if(a<0||b<0||c<0||a>=world.Length||b>=world.Length||c>=world.Length)throw new InvalidOperationException("overtex1 has an invalid triangle index.");
                    builder.Add(vertices[a],vertices[b],vertices[c],t/3,0);
                }
                var result=new MappingRecipe{Positions=builder.Positions.ToArray(),UV=builder.UV.ToArray(),Triangles=builder.Triangles.ToArray(),SourceFaces=builder.Sources.ToArray(),
                    midpoints=builder.Midpoints.ToArray(),outputs=builder.PointRecipes.ToArray(),inputCount=world.Length};
                result.evaluated=new Vector3[world.Length+result.midpoints.Length];
                Array.Copy(world,result.evaluated,world.Length);
                return result;
            }
            internal bool Refit(Vector3[] world)
            {
                if(world==null||world.Length!=inputCount)throw new InvalidOperationException("The overtex1 vertex count changed; rebuild its mapping.");
                ValidateWorld(world);
                bool changed=false;
                for(int i=0;i<inputCount;i++)if(world[i].x!=evaluated[i].x||world[i].y!=evaluated[i].y||world[i].z!=evaluated[i].z){changed=true;break;}
                if(!changed)return false;
                Array.Copy(world,evaluated,inputCount);
                for(int i=0;i<midpoints.Length;i++){Midpoint m=midpoints[i];evaluated[inputCount+i]=(evaluated[m.A]+evaluated[m.B])*.5f;}
                for(int i=0;i<Positions.Length;i++)Positions[i]=evaluated[outputs[i]];
                return true;
            }
            internal Vector2[] InterpolateCutoutUvs(Vector2[] input)
            {
                if(input.Length!=inputCount)throw new InvalidOperationException("The overlay's source UV layout has changed.");
                var coordinates=new Vector2[inputCount+midpoints.Length];
                Array.Copy(input,coordinates,inputCount);
                for(int i=0;i<midpoints.Length;i++)
                {
                    Midpoint mid=midpoints[i];
                    coordinates[inputCount+i]=(coordinates[mid.A]+coordinates[mid.B])*.5f;
                }
                var uv=new Vector2[outputs.Length];
                for(int i=0;i<uv.Length;i++)uv[i]=coordinates[outputs[i]];
                return uv;
            }
            private static void ValidateWorld(Vector3[] world)
            { foreach(Vector3 p in world)if(!Finite(p.x)||!Finite(p.y)||!Finite(p.z))throw new InvalidOperationException("overtex1 has invalid vertex positions."); }
        }
        private static bool Finite(float value){return !float.IsNaN(value)&&!float.IsInfinity(value);}

        internal static Vector2 OverlayUv(Vector2 uv,float vertexRed,float nip,float size)
        {
            Vector2 centered=uv-new Vector2(.5f,.5f);
            float radial=Mathf.Clamp01(centered.magnitude*16.666670f-1f);
            float resize=2f-1.4f*size, offset=-.5f+.7f*size;
            Vector2 shifted=uv*resize+new Vector2(offset,offset);
            return (uv+(shifted-uv)*(radial*nip))*vertexRed;
        }

#if !MATERIAL_MAPPING_TEST
        internal sealed class OverlayCache
        {
            private Renderer renderer;
            private Mesh mesh;
            private Material material;
            private Texture texture;
            private int slot,width,height,vertexCount;
            private float nip,size;
            private Vector2 scale,offset;
            private bool repeat;
            private Vector2[] uv;
            private Color[] colors;
            private int[] triangles;
            private MappingRecipe recipe;
            private TexturePaintSurface result;
            private PaintCutout lastCutout;
            internal void SetCutout(PaintCutout source)
            {
                if(ReferenceEquals(source,lastCutout))return;
                result.Surface.Cutout=source==null?null:new PaintCutout(recipe.InterpolateCutoutUvs(source.UV),
                    source.Coverage,source.Width,source.Height,source.Repeat,source.PointFilter,source.Threshold);
                lastCutout=source;
            }
            internal int BuildCount { get; private set; }
            internal int RefitCount { get; private set; }
            // Payload bytes retained by this mapping cache, including its output
            // surface arrays; excludes object headers and BrushSurface's BVH.
            internal long RetainedArrayBytes { get { return recipe==null?0:recipe.RetainedArrayBytes+uv.LongLength*8+(colors==null?0:colors.LongLength*16)+triangles.LongLength*4; } }

            internal TexturePaintSurface Update(Renderer target,int materialSlot,Material source,int imageWidth,int imageHeight,Vector3[] world,int[] sourceTriangles)
            {
                if(!target||!source||!source.HasProperty("_overtex1"))return null;
                Texture input=source.GetTexture("_overtex1");if(!input)return null;
                if(!source.HasProperty("_nip")||!source.HasProperty("_nipsize"))
                    throw new InvalidOperationException("This shader's overtex1 mapping is not recognized. Its main texture can be edited separately; overtex1 has not been changed.");
                var skin=target as SkinnedMeshRenderer;var filter=target.GetComponent<MeshFilter>();Mesh currentMesh=skin?skin.sharedMesh:filter?filter.sharedMesh:null;
                if(!currentMesh)throw new InvalidOperationException("The overtex1 mesh is no longer available.");
                Vector2[] currentUv=currentMesh.uv2;Color[] currentColors=currentMesh.colors;
                Vector2 currentScale=source.GetTextureScale("_overtex1"),currentOffset=source.GetTextureOffset("_overtex1");
                float currentNip=source.GetFloat("_nip"),currentSize=source.GetFloat("_nipsize");bool currentRepeat=input.wrapMode==TextureWrapMode.Repeat;
                if(!Finite(currentOffset.x)||!Finite(currentOffset.y))throw new InvalidOperationException("overtex1 has invalid texture offsets.");
                bool same=recipe!=null&&world!=null&&vertexCount==world.Length&&renderer==target&&mesh==currentMesh&&material==source&&texture==input&&slot==materialSlot&&width==imageWidth&&height==imageHeight&&
                    nip==currentNip&&size==currentSize&&scale.Equals(currentScale)&&offset.Equals(currentOffset)&&repeat==currentRepeat&&
                    SameUv(uv,currentUv)&&SameColors(colors,currentColors,world==null?0:world.Length)&&SameTriangles(triangles,sourceTriangles);
                if(!same)
                {
                    // Build into locals first: invalid replacement inputs cannot
                    // partially overwrite a previously usable cache.
                    MappingRecipe next=MappingRecipe.Build(world,currentUv,currentColors,sourceTriangles,currentNip,currentSize,
                        new Vector2(Math.Abs(currentScale.x)*imageWidth,Math.Abs(currentScale.y)*imageHeight));
                    var nextSurface=new TexturePaintSurface{Positions=next.Positions,UV=next.UV,Triangles=next.Triangles,SourceFaces=next.SourceFaces,
                        Scale=currentScale,Offset=currentOffset,Repeat=currentRepeat,UvChannel=1};
                    nextSurface.Surface=new BrushSurface(nextSurface.Positions,nextSurface.Triangles);
                    UpdateBounds(nextSurface);
                    recipe=next;result=nextSurface;lastCutout=null;renderer=target;mesh=currentMesh;material=source;texture=input;slot=materialSlot;width=imageWidth;height=imageHeight;vertexCount=world.Length;
                    nip=currentNip;size=currentSize;scale=currentScale;offset=currentOffset;repeat=currentRepeat;
                    uv=(Vector2[])currentUv.Clone();colors=currentColors==null?null:(Color[])currentColors.Clone();triangles=(int[])sourceTriangles.Clone();
                    BuildCount++;
                }
                else if(recipe.Refit(world))
                {
                    // BrushSurface revision invalidates CPU coefficient/visibility
                    // caches and GPU geometry packets without dropping selections.
                    result.Surface.Refit(result.Positions);UpdateBounds(result);RefitCount++;
                }
                return result;
            }
            private static void UpdateBounds(TexturePaintSurface value)
            {value.Bounds=new Bounds(value.Positions[0],Vector3.zero);foreach(Vector3 p in value.Positions)value.Bounds.Encapsulate(p);}
            private static bool SameUv(Vector2[] a,Vector2[] b)
            {if(a==null||b==null||a.Length!=b.Length)return false;for(int i=0;i<a.Length;i++)if(a[i].x!=b[i].x||a[i].y!=b[i].y)return false;return true;}
            private static bool SameColors(Color[] a,Color[] b,int count)
            {
                bool hasA=a!=null&&a.Length==count,hasB=b!=null&&b.Length==count;
                if(hasA!=hasB)return false;if(!hasA)return true;
                for(int i=0;i<count;i++)if(a[i].r!=b[i].r)return false;return true;
            }
            private static bool SameTriangles(int[] a,int[] b)
            {if(a==null||b==null||a.Length!=b.Length)return false;for(int i=0;i<a.Length;i++)if(a[i]!=b[i])return false;return true;}
        }

        internal static TexturePaintSurface CreateOverlaySurface(Renderer renderer,int slot,Material material,int width,int height)
        {
            if(!renderer||!material||!material.HasProperty("_overtex1")||!material.GetTexture("_overtex1"))return null;
            MeshData data=RuntimeCapture.CaptureMesh(renderer,slot);
            var world=new Vector3[data.Positions.Length];for(int i=0;i<world.Length;i++){V3 p=data.Positions[i];world[i]=new Vector3(p.X,p.Y,p.Z);}
            return new OverlayCache().Update(renderer,slot,material,width,height,world,data.Triangles);
        }

        internal static string TransparencyHint(Material material, bool editingAlpha)
        {
            if (!editingAlpha || !material) return null;
            string type = material.GetTag("RenderType", false, "");
            if (type == "Transparent") return null;
            if (type == "TransparentCutout")
                return "This shader cuts holes at its alpha cutoff. Use With transparency in the 2D view to see soft edges.";
            return "This shader may keep the garment opaque. Use With transparency in the 2D view to check the painted alpha.";
        }
#endif
    }
}
