using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed class UvProjectRecord
    {
        internal string Key, Label;
        internal byte[] Patch; // null: restore the original UVs or normals
    }

    internal sealed class ProjectUvLayout
    {
        internal Vector2[] OriginalPrimary, OriginalSecondary, SavedPrimary, SavedSecondary;
    }

    internal enum UvRecordState { Ready, OtherMesh, Missing, Invalid }

    public sealed partial class ClothingUvController
    {
        // The full key of one edited mesh channel, as Commit stores it.
        internal static string EditKey(ChaControl character, Renderer renderer, int channel)
        { return EditKey(character, renderer, channel.ToString(System.Globalization.CultureInfo.InvariantCulture)); }

        // By Claude (0.49.0): channel "N" = painted normals.
        internal static string EditKey(ChaControl character, Renderer renderer, string channel)
        {
            var controller = character ? character.GetComponent<ClothingUvController>() : null;
            if (!controller) return null;
            string path = controller.PathFor(renderer, channel == "N");
            if (path == null) return null;
            Mesh source = controller.SourceForEdit(renderer);
            return source && source.isReadable && !TemporaryFit(source)
                ? path + PaintingMeshIdentity.Topology(source) + "|" + channel
                : null;
        }

        private string PathFor(Renderer renderer, bool normals)
        {
            CharacterUvPart part;
            if (normals)
            {
                string path;
                return TryNormalTarget(ChaControl, renderer, out part, out path) ? path : null;
            }
            // By Claude (0.50.162): accessory UVs use the keys of their painted normals.
            if (IsAccessoryPiece(ChaControl, renderer))
            {
                string accessoryPath;
                return TryNormalTarget(ChaControl, renderer, out part, out accessoryPath) ? accessoryPath : null;
            }
            part = PartOf(ChaControl, renderer);
            if (part != CharacterUvPart.None) return PartRendererKey(ChaControl, renderer, part);
            int slot = Slot(ChaControl, renderer);
            if (slot < 0) return null;
            string partKey = PartKey(ChaControl, slot);
            return partKey == null ? null : RendererKey(ChaControl, ChaControl.objClothes[slot].transform, renderer, partKey);
        }

        private static bool IsBodyKey(string key) { return key.StartsWith(BodyPartPrefix, StringComparison.Ordinal); }
        private static bool IsFaceKey(string key) { return key.StartsWith(FacePartPrefix, StringComparison.Ordinal); }

        internal byte[] CurrentPatch(string key)
        {
            byte[] patch = WorkingPatch(key);
            return patch == null ? null : (byte[])patch.Clone();
        }

        // Every renderer that could hold this key's kind of edit, with its path.
        private IEnumerable<KeyValuePair<Renderer, string>> Candidates(string key, bool normals)
        {
            if (key.StartsWith(AccessoryNormalPrefix, StringComparison.Ordinal))
            {
                // By Claude (0.50.162): accessory UVs use the same keys as their normals.
                foreach (var candidate in AccessoryNormalCandidates(ChaControl, key)) yield return candidate;
                yield break;
            }
            if (IsFaceKey(key) || IsBodyKey(key) || IsHairKey(key))
            {
                var part = IsFaceKey(key) ? CharacterUvPart.Face : IsHairKey(key) ? CharacterUvPart.Hair : CharacterUvPart.Body;
                foreach (var renderer in PartRenderers(ChaControl, part))
                {
                    if (normals)
                    {
                        CharacterUvPart rendererPart;
                        string path;
                        if (TryNormalTarget(ChaControl, renderer, out rendererPart, out path) && rendererPart == part)
                            yield return new KeyValuePair<Renderer, string>(renderer, path);
                    }
                    else if (PartOf(ChaControl, renderer) == part)
                        yield return new KeyValuePair<Renderer, string>(renderer, PartRendererKey(ChaControl, renderer, part));
                }
                yield break;
            }
            if (normals)
            {
                foreach (var candidate in ClothingNormalCandidates(ChaControl, key)) yield return candidate;
                yield break;
            }
            if (ChaControl.objClothes == null) yield break;
            for (int slot = 0; slot < ChaControl.objClothes.Length; slot++)
            {
                var root = ChaControl.objClothes[slot];
                string partKey = root ? PartKey(ChaControl, slot) : null;
                if (partKey == null || !key.StartsWith(partKey, StringComparison.Ordinal)) continue;
                foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
                    yield return new KeyValuePair<Renderer, string>(renderer, RendererKey(ChaControl, root.transform, renderer, partKey));
            }
        }

        // Read, but never install, the UVs of a project's exact saved renderer and topology.
        // A patch can prove compatibility only when its moved points match the real source UVs.
        internal ProjectUvLayout PreviewProjectUv(Renderer renderer, Mesh visible, IDictionary<string, UvProjectRecord> records)
        {
            string path = PathFor(renderer, false);
            if (path == null || !visible || !visible.isReadable || TemporaryFit(visible)) return null;
            Mesh source = SourceForEdit(renderer);
            if (!source || !source.isReadable || TemporaryFit(source)) return null;
            string key = path + PaintingMeshIdentity.Topology(source) + "|";
            UvProjectRecord primary, secondary;
            records.TryGetValue(key + "0", out primary);
            records.TryGetValue(key + "1", out secondary);
            if (primary == null && secondary == null) return null;

            var result = new ProjectUvLayout();
            result.OriginalPrimary = primary == null ? visible.uv : source.uv;
            result.OriginalSecondary = secondary == null ? visible.uv2 : source.uv2;
            result.SavedPrimary = result.OriginalPrimary;
            result.SavedSecondary = result.OriginalSecondary;
            if (primary != null && primary.Patch != null &&
                !ClothingUvPatch.TryApplyToOriginal(primary.Patch, result.OriginalPrimary, out result.SavedPrimary)) return null;
            if (secondary != null && secondary.Patch != null &&
                !ClothingUvPatch.TryApplyToOriginal(secondary.Patch, result.OriginalSecondary, out result.SavedSecondary)) return null;
            return result;
        }

        internal UvRecordState Check(UvProjectRecord record)
        {
            if (record == null || string.IsNullOrEmpty(record.Key)) return UvRecordState.Invalid;
            bool normals = record.Key.EndsWith("|N", StringComparison.Ordinal);
            bool samePath = false;
            foreach (var candidate in Candidates(record.Key, normals))
            {
                if (!candidate.Key || string.IsNullOrEmpty(candidate.Value)) continue;
                if (!record.Key.StartsWith(candidate.Value, StringComparison.Ordinal)) continue;
                samePath = true;
                Mesh visible = MeshForRenderer(candidate.Key);
                Mesh source = SourceForEdit(candidate.Key);
                if (!visible || !source || !source.isReadable || TemporaryFit(visible) || TemporaryFit(source)) continue;
                string topology = candidate.Value + PaintingMeshIdentity.Topology(source) + "|";
                if (!record.Key.StartsWith(topology, StringComparison.Ordinal)) continue;
                string channel = record.Key.Substring(topology.Length);
                if (channel != "N" && channel != "0" && channel != "1") return UvRecordState.Invalid;
                if (record.Patch == null) return UvRecordState.Ready;
                if (normals)
                {
                    Vector3[] edited;
                    return ClothingNormalPatch.TryApply(record.Patch, source.normals, out edited) ? UvRecordState.Ready : UvRecordState.Invalid;
                }
                Vector2[] baseline = channel == "1" ? source.uv2 : source.uv;
                Vector2[] ignored;
                return ClothingUvPatch.TryApply(record.Patch, baseline, false, out ignored) ? UvRecordState.Ready : UvRecordState.Invalid;
            }
            return samePath ? UvRecordState.OtherMesh : UvRecordState.Missing;
        }

        // Mesh/asset validation precedes staging records from an opened project.
        internal void ApplyRecord(UvProjectRecord record)
        {
            StageProjectPatch(record.Key, record.Patch, null, null);
        }
    }
}
