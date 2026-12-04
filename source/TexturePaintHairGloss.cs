using BodyNormalBaker;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private const string MissingHairGlossUvsMessage =
            "This mesh has no secondary UVs for Hair gloss. Paint the texture in the 2D view.";

        private static bool HairGlossShaderUsesSecondaryUvs(string shader)
        {
            return shader == "xukmi/HairPlus" || shader == "xukmi/HairFrontPlus" ||
                shader == "xukmi/HairPlusReflect" || shader == "xukmi/HairFrontPlusReflect";
        }

        private static bool UsesHairGlossShaderMapping(Material material, string property)
        {
            return property == HairGlossProperty && material && material.shader &&
                HairGlossShaderUsesSecondaryUvs(material.shader.name);
        }

        private static int PaintUvChannel(Material material, string property, int requested)
        {
            if (property == ClothingMaskProperty) return 0;
            return UsesHairGlossShaderMapping(material, property) ? 1 : requested;
        }

        private int ActivePaintUvChannel
        {
            get
            {
                if (mode == ClothingMaskMode) return 0;
                if (mode == HairGlossMode && target)
                    return PaintUvChannel(LookupOriginalMaskMaterial(target, slot), HairGlossProperty, uvChannel);
                return uvChannel;
            }
        }

        private static void CaptureMappedPaintSurface(TexturePaintSurface geometry, Renderer renderer, int index,
            Material material, string property, int requested)
        {
            geometry.MissingHairGlossUvs = false;
            geometry.UvChannel = PaintUvChannel(material, property, requested);
            if (!UsesHairGlossShaderMapping(material, property))
            {
                geometry.RememberUnshiftedUvs(null);
                geometry.Capture(renderer, index);
                return;
            }

            geometry.Capture(renderer, index, delegate(MeshData data)
            {
                if (data == null || data.Positions == null) return;
                if (data.UV1 == null || data.UV1.Length != data.Positions.Length)
                {
                    // Keep the document and direct 2D painting available. Spatial
                    // tools must not project Hair gloss to primary UVs.
                    geometry.MissingHairGlossUvs = true;
                    geometry.RememberUnshiftedUvs(null);
                    geometry.UvChannel = 0;
                    return;
                }
                geometry.RememberUnshiftedUvs(data.UV1);
                ApplyHairGlossPhase(data, material);
            });
        }

        private static string HairGlossSourceProblem(Texture image)
        {
            if (!image) return "This material has no assigned Hair gloss texture.";
            if (!(image is Texture2D || image is RenderTexture))
                return "This Hair gloss image cannot be read for painting.";
            if (image.width < 1 || image.height < 1 || image.width > 4096 || image.height > 4096)
                return "Hair gloss textures need to be between 1 and 4096 pixels per side.";
            return null;
        }

        private bool HasWorkingHairGloss(Renderer piece, int index, Texture source)
        {
            return piece && ExistingMultiEntry(MultiDocumentKey(piece, index, HairGlossProperty), source) != null;
        }

        private bool SupportsPaintMode(Material material, Renderer piece, int index, int paintMode)
        {
            if (paintMode >= FirstCustomTextureMode)
                return paintMode < Properties.Count && CustomMultiSlotProblem(material, Properties[paintMode]) == null;
            if (paintMode == ClothingMaskMode)
                return MultiMaskProblem(MultiMaskBinding(piece, index, material)) == null;
            if (!material || !material.HasProperty(Properties[paintMode])) return false;
            if (paintMode != HairGlossMode) return true;
            Texture source = AssignedPaintTexture(material, HairGlossProperty);
            return source ? HairGlossSourceProblem(source) == null : HasWorkingHairGloss(piece, index, source);
        }
    }
}
