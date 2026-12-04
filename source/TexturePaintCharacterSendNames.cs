using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private const string SendNameMarker = " [TP:";
        private const int SendNameHashLength = 16;

        private static string OriginalSendMaterialName(string name)
        {
            int start = name.Length - SendNameMarker.Length - SendNameHashLength - 1;
            if (start <= 0 || !name.EndsWith("]", StringComparison.Ordinal) ||
                string.CompareOrdinal(name, start, SendNameMarker, 0, SendNameMarker.Length) != 0) return name;
            for (int i = start + SendNameMarker.Length; i < name.Length - 1; i++)
                if (!Uri.IsHexDigit(name[i])) return name;
            return name.Substring(0, start);
        }

        private sealed class CharacterSendMaterial
        {
            internal Renderer Renderer;
            internal int Slot;
            internal Material Material;
            internal bool Character;
        }

        private Dictionary<string,List<CharacterSendMaterial>> CharacterSendMaterials(GameObject root)
        {
            var result = new Dictionary<string,List<CharacterSendMaterial>>(StringComparer.Ordinal);
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                var owner = ProjectOwner(renderer);
                bool characterMesh = owner != null && owner.Character && owner.Slot < 0;
                var slots = renderer.sharedMaterials;
                for (int i = 0; i < slots.Length; i++)
                {
                    var material = MultiOriginalMaterial(renderer, i);
                    if (!material) continue;
                    string name = FormattedSendMaterial(material.name);
                    List<CharacterSendMaterial> users;
                    if (!result.TryGetValue(name, out users)) result.Add(name, users = new List<CharacterSendMaterial>());
                    users.Add(new CharacterSendMaterial { Renderer = renderer, Slot = i, Material = material, Character = characterMesh });
                }
            }
            return result;
        }

        private static bool NeedsCharacterSendName(Dictionary<string,List<CharacterSendMaterial>> materials, string name, Material material)
        {
            List<CharacterSendMaterial> users;
            return materials.TryGetValue(name, out users) && users.Exists(user => !user.Character || user.Material != material);
        }

        private static string CharacterSendName(GameObject root, Renderer piece, int index, string materialName)
        {
            string key = ProjectKey(ProjectPath(root.transform, piece), index.ToString(System.Globalization.CultureInfo.InvariantCulture), materialName);
            return materialName + SendNameMarker + key.Substring(0, SendNameHashLength) + "]";
        }

        private static void CheckCharacterSendName(SendSlot group, Dictionary<string,List<CharacterSendMaterial>> materials)
        {
            if (MaterialEditorApi.Rename == null)
                throw new IOException("This Material Editor version cannot save a separate name for " + group.RenameRenderer.name + ".");
            List<CharacterSendMaterial> users;
            string rendererName = FormattedSendMaterial(group.RenameRenderer.name);
            if (!materials.TryGetValue(group.OriginalName, out users) ||
                users.FindAll(user => FormattedSendMaterial(user.Renderer.name) == rendererName).Count != 1 ||
                !users.Exists(user => user.Character && user.Renderer == group.RenameRenderer && user.Slot == group.RenameSlot))
                throw new IOException("Material Editor cannot distinguish " + group.RenameRenderer.name + " / " + group.OriginalName +
                    " from another slot with the same mesh and material names.");
            if (materials.ContainsKey(group.Name))
                throw new IOException("The separate Material Editor name for " + group.RenameRenderer.name + " is already in use.");
        }

        private Material ApplyCharacterSendName(Component controller, SendSlot group, Material material)
        {
            if (!group.RenameRenderer || FormattedSendMaterial(material.name) == group.Name) return material;
            MaterialEditorApi.Rename.Invoke(controller, new object[] {
                group.Slot, group.Kind, group.RenameRenderer, material, group.Name, group.Root, true
            });
            material = MultiOriginalMaterial(group.RenameRenderer, group.RenameSlot);
            if (!material || FormattedSendMaterial(material.name) != group.Name)
                throw new IOException("Material Editor could not rename the material on " + group.RenameRenderer.name + ".");
            foreach (var renderer in group.Root.GetComponentsInChildren<Renderer>(true))
            {
                var slots = renderer.sharedMaterials;
                for (int index = 0; index < slots.Length; index++)
                    if ((renderer != group.RenameRenderer || index != group.RenameSlot) &&
                        slots[index] && FormattedSendMaterial(slots[index].name) == group.Name)
                        throw new IOException("Material Editor assigned the separate material name to another slot.");
            }
            return material;
        }
    }
}
