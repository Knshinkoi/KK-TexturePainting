using System;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.281): the body's alpha mask (the yellow, green and black image that hides skin under a top).
    // Material Editor records it but skips it when a card loads (its CheckBlacklist), and Overlay Mods replaces
    // every image put in that slot with its own body mask. That body mask is saved with the outfit, so it is
    // where a painted one has to go.
    internal static class BodyMaskOverlay
    {
        private const BindingFlags Members = BindingFlags.Instance | BindingFlags.Public;
        private const string Id = "BodyMask"; // KoiClothesOverlayX.MaskKind
        private static readonly MethodInfo Read = ReleasedColorMaskSource.Controller == null ? null :
            ReleasedColorMaskSource.Controller.GetMethod("GetOverlayTex", Members, null, new[] { typeof(string), typeof(bool) }, null);
        private static readonly PropertyInfo Image = Read == null ? null : Read.ReturnType.GetProperty("Texture", Members);
        private static readonly Regex Body = new Regex(@"^c[mf]_m_body(\.MECopy\d+)?$");

        internal static bool Available { get { return Read != null && Image != null && Image.CanWrite && Image.PropertyType == typeof(Texture2D); } }

        // The same names Material Editor leaves out.
        internal static bool KeptOutOfMaterialEditor(string property, string material)
        { return string.Equals(property, "_AlphaMask", StringComparison.OrdinalIgnoreCase) && material != null && Body.IsMatch(material); }
        // Overlay Mods fills only the body's own material, not copies of it.
        internal static bool Accepts(string material) { return Available && material.IndexOf(".MECopy", StringComparison.Ordinal) < 0; }

        // Overlay Mods owns the returned image from here on and destroys it when it is replaced.
        internal static Texture2D Store(ChaControl who, Texture2D finished)
        {
            var controller = Available ? who.GetComponent(ReleasedColorMaskSource.Controller) : null;
            if (!controller) throw new IOException("Overlay Mods is not ready on this character.");
            object record = Read.Invoke(controller, new object[] { Id, true });
            if (record == null) throw new IOException("Overlay Mods has no body mask slot for this outfit.");
            var image = new Texture2D(finished.width, finished.height, TextureFormat.RGBA32, false);
            try
            {
                image.LoadRawTextureData(finished.GetRawTextureData());
                image.Apply(false, false);
                Image.SetValue(record, image, null); // also stores the PNG that is saved with the card
            }
            catch { UnityEngine.Object.Destroy(image); throw; }
            return image;
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        // Show the new mask at once. Reloading the clothes would replace the meshes that are still being sent.
        private Texture2D SendBodyMask(SendSlot group, Texture2D finished)
        {
            Texture2D image = BodyMaskOverlay.Store(character, finished);
            if (character.customMatBody) character.customMatBody.SetTexture(group.Property, image);
            foreach (var member in group.Members)
            {
                var live = member.Texture.Edit.Renderer.sharedMaterials;
                int index = member.Texture.Edit.Slot;
                if (index < live.Length && live[index] && live[index] != character.customMatBody) live[index].SetTexture(group.Property, image);
            }
            return image;
        }

        private static bool SendsBodyMask(SendPlan plan)
        {
            foreach (var group in plan.Slots.Values) if (group.BodyMask) return true;
            return false;
        }

        private string BodyMaskSentNote(SendPlan plan)
        {
            if (!SendsBodyMask(plan)) return "";
            bool top = character && character.objClothes != null && character.objClothes.Length > 0 && character.objClothes[0];
            return BodyMaskNote(top);
        }
        internal static string BodyMaskNote(bool topWorn)
        {
            return " The body alpha mask went to Overlay Mods instead, as this outfit's body mask, because Material Editor does not save it." +
                (topWorn ? "" : " The game uses it while a top is worn.");
        }
    }
}
