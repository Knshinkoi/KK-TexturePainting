using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using ExtensibleSaveFormat;
using KKAPI.Chara;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.162): UV editing for hair and accessories.
    // Hair belongs to the character, like the body and face, but the card keeps
    // it in a section of its own. Its edits are stored on that hair section so
    // Maker's Hair load toggle carries them. KKAPI has helpers only for the body
    // and face sections; these do the same on the hair section: read and write
    // the card KKAPI targets, and also Maker's own copy when that is another file.
    // Accessories belong to the outfit and use the keys their painted normals use.
    public sealed partial class ClothingUvController
    {
        private const string HairPartPrefix = "hair|";
        private static readonly MethodInfo ExtDataTarget = typeof(CharaCustomFunctionController).GetMethod(
            "GetExtDataTargetChaFile", BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(bool) }, null);

        private ChaFile HairDataFile(bool write)
        {
            ChaFile file = null;
            if (ExtDataTarget != null)
            {
                try { file = ExtDataTarget.Invoke(this, new object[] { write }) as ChaFile; }
                catch (TargetInvocationException) { file = null; }
            }
            return file ?? ChaFileControl;
        }

        private PluginData GetHairExtData()
        {
            var file = HairDataFile(false);
            if (file == null || file.custom == null || file.custom.hair == null) return null;
            PluginData data;
            return file.custom.hair.TryGetExtendedDataById(ExtendedDataId, out data) ? data : null;
        }

        private void SetHairExtData(PluginData data)
        {
            var file = HairDataFile(true);
            if (file == null || file.custom == null || file.custom.hair == null)
                throw new InvalidOperationException("The character's hair data is not loaded yet.");
            file.custom.hair.SetExtendedDataById(ExtendedDataId, data);
            ChaFile own = ChaFileControl;
            if (own != null && !ReferenceEquals(own, file) && own.custom != null && own.custom.hair != null)
                own.custom.hair.SetExtendedDataById(ExtendedDataId, data);
        }

        private static bool IsHairKey(string key) { return key.StartsWith(HairPartPrefix, StringComparison.Ordinal); }

        // The hair slot (back, front, side or extension) whose object holds this mesh, or -1.
        private static int HairSlot(ChaControl character, Renderer renderer)
        {
            if (!character || !renderer || character.objHair == null || !renderer.transform.IsChildOf(character.transform)) return -1;
            for (Transform t = renderer.transform; t && t != character.transform; t = t.parent)
            {
                if (t.name.StartsWith("Highlight_", StringComparison.OrdinalIgnoreCase) ||
                    t.name.StartsWith("CF Highlight", StringComparison.OrdinalIgnoreCase)) return -1;
                for (int i = 0; i < character.objHair.Length; i++)
                    if (character.objHair[i] && t == character.objHair[i].transform) return i;
            }
            return -1;
        }

        internal static bool IsHairPiece(ChaControl character, Renderer renderer)
        {
            if (HairSlot(character, renderer) < 0) return false;
            foreach (Transform fit in RuntimeGuards.FitRoots(character)) if (renderer.transform.IsChildOf(fit)) return false;
            return true;
        }

        // A mesh of an equipped accessory (also one another plugin parented below the body or head).
        internal static bool IsAccessoryPiece(ChaControl character, Renderer renderer)
        {
            return character && renderer && IsNormalTargetHierarchy(character, renderer) &&
                AccessoryNormalRoot(character, renderer, AccessoryNormalRoots(character)) != null;
        }

        // The asset identity keeps two hairstyles in the same slot apart; the topology
        // hash added by callers rejects any mesh whose triangles differ.
        private static string HairRendererKey(ChaControl character, Renderer renderer)
        {
            int slot = HairSlot(character, renderer);
            var file = character.fileHair;
            if (slot < 0 || file == null || file.parts == null || slot >= file.parts.Length || file.parts[slot] == null) return null;
            var infos = character.infoHair;
            var info = infos != null && slot < infos.Length ? infos[slot] : null;
            string prefix = HairPartPrefix + slot.ToString(CultureInfo.InvariantCulture) + "|" + AssetKey(info, file.parts[slot].id) + "|";
            return RendererKey(character, character.objHair[slot].transform, renderer, prefix, false);
        }

        // Every renderer below the objects of one character part.
        private static IEnumerable<Renderer> PartRenderers(ChaControl character, CharacterUvPart part)
        {
            if (part == CharacterUvPart.Hair)
            {
                if (character.objHair == null) yield break;
                foreach (var root in character.objHair)
                    if (root)
                        foreach (var renderer in root.GetComponentsInChildren<Renderer>(true)) yield return renderer;
                yield break;
            }
            var main = PartRoot(character, part);
            if (!main) yield break;
            foreach (var renderer in main.GetComponentsInChildren<Renderer>(true)) yield return renderer;
        }

        // The words used in messages for the kind of mesh being edited.
        internal static string PieceName(ChaControl character, Renderer renderer)
        {
            switch (PartOf(character, renderer))
            {
                case CharacterUvPart.Face: return "face";
                case CharacterUvPart.Body: return "body";
                case CharacterUvPart.Hair: return "hair";
            }
            return IsAccessoryPiece(character, renderer) ? "accessory" : "clothing";
        }
    }
}
