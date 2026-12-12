using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.234): which textures "Copy texture to moved UVs" goes to.
    //   Blank working textures (an empty slot opened from its tab: no image on the material and
    //   untouched layers, the same test as "Remove textures with no edits") are left out.
    //   A texture whose own tiling and offset put the moved island completely outside its image
    //   (and that does not repeat) is left out and named; the other textures are still copied.
    internal static partial class UvTextureCopy
    {
        // Null when the moved faces land on the image; otherwise why they do not, in plain words.
        // Mirrors BuildMap: a non-repeating texture clips the island's box to the image.
        internal static string MissesImage(int width, int height, Vector2 scale, Vector2 offset, bool repeat,
            Vector2[] after, int[] triangles, List<int> moved)
        {
            if (width < 1 || height < 1 || after == null || triangles == null || moved == null || moved.Count == 0) return null;
            if (Mathf.Abs(scale.x) < 1e-6f || Mathf.Abs(scale.y) < 1e-6f)
                return "its tiling is zero" + TilingText(scale, offset);
            if (repeat) return null;
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            foreach (int t in moved)
                for (int k = 0; k < 3; k++)
                {
                    int index = t + k;
                    if (index < 0 || index >= triangles.Length || triangles[index] < 0 || triangles[index] >= after.Length) return null;
                    Vector2 p;
                    try { p = Pixel(after[triangles[index]], scale, offset, width, height); }
                    catch (InvalidOperationException) { return null; } // BuildMap reports these itself
                    minX = Mathf.Min(minX, p.x); minY = Mathf.Min(minY, p.y); maxX = Mathf.Max(maxX, p.x); maxY = Mathf.Max(maxY, p.y);
                }
            if (minX > maxX) return null;
            int x0 = Math.Max(0, Mathf.FloorToInt(minX) - Padding - 1), y0 = Math.Max(0, Mathf.FloorToInt(minY) - Padding - 1);
            int x1 = Math.Min(width - 1, Mathf.CeilToInt(maxX) + Padding + 1), y1 = Math.Min(height - 1, Mathf.CeilToInt(maxY) + Padding + 1);
            if (x1 >= x0 && y1 >= y0) return null;
            return "the new spot is outside this texture with its tiling" + TilingText(scale, offset);
        }

        private static string TilingText(Vector2 scale, Vector2 offset)
        {
            var c = CultureInfo.InvariantCulture;
            string text = ", Scale " + scale.x.ToString("0.###", c) + " x " + scale.y.ToString("0.###", c);
            if (offset != Vector2.zero) text += ", Offset " + offset.x.ToString("0.###", c) + " x " + offset.y.ToString("0.###", c);
            return text;
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        // True when this slot's working texture has no real edits (or there is none).
        private bool BlankUvCopySlot(string documentKey)
        {
            DocumentEntry entry;
            if (documentKey == null || !documents.TryGetValue(documentKey, out entry)) return true;
            foreach (var record in namedTextures.Values)
                if (record.Edit == entry) return !HasMeaningfulTextureEdit(record);
            return false; // not a project texture we can judge: keep it, as before
        }

        // Called with the texture just opened (document, surface): null when the moved island lands on it.
        private string MovedIslandMissesTexture(Vector2[] after, int[] faces, List<int> moved)
        {
            if (document == null || surface == null) return null;
            if (UsesHairGlossShaderMapping(SourceMaterial(), document.Property)) return null; // own mapping, checked when copying
            return UvTextureCopy.MissesImage(document.Width, document.Height, surface.Scale, surface.Offset, surface.Repeat,
                after, faces, moved);
        }

        // The hover of "Copy texture to moved UVs": the textures it will copy onto.
        private string UvCopyTargetsText()
        {
            if (!target || !uvEditActive) return "";
            List<int> modes;
            try { modes = UvCopyModes(SourceMaterial(), uvEditChannel, target, slot); }
            catch (Exception) { return ""; }
            if (modes.Count == 0) return " Nothing to copy onto: this material has no texture images or edits on this UV set.";
            var names = new List<string>();
            foreach (int m in modes) if (m >= 0 && m < Modes.Count) names.Add(Modes[m]);
            return " Copies onto: " + string.Join(", ", names.ToArray()) +
                ". Empty slots you only opened are left out, and so is a texture whose tiling puts the new spot outside its image (the message names it).";
        }
    }
}
