using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using BepInEx.Configuration;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.290): the canvas an empty texture slot starts with: a size and one color with its
    // opacity. The plugin can't know what a custom shader wants in a slot (gray for a displacement map,
    // nothing for an overlay), so the user decides, and the choice is remembered for that slot of that shader.
    // Kept free of panel state so it can be checked outside the game.
    internal sealed class StartingTemplate
    {
        internal const int MaxSide = 4096, NameLength = 30;
        internal string Name = "";
        internal int Width = 1024, Height = 1024;
        internal Color32 Color = new Color32(255, 255, 255, 255);

        internal static bool ValidSide(int side) { return side >= 1 && side <= MaxSide; }
        internal bool Same(int width, int height, Color32 color) { return Width == width && Height == height && SameColor(Color, color); }

        // Two fully transparent colors are only the same when their hidden colors are, as shaders can read those.
        internal static bool SameColor(Color32 a, Color32 b) { return a.r == b.r && a.g == b.g && a.b == b.b && a.a == b.a; }

        internal byte[] Pixels()
        {
            var pixels = new byte[checked(Width * Height * 4)];
            if (pixels.Length < 4) return pixels;
            pixels[0] = Color.r; pixels[1] = Color.g; pixels[2] = Color.b; pixels[3] = Color.a;
            for (int done = 4; done < pixels.Length; done *= 2) Buffer.BlockCopy(pixels, 0, pixels, done, Math.Min(done, pixels.Length - done));
            return pixels;
        }

        internal static string ColorName(Color32 c)
        {
            if (c.a == 0) return "Transparent";
            string name = c.r == 255 && c.g == 255 && c.b == 255 ? "White" : c.r == 0 && c.g == 0 && c.b == 0 ? "Black" :
                c.r == 128 && c.g == 128 && c.b == 128 ? "50% gray" : string.Format(CultureInfo.InvariantCulture, "#{0:X2}{1:X2}{2:X2}", c.r, c.g, c.b);
            return c.a == 255 ? name : name + ", " + Mathf.RoundToInt(c.a / 2.55f) + "% opacity";
        }

        internal string Describe() { return ColorName(Color) + " · " + Width + " × " + Height; }

        // ---- which slots, and what they start with when nothing is remembered ----

        // Normal maps start flat and the garment's Color mask has rules of its own.
        internal static bool Eligible(string property)
        {
            return !string.IsNullOrEmpty(property) && property[0] == '_' && property != "_NormalMap" && property != "_NormalMapDetail" &&
                property != "_HairGloss" && property != "_ColorMask" && property != "_overtex1";
        }

        internal static StartingTemplate Usual(string property)
        {
            bool mask = property == "_LineMask" || property == "_DetailMask";
            return new StartingTemplate { Color = mask ? new Color32(0, 0, 0, 0) : new Color32(255, 255, 255, 255) };
        }

        internal static string UsualName(string property) { return Usual(property).Color.a == 0 ? "transparent black" : "white"; }

        // ---- as text, for the settings file ----

        internal string Encode()
        {
            return Width.ToString(CultureInfo.InvariantCulture) + "|" + Height.ToString(CultureInfo.InvariantCulture) + "|" +
                string.Format(CultureInfo.InvariantCulture, "{0:X2}{1:X2}{2:X2}{3:X2}", Color.r, Color.g, Color.b, Color.a);
        }

        internal static bool TryDecode(string[] parts, int at, out StartingTemplate value)
        {
            value = null;
            int width, height; uint color;
            if (parts.Length != at + 3 || !int.TryParse(parts[at], NumberStyles.None, CultureInfo.InvariantCulture, out width) ||
                !int.TryParse(parts[at + 1], NumberStyles.None, CultureInfo.InvariantCulture, out height) || !ValidSide(width) || !ValidSide(height) ||
                parts[at + 2].Length != 8 || !uint.TryParse(parts[at + 2], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out color)) return false;
            value = new StartingTemplate { Width = width, Height = height, Color = new Color32((byte)(color >> 24), (byte)(color >> 16), (byte)(color >> 8), (byte)color) };
            return true;
        }
    }

    internal static class StartingTemplates
    {
        internal const int MaxSaved = 64, MaxRemembered = 512;
        private static ConfigEntry<string> savedEntry, rememberedEntry;
        private static List<StartingTemplate> saved;
        private static Dictionary<string, StartingTemplate> remembered;

        internal static void Initialize(ConfigFile config)
        {
            savedEntry = config.Bind("Painting", "StartingTemplates", "", "Templates saved for other textures: name|width|height|RRGGBBAA, separated by ;. Change them in the plugin.");
            rememberedEntry = config.Bind("Painting", "RememberedStarts", "", "What an empty texture slot starts with: shader|property|width|height|RRGGBBAA, separated by ;. Change them in the plugin.");
            saved = null; remembered = null;
        }

        internal static List<StartingTemplate> Saved { get { return saved ?? (saved = DecodeSaved(savedEntry == null ? "" : savedEntry.Value)); } }
        private static Dictionary<string, StartingTemplate> Remembered
        { get { return remembered ?? (remembered = DecodeRemembered(rememberedEntry == null ? "" : rememberedEntry.Value)); } }

        // ---- remembered for a slot of a shader ----

        private static string SlotKey(string shader, string property) { return Uri.EscapeDataString(shader ?? "") + "|" + Uri.EscapeDataString(property ?? ""); }

        internal static StartingTemplate For(string shader, string property)
        {
            StartingTemplate value;
            return StartingTemplate.Eligible(property) && Remembered.TryGetValue(SlotKey(shader, property), out value) ? value : null;
        }

        // What a new edit of this empty slot starts with.
        internal static StartingTemplate Start(string shader, string property) { return For(shader, property) ?? StartingTemplate.Usual(property); }

        // null forgets it.
        internal static void Remember(string shader, string property, StartingTemplate value)
        {
            string key = SlotKey(shader, property);
            if (value == null) { if (!Remembered.Remove(key)) return; }
            else
            {
                if (!Remembered.ContainsKey(key) && Remembered.Count >= MaxRemembered) throw new InvalidOperationException("The plugin already remembers " + MaxRemembered + " starting templates.");
                Remembered[key] = new StartingTemplate { Width = value.Width, Height = value.Height, Color = value.Color };
            }
            if (rememberedEntry != null) rememberedEntry.Value = EncodeRemembered(Remembered);
        }

        // ---- saved for other textures ----

        // Null when it was saved, otherwise what is wrong with the name.
        internal static string Save(string name, StartingTemplate value)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0) return "Type a name first.";
            if (Saved.Exists(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase))) return "That name is already used. Try another.";
            if (Saved.Count >= MaxSaved) return "You have " + MaxSaved + " templates, which is the limit. Delete one first.";
            Saved.Add(new StartingTemplate { Name = name, Width = value.Width, Height = value.Height, Color = value.Color });
            Keep(); return null;
        }

        internal static void Delete(StartingTemplate template) { if (Saved.Remove(template)) Keep(); }
        private static void Keep() { if (savedEntry != null) savedEntry.Value = EncodeSaved(Saved); }

        // ---- text ----

        internal static string EncodeSaved(List<StartingTemplate> list)
        {
            var text = new StringBuilder();
            foreach (var t in list) text.Append(text.Length == 0 ? "" : ";").Append(Uri.EscapeDataString(t.Name)).Append('|').Append(t.Encode());
            return text.ToString();
        }

        // Entries that can't be read are left out; the others are kept.
        internal static List<StartingTemplate> DecodeSaved(string text)
        {
            var list = new List<StartingTemplate>();
            foreach (string item in (text ?? "").Split(';'))
            {
                var parts = item.Split('|'); StartingTemplate value;
                if (list.Count >= MaxSaved || !StartingTemplate.TryDecode(parts, 1, out value)) continue;
                value.Name = Uri.UnescapeDataString(parts[0]).Trim();
                if (value.Name.Length > StartingTemplate.NameLength) value.Name = value.Name.Substring(0, StartingTemplate.NameLength);
                if (value.Name.Length != 0 && !list.Exists(t => string.Equals(t.Name, value.Name, StringComparison.OrdinalIgnoreCase))) list.Add(value);
            }
            return list;
        }

        internal static string EncodeRemembered(Dictionary<string, StartingTemplate> map)
        {
            var text = new StringBuilder();
            foreach (var pair in map) text.Append(text.Length == 0 ? "" : ";").Append(pair.Key).Append('|').Append(pair.Value.Encode());
            return text.ToString();
        }

        internal static Dictionary<string, StartingTemplate> DecodeRemembered(string text)
        {
            var map = new Dictionary<string, StartingTemplate>(StringComparer.Ordinal);
            foreach (string item in (text ?? "").Split(';'))
            {
                var parts = item.Split('|'); StartingTemplate value;
                if (map.Count < MaxRemembered && StartingTemplate.TryDecode(parts, 2, out value)) map[parts[0] + "|" + parts[1]] = value;
            }
            return map;
        }
    }

    // What is typed and chosen in the window.
    internal sealed class StartingTemplateForm
    {
        internal string Slot, Property, Shader;
        internal string WidthText = "", HeightText = "", OpacityText = "", NameText = "", Error;
        internal bool Keep = true, Remember = true, Naming;
        internal Color32 Color = new Color32(255, 255, 255, 255); // always opaque here; Opacity holds the rest
        internal int Opacity = 100;
        private double ratio = 1;

        internal static readonly StartingTemplate[] BuiltIn = {
            new StartingTemplate { Name = "White", Color = new Color32(255, 255, 255, 255) },
            new StartingTemplate { Name = "Black", Color = new Color32(0, 0, 0, 255) },
            new StartingTemplate { Name = "50% gray", Color = new Color32(128, 128, 128, 255) },
            new StartingTemplate { Name = "Transparent", Color = new Color32(255, 255, 255, 0) } };

        private static string Text(int value) { return value.ToString(CultureInfo.InvariantCulture); }
        private static bool Side(string text, out int value)
        { return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out value) && StartingTemplate.ValidSide(value); }
        private static string Digits(string text)
        {
            var kept = new StringBuilder();
            foreach (char c in text ?? "") if (c >= '0' && c <= '9') kept.Append(c);
            return kept.ToString();
        }

        internal void TakeColor(Color32 value) { Color = new Color32(value.r, value.g, value.b, 255); SetOpacity(Mathf.RoundToInt(value.a / 2.55f)); }
        internal void Take(StartingTemplate value) { TakeColor(value.Color); TakeSize(value.Width, value.Height); }
        internal void TakeSize(int width, int height) { WidthText = Text(width); HeightText = Text(height); ratio = width / (double)height; shownWidth = width; shownHeight = height; Error = null; }

        internal void SetOpacity(int value) { Opacity = Math.Max(0, Math.Min(100, value)); OpacityText = Text(Opacity); Error = null; }
        internal void TypeOpacity(string text)
        {
            OpacityText = Digits(text); Error = null;
            int value;
            if (int.TryParse(OpacityText, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value <= 100) Opacity = value;
        }

        internal void TypeWidth(string text)
        {
            WidthText = Digits(text); Error = null; int width;
            if (Keep && Side(WidthText, out width)) HeightText = Text(Clamp(width / ratio));
        }
        internal void TypeHeight(string text)
        {
            HeightText = Digits(text); Error = null; int height;
            if (Keep && Side(HeightText, out height)) WidthText = Text(Clamp(height * ratio));
        }
        private static int Clamp(double side) { return Math.Max(1, Math.Min(StartingTemplate.MaxSide, (int)Math.Round(side, MidpointRounding.AwayFromZero))); }

        // Turned on again, it keeps the shape typed meanwhile.
        internal void SetKeep(bool keep)
        {
            int width, height;
            if (keep && !Keep && Side(WidthText, out width) && Side(HeightText, out height)) ratio = width / (double)height;
            Keep = keep;
        }

        internal bool Reads(StartingTemplate value, bool size)
        {
            int width, height;
            var color = value.Color; int opacity = Mathf.RoundToInt(color.a / 2.55f);
            return opacity == Opacity && color.r == Color.r && color.g == Color.g && color.b == Color.b &&
                (!size || (Side(WidthText, out width) && Side(HeightText, out height) && width == value.Width && height == value.Height));
        }

        internal bool IsSquare(int side) { return WidthText == Text(side) && HeightText == Text(side); }

        // By Claude (0.50.291): for the picture in the window; the last size that could be read.
        private int shownWidth = 1, shownHeight = 1;
        private void NoteSize()
        {
            int width, height;
            if (Side(WidthText, out width) && Side(HeightText, out height)) { shownWidth = width; shownHeight = height; }
        }
        internal float Shape { get { NoteSize(); return shownWidth / (float)shownHeight; } }
        internal string Summary
        {
            get { NoteSize(); return new StartingTemplate { Width = shownWidth, Height = shownHeight, Color = new Color32(Color.r, Color.g, Color.b, (byte)Mathf.RoundToInt(Opacity * 2.55f)) }.Describe(); }
        }

        internal string ShapeNote
        {
            get
            {
                int width, height;
                return Side(WidthText, out width) && Side(HeightText, out height) && width != height ? "Not square: " + width + " × " + height : null;
            }
        }

        // Null, with Error set, when something can't be used.
        internal StartingTemplate Read()
        {
            int width, height, opacity; Error = null;
            if (!Side(WidthText, out width) || !Side(HeightText, out height)) { Error = "Type whole numbers from 1 to 4096 for the width and height."; return null; }
            if (!int.TryParse(OpacityText, NumberStyles.None, CultureInfo.InvariantCulture, out opacity) || opacity > 100) { Error = "Type an opacity from 0 to 100."; return null; }
            return new StartingTemplate { Width = width, Height = height, Color = new Color32(Color.r, Color.g, Color.b, (byte)Mathf.RoundToInt(opacity * 2.55f)) };
        }
    }

    internal sealed partial class TexturePaintDocument
    {
        private byte[] startColorFor; private bool startColorKnown; private Color32 startColor;

        // The one color of the image under the layers; false for a picture. Scanned once for each image.
        internal bool StartColor(out Color32 color)
        {
            if (!ReferenceEquals(startColorFor, Original))
            {
                startColorFor = Original; startColor = new Color32(Original[0], Original[1], Original[2], Original[3]); startColorKnown = true;
                for (int i = 4; i < Original.Length; i++) if (Original[i] != Original[i & 3]) { startColorKnown = false; break; }
            }
            color = startColor; return startColorKnown;
        }

        internal bool StartsAs(StartingTemplate value)
        {
            Color32 color;
            return Width == value.Width && Height == value.Height && StartColor(out color) && StartingTemplate.SameColor(color, value.Color);
        }

        internal bool HasNoPaint
        {
            get
            {
                if (UvBaseCoverage != null || AtlasExpanded) return false;
                foreach (var layer in Layers) if (layer.Tiles.Count != 0) return false;
                return true;
            }
        }

        // One Undo step; the layers and their settings stay.
        internal void StartFrom(StartingTemplate value)
        {
            if (!HasNoPaint) throw new InvalidOperationException("This texture is already painted, so its start can't be changed anymore.");
            var pixels = value.Pixels();
            AdoptBase(value.Width, value.Height, pixels);
            var step = undo.Last;
            if (step != null && step.Value.NewResolution != null && ReferenceEquals(step.Value.NewResolution.Original, pixels)) step.Value.ActionName = "Create starting template";
        }
    }
}
