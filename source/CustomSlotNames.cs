using System;
using System.Collections.Generic;
using BepInEx.Configuration;

namespace ClothingFitPreview
{
    // By Claude (0.50.183): custom texture slot names (shader properties) opened or used as a guide
    // before. The guide list offers the ones the current material has, read straight from it, so a
    // slot never has to be opened for editing (or stay open) to be used as a guide.
    internal static class CustomSlotNames
    {
        private const int Limit = 40;
        private static ConfigEntry<string> entry;
        private static readonly List<string> names = new List<string>();

        internal static void Initialize(ConfigFile file)
        {
            names.Clear(); entry = null;
            if (file == null) return;
            entry = file.Bind("Custom texture slots", "RememberedNames", "",
                "Custom texture slot names opened or used as a guide before, separated by commas. The guide list offers the ones the current material has.");
            foreach (string part in (entry.Value ?? "").Split(','))
            {
                string name = part.Trim();
                if (Valid(name) && !names.Contains(name)) names.Add(name);
            }
            while (names.Count > Limit) names.RemoveAt(0);
        }

        internal static List<string> All { get { return names; } }

        internal static void Remember(string property)
        {
            if (!Valid(property) || names.Contains(property)) return;
            names.Add(property);
            while (names.Count > Limit) names.RemoveAt(0);
            if (entry != null) entry.Value = string.Join(",", names.ToArray());
        }

        internal static bool Valid(string property)
        {
            if (string.IsNullOrEmpty(property) || property.Length < 2 || property[0] != '_') return false;
            for (int i = 1; i < property.Length; i++)
                if (!char.IsLetterOrDigit(property[i]) && property[i] != '_') return false;
            return true;
        }
    }
}
