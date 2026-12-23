using System;
using UnityEngine;
namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintDocument
    {
        internal bool IsNormalMap
        {
            get
            {
                return Property == "_NormalMap" || Property == "_NormalMapDetail";
            }
        }
        internal byte[] NormalBefore;
        // By Claude (0.43.19): kept between strokes; counted in EstimatedBytes.
        private byte[] normalBeforeSpare;
        private void KeepNormalSpare()
        {
            if (NormalBefore != null && NormalBefore != Composite) normalBeforeSpare = NormalBefore;
            NormalBefore = null;
        }
        internal int NormalAction; internal float Relief = .35f; internal bool RoundedRelief = true, ImageRelief, NormalLinear;
    }
    internal static class NormalPaintMath
    {
        private static float Decode(float g, bool linear)
        {
            return linear ? (g <= .04045f ? g / 12.92f : (float)Math.Pow((g + .055f) / 1.055f, 2.4)) : g;
        }
        private static float Encode(float g, bool linear)
        {
            return linear ? (g <= .0031308f ? g * 12.92f : 1.055f * (float)Math.Pow(g, 1 / 2.4) - .055f) : g;
        }
        internal static void FillFlat(byte[] pixels, bool linear)
        {
            byte green = (byte)Mathf.RoundToInt(Encode(.5f, linear) * 255);
            for (int i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = pixels[i + 2] = 255;
                pixels[i + 1] = green;
                pixels[i + 3] = 128;
            }
        }
        // By Claude (0.43.69): key = the value a stroke uses to decide which dab wins at a texel
        // (the highest). For signed relief brushes that is the brush outline, not the signed
        // height, so sunken detail is not thrown away.
        internal static float Height(Vector2 p, TextureBrushShape shape, float footprint, float soft, bool rounded, bool shading, bool key = false)
        {
            float distance = shape == null ? p.magnitude : Mathf.Max(Mathf.Abs(p.x), Mathf.Abs(p.y));
            if (distance >= 1)
                return 0;
            float h = shape == null && rounded ? Mathf.Sqrt(Mathf.Max(0, 1 - distance * distance)) :
                shape == null && soft > .001f && BrushFalloff.Custom ? BrushFalloff.Weight(Mathf.Clamp01((distance - (1 - Mathf.Max(.02f, soft))) / Mathf.Max(.02f, soft))) : 1 - Mathf.SmoothStep(0, 1, Mathf.Clamp01((distance - (1 - Mathf.Max(.02f, soft))) / Mathf.Max(.02f, soft)));
            if (shape != null)
            {
                var f = shape.PrepareFilter(footprint);
                if (shading && shape.HasColors)
                {
                    byte r, g, b;
                    float alpha = f.SampleColor(p.x, p.y, out r, out g, out b);
                    float brightness = (r * .2126f + g * .7152f + b * .0722f) / 255;
                    // Signed relief: 0.5 is the surface level, up and down from there.
                    if (shape.SignedRelief) h *= key ? alpha : alpha * (brightness * 2f - 1f);
                    else h *= alpha * brightness;
                }
                else
                    h *= f.Sample(p.x, p.y);
            }
            return h;
        }
        internal static Color32 Color(TexturePaintDocument doc, int pixel, Vector2 local, Vector2 dx, Vector2 dy, TextureBrushShape shape, float footprint, float softness, Vector2? heightGradient = null)
        {
            byte[] before = doc.NormalBefore ?? doc.Composite;
            int at = pixel * 4;
            if (doc.NormalAction >= 2)
                return AddSlope(before, at, 0, 0, doc.NormalLinear,
                    doc.NormalAction == 2 ? 1 + doc.Relief : Mathf.Max(0, 1 - doc.Relief));
            const float e = .01f;
            float gx = (Height(local + dx * e, shape, footprint, softness, doc.RoundedRelief, doc.ImageRelief) - Height(local - dx * e, shape, footprint, softness, doc.RoundedRelief, doc.ImageRelief)) / (2 * e);
            float gy = (Height(local + dy * e, shape, footprint, softness, doc.RoundedRelief, doc.ImageRelief) - Height(local - dy * e, shape, footprint, softness, doc.RoundedRelief, doc.ImageRelief)) / (2 * e);
            Vector2 gradient = (heightGradient ?? new Vector2(gx, gy)) * doc.Relief * (doc.NormalAction == 1 ? 1 : -1);
            return AddSlope(before, at, gradient.x, gradient.y, doc.NormalLinear);
        }

        internal static Color32 AddSlope(byte[] before, int at, float dx, float dy, bool linear, float multiplier = 1)
        {
            float x = before[at + 3] / 255f * 2 - 1, y = Decode(before[at + 1] / 255f, linear) * 2 - 1;
            float z = Mathf.Sqrt(Mathf.Max(.0001f, 1 - x * x - y * y));
            var slope = new Vector2(x / z * multiplier + dx, y / z * multiplier + dy);
            var normal = new Vector3(slope.x, slope.y, 1).normalized;
            return new Color32(255, (byte)Mathf.RoundToInt(Encode(normal.y * .5f + .5f, linear) * 255), 255, (byte)Mathf.RoundToInt((normal.x * .5f + .5f) * 255));
        }
    }
}
