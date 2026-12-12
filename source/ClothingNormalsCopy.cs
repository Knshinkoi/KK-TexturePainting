using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.229): Copy normals / Paste normals between characters. The body and face
    // meshes whose normals can be painted, and the edit each one shows right now (the open
    // project's edit, otherwise the card's). Keys carry the body or head asset and the mesh
    // topology, so a copied edit only ever matches the same mesh on another character.
    public sealed partial class ClothingUvController
    {
        internal static List<Renderer> CharacterNormalRenderers(ChaControl character, CharacterUvPart part)
        {
            var list = new List<Renderer>();
            if (!character || (part != CharacterUvPart.Body && part != CharacterUvPart.Face)) return list;
            foreach (var renderer in PartRenderers(character, part))
            {
                CharacterUvPart found;
                string path;
                if (renderer && TryNormalTarget(character, renderer, out found, out path) && found == part) list.Add(renderer);
            }
            return list;
        }

        internal static byte[] ShownNormalPatch(ChaControl character, string key)
        {
            var controller = character ? character.GetComponent<ClothingUvController>() : null;
            return controller && key != null ? controller.CurrentPatch(key) : null;
        }
    }
}
