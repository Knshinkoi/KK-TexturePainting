using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private readonly Dictionary<int, string> multiColorSourceCounts = new Dictionary<int, string>();
        private readonly Dictionary<int, string> multiColorSourceHints = new Dictionary<int, string>();
        private readonly List<string> multiColorSourceNames = new List<string>();
        private TexturePaintDocument lastMultiColorFocus;
        private int lastMultiColorTargetCount, lastMultiColorRecordCount;
        private float refreshMultiColorAt;

        private struct MultiColorSource
        {
            internal MultiPaintTarget Member;
            internal TexturePaintDocument Destination, Edited;
            internal Texture Image;
            internal Rect Mapping;

            internal bool SameSample(MultiColorSource other)
            {
                return Destination == other.Destination && Edited == other.Edited && Image == other.Image && Mapping == other.Mapping;
            }
        }

        // Reading the assigned image is enough on other checked materials. Only a name already
        // opened for editing can enter the picker. Sampling never creates a project document.
        private void RefreshMultiColorSources(bool force)
        {
            if (!force && Time.realtimeSinceStartup < refreshMultiColorAt && lastMultiColorFocus == document &&
                lastMultiColorTargetCount == multiTargets.Count && lastMultiColorRecordCount == namedTextures.Count) return;
            refreshMultiColorAt = Time.realtimeSinceStartup + .3f;
            lastMultiColorFocus = document;
            lastMultiColorTargetCount = multiTargets.Count;
            lastMultiColorRecordCount = namedTextures.Count;
            colorSourceSlots.Clear();
            multiColorSourceCounts.Clear();
            multiColorSourceHints.Clear();
            if (Properties.Count <= FirstCustomTextureMode) return;
            foreach (var record in namedTextures.Values)
            {
                var edit = record.Edit;
                if (record.CleanupHidden || edit == null || edit.Document == null || edit.MissingImageBlocked || !string.IsNullOrEmpty(edit.SourceError)) continue;
                int id = Properties.IndexOf(record.Info.Property);
                if (id < FirstCustomTextureMode || colorSourceSlots.Contains(id)) continue;
                var member = FindMultiTarget(edit.Renderer, edit.Slot);
                MultiColorSource info;
                if (TryMultiColorSource(member, id, out info) && info.Edited == edit.Document)
                    colorSourceSlots.Add(id);
            }
            colorSourceSlots.Sort();
            foreach (int id in colorSourceSlots)
            {
                multiColorSourceNames.Clear();
                foreach (var member in multiTargets)
                {
                    MultiColorSource info;
                    if (TryMultiColorSource(member, id, out info)) multiColorSourceNames.Add(member.Renderer.name + " (slot " + (member.Slot + 1) + ")");
                }
                multiColorSourceCounts.Add(id, multiColorSourceNames.Count + "/" + multiTargets.Count + " slots");
                multiColorSourceHints.Add(id, "Read " + Modes[id] + " on " + string.Join(", ", multiColorSourceNames.ToArray()) +
                    ". The selection goes on the painting texture.");
            }
        }

        private string MultiColorScope(int id)
        {
            string caption;
            return multiColorSourceCounts.TryGetValue(id, out caption) ? caption : "0/" + multiTargets.Count + " slots";
        }

        private string MultiColorScopeHint(int id)
        {
            string hint;
            return multiColorSourceHints.TryGetValue(id, out hint) ? hint : "No compatible checked material has this source. Choose another source.";
        }

        private bool TryMultiColorSource(MultiPaintTarget member, int id, out MultiColorSource info)
        {
            info = new MultiColorSource();
            if (id < FirstCustomTextureMode || id >= Properties.Count || member == null || !member.Visible ||
                member.Document == null || member.Surface == null || member.Document.Property == Properties[id]) return false;
            string property = Properties[id];
            Material material = MultiOriginalMaterial(member.Renderer, member.Slot);
            if (CustomMultiSlotProblem(material, property) != null || UsesHairGlossShaderMapping(material, member.Document.Property) ||
                member.Surface.UvChannel != PaintUvChannel(material, property, uvChannel)) return false;
            var image = AssignedPaintTexture(material, property);
            if (!image) return false; // By Claude (0.50.275): an empty custom slot has no colors to match
            if (image.wrapMode != TextureWrapMode.Repeat && image.wrapMode != TextureWrapMode.Clamp) return false;
            Rect mapping;
            if (!GuideCoordinates(member.Surface.Scale, member.Surface.Offset, material.GetTextureScale(property), material.GetTextureOffset(property), out mapping))
                return false;
            var entry = ExistingMultiEntry(MultiDocumentKey(member.Renderer, member.Slot, property), image) ??
                SharedMaterialEntry(member.Renderer, member.Slot, material, property, image);
            if (entry != null && (entry.MissingImageBlocked || !string.IsNullOrEmpty(entry.SourceError) || entry.Document == null)) return false;
            if (entry == null && TooLarge(image)) return false; // By Claude (0.50.276): open it first, as a reduced copy
            info = new MultiColorSource { Member = member, Destination = member.Document, Image = image, Edited = entry == null ? null : entry.Document, Mapping = mapping };
            return true;
        }

        private void PickMultiCustomColor(MultiPaintTarget clicked, Vector2 uv, bool repeat, bool add, bool subtract, int bits)
        {
            int id = customColorMode;
            // Do not silently use the destination pixels if a selected source disappears.
            RefreshMultiColorSources(true);
            if (!colorSourceSlots.Contains(id))
            { Message("The selected custom source is no longer open on a compatible checked material. Choose another source."); return; }
            MultiColorSource first;
            if (!TryMultiColorSource(clicked, id, out first))
            { Message("Cannot select here. This material has no compatible " + Modes[id] + " source."); return; }

            FlushSelectionRecord();
            int x = ColorUvPixel(uv.x, clicked.Document.Width, repeat), y = ColorUvPixel(uv.y, clicked.Document.Height, repeat);
            byte[] before = clicked.Document.ColorSelectionMask;
            int operation = subtract || (before != null && before[y * clicked.Document.Width + x] != 0) ? 2 : add ? 1 : 0;
            var sources = new List<MultiColorSource> { first };
            var skipped = new List<string>();
            if (multiColorAll)
                foreach (var member in multiTargets)
                {
                    if (member == clicked || !member.Visible) continue;
                    MultiColorSource info;
                    if (!TryMultiColorSource(member, id, out info)) { skipped.Add(member.Renderer.name + " (slot " + (member.Slot + 1) + ")"); continue; }
                    if (!sources.Exists(info.SameSample)) sources.Add(info);
                }
            string details = skipped.Count == 0 ? "" : " Skipped " + string.Join(", ", skipped.ToArray()) + " (no compatible " + Modes[id] + ").";
            jobs.Enqueue(BuildMultiCustomSelection(id, sources, x, y, bits, connectedColors, colorTolerance, operation, details).GetEnumerator());
        }

        private IEnumerable<int> BuildMultiCustomSelection(int id, List<MultiColorSource> sources, int x, int y, int bits, bool connected,
            float tolerance, int operation, string details)
        {
            selectingColors = true;
            var results = new Dictionary<TexturePaintDocument, byte[]>();
            byte[] reference = null;
            try
            {
                foreach (var source in sources)
                {
                    MultiColorSource live;
                    if (!TryMultiColorSource(source.Member, id, out live) || !source.SameSample(live))
                    { Message("A selection source changed. Pick the color again."); yield break; }
                    var doc = source.Destination;
                    int width = source.Edited == null ? source.Image.width : source.Edited.Width;
                    int height = source.Edited == null ? source.Image.height : source.Edited.Height;
                    EnsureWorkspaceGrowth((long)width * height * 4 + (long)doc.Width * doc.Height * 12);
                    byte[] pixels;
                    if (source.Edited == null) pixels = ReadPaintPixels(source.Image);
                    else { source.Edited.RecomposeDirty(); pixels = source.Edited.Composite; }

                    Rect map = source.Mapping;
                    var sampler = new ClothingMaskReference(pixels, width, height, doc.Width, doc.Height, map.width, map.height,
                        map.x, map.y, source.Image.wrapMode == TextureWrapMode.Repeat, source.Image.filterMode != FilterMode.Point, true);
                    byte[] mapped = new byte[doc.Width * doc.Height * 4];
                    foreach (int work in sampler.CopyInto(mapped)) yield return work;
                    var request = reference == null
                        ? new TextureColorSelection(mapped, doc.Width, doc.Height, x, y, bits, connected, 0, null)
                        : new TextureColorSelection(mapped, doc.Width, doc.Height, reference, bits, 0, null);
                    if (reference == null) reference = request.ReferenceColor;
                    foreach (int work in request.Build(tolerance)) yield return work;
                    byte[] merged;
                    if (results.TryGetValue(doc, out merged))
                    {
                        // Different source mappings can feed one shared painting document.
                        // Combine their footprints first, then apply add/remove and record Undo once.
                        for (int i = 0; i < merged.Length; i++)
                        {
                            merged[i] |= request.Result[i];
                            if ((i & 65535) == 65535) yield return i;
                        }
                    }
                    else { results.Add(doc, request.Result); pendingColorMaskBytes += request.Result.LongLength; }
                }
                if (operation != 0)
                    foreach (var entry in results)
                    {
                        byte[] previous = entry.Key.ColorSelectionMask, result = entry.Value;
                        for (int i = 0; i < result.Length; i++)
                        {
                            byte old = previous == null ? (byte)0 : previous[i];
                            result[i] = operation == 1 ? (byte)(old | result[i]) : (byte)(old & ~result[i]);
                            if ((i & 65535) == 65535) yield return i;
                        }
                    }
                foreach (var source in sources)
                {
                    MultiColorSource live;
                    if (!multiTargets.Contains(source.Member) || !TryMultiColorSource(source.Member, id, out live) || !source.SameSample(live))
                    { Message("A selection source changed. Pick the color again."); yield break; }
                }
                InstallMultiColorResults(results, operation, details);
            }
            finally { selectingColors = false; pendingColorMaskBytes = 0; }
        }
    }
}
