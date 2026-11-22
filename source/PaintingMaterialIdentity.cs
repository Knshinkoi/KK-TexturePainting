using System;

namespace BodyNormalBaker
{
    // Stable material identity used by texture seam padding.
    internal static class PaintingMaterialIdentity
    {
        internal static string MaterialKey(int id, string name, string shader)
        {
            string normalized = NormalizeName(name);
            if (normalized.Length == 0 || String.IsNullOrEmpty(shader)) return "id:" + id;
            return "named:" + normalized.Length + ":" + normalized + shader.Length + ":" + shader;
        }
        internal static string NormalizeName(string name)
        {
            string value = (name ?? String.Empty).Trim();
            bool changed;
            do
            {
                changed = false;
                foreach (string suffix in new[] { " (Instance)", " (Clone)" })
                    if (value.EndsWith(suffix, StringComparison.Ordinal))
                    { value = value.Substring(0, value.Length - suffix.Length).TrimEnd(); changed = true; }
            } while (changed);
            return value;
        }
    }
}
