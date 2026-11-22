using System;

namespace ClothingFitPreview
{
    internal static class TextureFillDetail
    {
        // Color blending keeps the backdrop's brightness while using the fill
        // hue/saturation. ClipColor follows the W3C compositing color-blend rule.
        // Work in byte units and keep the same operation order in the GPU shader.
        // https://www.w3.org/TR/compositing-1/#blendingnonseparable
        internal static uint Blend(uint color, uint backdrop, float strength)
        {
            if (strength <= 0) return color;
            strength = Math.Min(1, strength);
            float red = color & 255, green = (color >> 8) & 255, blue = (color >> 16) & 255;
            float light = (30 * (backdrop & 255) + 59 * ((backdrop >> 8) & 255) + 11 * ((backdrop >> 16) & 255)) / 100f;
            float difference = light - (30 * red + 59 * green + 11 * blue) / 100f;
            float r = red + difference, g = green + difference, b = blue + difference;
            float minimum = Math.Min(r, Math.Min(g, b)), maximum = Math.Max(r, Math.Max(g, b));
            if (minimum < 0)
            {
                float factor = light / (light - minimum);
                r = light + (r - light) * factor;
                g = light + (g - light) * factor;
                b = light + (b - light) * factor;
            }
            if (maximum > 255)
            {
                float factor = (255 - light) / (maximum - light);
                r = light + (r - light) * factor;
                g = light + (g - light) * factor;
                b = light + (b - light) * factor;
            }
            return (color & 0xff000000u) | Round(red + (r - red) * strength) |
                (Round(green + (g - green) * strength) << 8) | (Round(blue + (b - blue) * strength) << 16);
        }
        private static uint Round(float value) { return (uint)Math.Max(0, Math.Min(255, (int)(value + .5f))); }
    }
}
