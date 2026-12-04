using System;
using System.Collections.Generic;
using ExtensibleSaveFormat;
using UnityEngine;

namespace ClothingFitPreview
{
    public sealed partial class ClothingUvController
    {
        // KKAPI serializes the actual body, face and clothing sections, including on
        // partial saves. Project previews only participate in building renderer copies.
        private readonly Dictionary<string, byte[]> projectPatches = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        private int previewSerial, previewId, previewOutfit;
        internal int ProjectCoordinateRevision { get; private set; }
        private sealed class ProjectSectionCache
        {
            internal PluginData Card, Working;
        }
        private readonly ProjectSectionCache[] workingSections = new ProjectSectionCache[4]; // CharacterUvPart (Hair by Claude, 0.50.162)

        internal int BeginProjectPreview()
        {
            if (previewId != 0) EndProjectPreview(previewId);
            previewOutfit = ChaControl.fileStatus.coordinateType;
            if (++previewSerial == 0) ++previewSerial;
            return previewId = previewSerial;
        }

        private bool ProjectTargetCurrent
        {
            get { return previewId != 0 && ChaControl && ChaControl.fileStatus.coordinateType == previewOutfit; }
        }

        internal bool HasProjectPreview(int generation) { return generation == previewId && ProjectTargetCurrent; }

        internal bool EndProjectPreview(int generation)
        {
            if (generation == 0 || generation != previewId) return false;
            DropProjectPreview();
            RefreshMeshBindings();
            return true;
        }

        private void DropProjectPreview()
        {
            if (previewId == 0) return;
            previewId = 0;
            projectPatches.Clear();
            Array.Clear(workingSections, 0, workingSections.Length);
            // A held normal preview can modify an existing, already-sent mesh copy
            // without changing its patch bytes. Rebuild that copy from the real data.
            foreach (var pair in new List<KeyValuePair<Renderer, Binding>>(active))
                if (pair.Value.PreviewUntil > 0) Release(pair.Key, pair.Value);
            Invalidate();
        }

        private static CharacterUvPart SectionForKey(string key)
        {
            return IsFaceKey(key) ? CharacterUvPart.Face : IsBodyKey(key) ? CharacterUvPart.Body : IsHairKey(key) ? CharacterUvPart.Hair : CharacterUvPart.None;
        }

        internal static bool IsOutfitRecord(string key) { return SectionForKey(key) == CharacterUvPart.None; }

        private void InvalidateProjectCoordinate()
        {
            if (previewId == 0) return;
            // Loading a coordinate file can replace the clothes without changing
            // Uniform Type. The panel will recheck its records on the new meshes.
            foreach (var key in new List<string>(projectPatches.Keys))
                if (IsOutfitRecord(key)) projectPatches.Remove(key);
            workingSections[(int)CharacterUvPart.None] = null;
            ProjectCoordinateRevision++;
        }

        private PluginData CardSection(CharacterUvPart part, int outfit)
        { return part == CharacterUvPart.None ? GetClothesExtData(outfit) : GetPartData(part); }

        private void WriteCardSection(CharacterUvPart part, int outfit, PluginData data)
        {
            if (part == CharacterUvPart.None) SetClothesExtData(data, outfit);
            else SetPartData(part, data);
        }

        private byte[] WorkingPatch(string key)
        {
            byte[] bytes;
            return ProjectTargetCurrent && projectPatches.TryGetValue(key, out bytes)
                ? bytes : Patch(CardSection(SectionForKey(key), -1), key);
        }

        private PluginData WorkingSection(CharacterUvPart part)
        {
            var saved = CardSection(part, -1);
            if (!ProjectTargetCurrent || projectPatches.Count == 0 || (saved != null && saved.version != Format)) return saved;
            // RefreshMeshBindings uses reference identity to skip topology checks.
            // KKAPI can also hand back a freshly deserialized but equivalent section.
            var cache = workingSections[(int)part];
            if (cache != null && SameCardData(cache.Card, saved)) return cache.Working;
            // Snapshot the key/value table too: a sender can replace entries on
            // the same PluginData instance. Patch payloads are immutable here.
            PluginData card = null;
            if (saved != null)
            {
                card = new PluginData { version = saved.version };
                foreach (var entry in saved.data) card.data.Add(entry.Key, entry.Value);
            }
            var working = MergeProjectPatches(card, part, null);
            workingSections[(int)part] = new ProjectSectionCache { Card = card, Working = working };
            return working;
        }

        private static bool SameCardData(PluginData first, PluginData second)
        {
            if (ReferenceEquals(first, second)) return true;
            if (first == null || second == null || first.version != second.version || first.data.Count != second.data.Count) return false;
            foreach (var entry in first.data)
            {
                object other;
                if (!second.data.TryGetValue(entry.Key, out other)) return false;
                if (ReferenceEquals(entry.Value, other)) continue;
                var bytes = entry.Value as byte[];
                if (bytes == null || !SameBytes(bytes, other as byte[])) return false;
            }
            return true;
        }

        private static void CheckWritableSection(PluginData saved)
        {
            if (saved != null && saved.version != Format)
                throw new InvalidOperationException("These mesh edits were saved by a different plugin version.");
        }

        // Put the overlay above fresh card data so other tools can change unrelated
        // keys while the project is open. A null patch explicitly restores a mesh.
        private PluginData MergeProjectPatches(PluginData saved, CharacterUvPart part, bool? normals)
        {
            PluginData merged = null;
            foreach (var entry in projectPatches)
            {
                if (SectionForKey(entry.Key) != part ||
                    (normals.HasValue && entry.Key.EndsWith("|N", StringComparison.Ordinal) != normals.Value)) continue;
                if (merged == null)
                {
                    CheckWritableSection(saved);
                    merged = new PluginData { version = Format };
                    if (saved != null)
                        foreach (var item in saved.data) merged.data.Add(item.Key, item.Value);
                }
                if (entry.Value == null) merged.data.Remove(entry.Key);
                else merged.data[entry.Key] = entry.Value;
            }
            return merged == null ? saved : merged.data.Count == 0 ? null : merged;
        }

        private void StageProjectPatch(string key, byte[] bytes, Renderer renderer, string path)
        {
            if (!ProjectTargetCurrent) throw new InvalidOperationException("Open the painting project on this character and outfit before editing its mesh.");
            var part = SectionForKey(key);
            var saved = CardSection(part, -1);
            CheckWritableSection(saved);
            bool matches = SameBytes(Patch(saved, key), bytes);
            if (part == CharacterUvPart.None)
            {
                var stored = GetClothesExtData(previewOutfit);
                CheckWritableSection(stored);
                matches = matches && SameBytes(Patch(stored, key), bytes);
                RememberLoadedOutfit(previewOutfit, saved);
            }
            else RememberLoadedPart(part, saved);

            byte[] previous;
            bool hadPrevious = projectPatches.TryGetValue(key, out previous);
            if (matches) projectPatches.Remove(key);
            else projectPatches[key] = bytes;
            workingSections[(int)part] = null;
            try
            {
                if (renderer) Apply(renderer, path, MergeProjectPatches(saved, part, null), true);
            }
            catch
            {
                if (hadPrevious) projectPatches[key] = previous;
                else projectPatches.Remove(key);
                if (renderer) Apply(renderer, path, MergeProjectPatches(saved, part, null), true);
                throw;
            }
            Invalidate();
        }

        internal int PendingProjectChanges(int generation, bool normals)
        {
            if (!HasProjectPreview(generation)) return 0;
            int count = 0;
            foreach (var key in projectPatches.Keys)
                if (key.EndsWith("|N", StringComparison.Ordinal) == normals) count++;
            return count;
        }

        private sealed class ProjectCardWrite
        {
            internal CharacterUvPart Part;
            internal int Outfit;
            internal PluginData Before, After;
        }

        internal int SendProjectChanges(int generation, bool normals)
        {
            if (!HasProjectPreview(generation)) throw new InvalidOperationException("This character or outfit changed. Reopen the project to send mesh edits.");
            var keys = new List<string>();
            var parts = new HashSet<CharacterUvPart>();
            foreach (var key in projectPatches.Keys)
                if (key.EndsWith("|N", StringComparison.Ordinal) == normals)
                {
                    keys.Add(key);
                    parts.Add(SectionForKey(key));
                }
            // The worn and stored outfit are distinct in Maker. Merge each
            // separately, and prepare all destinations before writing any of them.
            var writes = new List<ProjectCardWrite>();
            foreach (var part in parts)
            {
                PrepareCardWrite(writes, part, -1, normals);
                if (part == CharacterUvPart.None) PrepareCardWrite(writes, part, previewOutfit, normals);
            }
            int applied = 0;
            try
            {
                for (; applied < writes.Count; applied++)
                {
                    var next = writes[applied];
                    WriteCardSection(next.Part, next.Outfit, next.After);
                }
            }
            catch
            {
                for (int i = applied - 1; i >= 0; i--)
                    WriteCardSection(writes[i].Part, writes[i].Outfit, writes[i].Before);
                throw;
            }
            foreach (var key in keys) projectPatches.Remove(key);
            foreach (var part in parts) workingSections[(int)part] = null;
            return keys.Count;
        }

        private void PrepareCardWrite(List<ProjectCardWrite> writes, CharacterUvPart part, int outfit, bool normals)
        {
            var before = CardSection(part, outfit);
            writes.Add(new ProjectCardWrite { Part = part, Outfit = outfit, Before = before, After = MergeProjectPatches(before, part, normals) });
        }
    }
}
