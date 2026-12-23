using System;
using System.Collections.Generic;
using BodyNormalBaker;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        // The UV tools operate on a material's usual maps plus the custom properties
        // opened on it in this project. A guide read by name creates no edit.
        private List<int> UvMapModes(Material material, Renderer piece, int index)
        {
            var result = new List<int>(RoomModes);
            foreach (var record in namedTextures.Values)
            {
                var edit = record.Edit;
                string property = record.Info.Property;
                if (record.CleanupHidden || edit == null || edit.Document == null || !edit.Renderer || !IsCustomTextureProperty(property)) continue;
                bool direct = edit.Renderer == piece && edit.Slot == index;
                if (!direct)
                {
                    if (!material.HasProperty(property)) continue;
                    var source = AssignedPaintTexture(material, property);
                    var opened = MultiOriginalMaterial(edit.Renderer, edit.Slot);
                    if (!source || !opened || !SameMaterialDestination(piece, material, edit.Renderer, opened) ||
                        !SameSharedImage(source, AssignedPaintTexture(opened, property), property)) continue;
                }
                int id = RegisterCustomTextureMode(property);
                if (!result.Contains(id)) result.Add(id);
            }
            return result;
        }

        private static int UvMapChannel(Material material, int mapMode, int requested)
        {
            string property = Properties[mapMode];
            // Unity Standard can bind its detail textures to an explicitly different UV set.
            if (mapMode >= FirstCustomTextureMode && material.shader &&
                (material.shader.name == "Standard" || material.shader.name == "Standard (Specular setup)") &&
                (property == "_DetailAlbedoMap" || property == "_DetailNormalMap") && material.HasProperty("_UVSec"))
                return material.GetFloat("_UVSec") == 1f ? 1 : 0;
            return PaintUvChannel(material, property, requested);
        }

        private void CheckUvCustomMap(Material material, Renderer piece, int slotIndex, int mapMode)
        {
            string property = Properties[mapMode];
            string problem = CustomMultiSlotProblem(material, property);
            if (problem != null) throw new InvalidOperationException(piece.name + ": " + problem);
            Texture image = AssignedPaintTexture(material, property);
            var edit = ExistingMultiEntry(MultiDocumentKey(piece, slotIndex, property), image);
            if (edit != null && (edit.MissingImageBlocked || !string.IsNullOrEmpty(edit.SourceError)))
                throw new InvalidOperationException("Reopen " + Modes[mapMode] + " on " + piece.name + " and resolve the changed image before moving its pixels.");
            Vector2 scale = material.GetTextureScale(property), offset = material.GetTextureOffset(property);
            if (!NormalMath.Finite(scale.x) || !NormalMath.Finite(scale.y) || !NormalMath.Finite(offset.x) || !NormalMath.Finite(offset.y) ||
                Mathf.Abs(scale.x) < 1e-6f || Mathf.Abs(scale.y) < 1e-6f ||
                (image && image.wrapMode != TextureWrapMode.Clamp && image.wrapMode != TextureWrapMode.Repeat)) // By Claude (0.50.275): the slot can be empty
                throw new InvalidOperationException(Modes[mapMode] + " on " + piece.name + " needs valid texture tiling, offset and Repeat or Clamp wrapping to move its pixels.");
        }
    }
}
