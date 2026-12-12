using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.233): when a saved edit (Primary UVs, Secondary UVs or painted normals) no
    // longer fits its mesh, say so in plain words instead of silently showing the game's layout.
    // The numbers tell a tiny rounding drift apart from a mesh that really changed. Each misfit is
    // reported once per game session (same mesh key and same saved data).
    public sealed partial class ClothingUvController
    {
        private static readonly HashSet<string> reportedMisfits = new HashSet<string>(StringComparer.Ordinal);
        private static readonly List<string> misfitNotices = new List<string>();
        private const int MaxMisfitNotices = 6;

        // Taken by the painting window (shown as its message) the next time it runs.
        internal static string TakeMisfitNotices()
        {
            if (misfitNotices.Count == 0) return null;
            string text = string.Join(" ", misfitNotices.ToArray());
            misfitNotices.Clear();
            return text;
        }

        private void ReportSavedEditMisfit(Renderer renderer, string key, byte[] primary, Vector2[] uv,
            byte[] secondary, Vector2[] uv2, byte[] normals, Vector3[] sourceNormals)
        {
            string id = key + "|" + Fingerprint(primary) + "|" + Fingerprint(secondary) + "|" + Fingerprint(normals);
            if (!reportedMisfits.Add(id)) return;
            var parts = new List<string>();
            var names = new List<string>();
            if (primary != null) { names.Add("Primary UVs"); parts.Add("Primary UVs: " + ClothingUvPatch.DescribeMisfit(primary, uv)); }
            if (secondary != null) { names.Add("Secondary UVs"); parts.Add("Secondary UVs: " + ClothingUvPatch.DescribeMisfit(secondary, uv2)); }
            if (normals != null) { names.Add("normals"); parts.Add("normals: " + ClothingNormalPatch.DescribeMisfit(normals, sourceNormals)); }
            string mesh = renderer ? renderer.name : "a mesh";
            string who = CharacterLabel();
            string text = "The saved " + JoinWords(names) + " on " + mesh + (who.Length == 0 ? "" : " (" + who + ")") +
                " no longer fit " + (names.Count == 1 ? "its" : "their") + " mesh, so " + (names.Count == 1 ? "it is" : "they are") +
                " left off and the game's own " + (names.Count == 1 ? "layout shows" : "layouts show") + " there. " +
                string.Join("; ", parts.ToArray()) + ". Any other saved edits on this mesh still apply.";
            if (Plugin.Log != null) Plugin.Log.LogWarning(text + " [key " + key + "]");
            if (misfitNotices.Count < MaxMisfitNotices) misfitNotices.Add(text);
        }

        private string CharacterLabel()
        {
            try
            {
                var card = ChaControl ? ChaControl.chaFile : null;
                if (card != null && card.parameter != null && !string.IsNullOrEmpty(card.parameter.fullname)) return card.parameter.fullname;
            }
            catch (NullReferenceException) { }
            return "";
        }

        private static string JoinWords(List<string> words)
        {
            if (words.Count <= 1) return words.Count == 0 ? "" : words[0];
            return string.Join(", ", words.GetRange(0, words.Count - 1).ToArray()) + " and " + words[words.Count - 1];
        }

        private static string Fingerprint(byte[] bytes)
        {
            if (bytes == null) return "-";
            uint hash = 2166136261;
            foreach (byte value in bytes) { hash ^= value; hash *= 16777619; }
            return bytes.Length.ToString(CultureInfo.InvariantCulture) + ":" + hash.ToString("x8", CultureInfo.InvariantCulture);
        }

        internal static string Amount(float value)
        {
            return value > 0f && value < 5e-7f ? "less than 0.000001" : value.ToString("0.######", CultureInfo.InvariantCulture);
        }
    }

    internal static class SavedEditMisfitText
    {
        // "12 of 40 saved points still match; 28 are off by up to 0.25 (the mesh's layout changed)."
        internal static string Points(int total, int matching, int tiny, float worst, string tinyWords, string changedWords)
        {
            int off = total - matching;
            string text = matching + " of " + total + " saved points still match";
            if (off <= 0) return text;
            return text + ", " + off + " " + (off == 1 ? "is" : "are") + " off by up to " + ClothingUvController.Amount(worst) +
                " (" + (tiny == off ? tinyWords : changedWords) + ")";
        }
    }
}
