using System;
using System.Collections.Generic;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.41.5): optional brush pass-through for the invisible parts of
    // checked (painted) meshes. Their transparency comes from the live painted
    // texture, so it follows your own alpha edits after each stroke.
    internal sealed partial class TexturePaintingPanel
    {
        private bool checkedAlphaPassThrough;
        private sealed class CheckedAlphaImage
        {
            internal long Revision;
            internal float Threshold;
            internal byte[] Coverage;
        }
        private sealed class CheckedAlphaBinding
        {
            internal byte[] Coverage;
            internal Vector2[] SourceUV;
            internal Vector2 Scale,Offset;
            internal bool Repeat,Point;
            internal int Width,Height;
            internal PaintCutout Result;
        }
        private readonly Dictionary<TexturePaintDocument,CheckedAlphaImage> checkedAlphaImages=new Dictionary<TexturePaintDocument,CheckedAlphaImage>();
        private readonly Dictionary<long,CheckedAlphaBinding> checkedAlphaBindings=new Dictionary<long,CheckedAlphaBinding>();
        private readonly HashSet<TexturePaintDocument> checkedAlphaInUse=new HashSet<TexturePaintDocument>();
        private readonly List<TexturePaintDocument> checkedAlphaStale=new List<TexturePaintDocument>();

        // Runs right after the checked surfaces are captured, while each one
        // still holds only its alpha-mask cutout.
        private void ApplyCheckedAlphaCutouts()
        {
            // By Claude (0.43.5): only Main texture color strokes; mask documents have no Main alpha.
            if(!checkedAlphaPassThrough || !PaintAcrossCheckedMeshes || !MultiPaintsMainColor)
            {
                checkedAlphaImages.Clear();checkedAlphaBindings.Clear();
                return;
            }
            checkedAlphaInUse.Clear();
            foreach(var item in multiTargets)
            {
                if(!item.Visible || item.Surface==null || item.Surface.Surface==null || item.Document==null || !item.Renderer || !UsesMainAlpha(item.Original))continue;
                checkedAlphaInUse.Add(item.Document);
                float threshold=MainAlphaThreshold(item.Original);
                byte[] coverage=CheckedAlphaCoverage(item.Document,threshold);
                if(coverage==null)continue;
                PaintCutout alpha=BindCheckedAlpha(item,coverage,threshold);
                if(alpha==null)continue;
                PaintCutout mask=item.Surface.Surface.Cutout;
                // Both maps line up only when the painted UVs are the material's first UVs.
                if(mask==null)item.Surface.Surface.Cutout=alpha;
                else if(item.Surface.UvChannel==0)item.Surface.Surface.Cutout=CombineCutouts(item.Renderer,item.Slot,item.Original,alpha,mask);
            }
            checkedAlphaStale.Clear();
            foreach(var doc in checkedAlphaImages.Keys)if(!checkedAlphaInUse.Contains(doc))checkedAlphaStale.Add(doc);
            foreach(var doc in checkedAlphaStale)checkedAlphaImages.Remove(doc);
            checkedAlphaStale.Clear();checkedAlphaInUse.Clear();
        }

        // Alpha of the painted result (all visible layers). Null when no pixel
        // is below the 5% visibility limit.
        private byte[] CheckedAlphaCoverage(TexturePaintDocument doc,float threshold)
        {
            CheckedAlphaImage image;
            long revision=doc.GpuRevision;
            bool known=checkedAlphaImages.TryGetValue(doc,out image) && image.Threshold==threshold;
            if(known && image.Revision==revision)return image.Coverage;
            doc.RecomposeDirty();
            byte[] pixels=doc.Composite;
            byte[] coverage=null;
            if(pixels!=null && pixels.LongLength==(long)doc.Width*doc.Height*4)
            {
                // By Claude (0.50.53): a stroke that left the transparency as it was keeps the same array.
                // Its cutout, the combined alpha-mask cutout and the GPU picking scene are keyed by that
                // array, so they all stay cached. A new array (before: after every stroke) made release
                // re-sample the alpha mask (~270 ms) and the next press rebuild the GPU scene.
                if(known && SameAlpha(pixels,image.Coverage,doc.Width*doc.Height))
                { image.Revision=revision; return image.Coverage; }
                int limit=Mathf.CeilToInt(threshold*255f);
                bool holes=false;
                for(int i=3;i<pixels.Length;i+=4)if(pixels[i]<limit){holes=true;break;}
                if(holes)
                {
                    coverage=new byte[doc.Width*doc.Height];
                    for(int i=0;i<coverage.Length;i++)coverage[i]=pixels[i*4+3];
                }
            }
            checkedAlphaImages[doc]=new CheckedAlphaImage{Revision=revision,Threshold=threshold,Coverage=coverage};
            return coverage;
        }

        // By Claude (0.50.53): the composite's alpha equals the stored coverage (a null coverage means "no
        // pixel below the limit", which is checked by the normal scan instead). No allocation.
        internal static bool SameAlpha(byte[] rgba,byte[] coverage,int count)
        {
            if(coverage==null || coverage.Length!=count || rgba==null || rgba.LongLength<(long)count*4)return false;
            for(int i=0,j=3;i<count;i++,j+=4)if(rgba[j]!=coverage[i])return false;
            return true;
        }

        private PaintCutout BindCheckedAlpha(MultiPaintTarget item,byte[] coverage,float threshold)
        {
            Vector2[] source=item.Surface.UV;
            if(source==null)return null;
            Vector2 scale=item.Surface.Scale,offset=item.Surface.Offset;
            bool repeat=item.Surface.Repeat,point=item.Source && item.Source.filterMode==FilterMode.Point;
            int width=item.Document.Width,height=item.Document.Height;
            long key=((long)item.Renderer.GetInstanceID()<<32)|(uint)item.Slot;
            CheckedAlphaBinding cached;
            if(checkedAlphaBindings.TryGetValue(key,out cached) && ReferenceEquals(cached.Coverage,coverage) && ReferenceEquals(cached.SourceUV,source) &&
                cached.Scale.Equals(scale) && cached.Offset.Equals(offset) && cached.Repeat==repeat && cached.Point==point && cached.Width==width && cached.Height==height &&
                cached.Result.Threshold==threshold)
                return cached.Result;
            var uv=new Vector2[source.Length];
            for(int i=0;i<uv.Length;i++)
            {
                var mapped=Vector2.Scale(source[i],scale)+offset;
                if(float.IsNaN(mapped.x)||float.IsNaN(mapped.y)||float.IsInfinity(mapped.x)||float.IsInfinity(mapped.y))return null;
                uv[i]=mapped;
            }
            var result=new PaintCutout(uv,coverage,width,height,repeat,point,threshold);
            checkedAlphaBindings[key]=new CheckedAlphaBinding{Coverage=coverage,SourceUV=source,Scale=scale,Offset=offset,Repeat=repeat,Point=point,Width=width,Height=height,Result=result};
            return result;
        }

        private void DrawCheckedAlphaToggle()
        {
            bool passThrough=GUILayout.Toggle(checkedAlphaPassThrough,new GUIContent("Brush passes through invisible parts of checked meshes",
                "Where a checked mesh is less than 5% visible, or hidden by its material's cutoff, paint reaches the surface behind it instead. Turn off to paint onto the invisible parts of checked meshes."));
            if(passThrough==checkedAlphaPassThrough)return;
            checkedAlphaPassThrough=passThrough;
            // Recapture restores the plain alpha-mask cutouts, then applies this setting.
            nextCapture=0;nextMultiCursor=0;
        }

        // By Claude (0.41.11): how far in front of a checked mesh the body may lie
        // and still let the brush through (tight clothing the body pokes through).
        private void DrawBodyContactSlider(UiTheme theme)
        {
            float current=BrushSurface.BodyContactDistance*1000f;
            GUILayout.Label(new GUIContent("Brush ignores the body closer than: "+current.ToString("0.0",System.Globalization.CultureInfo.InvariantCulture)+" mm",
                "If the body sticks out through the clothing you are painting by less than this, the brush paints over it anyway. Raise it if tight clothing won't take paint in some spots. Lower it if paint lands where the body should cover it, such as under an arm resting on the torso. Used for single-mesh and multi-mesh painting, and also decides how far the selection grid may show through the body on tight clothing."));
            float value=GUILayout.HorizontalSlider(current,0f,20f,theme.Skin.horizontalSlider,theme.Skin.horizontalSliderThumb);
            value=Mathf.Round(value*2f)/2f;
            if(Mathf.Abs(value-current)<.01f)return;
            BrushSurface.BodyContactDistance=value/1000f;
            // The GPU scene stores this distance per body triangle; rebuild it.
            // (The single-mesh GPU scene notices the change by itself.)
            lastMultiGpuGeometry=null;nextMultiCursor=0;
        }

        // By Claude (0.41.14): the same allowance for every other mesh: unticked
        // clothing and the other checked meshes painted in the same stroke.
        private void DrawMeshContactSlider(UiTheme theme)
        {
            float current=BrushSurface.MeshContactDistance*1000f;
            GUILayout.Label(new GUIContent("Brush ignores other meshes closer than: "+current.ToString("0.0",System.Globalization.CultureInfo.InvariantCulture)+" mm",
                "If another piece of clothing (checked or not) sits on top of the spot you are painting by less than this, the brush paints under it anyway. Raise it if a tight layer lying on top blocks paint in some spots. Lower it if paint lands under clothing that should cover it. Used for single-mesh and multi-mesh painting."));
            float value=GUILayout.HorizontalSlider(current,0f,20f,theme.Skin.horizontalSlider,theme.Skin.horizontalSliderThumb);
            value=Mathf.Round(value*2f)/2f;
            if(Mathf.Abs(value-current)<.01f)return;
            BrushSurface.MeshContactDistance=value/1000f;
            // The GPU scene stores this distance per triangle; rebuild it.
            lastMultiGpuGeometry=null;nextMultiCursor=0;
        }
    }
}
