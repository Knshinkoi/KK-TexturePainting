using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.220): when the see-through maps (alpha masks and textures with transparent parts)
    // of the meshes the brush has to consider do not fit the GPU mask buffer, name the meshes that take
    // the most space, so the user knows what to hide or uncheck (user request). Plain text work only.
    internal static class GpuMaskSpace
    {
        internal struct Entry
        {
            internal object Image;     // the map's pixels; meshes sharing one map count it once
            internal int Width, Height;
            internal long Bytes;
            internal string Mesh;
            internal bool Checked;     // being painted (otherwise it only blocks the brush)
        }

        private sealed class Group
        {
            internal int Width, Height;
            internal long Bytes;
            internal readonly List<string> Meshes = new List<string>();
            internal bool AnyChecked;
            internal int Order;        // first found first among equals, so the list is the same every time
        }

        internal static long Rounded(long bytes) { return (bytes + 3) & ~3L; } // as the GPU buffer stores them

        internal static string LimitMessage(long bytes, long limit)
        {
            const long mb = 1024 * 1024;
            // Round up so even a small excess is visible next to a whole-MB preset.
            long needed = (bytes + mb - 1) / mb;
            string summary = "The transparency masks need " + needed + " MB. Your GPU mask limit is " + (limit / mb) + " MB. ";
            // By Claude (0.50.225): only suggest sizes this graphics card can hold.
            int memory = PaintMemoryPreferences.GraphicsMemoryMiB, maximum = PaintMemoryPreferences.MaskPresets[0];
            foreach (int preset in PaintMemoryPreferences.MaskPresets)
            {
                if (!PaintMemoryPreferences.MaskPresetSafe(preset, memory)) continue;
                maximum = preset;
                if (bytes <= preset * mb)
                    return summary + "In Paint tools → Painting engine, set GPU mask limit to " + preset + " MB to fit these masks" +
                        (preset > PaintMemoryPreferences.RecommendedMaskMiB(memory) ? " (more than recommended for your graphics card; it uses more graphics memory)." : ".");
            }

            string setting = limit < maximum * mb ? "Select " + maximum + " MB in Paint tools → Painting engine and reduce" : "Reduce";
            return summary + setting + " the resolution of the largest alpha masks or textures with transparency. " +
                "Free " + (needed - maximum) + " MB to fit the " + maximum + " MB maximum. Halving both dimensions cuts a map’s memory use to about one quarter.";
        }

        internal static string Describe(IList<Entry> entries, int largest)
        {
            var groups = new List<Group>();
            var byImage = new Dictionary<object, Group>();
            foreach (var entry in entries)
            {
                if (entry.Image == null) continue;
                Group group;
                if (!byImage.TryGetValue(entry.Image, out group))
                {
                    group = new Group { Width = entry.Width, Height = entry.Height, Bytes = Rounded(entry.Bytes), Order = groups.Count };
                    byImage.Add(entry.Image, group); groups.Add(group);
                }
                string name = (entry.Mesh ?? "?") + (entry.Checked ? " (checked)" : "");
                if (!group.Meshes.Contains(name)) group.Meshes.Add(name);
                group.AnyChecked |= entry.Checked;
            }
            if (groups.Count == 0) return null;
            // Largest first; at equal size, maps only blocking the brush first (those are the ones to hide).
            groups.Sort((a, b) => a.Bytes != b.Bytes ? b.Bytes.CompareTo(a.Bytes) : a.AnyChecked != b.AnyChecked ? a.AnyChecked.CompareTo(b.AnyChecked) : a.Order.CompareTo(b.Order));

            var text = new StringBuilder();
            text.Append("Largest masks: ");
            int shown = Math.Min(Math.Max(1, largest), groups.Count);
            for (int i = 0; i < shown; i++)
            {
                var group = groups[i];
                if (i > 0) text.Append("; ");
                const int names = 3;
                for (int k = 0; k < group.Meshes.Count && k < names; k++) text.Append(k == 0 ? "" : ", ").Append(group.Meshes[k]);
                if (group.Meshes.Count > names) text.Append(" and ").Append(group.Meshes.Count - names).Append(" more");
                text.Append(" (").Append(group.Width).Append(" × ").Append(group.Height).Append(", ").Append(Megabytes(group.Bytes)).Append(")");
            }
            if (groups.Count > shown) text.Append("; and ").Append(groups.Count - shown).Append(groups.Count - shown == 1 ? " smaller map" : " smaller maps");
            text.Append(".");
            text.Append(" Hiding meshes you are not painting near can also reduce mask usage. CPU painting gives the same result, only slower.");
            return text.ToString();
        }

        internal static string Megabytes(long bytes)
        {
            double mb = bytes / (1024.0 * 1024.0);
            return (mb >= 10 ? Math.Round(mb).ToString("0", System.Globalization.CultureInfo.InvariantCulture)
                : mb.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)) + " MB";
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        // The full explanation for a GPU fallback; other errors keep their own text.
        private string GpuFallbackText(Exception error, bool multi)
        {
            if (!(error is GpuMaskLimitException)) return error.Message;
            try
            {
                var entries = new List<GpuMaskSpace.Entry>();
                if (multi)
                {
                    foreach (var part in multiViewTargets)
                        if (part.Visible && part.Surface != null && part.Renderer)
                            AddMaskEntry(entries, part.Surface.Surface, part.Renderer.name, true);
                    foreach (var blocker in multiBlockers)
                        if (blocker.Renderer && !blocker.Unreadable) AddMaskEntry(entries, blocker.Tree, blocker.Renderer.name, false);
                }
                else
                {
                    if (surface != null && target) AddMaskEntry(entries, surface.Surface, target.name, true);
                    foreach (var blocker in singleBlockers)
                        if (blocker.Renderer && !blocker.Unreadable) AddMaskEntry(entries, blocker.Tree, blocker.Renderer.name, false);
                }
                string report = GpuMaskSpace.Describe(entries, 5);
                return report == null ? error.Message : error.Message + " " + report;
            }
            catch (Exception) { return error.Message; }
        }

        private static void AddMaskEntry(List<GpuMaskSpace.Entry> entries, BrushSurface tree, string mesh, bool painted)
        {
            PaintCutout mask = tree == null ? null : tree.Cutout;
            if (mask == null || mask.Coverage == null) return;
            entries.Add(new GpuMaskSpace.Entry { Image = mask.Coverage, Width = mask.Width, Height = mask.Height,
                Bytes = mask.Coverage.LongLength, Mesh = mesh, Checked = painted });
        }
    }
}
