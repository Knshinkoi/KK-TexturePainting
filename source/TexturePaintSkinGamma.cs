using System;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintDocument
    {
        // Both lookup functions use byte-scale floats. RGB intermediates stay
        // fractional across layers. The linear-light tables are only initialized
        // for texture stacks that actually contain a linear skin component.
        private static class SkinGamma
        {
            internal static readonly float[] Linear = new float[256];
            internal static readonly float[] Srgb = new float[8193];

            static SkinGamma()
            {
                for (int i = 0; i < Linear.Length; i++)
                {
                    double v = i / 255.0;
                    Linear[i] = (float)(255 * (v <= .04045 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4)));
                }
                for (int i = 0; i < Srgb.Length; i++)
                {
                    double v = i / (double)(Srgb.Length - 1);
                    Srgb[i] = (float)(255 * (v <= .0031308 ? 12.92 * v : 1.055 * Math.Pow(v, 1 / 2.4) - .055));
                }
            }
        }

        internal static float SkinLinearValue(float value)
        {
            if (value <= 0) return 0;
            if (value >= 255) return 255;
            int i = (int)value;
            var table = SkinGamma.Linear;
            return table[i] + (table[i+1] - table[i]) * (value - i);
        }

        internal static float SkinSrgbValue(float linear)
        {
            if (linear <= 0) return 0;
            if (linear >= 255) return 255;
            var table = SkinGamma.Srgb;
            float position = linear * ((table.Length - 1) / 255f);
            int i = (int)position;
            if (i >= table.Length - 1) return 255;
            return table[i] + (table[i+1] - table[i]) * (position - i);
        }

        private static float SkinMix(float below, float paint, float weight)
        {
            if (weight <= 0 || below == paint) return below;
            if (weight >= 1) return paint;
            float background = SkinLinearValue(below);
            return SkinSrgbValue(background + (SkinLinearValue(paint) - background) * weight);
        }

        private static void BlendSkinRgb(ref float r, ref float g, ref float b, float sr, float sg, float sb,
            float redWeight, float greenWeight, float blueWeight)
        {
            r = SkinMix(r, sr, redWeight);
            g = SkinMix(g, sg, greenWeight);
            b = SkinMix(b, sb, blueWeight);
        }

        // Shared by masked composition and Clone's source sampler.
        private static void BlendPaintRgb(TexturePaintLayer layer, ref float r, ref float g, ref float b,
            float sr, float sg, float sb, float wr, float wg, float wb)
        {
            if (layer.UsesLinearSkinBlend)
            {
                BlendSkinRgb(ref r, ref g, ref b, sr, sg, sb, wr, wg, wb);
                return;
            }
            if (layer.Blend != 0)
            {
                sr = BlendChannel(layer.Blend, r, sr);
                sg = BlendChannel(layer.Blend, g, sg);
                sb = BlendChannel(layer.Blend, b, sb);
            }
            r += (sr-r)*wr;
            g += (sg-g)*wg;
            b += (sb-b)*wb;
        }
    }
}
