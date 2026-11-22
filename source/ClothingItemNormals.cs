using System;
using System.Collections.Generic;
using System.Globalization;
using ExtensibleSaveFormat;
using KKAPI.Maker;
using UnityEngine;

namespace ClothingFitPreview
{
    public sealed partial class ClothingUvController
    {
        private const string AccessoryNormalPrefix = "accessory|";
        private const string ClothingPartNormalPrefix = "garment-part|";

        private static bool IsNormalTargetHierarchy(ChaControl character, Renderer renderer)
        {
            if (!character || !renderer || !renderer.transform.IsChildOf(character.transform)) return false;
            for (Transform node = renderer.transform; node && node != character.transform; node = node.parent)
                if (node.name.StartsWith("Highlight_", StringComparison.OrdinalIgnoreCase) ||
                    node.name.StartsWith("CF Highlight", StringComparison.OrdinalIgnoreCase)) return false;
            return true;
        }

        private static Dictionary<Transform, int> AccessoryNormalRoots(ChaControl character)
        {
            var roots = new Dictionary<Transform, int>();
            var native = character.objAccessory;
            if (native != null)
                for (int i = 0; i < native.Length; i++)
                    if (native[i] && native[i].transform.IsChildOf(character.transform))
                        roots[native[i].transform] = i;

            // KKAPI preserves empty entries, so the index is still the actual Maker slot
            // for extended accessories. Keep native slots even during an inventory refresh.
            var equipped = AccessoriesApi.GetAccessoryObjects(character);
            if (equipped != null)
            {
                int slot = 0;
                foreach (var item in equipped)
                {
                    if (item && item.transform.IsChildOf(character.transform)) roots[item.transform] = slot;
                    slot++;
                }
            }
            return roots;
        }

        private static Transform AccessoryNormalRoot(ChaControl character, Renderer renderer, Dictionary<Transform, int> roots)
        {
            for (Transform node = renderer.transform; node && node != character.transform; node = node.parent)
                if (roots.ContainsKey(node)) return node;
            return null;
        }

        private static string AccessoryNormalKey(ChaControl character, Transform root, int slot)
        {
            var component = root.GetComponent<ListInfoComponent>();
            var infos = character.infoAccessory;
            var info = component && component.data != null ? component.data :
                infos != null && slot < infos.Length ? infos[slot] : null;
            if (info == null) return null;
            return AccessoryNormalPrefix + slot.ToString(CultureInfo.InvariantCulture) + "|" +
                info.Category.ToString(CultureInfo.InvariantCulture) + "|" + AssetKey(info, info.Id) + "|";
        }

        private static IEnumerable<KeyValuePair<Renderer, string>> AccessoryNormalCandidates(ChaControl character, string key, PluginData data = null)
        {
            if (!character || (key != null && !key.StartsWith(AccessoryNormalPrefix, StringComparison.Ordinal))) yield break;
            var roots = AccessoryNormalRoots(character);
            foreach (var item in roots)
            {
                string prefix = AccessoryNormalKey(character, item.Key, item.Value);
                if (prefix == null || (key != null && !key.StartsWith(prefix, StringComparison.Ordinal)) ||
                    (data != null && !HasEntry(data, prefix))) continue;
                foreach (var renderer in item.Key.GetComponentsInChildren<Renderer>(true))
                    if (IsNormalTargetHierarchy(character, renderer) && AccessoryNormalRoot(character, renderer, roots) == item.Key)
                        yield return new KeyValuePair<Renderer, string>(renderer, RendererKey(character, item.Key, renderer, prefix, false));
            }
        }

        private static string ClothingPartNormalKey(ChaControl character, int part)
        {
            string top = PartKey(character, 0);
            var infos = character.infoParts;
            var info = infos != null && part < infos.Length ? infos[part] : null;
            var ids = character.nowCoordinate.clothes.subPartsId;
            if (top == null || (info == null && (ids == null || part >= ids.Length))) return null;
            return ClothingPartNormalPrefix + top + part.ToString(CultureInfo.InvariantCulture) + "|" +
                AssetKey(info, ids != null && part < ids.Length ? ids[part] : -1) + "|";
        }

        private static string ClothingNormalPath(ChaControl character, Renderer renderer)
        {
            if (!IsNormalTargetHierarchy(character, renderer) || character.nowCoordinate == null ||
                character.nowCoordinate.clothes == null) return null;
            int slot = Slot(character, renderer);
            if (slot >= 0)
            {
                string prefix = PartKey(character, slot);
                return prefix == null ? null : RendererKey(character, character.objClothes[slot].transform, renderer, prefix);
            }

            // Some tops have separately rooted collars or other garment parts.
            if (character.objParts != null)
                for (var node = renderer.transform; node && node != character.transform; node = node.parent)
                    for (int i = 0; i < character.objParts.Length; i++)
                        if (character.objParts[i] && character.objParts[i].transform == node)
                        {
                            string prefix = ClothingPartNormalKey(character, i);
                            return prefix == null ? null : RendererKey(character, node, renderer, prefix, false);
                        }
            return null;
        }

        private static IEnumerable<KeyValuePair<Renderer, string>> ClothingNormalCandidates(ChaControl character, string key, PluginData data = null)
        {
            if (!character || character.nowCoordinate == null || character.nowCoordinate.clothes == null) yield break;
            bool separatePart = key == null || key.StartsWith(ClothingPartNormalPrefix, StringComparison.Ordinal);
            var roots = separatePart ? character.objParts : character.objClothes;
            if (roots == null) yield break;
            var accessories = AccessoryNormalRoots(character);
            for (int slot = 0; slot < roots.Length; slot++)
            {
                var root = roots[slot];
                if (!root || !root.transform.IsChildOf(character.transform)) continue;
                string prefix = separatePart ? ClothingPartNormalKey(character, slot) : PartKey(character, slot);
                if (prefix == null || (key != null && !key.StartsWith(prefix, StringComparison.Ordinal)) ||
                    (data != null && !HasEntry(data, prefix))) continue;
                foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
                {
                    if (!IsNormalTargetHierarchy(character, renderer) || AccessoryNormalRoot(character, renderer, accessories)) continue;
                    string path = ClothingNormalPath(character, renderer);
                    if (path != null && (key == null || key.StartsWith(path, StringComparison.Ordinal)))
                        yield return new KeyValuePair<Renderer, string>(renderer, path);
                }
            }
        }

        private static bool TryNormalTarget(ChaControl character, Renderer renderer, out CharacterUvPart part, out string path)
        {
            part = CharacterUvPart.None;
            path = null;
            if (!IsNormalTargetHierarchy(character, renderer)) return false;
            var accessories = AccessoryNormalRoots(character);
            var accessory = AccessoryNormalRoot(character, renderer, accessories);
            if (accessory)
            {
                string prefix = AccessoryNormalKey(character, accessory, accessories[accessory]);
                if (prefix != null) path = RendererKey(character, accessory, renderer, prefix, false);
                return path != null;
            }
            path = ClothingNormalPath(character, renderer);
            if (path != null) return true;
            part = PartOf(character, renderer);
            if (part != CharacterUvPart.None) path = PartRendererKey(character, renderer, part);
            return path != null;
        }

        private void CommitOutfitNormals(Renderer renderer, string path, Vector3[] edited)
        {
            var source = SourceForEdit(renderer);
            string key = path + PaintingMeshIdentity.Topology(source) + "|N";
            byte[] bytes = ClothingNormalPatch.Encode(source.normals, edited);
            int outfit = ChaControl.fileStatus.coordinateType;
            var oldCurrent = GetClothesExtData(-1);
            var oldStored = GetClothesExtData(outfit);
            RememberLoadedOutfit(outfit, oldCurrent);
            var newCurrent = WithPatch(oldCurrent, key, bytes);
            var newStored = WithPatch(oldStored, key, bytes);
            SetClothesExtData(newCurrent, -1);
            try
            {
                SetClothesExtData(newStored, outfit);
                Apply(renderer, path, newCurrent, true);
            }
            catch
            {
                SetClothesExtData(oldCurrent, -1);
                SetClothesExtData(oldStored, outfit);
                Apply(renderer, path, oldCurrent, true);
                throw;
            }
            nextScan = 0;
        }
    }
}
