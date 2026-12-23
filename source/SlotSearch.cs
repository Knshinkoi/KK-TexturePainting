using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Text;

namespace ClothingFitPreview
{
    // By Claude (0.50.291): finding a texture slot without knowing its exact name (user request: "as loose as
    // possible"). Capital letters, spaces, underscores and the order of the words don't matter; parts of words,
    // typing slips and letters that only appear in the same order still find something. The closest come first.
    internal static class SlotSearch
    {
        internal const int None = int.MaxValue;
        private static readonly HashSet<string> General = new HashSet<string> { "tex", "texture", "textures", "map", "maps", "mask", "masks", "slot", "image", "the", "a", "of", "for", "my" };

        // Letters and digits only, in small letters.
        internal static string Squash(string text)
        {
            var kept = new StringBuilder();
            foreach (char c in text ?? "") if (char.IsLetterOrDigit(c)) kept.Append(char.ToLowerInvariant(c));
            return kept.ToString();
        }

        // "1st_ShadeMap" is 1st, shade, map; "UVMask2" is uv, mask, 2.
        internal static List<string> Parts(string text)
        {
            var parts = new List<string>(); var part = new StringBuilder();
            text = text ?? "";
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                bool sign = !char.IsLetterOrDigit(c);
                if (part.Length > 0 && !sign)
                {
                    char before = text[i - 1];
                    if ((char.IsUpper(c) && (char.IsLower(before) || (char.IsUpper(before) && i + 1 < text.Length && char.IsLower(text[i + 1])))) ||
                        (char.IsDigit(c) && char.IsLetter(before)) || (char.IsDigit(before) && char.IsUpper(c))) { parts.Add(part.ToString()); part.Length = 0; }
                }
                if (!sign) part.Append(char.ToLowerInvariant(c));
                else if (part.Length > 0) { parts.Add(part.ToString()); part.Length = 0; }
            }
            if (part.Length > 0) parts.Add(part.ToString());
            return parts;
        }

        private static List<string> Words(string typed)
        {
            var words = Parts(typed);
            for (int i = 0; i < words.Count; i++)
                words[i] = words[i] == "first" ? "1st" : words[i] == "second" ? "2nd" : words[i] == "third" ? "3rd" : words[i] == "grey" ? "gray" : words[i] == "colour" ? "color" : words[i];
            return words;
        }

        // Lower is closer; None: nothing in common worth showing.
        internal static int Score(string name, string typed)
        {
            string whole = Squash(name);
            var words = Words(typed);
            string all = string.Join("", words.ToArray());
            if (all.Length == 0 || whole.Length == 0) return None;
            if (whole == all) return 0;
            if (whole.StartsWith(all, StringComparison.Ordinal)) return 1;
            if (whole.Contains(all)) return 2;
            if (words.TrueForAll(w => whole.Contains(w))) return 3;          // the words in any order
            if (Pieces(all, Parts(name), 0)) return 4;                       // the same without spaces: "mapshade"
            var telling = words.FindAll(w => !General.Contains(w));
            if (telling.Count > 0 && telling.Count < words.Count && telling.TrueForAll(w => whole.Contains(w))) return 5; // "height map" for HeightTex
            if (telling.Count == 0) telling = words;

            int slips = 0;
            foreach (string word in telling)
            {
                int allowed = word.Length < 4 ? 0 : word.Length < 7 ? 1 : 2, wrong = Slips(whole, word);
                slips = wrong > allowed ? 1000 : slips + wrong;
            }
            if (slips < 1000) return 5 + Math.Min(4, Math.Max(1, slips));    // typing slips: "hieght", "dispalce"
            if (all.Length >= 4 && Slips(whole, all) <= (all.Length < 7 ? 1 : 2)) return 10;
            if (all.Length >= 2 && InOrder(whole, all)) return 12;           // "htx", "1sm"
            int found = 0;
            foreach (string word in telling) if (word.Length >= 2 && whole.Contains(word)) found++;
            if (found > 0) return 14 + Math.Min(5, telling.Count - found);
            if (Shared(whole, all) >= Math.Max(3, (all.Length + 1) / 2)) return 22;
            return all.Length >= 3 && SameLetters(whole, all) ? 25 : None;
        }

        // 'typed' is made of the starts of the name's parts, in any order and each used once.
        private static bool Pieces(string typed, List<string> parts, int used)
        {
            if (typed.Length == 0) return true;
            for (int i = 0; i < parts.Count && i < 31; i++)
            {
                if ((used & (1 << i)) != 0) continue;
                for (int length = Math.Min(parts[i].Length, typed.Length); length >= Math.Min(2, parts[i].Length); length--)
                    if (length <= typed.Length && string.CompareOrdinal(parts[i], 0, typed, 0, length) == 0 && Pieces(typed.Substring(length), parts, used | (1 << i))) return true;
            }
            return false;
        }

        // The fewest wrong, missing, extra or swapped letters between 'word' and any stretch of 'text'.
        internal static int Slips(string text, string word)
        {
            int n = word.Length;
            int[] older = null, above = new int[text.Length + 1], row;
            for (int i = 1; i <= n; i++)
            {
                row = new int[text.Length + 1]; row[0] = i;
                for (int j = 1; j <= text.Length; j++)
                {
                    int best = Math.Min(Math.Min(above[j], row[j - 1]) + 1, above[j - 1] + (word[i - 1] == text[j - 1] ? 0 : 1));
                    if (i > 1 && j > 1 && word[i - 1] == text[j - 2] && word[i - 2] == text[j - 1]) best = Math.Min(best, older[j - 2] + 1);
                    row[j] = best;
                }
                older = above; above = row;
            }
            int least = n;
            foreach (int value in above) least = Math.Min(least, value);
            return least;
        }

        private static bool InOrder(string text, string letters)
        {
            int at = 0;
            foreach (char c in letters) { at = text.IndexOf(c, at) + 1; if (at == 0) return false; }
            return true;
        }

        private static int Shared(string a, string b)
        {
            int best = 0;
            for (int i = 0; i < a.Length; i++) for (int j = 0; j < b.Length; j++)
            {
                int length = 0;
                while (i + length < a.Length && j + length < b.Length && a[i + length] == b[j + length]) length++;
                best = Math.Max(best, length);
            }
            return best;
        }

        private static bool SameLetters(string text, string letters)
        {
            var left = new List<char>(text);
            foreach (char c in letters) if (!left.Remove(c)) return false;
            return true;
        }

        // The closest first. Far guesses are left out when something fits well.
        internal static List<T> Rank<T>(IEnumerable<T> items, Func<T, string> name, string typed)
        {
            var scored = new List<KeyValuePair<int, T>>(); int best = None;
            foreach (T item in items)
            {
                int score = Score(name(item), typed);
                if (score == None) continue;
                scored.Add(new KeyValuePair<int, T>(score, item)); best = Math.Min(best, score);
            }
            int furthest = best <= 5 ? 9 : best <= 12 ? 19 : None;
            scored.RemoveAll(x => x.Key > furthest);
            scored.Sort(delegate (KeyValuePair<int, T> a, KeyValuePair<int, T> b)
            {
                string first = name(a.Value), second = name(b.Value);
                return a.Key != b.Key ? a.Key.CompareTo(b.Key) : first.Length != second.Length ? first.Length.CompareTo(second.Length) : string.CompareOrdinal(first, second);
            });
            return scored.ConvertAll(x => x.Value);
        }

        // The one slot that is clearly meant, or null with the closest names in 'near'.
        internal static string Resolve(List<string> names, string typed, List<string> near)
        {
            near.Clear();
            string exact = (typed ?? "").Trim();
            if (names.Contains(exact)) return exact;
            if (names.Contains("_" + exact)) return "_" + exact;
            var ranked = Rank(names, n => n, typed);
            if (ranked.Count == 0) return null;
            int first = Score(ranked[0], typed), second = ranked.Count > 1 ? Score(ranked[1], typed) : None;
            if (first == 0 ? second != 0 : (first <= 5 && second > first) || (first <= 9 && second == None)) return ranked[0];
            for (int i = 0; i < ranked.Count && i < 3; i++) near.Add(ranked[i]);
            return null;
        }
    }

    // The texture slots each shader has, from the list Material Editor loads for its own window. Unity 5.6 can't
    // list a shader's properties. Without Material Editor there are only the names used before.
    internal static class ShaderSlotNames
    {
        private static FieldInfo table;
        private static bool looked;
        private static readonly Dictionary<string, List<string>> known = new Dictionary<string, List<string>>();
        private static int knownShaders = -1;

        internal static List<string> For(string shader)
        {
            try
            {
                if (!looked)
                {
                    looked = true;
                    Type editor = Type.GetType("MaterialEditorAPI.MaterialEditorPluginBase, " + PaintGameTarget.ModPrefix + "MaterialEditor", false);
                    table = editor == null ? null : editor.GetField("XMLShaderProperties", BindingFlags.Public | BindingFlags.Static);
                }
                return Read(table == null ? null : table.GetValue(null) as IDictionary, shader ?? "");
            }
            catch (Exception) { return new List<string>(); } // another Material Editor version: the search still knows the names used before
        }

        internal static List<string> Read(IDictionary shaders, string shader)
        {
            if (shaders == null) return new List<string>();
            if (knownShaders != shaders.Count) { known.Clear(); knownShaders = shaders.Count; }
            List<string> names;
            if (known.TryGetValue(shader, out names)) return names;
            names = new List<string>();
            var seen = new HashSet<string>();
            // A shader Material Editor has no list for: every name it knows; the material says which ones it has.
            if (shaders.Contains(shader)) Add(shaders[shader] as IDictionary, names, seen);
            else foreach (object list in shaders.Values) Add(list as IDictionary, names, seen);
            return known[shader] = names;
        }

        private static void Add(IDictionary properties, List<string> names, HashSet<string> seen)
        {
            if (properties == null) return;
            foreach (DictionaryEntry pair in properties)
            {
                if (pair.Value == null) continue;
                var kind = pair.Value.GetType().GetField("Type");
                object value = kind == null ? null : kind.GetValue(pair.Value);
                if (value == null || value.ToString() != "Texture") continue;
                string name = "_" + (pair.Key as string ?? "").TrimStart('_');
                if (CustomSlotNames.Valid(name) && seen.Add(name)) names.Add(name);
            }
        }
    }
}
