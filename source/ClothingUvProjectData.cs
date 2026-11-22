using System;
using System.Collections.Generic;
using ExtensibleSaveFormat;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.39.0). UV edits that belong to a painting project.
    //  - A snapshot of the character's UV data is taken when a project opens, so
    //    "Keep UV changes on character card" OFF can put it back when it closes.
    //  - Project records copy single UV patches (one mesh, one UV channel) by
    //    their full key: renderer path + mesh topology + channel. A record is only
    //    applied to a mesh with the same path AND the same topology. Normals
    //    also check their recorded baseline so they follow the original mesh.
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

    internal sealed class UvCardSnapshot
    {
        internal int Generation, Outfit;
        internal PluginData Current, Body, Face;
        internal readonly Dictionary<int, PluginData> Stored = new Dictionary<int, PluginData>();
    }

    public sealed partial class ClothingUvController
    {
        internal UvCardSnapshot TakeSnapshot()
        {
            var snapshot = new UvCardSnapshot { Generation = LoadedGeneration, Outfit = ChaControl.fileStatus.coordinateType };
            snapshot.Current = CopyLoadedPatches(GetClothesExtData(-1));
            snapshot.Body = CopyLoadedPatches(GetBodyExtData());
            snapshot.Face = CopyLoadedPatches(GetFaceExtData());
            if (ChaControl.chaFile.coordinate != null)
                for (int i = 0; i < ChaControl.chaFile.coordinate.Length; i++)
                    if (ChaControl.chaFile.coordinate[i] != null)
                        snapshot.Stored[i] = CopyLoadedPatches(GetClothesExtData(i));
            return snapshot;
        }

        // False when the character was reloaded since the snapshot: its data then
        // belongs to another card and must not be overwritten.
        internal bool RestoreSnapshot(UvCardSnapshot snapshot) { return RestoreSnapshot(snapshot, true, true); }

        // By Claude (0.49.3): put back only the UV edits, only the painted normals ("|N" entries),
        // or both. What is not put back stays as it is now.
        internal bool RestoreSnapshot(UvCardSnapshot snapshot, bool uv, bool normals)
        {
            if (snapshot == null || snapshot.Generation != LoadedGeneration) return false;
            if (!uv && !normals) return true;
            if (!uv || !normals)
            {
                foreach (var pair in snapshot.Stored)
                    if (ChaControl.chaFile.coordinate != null && pair.Key < ChaControl.chaFile.coordinate.Length && ChaControl.chaFile.coordinate[pair.Key] != null)
                        SetClothesExtData(MixPatches(GetClothesExtData(pair.Key), pair.Value, uv, normals), pair.Key);
                int worn = ChaControl.fileStatus.coordinateType;
                PluginData wornSaved;
                if (worn == snapshot.Outfit || !snapshot.Stored.TryGetValue(worn, out wornSaved)) wornSaved = snapshot.Current;
                SetClothesExtData(MixPatches(GetClothesExtData(-1), wornSaved, uv, normals), -1);
                SetBodyExtData(MixPatches(GetBodyExtData(), snapshot.Body, uv, normals));
                SetFaceExtData(MixPatches(GetFaceExtData(), snapshot.Face, uv, normals));
                Invalidate();
                return true;
            }
            foreach (var pair in snapshot.Stored)
                if (ChaControl.chaFile.coordinate != null && pair.Key < ChaControl.chaFile.coordinate.Length && ChaControl.chaFile.coordinate[pair.Key] != null)
                    SetClothesExtData(CopyLoadedPatches(pair.Value), pair.Key);
            int outfit = ChaControl.fileStatus.coordinateType;
            PluginData current;
            if (outfit != snapshot.Outfit && snapshot.Stored.TryGetValue(outfit, out current)) SetClothesExtData(CopyLoadedPatches(current), -1);
            else SetClothesExtData(CopyLoadedPatches(snapshot.Current), -1);
            SetBodyExtData(CopyLoadedPatches(snapshot.Body));
            SetFaceExtData(CopyLoadedPatches(snapshot.Face));
            Invalidate();
            return true;
        }

        // By Claude (0.49.3): the entries of 'now', except that the kinds being put back (UV edits,
        // painted normals) come from 'saved'. Copies; neither input is changed.
        internal static PluginData MixPatches(PluginData now, PluginData saved, bool uv, bool normals)
        {
            if ((now != null && now.version != Format) || (saved != null && saved.version != Format))
                return CopyLoadedPatches(uv ? saved : now); // an unknown layout: keep it whole
            var result = new PluginData { version = Format };
            if (now != null)
                foreach (var entry in now.data)
                {
                    bool isNormals = entry.Key.EndsWith("|N", StringComparison.Ordinal);
                    var bytes = entry.Value as byte[];
                    if (bytes != null && !(isNormals ? normals : uv)) result.data[entry.Key] = (byte[])bytes.Clone();
                }
            if (saved != null)
                foreach (var entry in saved.data)
                {
                    bool isNormals = entry.Key.EndsWith("|N", StringComparison.Ordinal);
                    var bytes = entry.Value as byte[];
                    if (bytes != null && (isNormals ? normals : uv)) result.data[entry.Key] = (byte[])bytes.Clone();
                }
            return result.data.Count == 0 ? null : result;
        }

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
            part = PartOf(ChaControl, renderer);
            if (part != CharacterUvPart.None) return PartRendererKey(ChaControl, renderer, part);
            int slot = Slot(ChaControl, renderer);
            if (slot < 0) return null;
            string partKey = PartKey(ChaControl, slot);
            return partKey == null ? null : RendererKey(ChaControl, ChaControl.objClothes[slot].transform, renderer, partKey);
        }

        private static bool IsBodyKey(string key) { return key.StartsWith(BodyPartPrefix, StringComparison.Ordinal); }
        private static bool IsFaceKey(string key) { return key.StartsWith(FacePartPrefix, StringComparison.Ordinal); }

        private PluginData DataForKey(string key)
        {
            return IsFaceKey(key) ? GetFaceExtData() : IsBodyKey(key) ? GetBodyExtData() : GetClothesExtData(-1);
        }

        internal byte[] CurrentPatch(string key)
        {
            byte[] patch = Patch(DataForKey(key), key);
            return patch == null ? null : (byte[])patch.Clone();
        }

        // Every renderer that could hold this key's kind of edit, with its path.
        private IEnumerable<KeyValuePair<Renderer, string>> Candidates(string key, bool normals)
        {
            if (key.StartsWith(AccessoryNormalPrefix, StringComparison.Ordinal))
            {
                if (normals)
                    foreach (var candidate in AccessoryNormalCandidates(ChaControl, key)) yield return candidate;
                yield break;
            }
            if (IsFaceKey(key) || IsBodyKey(key))
            {
                var part = IsFaceKey(key) ? CharacterUvPart.Face : CharacterUvPart.Body;
                var root = PartRoot(ChaControl, part);
                if (!root) yield break;
                foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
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

        // Writes the record into the character's data (both copies for outfit
        // items, like Commit). LateUpdate then rebuilds the affected meshes.
        internal void ApplyRecord(UvProjectRecord record)
        {
            if (IsFaceKey(record.Key) || IsBodyKey(record.Key))
            {
                var part = IsFaceKey(record.Key) ? CharacterUvPart.Face : CharacterUvPart.Body;
                var data = GetPartData(part);
                RememberLoadedPart(part, data);
                SetPartData(part, WithPatch(data, record.Key, record.Patch == null ? null : (byte[])record.Patch.Clone()));
            }
            else
            {
                int outfit = ChaControl.fileStatus.coordinateType;
                var current = GetClothesExtData(-1);
                var stored = GetClothesExtData(outfit);
                var bytes = record.Patch == null ? null : (byte[])record.Patch.Clone();
                var nextCurrent = WithPatch(current, record.Key, bytes);
                var nextStored = WithPatch(stored, record.Key, bytes);
                RememberLoadedOutfit(outfit, current);
                try
                {
                    SetClothesExtData(nextCurrent, -1);
                    SetClothesExtData(nextStored, outfit);
                }
                catch
                {
                    SetClothesExtData(current, -1);
                    SetClothesExtData(stored, outfit);
                    throw;
                }
            }
            Invalidate();
        }
    }
}
