using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private const string CutoutMaskProperty="_AlphaMask";
        private sealed class CutoutImage
        {
            internal byte[] Coverage;
            internal byte Minimum=255;
            internal Texture Source;
            internal int Width,Height;
        }
        private sealed class CutoutBinding
        {
            internal Mesh Mesh;
            internal Vector2[] SourceUV;
            internal Vector2 Scale,Offset;
            internal PaintCutout Mask;
        }
        private readonly Dictionary<long,CutoutImage> cutoutImages=new Dictionary<long,CutoutImage>();
        private readonly Dictionary<long,CutoutBinding> cutoutBindings=new Dictionary<long,CutoutBinding>();
        // Main-texture transparency of meshes that are not being painted.
        // Pixels below 5% opacity are treated as empty space by the brush.
        private const float MainAlphaVisible=.05f;
        private sealed class CombinedCutout
        {
            internal PaintCutout Main,Mask,Result;
        }
        private readonly Dictionary<long,CutoutBinding> mainAlphaBindings=new Dictionary<long,CutoutBinding>();
        private readonly Dictionary<long,CombinedCutout> combinedCutouts=new Dictionary<long,CombinedCutout>();

        private void ClearPaintCutouts()
        {
            cutoutImages.Clear();cutoutBindings.Clear();mainAlphaBindings.Clear();combinedCutouts.Clear();
            if(surface!=null && surface.Surface!=null)surface.Surface.Cutout=null;
            foreach(var member in multiTargets)
                if(member.Surface!=null && member.Surface.Surface!=null)member.Surface.Surface.Cutout=null;
            foreach(var blocker in multiBlockerCache.Values)
                if(blocker.Tree!=null){blocker.Tree.Cutout=null;blocker.Captured=false;}
            lastMultiGpuGeometry=null;
        }

        private PaintCutout ResolvePaintCutout(Renderer renderer,int slot,Mesh mesh,Material material,Vector2[] rawUv0)
        {
            return ResolvePaintCutout(renderer,slot,mesh,material,rawUv0,false);
        }

        // mainAlpha: also let the brush through pixels of the main texture that
        // are less than 5% opaque. Used for meshes that only block the brush.
        private PaintCutout ResolvePaintCutout(Renderer renderer,int slot,Mesh mesh,Material material,Vector2[] rawUv0,bool mainAlpha)
        {
            PaintCutout mask=ResolveMaskCutout(renderer,slot,mesh,material,rawUv0);
            if(!mainAlpha || !UsesMainAlpha(material))return mask;
            PaintCutout main=ResolveMainAlphaCutout(renderer,slot,mesh,material,rawUv0);
            if(main==null)return mask;
            if(mask==null)return main;
            return CombineCutouts(renderer,slot,material,main,mask);
        }

        // Shaders that blend the main texture's alpha. Opaque shaders ignore it,
        // so their texture alpha must never open holes for the brush.
        private static bool UsesMainAlpha(Material material)
        {
            return MainAlphaThreshold(material)>0f;
        }

        // Main-texture alpha below this value lets the brush through; 0 when the
        // shader ignores the main texture's alpha. By Claude (0.41.13): shaders
        // that cut pixels with a cutoff setting (Main opaque plus and similar)
        // also count. They hide pixels whose alpha is below the cutoff, so the
        // brush passes there too (at least the 5% rule); a cutoff of 1 hides
        // the whole mesh, so the brush passes everywhere.
        private static float MainAlphaThreshold(Material material)
        {
            if(!material || !material.HasProperty("_MainTex"))return 0f;
            string name=material.shader?material.shader.name:"";
            if(name!=null && name.IndexOf("alpha",StringComparison.OrdinalIgnoreCase)>=0)return MainAlphaVisible;
            if(string.Equals(material.GetTag("RenderType",false,""),"Transparent",StringComparison.OrdinalIgnoreCase))return MainAlphaVisible;
            if(!material.HasProperty("_Cutoff"))return 0f;
            float cutoff=material.GetFloat("_Cutoff");
            if(float.IsNaN(cutoff))return MainAlphaVisible;
            if(cutoff>=.999f)return 1.01f;
            return Mathf.Max(MainAlphaVisible,cutoff);
        }

        private static bool UsableCutoutImage(Texture image)
        {
            if(!image || image.width<=0 || image.height<=0 || image.width>4096 || image.height>4096 ||
                (image.wrapMode!=TextureWrapMode.Repeat && image.wrapMode!=TextureWrapMode.Clamp))return false;
            // Maker can supply an assigned texture as a GPU render target.
            // Snapshot it with the same blit used for unreadable Texture2Ds.
            var rendered=image as RenderTexture;
            if(rendered)
                return rendered.IsCreated() && rendered.dimension==UnityEngine.Rendering.TextureDimension.Tex2D &&
                    rendered.format!=RenderTextureFormat.Depth && rendered.format!=RenderTextureFormat.Shadowmap;
            return image is Texture2D;
        }

        private CutoutImage CutoutPixels(Texture image,CutoutChannels channels)
        {
            long imageKey=((long)image.GetInstanceID()<<32)|(uint)channels;
            CutoutImage pixels;
            if(!cutoutImages.TryGetValue(imageKey,out pixels) || pixels.Source!=image || pixels.Width!=image.width || pixels.Height!=image.height)
            {
                // Unreadable images remain solid. Remember failed reads too so the
                // next mouse event never retries a synchronous GPU copy in a loop.
                try { pixels=ReadCutoutImage(image,channels); }
                catch(UnityException) { pixels=new CutoutImage(); }
                catch(ArgumentException) { pixels=new CutoutImage(); }
                pixels.Source=image;pixels.Width=image.width;pixels.Height=image.height;
                cutoutImages[imageKey]=pixels;
            }
            return pixels;
        }

        private PaintCutout ResolveMainAlphaCutout(Renderer renderer,int slot,Mesh mesh,Material material,Vector2[] rawUv0)
        {
            if(!renderer || !mesh)return null;
            var image=AssignedPaintTexture(material,"_MainTex");
            if(!UsableCutoutImage(image))return null;
            CutoutImage pixels=CutoutPixels(image,CutoutChannels.Alpha);
            float threshold=MainAlphaThreshold(material);
            if(pixels.Coverage==null || pixels.Minimum/255f>=threshold)return null;
            return BindCutout(mainAlphaBindings,renderer,slot,mesh,material,"_MainTex",rawUv0,image,pixels,threshold);
        }

        // One coverage map for CPU and GPU picking: a texel is solid only if
        // both the alpha mask and the main texture show it. Built in the main
        // texture's pixels; falls back to the alpha mask alone when the two
        // cannot be lined up exactly (repeating or out-of-range coordinates).
        private PaintCutout CombineCutouts(Renderer renderer,int slot,Material material,PaintCutout main,PaintCutout mask)
        {
            long key=((long)renderer.GetInstanceID()<<32)|(uint)slot;
            CombinedCutout cached;
            if(combinedCutouts.TryGetValue(key,out cached) && ReferenceEquals(cached.Main,main) && ReferenceEquals(cached.Mask,mask))
                return cached.Result;
            PaintCutout result=mask;
            Vector2 mainScale=material.GetTextureScale("_MainTex"),mainOffset=material.GetTextureOffset("_MainTex");
            Vector2 maskScale=material.GetTextureScale(CutoutMaskProperty),maskOffset=material.GetTextureOffset(CutoutMaskProperty);
            bool aligned=!main.Repeat && Mathf.Abs(mainScale.x)>1e-6f && Mathf.Abs(mainScale.y)>1e-6f && main.UV.Length==mask.UV.Length;
            if(aligned)
                foreach(var uv in main.UV)
                    if(uv.x<-.0001f || uv.x>1.0001f || uv.y<-.0001f || uv.y>1.0001f) { aligned=false; break; }
            if(aligned)
            {
                var coverage=new byte[main.Coverage.Length];
                for(int y=0;y<main.Height;y++)
                {
                    float v=((y+.5f)/main.Height-mainOffset.y)/mainScale.y*maskScale.y+maskOffset.y;
                    for(int x=0;x<main.Width;x++)
                    {
                        int i=y*main.Width+x;
                        if(main.Coverage[i]==0)continue;
                        float u=((x+.5f)/main.Width-mainOffset.x)/mainScale.x*maskScale.x+maskOffset.x;
                        if(mask.VisibleAt(u,v))coverage[i]=main.Coverage[i];
                    }
                }
                result=new PaintCutout(main.UV,coverage,main.Width,main.Height,main.Repeat,main.PointFilter,main.Threshold);
            }
            combinedCutouts[key]=new CombinedCutout{Main=main,Mask=mask,Result=result};
            return result;
        }

        // Main textures can change while the game runs (Maker recolors render
        // targets in place). Read them again whenever multi-mesh painting restarts.
        private void ForgetMainAlphaCutouts()
        {
            mainAlphaBindings.Clear();combinedCutouts.Clear();
            var stale=new List<long>();
            foreach(var key in cutoutImages.Keys)
                if((uint)key==(uint)CutoutChannels.Alpha)stale.Add(key);
            foreach(var key in stale)cutoutImages.Remove(key);
        }

        private PaintCutout ResolveMaskCutout(Renderer renderer,int slot,Mesh mesh,Material material,Vector2[] rawUv0)
        {
            if(!renderer || !mesh || !material || !material.HasProperty(CutoutMaskProperty))return null;
            var image=AssignedPaintTexture(material,CutoutMaskProperty);
            if(!UsableCutoutImage(image))return null;

            // Koikatsu's two mask gates disable red/green independently. If the
            // shader does not expose them, only confidently dark pixels pass a ray.
            float threshold;
            CutoutChannels channels;
            if(!TryMaskCutoutRule(material,image.filterMode==FilterMode.Point,out channels,out threshold))return null;
            CutoutImage pixels=CutoutPixels(image,channels);
            if(pixels.Coverage==null || pixels.Minimum/255f>=threshold)return null;
            return BindCutout(cutoutBindings,renderer,slot,mesh,material,CutoutMaskProperty,rawUv0,image,pixels,threshold);
        }

        private static bool TryMaskCutoutRule(Material material,bool point,out CutoutChannels channels,out float threshold)
        {
            threshold=.5f/255f;
            channels=CutoutChannels.DarkOnly;
            if(material.HasProperty("_Cutoff") && material.HasProperty("_alpha_a") && material.HasProperty("_alpha_b"))
            {
                int option=1;
                if(material.HasProperty("_AlphaOptionCutoff") && material.shader && material.shader.name=="xukmi/MainAlphaPlus")
                    option=material.GetInt("_AlphaOptionCutoff");
                if(!PaintCutoutCoverage.TryGates(Mathf.Clamp01(material.GetFloat("_Cutoff")),
                    material.GetFloat("_alpha_a"),material.GetFloat("_alpha_b"),option,point,out channels,out threshold))return false;
            }
            else if(material.HasProperty("_Cutoff") && string.Equals(material.GetTag("RenderType",false,""),"TransparentCutout",StringComparison.OrdinalIgnoreCase))
            {
                threshold=Mathf.Clamp01(material.GetFloat("_Cutoff"));
                if(threshold<=0)return false;
            }
            return !float.IsNaN(threshold);
        }

        private static PaintCutout BindCutout(Dictionary<long,CutoutBinding> bindings,Renderer renderer,int slot,Mesh mesh,Material material,
            string property,Vector2[] rawUv0,Texture image,CutoutImage pixels,float threshold)
        {
            bool point=image.filterMode==FilterMode.Point;
            Vector2 scale=material.GetTextureScale(property),offset=material.GetTextureOffset(property);
            bool repeat=image.wrapMode==TextureWrapMode.Repeat;
            long key=((long)renderer.GetInstanceID()<<32)|(uint)slot;
            CutoutBinding cached;
            if(bindings.TryGetValue(key,out cached) && cached.Mesh==mesh && ReferenceEquals(rawUv0,cached.SourceUV) &&
                cached.Scale.Equals(scale) && cached.Offset.Equals(offset) && cached.Mask.Threshold==threshold &&
                cached.Mask.Repeat==repeat && cached.Mask.PointFilter==point && ReferenceEquals(pixels.Coverage,cached.Mask.Coverage))
                return cached.Mask;

            Vector2[] source=rawUv0;
            if(source==null)
            {
                try { source=mesh.uv; }
                catch(UnityException) { return null; }
            }
            if(source==null || source.Length!=mesh.vertexCount)return null;
            var uv=new Vector2[source.Length];
            for(int i=0;i<uv.Length;i++)
            {
                var mapped=Vector2.Scale(source[i],scale)+offset;
                if(float.IsNaN(mapped.x)||float.IsNaN(mapped.y)||float.IsInfinity(mapped.x)||float.IsInfinity(mapped.y))return null;
                uv[i]=mapped;
            }
            var result=new PaintCutout(uv,pixels.Coverage,image.width,image.height,repeat,point,threshold);
            bindings[key]=new CutoutBinding{Mesh=mesh,SourceUV=rawUv0,Scale=scale,Offset=offset,Mask=result};
            return result;
        }

        private static CutoutImage ReadCutoutImage(Texture image,CutoutChannels channels)
        {
            // Match the shader's sampled values (including hardware sRGB decode).
            // The standard paint editing copy re-encodes RGB for export, which
            // would apply the wrong cutoff to gray mask texels in a linear scene.
            var previous=RenderTexture.active;bool srgb=GL.sRGBWrite;
            RenderTexture copy=null;Texture2D readable=null;
            try
            {
                copy=RenderTexture.GetTemporary(image.width,image.height,0,RenderTextureFormat.ARGB32,RenderTextureReadWrite.Linear);
                GL.sRGBWrite=false;
                Graphics.Blit(image,copy);RenderTexture.active=copy;
                readable=new Texture2D(image.width,image.height,TextureFormat.RGBA32,false,true);
                readable.hideFlags=HideFlags.HideAndDontSave;
                readable.ReadPixels(new Rect(0,0,image.width,image.height),0,0,false);
                byte[] rgba=readable.GetRawTextureData();
                var result=new CutoutImage();
                result.Coverage=PaintCutoutCoverage.Extract(rgba,image.width,image.height,channels,out result.Minimum);
                return result;
            }
            finally
            {
                RenderTexture.active=previous;GL.sRGBWrite=srgb;
                if(copy)RenderTexture.ReleaseTemporary(copy);
                if(readable)UnityEngine.Object.Destroy(readable);
            }
        }
    }
}
