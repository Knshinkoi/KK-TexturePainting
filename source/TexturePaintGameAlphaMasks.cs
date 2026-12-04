using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.174): Koikatsu's own undress alpha masks. When it loads a top's parts, the game
    // puts its inner, bra or body alpha mask (from the item list, for the half-undressed states) on
    // each affected mesh's own material copy (renderer.material). Two meshes that share one material
    // in Material Editor can then show the custom mask on one and the game's mask on the other. The
    // game's mask is a state, not a picture the user chose, so it never splits a shared texture,
    // never becomes the base of an edit and never replaces it.
    internal sealed partial class TexturePaintingPanel
    {
        private const BindingFlags GameMaskFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly PropertyInfo GameBraAlphaMask = typeof(ChaControl).GetProperty("texBraAlphaMask", GameMaskFlags);
        private static readonly PropertyInfo GameBodyAlphaMask = typeof(ChaControl).GetProperty("texBodyAlphaMask", GameMaskFlags);

        private Texture ReadGameAlphaMask(PropertyInfo property)
        {
            if (property == null || !character) return null;
            try { return property.GetValue(character, null) as Texture; }
            catch (Exception) { return null; }
        }

        // One of the character's current undress alpha masks, shown in an alpha mask slot.
        private bool GameAlphaMask(Texture texture, string property)
        {
            if (!texture || !character || !string.Equals(property, "_AlphaMask", StringComparison.OrdinalIgnoreCase)) return false;
            return texture == character.texInnerAlphaMask || texture == ReadGameAlphaMask(GameBraAlphaMask) || texture == ReadGameAlphaMask(GameBodyAlphaMask);
        }

        // By Claude (0.50.175): one of this plugin's own temporary images (live paint preview, placement,
        // padding, guides…). A mesh can end up holding one in a material copy the plugin did not make
        // (user report: o_inner_a showed "CF private texture painting preview"). It is never a real image.
        internal static bool OwnPreviewImage(Texture texture)
        {
            if (!texture) return false;
            string name = texture.name ?? "";
            return name.StartsWith("CF ", StringComparison.Ordinal) || name.StartsWith("Clothing Fit", StringComparison.Ordinal) ||
                name.StartsWith("Texture Painting", StringComparison.Ordinal) || name.StartsWith("TP ", StringComparison.Ordinal);
        }

        // Not a picture the user chose: the game's undress mask or one of our own temporary images.
        private bool PlaceholderImage(Texture texture, string property)
        {
            return OwnPreviewImage(texture) || GameAlphaMask(texture, property);
        }

        // Two slots show the same image for sharing purposes: the same texture, or one of them only
        // shows a placeholder (the game's undress mask, or our own temporary image) for now.
        private bool SameSharedImage(Texture first, Texture second, string property)
        {
            return first == second || PlaceholderImage(first, property) || PlaceholderImage(second, property);
        }

        // By Claude (0.50.177): RepairStrayPreviewCopies (0.50.175) was removed. Writing the real image back
        // into material copies the plugin does not own, at every source check, fought the preview and made
        // the model blink. Our temporary images stay placeholders; closing the edits cleans such copies.

        // When the mesh being opened shows a placeholder (the game's mask, or since 0.50.175 one of our
        // temporary images), start from the real image another mesh of the same Material Editor material shows.
        private Texture CustomAlphaMaskFromSiblings(Renderer piece, int index, Material material, string property, Texture input)
        {
            if (!PlaceholderImage(input, property) || !piece || !material) return input;
            var owner = ProjectOwner(piece);
            if (owner == null || !owner.Root) return input;
            foreach (var other in owner.Root.GetComponentsInChildren<Renderer>(true))
            {
                if (!other || !OwnsPaintTransform(other.transform)) continue;
                int count = other.sharedMaterials.Length;
                for (int i = 0; i < count; i++)
                {
                    if (other == piece && i == index) continue;
                    Material otherMaterial = MultiOriginalMaterial(other, i);
                    if (!otherMaterial || !otherMaterial.HasProperty(property)) continue;
                    Texture image = AssignedPaintTexture(otherMaterial, property);
                    if (!image || PlaceholderImage(image, property)) continue;
                    if (SameMaterialDestination(piece, material, other, otherMaterial)) return image;
                }
            }
            return input;
        }

        // For the pause message: which image a mesh shows.
        private string DescribeSharedImage(Renderer piece, int index, Texture image, string property)
        {
            string name = !image ? "no image" : "\"" + (string.IsNullOrEmpty(image.name) ? "unnamed" : image.name) + "\" (" + image.width + " × " + image.height + ")";
            return (piece ? piece.name : "a mesh") + " · Slot " + (index + 1) + " shows " + name +
                (GameAlphaMask(image, property) ? ", the game's undress mask" : OwnPreviewImage(image) ? ", this plugin's own preview" : "");
        }

        // The meshes of this shared document that now show a different image, described for the message;
        // null when they still share one image.
        private string SharedSourceDifference(DocumentEntry watched, string property, Texture input)
        {
            if (property == ClothingMaskProperty || !PaintRoot) return null;
            var differ = new List<string>();
            foreach (var entry in documents.Values)
            {
                if (entry == watched || entry.Document != watched.Document || !entry.Renderer ||
                    (entry.Renderer == watched.Renderer && entry.Slot == watched.Slot) ||
                    !OwnsPaintTransform(entry.Renderer.transform)) continue;
                Texture other = AssignedPaintTexture(LookupOriginalMaskMaterial(entry.Renderer, entry.Slot), property);
                if (!SameSharedImage(other, input, property)) differ.Add(DescribeSharedImage(entry.Renderer, entry.Slot, other, property));
            }
            if (differ.Count == 0) return null;
            return DescribeSharedImage(watched.Renderer, watched.Slot, input, property) + "; " + string.Join("; ", differ.ToArray());
        }
    }
}
