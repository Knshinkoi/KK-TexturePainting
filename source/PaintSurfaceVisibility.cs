using UnityEngine;
using UnityEngine.Rendering;

namespace ClothingFitPreview
{
    internal static class PaintSurfaceVisibility
    {
        internal static bool DrawsPaintSurface(ShadowCastingMode mode, string shaderName)
        {
            // Koikatsu's shadow proxy can report an ordinary opaque render queue.
            return mode != ShadowCastingMode.ShadowsOnly && shaderName != "Shader Forge/shadowcast";
        }

        internal static bool DrawsPaintSurface(Renderer renderer, Material material)
        {
            if (!material) return false;
            var shader = material.shader;
            return DrawsPaintSurface(renderer.shadowCastingMode, shader ? shader.name : null);
        }
    }
}
