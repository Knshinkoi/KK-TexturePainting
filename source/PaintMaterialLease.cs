using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // Material Editor can address the renderer's private display copy while painting.
    // Compare what we last assigned with what is actually there before our next write.
    internal sealed class PaintMaterialLease
    {
        private static readonly string[] BuiltInProps = { "_MainTex", "_AlphaMask", "_LineMask", "_DetailMask", "_ColorMask", "_overtex1", "_NormalMap", "_NormalMapDetail", TexturePaintingPanel.HairGlossProperty };
        private readonly string[] Props;
        private readonly Texture[] displayed, sources;
        private readonly Vector2[] scales, offsets;
        private readonly Material source, display;
        private static readonly string[] SynchronizedFloats = { "_Cutoff", "_Alpha", "_alpha_a", "_alpha_b", "_AlphaOptionCutoff", "_AlphaOptionZWrite", "_Mode", "_SrcBlend", "_DstBlend", "_ZWrite", "_SpeclarHeight", "_SpecularHeightInvert" };
        private readonly float[] floatState = new float[SynchronizedFloats.Length];
        private int queue;
        private Shader shader;

        internal PaintMaterialLease(Material real, Material temporary) : this(real, temporary, null) {}

        internal PaintMaterialLease(Material real, Material temporary, IEnumerable<string> custom)
        {
            var properties = new List<string>(BuiltInProps);
            if (custom != null)
                foreach (string property in custom)
                    if (real.HasProperty(property) && !properties.Contains(property)) properties.Add(property);
            Props=properties.ToArray();
            displayed=new Texture[Props.Length];
            sources=new Texture[Props.Length];
            scales=new Vector2[Props.Length];
            offsets=new Vector2[Props.Length];
            source=real; display=temporary; Snapshot();
        }
        private void Snapshot()
        {
            shader=source.shader; queue=source.renderQueue;
            for(int i=0;i<SynchronizedFloats.Length;i++)
                if(source.HasProperty(SynchronizedFloats[i]))floatState[i]=source.GetFloat(SynchronizedFloats[i]);
            for(int i=0;i<Props.Length;i++)
            {
                string p=Props[i];
                sources[i]=source.HasProperty(p)?source.GetTexture(p):null;
                displayed[i]=display.HasProperty(p)?display.GetTexture(p):null;
                if(source.HasProperty(p)){scales[i]=source.GetTextureScale(p);offsets[i]=source.GetTextureOffset(p);}
            }
        }
        internal void Bind(string p,Texture image)
        {
            if(!display || !display.HasProperty(p))return;
            int i=Array.IndexOf(Props,p);
            Texture current=display.GetTexture(p);
            if(i<0 || shader!=display.shader || current!=displayed[i])return;
            if(current!=image)display.SetTexture(p,image);
            displayed[i]=image;
        }

        internal void RepairDetachedCopy(Material copy)
        {
            if(!copy || copy==source || copy==display || !source)return;
            for(int i=0;i<Props.Length;i++)
            {
                string p=Props[i];
                if(displayed[i] && displayed[i]!=sources[i] && copy.HasProperty(p) && copy.GetTexture(p)==displayed[i])
                    copy.SetTexture(p,source.HasProperty(p)?source.GetTexture(p):null);
            }
            if(display && (copy.name==display.name || copy.name==display.name+" (Instance)"))
                copy.name=source.name;
        }

        internal void Synchronize()
        {
            if(!display || !source)return;
            if(shader!=source.shader || shader!=display.shader)
            {
                // Prefer the real slot if both changed. If the change landed on our
                // display copy, transfer Material Editor's new shader and its settings.
                if(shader==source.shader)
                {
                    var previous=new Texture[Props.Length];
                    for(int i=0;i<Props.Length;i++)if(source.HasProperty(Props[i]))previous[i]=source.GetTexture(Props[i]);
                    source.shader=display.shader;
                    source.CopyPropertiesFromMaterial(display);
                    for(int i=0;i<Props.Length;i++)
                        if(displayed[i]!=sources[i] && source.HasProperty(Props[i]) && source.GetTexture(Props[i])==displayed[i])
                            source.SetTexture(Props[i],previous[i]);
                }
                display.shader=source.shader;
                display.CopyPropertiesFromMaterial(source);
                Snapshot();
                return;
            }
            // Preserve actual edits to rendering settings on either side of the clone.
            int displayQueue=display.renderQueue, sourceQueue=source.renderQueue;
            if(displayQueue!=queue && sourceQueue==queue){source.renderQueue=displayQueue;sourceQueue=displayQueue;}
            else if(displayQueue!=sourceQueue)display.renderQueue=sourceQueue;
            queue=sourceQueue;
            for(int i=0;i<SynchronizedFloats.Length;i++)
            {
                string key=SynchronizedFloats[i];if(!source.HasProperty(key))continue;
                float real=source.GetFloat(key),shown=display.GetFloat(key);
                if(shown!=floatState[i] && real==floatState[i]){source.SetFloat(key,shown);real=shown;}
                else if(shown!=real)display.SetFloat(key,real);
                floatState[i]=real;
            }
            for(int i=0;i<Props.Length;i++)
            {
                string p=Props[i];
                if(!source.HasProperty(p) || !display.HasProperty(p))continue;
                Texture observed=display.GetTexture(p), original=source.GetTexture(p);
                if(observed!=displayed[i] && original==sources[i])
                {
                    source.SetTexture(p,observed); original=observed;
                }
                if(displayed[i]==sources[i] || observed!=displayed[i])
                {
                    if(observed!=original)display.SetTexture(p,original);
                    displayed[i]=original;
                }
                sources[i]=original;
                Vector2 ds=display.GetTextureScale(p), ss=source.GetTextureScale(p);
                Vector2 delta=display.GetTextureOffset(p), off=source.GetTextureOffset(p);
                if(ds!=scales[i] && ss==scales[i]){source.SetTextureScale(p,ds);ss=ds;}
                if(delta!=offsets[i] && off==offsets[i]){source.SetTextureOffset(p,delta);off=delta;}
                if(ss!=ds)display.SetTextureScale(p,ss);
                if(off!=delta)display.SetTextureOffset(p,off);
                scales[i]=ss;offsets[i]=off;
            }
        }
    }
}
