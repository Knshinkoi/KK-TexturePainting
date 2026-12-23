using System;
using System.Collections.Generic;

namespace ClothingFitPreview
{
    // By Claude (0.50.283): the list behind "Find an option". Text and matching only, so it can be checked
    // outside the game. When an option is added, renamed or removed, change its line here too.
    internal enum OptionPlace { None, Window, Project, Targets, Preview, Reference, View, Editing, Layers, Tools, Save, Projects }
    internal enum OptionFold { None, Falloff, Engine, Pattern, MirrorPlane, PenSettings, SelectionDisplay, Bake, Reference, Memory, Storage, Paths }
    // What has to be true before the option is shown. Each one leads to the option that makes it true.
    internal enum OptionNeed { None, Project, Character, Texture, UvClosed, Several, SeveralChecked, Mirror, Pen, NormalMap, NotNormalMap, RoundBrush, LayerMask, MainTexture, Docked }

    internal sealed class OptionEntry
    {
        internal string Name, Section, Words, Missing;
        internal string[] Draws, Said; // the text on the control; the words messages use for it
        internal string Tools;         // one letter per tool that shows it; the first one is chosen when another tool is active
        internal OptionPlace Place;
        internal OptionFold Fold;
        internal OptionNeed Need;
        internal string[] NameWords, OtherWords;
    }

    internal static class OptionIndex
    {
        internal static readonly List<OptionEntry> Entries = Build();

        // P Paint, E Eraser, S Smear, B Blur, A Select area, Y Eyedropper, T Path, N Normals, C Clone.
        private const string ToolLetters = "PEAYSBTNC";
        internal static int ToolOf(char letter) { return ToolLetters.IndexOf(letter); }
        internal static bool ShownWith(OptionEntry entry, int tool)
        { return entry.Tools == null || (tool >= 0 && tool < ToolLetters.Length && entry.Tools.IndexOf(ToolLetters[tool]) >= 0); }

        // The first thing to do, and the option that does it.
        internal static string NeedText(OptionNeed need)
        {
            switch (need)
            {
                case OptionNeed.Project: return "Create or open a project first";
                case OptionNeed.Character: return "Load this project's character first";
                case OptionNeed.Texture: return "Choose a texture in Painting targets first";
                case OptionNeed.UvClosed: return "Close the UV editor first";
                case OptionNeed.Several: return "Turn on Paint across multiple meshes first";
                case OptionNeed.SeveralChecked: return "Check two or more textures in Painting targets first";
                case OptionNeed.Mirror: return "Turn on Mirror painting first";
                case OptionNeed.Pen: return "Turn on Pen pressure first";
                case OptionNeed.NormalMap: return "Open the Normal map texture first";
                case OptionNeed.NotNormalMap: return "Not for normal maps: open the Main texture first";
                case OptionNeed.RoundBrush: return "Choose Round brush first";
                case OptionNeed.LayerMask: return "Add a mask to the layer first";
                case OptionNeed.MainTexture: return "Open the Main texture first";
                case OptionNeed.Docked: return "Not on the toolbar: click Dock back there first";
                default: return null;
            }
        }
        internal static string NeedLeadsTo(OptionNeed need)
        {
            switch (need)
            {
                case OptionNeed.Project: return "Create project";
                case OptionNeed.Texture: case OptionNeed.SeveralChecked: return "Painting targets";
                case OptionNeed.UvClosed: return "UV editor";
                case OptionNeed.Several: return "Paint across multiple meshes";
                case OptionNeed.Mirror: return "Mirror painting";
                case OptionNeed.Pen: return "Pen pressure";
                case OptionNeed.NormalMap: return "Normal map";
                case OptionNeed.NotNormalMap: case OptionNeed.MainTexture: return "Main texture";
                case OptionNeed.RoundBrush: return "Round brush";
                case OptionNeed.LayerMask: return "Layer mask";
                case OptionNeed.Docked: return "Dock back";
                default: return null;
            }
        }

        internal static OptionEntry Named(string name)
        {
            foreach (OptionEntry entry in Entries) if (entry.Name == name) return entry;
            return null;
        }

        // ---- Does this control show the option? "Brush size: 36 px", "▶  Falloff: Smooth" and "Undo   Ctrl+Z"
        // match their names; "Restore visibility" is not "Restore".
        internal static bool Shows(OptionEntry entry, string text)
        {
            if (string.IsNullOrEmpty(text)) return false;
            int start = 0;
            while (start < text.Length && (text[start] == ' ' || text[start] == '▶' || text[start] == '▼' || text[start] == '✓')) start++;
            foreach (string name in entry.Draws)
            {
                if (string.CompareOrdinal(text, start, name, 0, name.Length) != 0) continue;
                int end = start + name.Length;
                if (end >= text.Length) return true;
                if (char.IsLetterOrDigit(text[end])) continue;
                if (text[end] == ' ' && end + 1 < text.Length && char.IsLetterOrDigit(text[end + 1])) continue;
                return true;
            }
            return false;
        }

        // ---- Search
        private static readonly HashSet<string> Fillers = new HashSet<string> { "a", "an", "the", "to", "of", "i", "my", "how", "do", "is", "in", "for", "can", "option", "setting", "enable", "make", "turn", "get", "want", "with", "when", "where", "what", "change", "use" };

        internal static string[] Split(string text)
        {
            var words = new List<string>();
            var word = new System.Text.StringBuilder();
            foreach (char letter in (text ?? "").ToLowerInvariant() + " ")
            {
                if (char.IsLetterOrDigit(letter)) { word.Append(letter); continue; }
                if (letter == '\'' || letter == '’' || word.Length == 0) continue;
                words.Add(word.ToString().Replace("colour", "color").Replace("grey", "gray"));
                word.Length = 0;
            }
            return words.ToArray();
        }

        // Lower is better; 0: exactly the option's name; -1: no match. missing: how many words may not fit.
        private const int Slip = 8, Missed = 100;
        private static int Score(OptionEntry entry, List<string> typed, int missing)
        {
            int total = 0;
            if (entry.NameWords.Length == typed.Count)
            {
                int same = 0;
                while (same < typed.Count && entry.NameWords[same] == typed[same]) same++;
                if (same == typed.Count) return 0;
            }
            foreach (string word in typed)
            {
                int best = Best(entry.NameWords, word, 0);
                if (best < 0 || best > 2) { int other = Best(entry.OtherWords, word, 3); if (other >= 0 && (best < 0 || other < best)) best = other; }
                if (best < 0) { if (--missing < 0) return -1; best = Missed; }
                total += best;
            }
            return total + 1;
        }
        private static int Best(string[] words, string typed, int cost)
        {
            int best = -1;
            foreach (string word in words)
            {
                int score = word == typed ? 0 : word.StartsWith(typed, StringComparison.Ordinal) ? 1 :
                    typed.Length > word.Length && word.Length >= 4 && typed.Length - word.Length <= 2 && typed.StartsWith(word, StringComparison.Ordinal) ? 1 :
                    typed.Length >= 5 && OneSlip(word, typed) ? Slip : -1;
                if (score >= 0 && (best < 0 || score + cost < best)) best = score + cost;
            }
            return best;
        }
        // One letter wrong, missing, extra or swapped, at the start of the word ("trasparent").
        private static bool OneSlip(string word, string typed)
        {
            int i = 0, n = typed.Length, m = word.Length;
            while (i < n && i < m && word[i] == typed[i]) i++;
            if (i == 0) return false;
            return Rest(word, i + 1, typed, i + 1) || Rest(word, i + 1, typed, i) || Rest(word, i, typed, i + 1) ||
                (i + 1 < n && i + 1 < m && word[i] == typed[i + 1] && word[i + 1] == typed[i] && Rest(word, i + 2, typed, i + 2));
        }
        private static bool Rest(string word, int a, string typed, int b)
        { int left = typed.Length - b; return left >= 0 && a + left <= word.Length && string.CompareOrdinal(word, a, typed, b, left) == 0; }

        // Fills found with the best matches first. Returns how many there are in all.
        internal static int Search(string text, List<OptionEntry> found, int limit)
        {
            found.Clear();
            var typed = new List<string>(Split(text));
            if (typed.Count > 1)
            {
                var useful = typed.FindAll(delegate(string word) { return !Fillers.Contains(word); });
                if (useful.Count > 0) typed = useful;
            }
            if (typed.Count == 0) return 0;
            var scored = new List<KeyValuePair<int, int>>();
            // When no option fits every word, the ones that fit all but one are still a good guess.
            for (int missing = 0; missing <= (typed.Count > 1 ? 1 : 0) && scored.Count == 0; missing++)
                for (int i = 0; i < Entries.Count; i++)
                {
                    int score = Score(Entries[i], typed, missing);
                    if (score >= 0) scored.Add(new KeyValuePair<int, int>(score, i));
                }
            // A guess for a typing slip is only useful when nothing fits exactly.
            int exact = 0;
            foreach (var item in scored) if (item.Key <= Slip) exact++;
            if (exact > 0) scored.RemoveAll(delegate(KeyValuePair<int, int> item) { return item.Key > Slip + 4 * (typed.Count - 1); });
            scored.Sort(delegate(KeyValuePair<int, int> a, KeyValuePair<int, int> b) { return a.Key != b.Key ? a.Key.CompareTo(b.Key) : a.Value.CompareTo(b.Value); });
            for (int i = 0; i < scored.Count && i < limit; i++) found.Add(Entries[scored[i].Value]);
            return scored.Count;
        }

        // ---- The option a message talks about: the longest name in it.
        internal static OptionEntry InMessage(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            OptionEntry best = null; int length = 0;
            foreach (OptionEntry entry in Entries)
                foreach (string phrase in entry.Said)
                    if (phrase.Length > length && Contains(text, phrase)) { best = entry; length = phrase.Length; }
            return best;
        }
        private static bool Contains(string text, string phrase)
        {
            for (int at = text.IndexOf(phrase, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(phrase, at + 1, StringComparison.OrdinalIgnoreCase))
                if ((at == 0 || !char.IsLetterOrDigit(text[at - 1])) && (at + phrase.Length == text.Length || !char.IsLetterOrDigit(text[at + phrase.Length]))) return true;
            return false;
        }
        // What to do comes before what is wrong.
        internal static OptionEntry InBlock(string title, string fix) { return InMessage(fix) ?? InMessage(title); }
        // Status messages also report finished work; only those that ask for something lead to an option.
        internal static OptionEntry InStatus(string text)
        {
            foreach (string verb in new[] { "turn on", "turn off", "choose", "set", "click", "open", "untick", "enable", "check", "adjust", "use", "unlock", "raise" })
                if (Contains(text ?? "", verb)) return InMessage(text);
            return null;
        }

        // ---- The list
        private static List<OptionEntry> list;
        private static void Add(OptionPlace place, string section, string name, string words, string draws = null, string tools = null,
            OptionNeed need = OptionNeed.None, OptionFold fold = OptionFold.None, string said = null, string missing = null)
        {
            var entry = new OptionEntry { Place = place, Section = section, Name = name, Words = words, Tools = tools, Need = need, Fold = fold, Missing = missing };
            entry.Draws = (draws ?? name).Split('|');
            // One-word names are ordinary words in a sentence, so they need their own phrase.
            var phrases = new List<string>();
            if (name.IndexOf(' ') > 0) phrases.Add(name.TrimEnd('…'));
            if (said != null) phrases.AddRange(said.Split('|'));
            entry.Said = phrases.ToArray();
            entry.NameWords = Split(name);
            entry.OtherWords = Split(words + " " + section);
            list.Add(entry);
        }

        private static List<OptionEntry> Build()
        {
            list = new List<OptionEntry>();
            OptionPlace at = OptionPlace.Targets;
            Add(at, "Work", "Paint across multiple meshes", "several many clothes garments together at once checklist");
            Add(at, "Work", "Painting targets", "choose mesh material garment clothes body hair accessory check uncheck tick");
            Add(at, "Painting targets", "Refresh meshes", "reload update read clothes changed wrong outdated");
            Add(at, "Painting targets", "Show hidden", "hidden mesh list");
            Add(at, "Painting targets", "Isolate", "hide other show only this garment alone solo", said: "Isolate");
            Add(at, "Painting targets", "Hide everything else", "isolate only solo alone body invisible");
            Add(at, "Painting targets", "Select all meshes", "check every tick");
            Add(at, "Painting targets", "Deselect all meshes", "uncheck none untick clear");
            Add(at, "Painting targets", "Restore visibility", "show again unhide missing hidden disappeared garment body", "Restore visibility|Restore garment visibility", missing: "Shown while something is hidden or isolated.");
            Add(at, "Painting targets", "Remove textures with no edits", "clean up empty unused memory");
            Add(at, "Painting targets", "Remove painted textures", "delete clear erase all paint start over", "Remove painted textures…");
            Add(at, "Painting targets", "Unequipped items in this project", "missing clothes other outfit accessory saved", missing: "Shown when the project has paint for items that aren't equipped.");

            at = OptionPlace.Preview;
            Add(at, "3D preview", "Preview while editing", "see my paint on the model live invisible not showing");
            Add(at, "3D preview", "Show all material edits in this project", "see other painted materials together");
            Add(at, "3D preview", "Disable body dynamic bones", "physics bust bounce jiggle freeze stop moving");
            Add(at, "3D preview", "Freeze accessory physics", "stop moving dynamic bones hair swing");
            // By Claude (0.50.290)
            Add(at, "2D view", "Create starting template", "new empty texture blank canvas background base color gray grey black transparent resolution size width height default white",
                "Create starting template|Change starting template", need: OptionNeed.Texture, missing: "Shown in the 2D view of a texture slot that is still empty.");
            Add(OptionPlace.Reference, "Work", "Reference image", "picture photo overlay trace guide", fold: OptionFold.Reference);

            at = OptionPlace.View;
            string view = "Texture and 2D view";
            Add(at, view, "Main texture", "color image diffuse maintex", need: OptionNeed.None, said: "the Main texture");
            Add(at, view, "Alpha mask", "transparent see through hide body hole visibility undress");
            Add(at, view, "Line mask", "outline dark lines drawn");
            Add(at, view, "Detail mask", "shine gloss specular shadow lines");
            Add(at, view, "Color mask", "recolor maker colors clothes red green blue", missing: "Shown for materials that can be recolored.");
            Add(at, view, "Normal map", "relief bump depth emboss raised folds");
            Add(at, view, "Detail normal map", "relief bump fine fabric");
            Add(at, view, "Hair gloss", "shine highlight angel ring", missing: "Shown for hair materials with a gloss texture.");
            Add(at, view, "Paint transparency", "transparent see through sheer invisible hole alpha cut lace erase cloth", need: OptionNeed.MainTexture);
            Add(at, view, "2D view", "flat image canvas texture preview show", said: "in the 2D view|the 2D view");
            Add(at, view, "Refresh texture", "reload update image changed material editor");
            Add(at, view, "Preview display", "channel red green blue rgb alpha view only", "Full color (RGB)");
            Add(at, view, "View alpha", "opacity grayscale transparent channel");
            Add(at, view, "With transparency", "checkerboard see through preview soft edges");
            Add(at, view, "UV editor", "edit uvs move islands unwrap mapping stretch seam", "Open UV editor|Close UV editor", said: "Open UV editor|Close UV editor|the UV editor");
            Add(at, view, "View zoom", "bigger closer magnify 2d");
            Add(at, view, "Double height", "bigger larger taller 2d preview", "Double height|Standard height");
            Add(at, view, "Reset view", "zoom fit whole texture 2d");
            Add(at, view, "Show UVs", "lines wireframe islands layout seams");
            Add(at, view, "Other meshes with this texture", "shared uv islands");
            Add(at, view, "Paint limit", "inside outside uv island only everywhere");
            Add(at, view, "View raw texture on 3D", "flat unshaded real colors model channel");
            Add(at, view, "Mirror UV editing", "symmetry left right uv", missing: "Shown while the UV editor is open.");

            at = OptionPlace.Editing;
            Add(at, "Work", "Turn editing on or off", "start stop painting brush camera", "Turn editing|OFF — Mesh is hidden|OFF — Choose a mesh to paint on|OFF — Material changed", said: "Turn editing on|Turn editing off|Editing is off");
            Add(at, "Work", "Dock back", "toolbar detach put tools window return", missing: "Shown while the paint tools are in the toolbar.");
            Add(at, "Work", "Undo", "back revert mistake ctrl z");
            Add(at, "Work", "Redo", "forward again ctrl y");

            at = OptionPlace.Layers;
            string active = "Layers → Active layer";
            Add(at, "Layers", "Link layer creation, deletion and settings", "same layer on every checked mesh together", need: OptionNeed.Several);
            Add(at, "Layers", "Show or hide a layer", "eye visible invisible hidden", "Layer eye", said: "its eye in Layers|eyes in Layers");
            Add(at, "Layers", "Lock a layer", "padlock protect unlock locked", "Layer lock", said: "Unlock it in Layers|Unlock them in Layers|Unlock it to paint");
            Add(at, active, "Layer opacity", "transparent see through faint strength fade", "Opacity", said: "raise it in Layers|0% opacity");
            Add(at, active, "Layer saturation", "vivid gray color stronger", "Saturation");
            Add(at, active, "Layer brightness", "darker lighter", "Brightness");
            Add(at, active, "Layer contrast", "stronger flatter dark light", "Contrast");
            Add(at, active, "Layer hue", "change color shift recolor rainbow", "Hue", need: OptionNeed.NotNormalMap);
            Add(at, active, "Layer blend mode", "multiply screen overlay add darken lighten soft light mix", "Blend", need: OptionNeed.NotNormalMap, missing: "Not shown for the Base texture layer.");
            Add(at, active, "Layer mask", "hide part without erasing", "Add mask|Mask", said: "change the mask|Add a mask");
            Add(at, active, "Paint on layer or mask", "switch mask layer", "Paint on", need: OptionNeed.LayerMask, said: "Set Paint on|Choose Paint on");
            Add(at, active, "Show mask on model", "see red tint", need: OptionNeed.LayerMask);
            Add(at, active, "Clip to layer below", "clipping mask keep inside shape only");
            Add(at, active, "Lock transparency", "alpha lock recolor only painted shape eraser does nothing");
            Add(at, "Layers → New layer from", "Base texture", "copy original image edit game texture", said: "a Base texture layer");
            Add(at, "Layers → New layer from", "Image file", "import png jpg picture logo place decal sticker load", "Image file…");
            Add(at, "Layers → New layer from", "Selection on layer", "copy selected area cut");
            Add(at, "Layers → New layer from", "Overlay & Underlay", "skin overlay body face tattoo card");
            Add(at, "Layers → Change this layer", "Transform", "move resize scale rotate flip position", "Transform…|Transforming…");
            Add(at, "Layers → Change this layer", "Repeat along path", "chain row stamp pattern curve", "Repeat along path…");
            Add(at, "Layers → Change this layer", "Tint", "recolor color whole layer", "Tint…");
            Add(at, "Layers → Whole stack", "Combine visible", "merge flatten layers");
            Add(at, "Layers → Whole stack", "Send to another texture", "copy move layers other normal mask", "Send to another texture…");
            Add(at, "Layers", "Bake effects", "shading light generate automatic effect", "Bake effects…|Bake effects", fold: OptionFold.Bake);
            string bake = "Layers → Bake effects";
            Add(at, bake, "Shading", "shadow folds ambient occlusion dark creases", fold: OptionFold.Bake);
            Add(at, bake, "Edge highlights", "light edges hems shine worn", fold: OptionFold.Bake);
            Add(at, bake, "Stitches", "sewing thread seam dashed stitch length", fold: OptionFold.Bake);
            Add(at, bake, "Dirt lines", "grime ink dark crease outline", fold: OptionFold.Bake);
            Add(at, bake, "Top light", "directional light sun from above", fold: OptionFold.Bake);
            Add(at, bake, "Thickness glow", "translucent light through cloth frill", fold: OptionFold.Bake);
            Add(at, bake, "Hem fade", "soft band edge gradient sleeve", fold: OptionFold.Bake);
            Add(at, bake, "Ombre", "gradient fade two colors dip dye", fold: OptionFold.Bake);
            Add(at, bake, "Dust", "dirty powder snow shoulders", fold: OptionFold.Bake);
            Add(at, bake, "Wet", "water soaked damp cling see through darker", fold: OptionFold.Bake);
            Add(at, bake, "Gloss accents", "shine highlight leather vinyl latex metal", fold: OptionFold.Bake);
            Add(at, bake, "Pattern border", "ornament trim lace band edge repeat", fold: OptionFold.Bake);
            Add(at, bake, "Bake relief", "emboss raised sunken normal map bevel", fold: OptionFold.Bake);
            Add(at, bake, "Noise", "grain rough fabric texture cells", fold: OptionFold.Bake);
            Add(at, bake, "Project body normals", "muscles ribs under clothes detail transfer", fold: OptionFold.Bake);
            Add(at, bake, "Grid", "squares hexagon fishnet checker brick lines triangle", fold: OptionFold.Bake);
            Add(at, bake, "Water runs", "drops sweat rain drip wet", fold: OptionFold.Bake);

            at = OptionPlace.Tools;
            string brush = "PESBC", tools = "Paint tools";
            Add(at, tools, "Paint", "brush draw color pen", "Tool 0");
            Add(at, tools, "Eraser", "erase remove delete rub", "Tool 1");
            Add(at, tools, "Smear", "smudge drag mix", "Tool 4");
            Add(at, tools, "Blur", "soften smooth", "Tool 5");
            Add(at, tools, "Select area", "selection choose region mask lasso", "Tool 2", said: "Select an area|Select area");
            Add(at, tools, "Eyedropper", "pick color sample copy", "Tool 3", need: OptionNeed.NotNormalMap);
            Add(at, tools, "Path", "curve line points spline pen", "Tool 6", need: OptionNeed.NotNormalMap, said: "the Path tool");
            Add(at, tools, "Normals", "shading direction face anime shadow spherize light", "Tool 7", need: OptionNeed.Docked);
            Add(at, tools, "Clone", "copy stamp heal another spot", "Tool 8", need: OptionNeed.NotNormalMap);
            Add(at, tools, "Clear all selections", "deselect none remove limit stuck can't paint only part", said: "clear the color selection");
            Add(at, tools, "Round brush", "circle default normal brush reset", tools: brush + "T");
            Add(at, tools, "Edit brush", "make custom brush text image png stamp warp draw own", tools: brush + "T");
            Add(at, tools, "Write text", "letters words font type bold name tattoo", "Edit brush", brush + "T");
            Add(at, tools, "Flip brush", "mirror stamp", "Flip", brush + "T");
            Add(at, tools, "Seamless pattern fill", "repeat print fabric whole garment tile", "Seamless pattern fill|Relief pattern fill", "P", fold: OptionFold.Pattern, need: OptionNeed.Docked);

            string mode = "Paint tools → Paint";
            Add(at, mode, "Freehand", "normal brush stroke", "Stroke Freehand", "PE");
            Add(at, mode, "Line", "straight two points", "Stroke Line", "PE");
            Add(at, mode, "Curve", "bend arc line", "Stroke Curve", "PE");
            Add(at, mode, "Spray", "airbrush scatter dots splatter size amount variation", "Stroke Spray", "PE");
            Add(at, mode, "Rectangle", "box square shape outline filled", "Stroke Rectangle", "PE");
            Add(at, mode, "Ellipse", "circle oval shape outline filled", "Stroke Ellipse", "PE");
            Add(at, mode, "Brush shape", "stretch stamp image drag size", "Stroke Brush shape", "PE");
            Add(at, mode, "Bucket", "fill whole area color tolerance padding", "Stroke Bucket", "PE");
            Add(at, mode, "Paint color", "palette pick hue red rainbow change swatch", tools: "P");
            Add(at, mode, "Brush size", "bigger smaller radius thick thin", tools: brush + "NTA");
            Add(at, mode, "Stroke opacity", "transparent strength weak faint smear blur erase", "Stroke opacity|Smear strength|Blur strength|Erase opacity|Fill opacity|Stamp opacity", brush + "T",
                said: "Stroke opacity is|Smear strength is|Blur strength is|Erase opacity is|Fill opacity is|Stamp opacity is|Brush opacity");
            Add(at, mode, "Flow", "build up slowly strength speed", tools: "PECT", said: "Flow is");
            Add(at, mode, "Softness", "hard edge soft blurry sharp feather", tools: brush + "NT", said: "Softness is");
            Add(at, mode, "Falloff", "curve edge fade profile custom hardness", tools: brush + "N", need: OptionNeed.RoundBrush, fold: OptionFold.Falloff);
            Add(at, "Paint tools → Blur", "Blur amount", "radius stronger soften", tools: "B");
            Add(at, "Paint tools → Brush shape", "Brush rotation", "angle turn tilt", tools: brush, missing: "Shown for strokes, not for shapes and fills.");
            Add(at, "Paint tools → Brush shape", "Brush aspect ratio", "oval flat wide narrow stretch proportions", tools: brush, missing: "Shown for strokes, not for shapes and fills.");
            Add(at, "Paint tools → Brush shape", "Brush spacing", "dots gap distance between stamps dashed", "Brush spacing|Image spacing", brush, missing: "Shown for strokes, not for shapes and fills.");
            string stroke = "Paint tools → Stroke behavior";
            Add(at, stroke, "Smooth edges", "antialias jagged pixel sharp", tools: brush, need: OptionNeed.RoundBrush);
            Add(at, stroke, "Wrap around surface", "folds curved follow bend", tools: brush);
            Add(at, stroke, "Pen pressure", "tablet stylus wacom", "Pen pressure|Use pen pressure", brush);
            Add(at, stroke, "Pen pressure settings", "tablet size opacity lightest smallest", "Settings", brush, OptionNeed.Pen, OptionFold.PenSettings);
            Add(at, stroke, "Reset pressure settings", "tablet defaults pen size opacity flow", "Reset pressure settings", brush, OptionNeed.Pen, OptionFold.PenSettings);
            Add(at, stroke, "Stroke stabilizer", "steady strokes stabilization smooth shaky hand delay", tools: brush);
            Add(at, stroke, "Straight lines", "ruler line", tools: "SB");
            Add(at, stroke, "Outer only", "outside visible side inside lining reach", tools: "PE", missing: "Shown for the Main texture and the Alpha mask.");
            Add(at, stroke, "Both sides", "inside and outside back lining interior reach", tools: "PE", missing: "Shown for the Main texture and the Alpha mask.");
            Add(at, stroke, "Lining only", "inside interior back of cloth reach", tools: "PE", missing: "Shown for the Main texture and the Alpha mask.");
            Add(at, stroke, "Paint only inside the selected area", "limit selection outside blocked", tools: brush, missing: "Shown after you select an area.");
            Add(at, stroke, "Show brush coverage on the mesh", "preview area circle", need: OptionNeed.Several, tools: brush + "AY");
            Add(at, stroke, "Brush passes through invisible parts of checked meshes", "see through transparent hole under body alpha blocked covered sheer", need: OptionNeed.Several, tools: brush + "AY",
                said: "brush passes through painted transparency");
            Add(at, stroke, "Brush ignores the body closer than", "skin tight gap distance clipping poke blocked under", tools: brush + "A");
            Add(at, stroke, "Brush ignores other meshes closer than", "gap distance clothes covered blocked under", tools: brush + "A");
            Add(at, "Paint tools → Select", "Brush selection", "paint select area", "Brush selection|Brush", "A");
            Add(at, "Paint tools → Select", "Select by color", "magic wand pick similar", "Select by color|By color", "A", need: OptionNeed.NotNormalMap);
            Add(at, "Paint tools → Select", "Face selection", "polygon triangle mesh faces", "Face selection|Faces", "A");
            Add(at, "Paint tools → Select", "UV island selection", "piece whole island faces", "UV island selection|UV island", "A");
            Add(at, "Paint tools → Select", "Color tolerance", "similar wand more less", "Tolerance", "A", missing: "Shown after you choose Select by color.");
            Add(at, "Paint tools → Select", "Invert selection", "opposite reverse other part", tools: "A");
            Add(at, "Paint tools → Select", "Grow selection", "expand bigger wider", "Grow", "A", missing: "Shown after you select an area.");
            Add(at, "Paint tools → Select", "Shrink selection", "smaller contract", "Shrink", "A", missing: "Shown after you select an area.");
            Add(at, "Paint tools → Select", "Show selected area", "outline grid highlight mark", tools: "A", missing: "Shown for Brush selection and Select by color.");
            Add(at, "Paint tools → Select", "Selection display", "outline color grid thickness look", tools: "A", fold: OptionFold.SelectionDisplay, missing: "Shown for Brush selection and Select by color.");
            Add(at, "Paint tools → Select", "Save current selection", "store keep saved load tile", "Save current", "A");
            Add(at, "Paint tools → Clone", "Aligned", "source follows stroke", "Aligned (the source follows each stroke)", "C");
            Add(at, "Paint tools → Clone", "Respect source transparency", "alpha copy see through", tools: "C");
            Add(at, "Paint tools → Clone", "Heal", "blend match color repair fix spot", tools: "C");
            Add(at, "Paint tools → Path", "Smooth corners", "round curve points", tools: "T");
            Add(at, "Paint tools → Path", "Turn brush along the path", "rotate follow direction", tools: "T");
            Add(at, "Paint tools → Path", "Clear path", "delete points remove empty", tools: "T");
            // By Claude (0.50.284)
            Add(at, "Paint tools → Path", "Paths", "list box saved curves all open close fold collapse hide rows delete trash", tools: "T"); // By Claude (0.50.289)
            Add(at, "Paint tools → Path", "New path", "another several more curve list switch between save keep store start", tools: "T", fold: OptionFold.Paths);
            Add(at, "Paint tools → Path", "Duplicate path", "copy curve same again", tools: "T", fold: OptionFold.Paths, missing: "Shown after you draw a path.");
            Add(at, "Paint tools → Path", "Path name", "rename curve label", tools: "T", fold: OptionFold.Paths, missing: "Shown after you draw a path.");
            Add(at, "Paint tools → Path", "Show other paths faintly", "hide lines curves all guide see", tools: "T", fold: OptionFold.Paths);
            Add(at, "Paint tools → Path", "Hide paths on materials you're not painting", "missing lost gone paths show all other mesh garment list", tools: "T", fold: OptionFold.Paths); // By Claude (0.50.285)
            string normals = "Paint tools → Normals";
            Add(at, normals, "Set direction", "toward camera picked light shadow", tools: "N", need: OptionNeed.Docked);
            Add(at, normals, "Spherize", "ball round face shading center", tools: "N", need: OptionNeed.Docked, missing: "Shown while Set direction is chosen.");
            Add(at, normals, "Show direction lines", "arrows normals see", tools: "N", need: OptionNeed.Docked);
            Add(at, normals, "Show as colors", "direction view", "Show as colours", "N", OptionNeed.Docked);
            Add(at, normals, "X-ray", "paint through hidden back eyelashes", tools: "N", need: OptionNeed.Docked);
            Add(at, normals, "Copy normals", "other character body face paste transfer", tools: "N", need: OptionNeed.Docked);
            Add(at, normals, "Match where meshes meet", "seam neck line head body", tools: "N", need: OptionNeed.Docked);
            string engine = "Paint tools → Mirror and engine";
            Add(at, engine, "Mirror painting", "symmetry both sides left right reflect", "Mirror painting across an adjustable plane", said: "Mirror painting across an adjustable plane", missing: "Not shown for this tool.");
            Add(at, engine, "Show mirror plane", "symmetry guide position", need: OptionNeed.Mirror, fold: OptionFold.MirrorPlane);
            Add(at, engine, "Show mirrored cursor", "symmetry second pointer", need: OptionNeed.Mirror, fold: OptionFold.MirrorPlane);
            Add(at, engine, "Reset mirror", "symmetry center default", need: OptionNeed.Mirror, fold: OptionFold.MirrorPlane);
            Add(at, engine, "Painting engine", "gpu cpu graphics card slow fast lag shapes", fold: OptionFold.Engine, said: "GPU under Painting engine|the GPU painting engine|GPU painting");
            Add(at, engine, "GPU painting memory allowance", "vram graphics limit ram", fold: OptionFold.Engine);
            Add(at, engine, "GPU mask limit", "vram graphics memory see through masks", fold: OptionFold.Engine);
            Add(at, engine, "Show why painting is blocked", "reason label message icon lock");
            Add(at, engine, "Shortcut guide", "keys keyboard hotkeys help controls");
            Add(at, tools, "Unlock colors", "alpha mask rgb channels yellow", missing: "Shown while the Alpha mask is open.");

            at = OptionPlace.Save;
            string save = "Save and export";
            Add(at, save, "Export PNG", "save image file picture texture");
            Add(at, save, "Send to Material Editor", "apply keep on card permanent finish", "Material Editor");
            Add(at, save, "Send when saving", "automatic material editor apply", missing: "Shown when Material Editor can receive textures.");
            Add(at, save, "Pad texture edges", "seam line gap bleed padding white");
            Add(at, save, "Padding width", "seam pixels gap edge");
            Add(at, save, "Keep other UV sets clear", "padding seam");
            Add(at, save, "Protect other meshes in this garment", "padding seam shared");
            Add(at, save, "Add saved layers", "load import layer file open");
            Add(at, save, "Show saved paths", "where folder file location");
            Add(at, save, "Memory use", "ram vram lag slow", fold: OptionFold.Memory);

            at = OptionPlace.Project;
            Add(at, "Work", "Autosave", "automatic save every minutes backup", said: "Autosave");
            Add(at, "Work", "Save project", "keep layers store");
            Add(at, "Work", "Reload project", "reopen last saved undo everything discard", "Reload");
            Add(at, "Work", "Close project", "finish exit free memory");

            at = OptionPlace.Projects;
            Add(at, "Projects", "Create project", "new start begin");
            Add(at, "Projects", "Search projects", "find name", "Search…|Hide search");
            Add(at, "Projects", "Sort projects", "order date name newest", "Sort by");
            Add(at, "Projects", "New folder", "group organize projects", "New folder…");
            Add(at, "Projects", "Storage locations", "where are files saved path disk folder change export", fold: OptionFold.Storage);

            at = OptionPlace.Window;
            Add(at, "Top of the window", "Solid background", "transparent window see through panel");
            Add(at, "Top of the window", "Enable explanations", "tooltips help hover hints");
            Add(at, "Top of the window", "Show latest event", "log error message copy report");
            Add(at, "Top of the window", "Show undo history", "steps list redo", need: OptionNeed.Project);
            Add(at, "Bottom of the window", "Scale proportionally", "window size bigger text zoom ui small");
            Add(at, "Bottom of the window", "Reset window size to 100%", "scale zoom ui text default", "Reset to 100%");
            var done = list; list = null; return done;
        }
    }
}
