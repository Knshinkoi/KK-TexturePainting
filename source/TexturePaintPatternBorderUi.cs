using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    // By Claude (0.50.5): the Pattern border bake effect (mock-up approved by the user): what the
    // border follows (visible edge, selection edge, UV pieces or a Path), a pattern library (five
    // starter patterns, the user's own PNG / JPG files, a capture from a pixel selection), a live
    // preview strip, colors, placement, size, seams and corners, piping. It bakes through the usual
    // Preview / Keep as layer / Undo path. The math is in TexturePaintPatternBorder.cs.
    // By Claude (0.50.6): faster preview at true size with a 1 cm ruler, sliders in real millimeters.
    internal sealed partial class TexturePaintingPanel
    {
        private const int BakePattern = 11;
        private int patternFollow, patternChoice, patternPlacement, patternPiping = 1;
        private float patternCutoff = 50f, patternWidthMm = 6f, patternRepeat = 100f, patternStrength = 100f, patternPipingMm = .8f;
        // By Claude (0.50.244): Look = Cut out: the pattern makes the fabric see-through (Main texture only).
        private bool patternCutout;
        private bool PatternCutsOut { get { return patternCutout && !patternNone && mode == 0; } }
        private static readonly GUIContent PatternCutoutContent = new GUIContent("Cut out",
            "Use the picture as a shape and make the fabric see-through there (lace trim, eyelets, cut-outs). Opaque or white parts of the picture become holes; colors are kept. Works on the Main texture; the garment's shader must show transparency.");
        private bool patternPainted = true, patternFlip, patternMirror, patternBlendEnds, patternFitLoops = true, patternMitre = true;
        private bool patternFlipAlong; // By Claude (0.50.24): the picture mirrored left to right (runs the other way along the line)
        private bool patternPreviewInLayout, patternFlipsBeside; // By Claude (0.50.24): decided at the Layout event
        private string[] patternFiles = new string[0], patternFileKeys = new string[0]; private bool patternFilesKnown;
        private string patternKeyCache; private int patternKeyFrame = -1; // By Claude (0.50.6)
        private readonly Dictionary<string, PatternTile> patternTiles = new Dictionary<string, PatternTile>();
        private readonly Dictionary<string, Texture2D> patternThumbs = new Dictionary<string, Texture2D>();
        private Texture2D patternPreview; private string patternPreviewKey; private float patternPreviewAt;
        // By Claude (0.50.8): No pattern (piping only); the preview background (0 auto, 1 light, 2 dark).
        private int patternThumbFrame = -1; // By Claude (0.50.22)
        private bool patternNone, patternPreviewLight; private int patternPreviewBack; private Texture2D patternNoneThumb; private GUIStyle patternRulerStyle;
        private static readonly GUIContent[] PatternBackContent = {
            new GUIContent("Auto", "Choose the preview background that contrasts best with the pattern and piping colors (light for dark colors, dark for light ones, gray when both are used)."),
            new GUIContent("Light", "Show the preview on a light background (good for black or dark patterns)."),
            new GUIContent("Dark", "Show the preview on a dark background (good for white, gold or light patterns).")
        };
        private const string PatternPipingColorId = "texture-paint-bake-pattern-piping";
        private Color PatternPipingColor
        {
            get { return ColorPreferences.Get(PatternPipingColorId, new Color(.94f, .82f, .44f, 1f)); }
            set { ColorPreferences.Set(PatternPipingColorId, value); }
        }
        private static string PatternFolder { get { return PluginOutputPaths.Get(PluginOutputPaths.Folder.BorderPatterns); } }

        private static readonly GUIContent[] PatternFollowContent = {
            new GUIContent("Visible edge", "Follow hems, openings, and thin rims between matching outer fabric and lining, including thin rims with UV seams across their walls and matching folds that share UVs. Also follows the outline of selected faces and where the material or main texture turns see-through. The pattern can still follow that edge when a nearby lining turns away from the band. It smooths small steps along the cut so the design repeats more evenly. Choose UV pieces to follow internal texture seams."),
            new GUIContent("Selection edge", "Follow the outline of selected faces or pixels. Adjacent selected faces share one outline. Choose Inside, Centred or Outside to place the band."),
            new GUIContent("UV pieces", "Follow the seams where the texture is cut into pieces, and the garment's open edges. Centred placement suits real seams."),
            new GUIContent("Path", "Follow a curve drawn with the Path tool (Z). If the 3D mirror is on, the band also follows the mirrored curve where it finds a matching surface.")
        };
        private static readonly GUIContent[] PatternPlacementContent = {
            new GUIContent("Inside", "The band lies on the inner side of the line (into the cloth or the selection)."),
            new GUIContent("Centred", "The band is centred on the line."),
            new GUIContent("Outside", "The band lies on the outer side of the line.")
        };
        private static readonly GUIContent[] PatternColorContent = {
            new GUIContent("As painted", "Use the picture's own colors; its transparent parts let the cloth show through."),
            new GUIContent("As a shape", "Use the picture only as a shape (white or opaque = pattern) and color it below: one color or colors from the texture. Good for black-and-white ornaments.")
        };
        private static readonly GUIContent[] PatternPipingContent = {
            new GUIContent("None", "No piping lines."),
            new GUIContent("On the line", "A thin line right on the followed line, like edging."),
            new GUIContent("Both sides", "A thin line along both edges of the band.")
        };

        // ---- The library ----

        private void RefreshPatternFiles()
        {
            patternFilesKnown = true;
            int starterCount = PatternBorder.StarterNames.Length;
            int fileIndex = patternChoice - starterCount;
            bool unsaved = IsSessionPattern(patternChoice);
            string selectedFile = fileIndex >= 0 && fileIndex < patternFiles.Length ? patternFiles[fileIndex] : null;
            string[] oldKeys = patternFileKeys;
            var list = new List<string>();
            string folder = PatternFolder;
            try
            {
                if (Directory.Exists(folder))
                    foreach (string file in Directory.GetFiles(folder))
                    {
                        string ext = Path.GetExtension(file).ToLowerInvariant();
                        if (ext == ".png" || ext == ".jpg" || ext == ".jpeg") list.Add(file);
                    }
            }
            catch (Exception) { }
            list.Sort(StringComparer.OrdinalIgnoreCase);
            patternFiles = list.ToArray();
            patternFileKeys = new string[patternFiles.Length];
            for (int i = 0; i < patternFiles.Length; i++)
            {
                try { patternFileKeys[i] = PatternFileKey(patternFiles[i]); }
                catch (Exception) { patternFileKeys[i] = patternFiles[i]; }
            }
            var liveKeys = new HashSet<string>(patternFileKeys, StringComparer.Ordinal);
            foreach (string key in oldKeys)
            {
                if (liveKeys.Contains(key)) continue;
                ReleasePattern(key);
            }
            patternKeyFrame = -1;
            if (unsaved) patternChoice = starterCount + patternFiles.Length;
            else if (fileIndex >= 0)
            {
                int index = list.BinarySearch(selectedFile, StringComparer.OrdinalIgnoreCase);
                patternChoice = index < 0 ? 0 : starterCount + index;
            }
        }

        private static string PatternFileKey(string path)
        {
            return path + "|" + File.GetLastWriteTimeUtc(path).Ticks.ToString(CultureInfo.InvariantCulture);
        }

        private void ReleasePattern(string key)
        {
            patternTiles.Remove(key);
            patternTiles.Remove(key + "|mirrored");
            Texture2D thumb;
            if (patternThumbs.TryGetValue(key, out thumb) && thumb) UnityEngine.Object.Destroy(thumb);
            patternThumbs.Remove(key);
        }

        private bool CanDeletePattern
        {
            get { return !patternNone && patternChoice >= PatternBorder.StarterNames.Length && patternChoice < PatternCount; }
        }

        private void ConfirmPatternDeletion()
        {
            if (!CanDeletePattern || HasPendingConfirmation) return;
            string key = PatternKey(patternChoice);
            string body = IsSessionPattern(patternChoice)
                ? "Remove “" + sessionBorderName + "” from this session? The unsaved pattern will be lost. Files on disk stay unchanged."
                : "Move “" + Path.GetFileName(patternFiles[patternChoice - PatternBorder.StarterNames.Length]) +
                    "” to the Deleted patterns subfolder? You can move it back and press Refresh to restore it.";
            AskProject("Delete custom pattern?", body, "Delete pattern", delegate { DeleteCustomPattern(key); }, null, null, true);
        }

        private void DeleteCustomPattern(string key)
        {
            // A refresh can reorder files or replace the in-memory tile while
            // a confirmation is open. Never use an old index as permission.
            if (!CanDeletePattern || string.IsNullOrEmpty(key) || key != PatternKey(patternChoice)) return;
            string note;
            if (IsSessionPattern(patternChoice))
            {
                note = "Removed “" + sessionBorderName + "” from this session.";
                ReleasePattern(key);
                sessionBorder = null;
                sessionBorderKey = sessionBorderName = null;
            }
            else
            {
                string path = patternFiles[patternChoice - PatternBorder.StarterNames.Length];
                string folder = Path.GetFullPath(PatternFolder);
                string expected = Path.Combine(folder, Path.GetFileName(path));
                if (!String.Equals(Path.GetFullPath(path), expected, StringComparison.OrdinalIgnoreCase) ||
                    !File.Exists(path) || PatternFileKey(path) != key)
                {
                    RefreshPatternFiles();
                    Message("The pattern file changed. Select it again before deleting.");
                    return;
                }
                string bin = Path.Combine(folder, "Deleted patterns");
                Directory.CreateDirectory(bin);
                string target = Path.Combine(bin, Path.GetFileName(path));
                for (int n = 2; File.Exists(target) || Directory.Exists(target); n++)
                    target = Path.Combine(bin, Path.GetFileNameWithoutExtension(path) + " (" + n + ")" + Path.GetExtension(path));
                File.Move(path, target);
                RefreshPatternFiles();
                note = "Moved “" + Path.GetFileName(target) + "” to Deleted patterns.";
            }
            patternChoice = 0;
            patternKeyFrame = -1;
            patternPreviewKey = null;
            patternPreviewAt = 0;
            Message(note);
        }

        private static string EnsurePatternFolder()
        {
            string folder = PatternFolder;
            if (PluginOutputPaths.UsesDefault(PluginOutputPaths.Folder.BorderPatterns)) Directory.CreateDirectory(folder);
            else if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("Border patterns folder unavailable: " + folder);
            return folder;
        }

        private string PatternKey(int choice)
        {
            if (IsSessionPattern(choice)) return sessionBorderKey;
            if (choice < PatternBorder.StarterNames.Length) return "starter:" + choice;
            return patternFileKeys[choice - PatternBorder.StarterNames.Length];
        }

        private PatternTile PatternTileFor(int choice)
        {
            if (IsSessionPattern(choice)) return sessionBorder;
            string key = PatternKey(choice); PatternTile tile;
            if (patternTiles.TryGetValue(key, out tile)) return tile;
            if (choice < PatternBorder.StarterNames.Length) tile = PatternBorder.Starter(choice);
            else tile = PatternTile.Decode(File.ReadAllBytes(patternFiles[choice - PatternBorder.StarterNames.Length]));
            if (patternTiles.Count > 48) patternTiles.Clear(); // By Claude (0.50.22): 21 starters now
            patternTiles[key] = tile;
            return tile;
        }

        // By Claude (0.50.24): the chosen picture as the bake and preview use it, mirrored left to right when
        // Flip ↔ is on (a cached copy; the thumbnails keep showing the picture as it is).
        private PatternTile CurrentPatternTile()
        {
            int choice = Mathf.Clamp(patternChoice, 0, PatternCount - 1);
            PatternTile tile = PatternTileFor(choice);
            if (!patternFlipAlong) return tile;
            string key = PatternKey(choice) + "|mirrored"; PatternTile mirrored;
            if (patternTiles.TryGetValue(key, out mirrored)) return mirrored;
            int w = tile.Width, h = tile.Height; byte[] source = tile.Rgba, rgba = new byte[source.Length];
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++)
            {
                int from = (y * w + (w - 1 - x)) * 4, to = (y * w + x) * 4;
                rgba[to] = source[from]; rgba[to + 1] = source[from + 1]; rgba[to + 2] = source[from + 2]; rgba[to + 3] = source[from + 3];
            }
            mirrored = new PatternTile(w, h, rgba);
            patternTiles[key] = mirrored;
            return mirrored;
        }

        private Texture2D PatternThumb(int choice)
        {
            string key = PatternKey(choice); Texture2D thumb;
            if (patternThumbs.TryGetValue(key, out thumb) && thumb) return thumb;
            // By Claude (0.50.22): at most one new thumbnail per frame (21 starters), so opening the panel never stalls.
            if (patternThumbFrame == Time.frameCount) return null;
            patternThumbFrame = Time.frameCount;
            PatternTile tile;
            try { tile = PatternTileFor(choice); } catch (Exception) { return null; }
            const int W = 80, H = 30;
            thumb = new Texture2D(W, H, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear };
            // By Claude (0.50.8): dark pictures get a light backdrop so they stay visible.
            var pixels = new Color32[W * H]; Color back = Luminance(tile.Average) < .4f ? new Color(.84f, .85f, .88f, 1f) : new Color(19 / 255f, 32 / 255f, 51 / 255f, 1f);
            float repeats = Mathf.Max(1f, Mathf.Round((float)W / H / tile.Aspect));
            for (int y = 0; y < H; y++) for (int x = 0; x < W; x++)
            {
                Color c = tile.Sample((x + .5f) / W * repeats % 1f, (y + .5f) / H);
                pixels[y * W + x] = (Color32)(c + back * (1 - c.a));
            }
            thumb.SetPixels32(pixels); thumb.Apply(false, false);
            patternThumbs[key] = thumb;
            return thumb;
        }

        // A selected strip of the texture becomes a pattern file (one repeat, as it lies in the texture).
        private void CapturePatternFromSelection()
        {
            var doc = document;
            if (doc == null || doc.ColorSelectionMask == null || doc.ColorSelectionCount == 0) { Message("Select a painted strip first (Select area), then capture it as a pattern."); return; }
            byte[] mask = doc.ColorSelectionMask; int w = doc.Width, h = doc.Height, x0 = w, y0 = h, x1 = -1, y1 = -1;
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) if (mask[y * w + x] != 0) { if (x < x0) x0 = x; if (x > x1) x1 = x; if (y < y0) y0 = y; if (y > y1) y1 = y; }
            int cw = x1 - x0 + 1, ch = y1 - y0 + 1;
            if (cw < 4 || ch < 2) { Message("The selected area is too small to be a pattern."); return; }
            if (cw > 2048 || ch > 1024) { Message("The selected area is too large for a pattern (at most 2048 x 1024 pixels)."); return; }
            doc.EndStroke(); doc.RecomposeDirty();
            byte[] picture = doc.Composite; var rgba = new byte[cw * ch * 4];
            for (int y = 0; y < ch; y++) for (int x = 0; x < cw; x++)
            {
                int from = (y0 + y) * w + x0 + x, to = (y * cw + x) * 4;
                rgba[to] = picture[from * 4]; rgba[to + 1] = picture[from * 4 + 1]; rgba[to + 2] = picture[from * 4 + 2];
                rgba[to + 3] = (byte)Math.Min(picture[from * 4 + 3], mask[from]);
            }
            byte[] png;
            var texture = new Texture2D(cw, ch, TextureFormat.RGBA32, false, true);
            try { texture.hideFlags = HideFlags.HideAndDontSave; texture.LoadRawTextureData(rgba); texture.Apply(false, false); png = texture.EncodeToPNG(); }
            finally { UnityEngine.Object.Destroy(texture); }
            string folder = EnsurePatternFolder();
            string path;
            for (int n = 1; ; n++) { path = Path.Combine(folder, "Captured pattern " + n + ".png"); if (!File.Exists(path)) break; }
            File.WriteAllBytes(path, png);
            RefreshPatternFiles();
            int index = Array.IndexOf(patternFiles, path);
            if (index >= 0) patternChoice = PatternBorder.StarterNames.Length + index;
            Message("Saved the selected strip as a pattern: " + Path.GetFileName(path) + ". Left to right runs along the line; the bottom sits on the line.");
        }

        // ---- Settings ----

        private BorderSettings PatternSettings()
        {
            return new BorderSettings
            {
                Width = patternWidthMm / 1000f, RepeatScale = patternRepeat / 100f, Placement = Mathf.Clamp(patternPlacement, 0, 2), Flip = patternFlip, Mirror = patternMirror,
                BlendEnds = patternBlendEnds, FitLoops = patternFitLoops, Mitre = patternMitre, Painted = patternPainted && !patternNone && !PatternCutsOut, Piping = Mathf.Clamp(patternPiping, 0, 2), NoPattern = patternNone,
                PipingWidth = patternPipingMm / 1000f, PipingColor = PatternPipingColor
            };
        }

        // Everything that needs a new bake (for the preview's "settings changed").
        private string PatternGeometryKey()
        {
            if (patternKeyFrame == Time.frameCount && patternKeyCache != null) return patternKeyCache;
            patternKeyFrame = Time.frameCount;
            return patternKeyCache = MakePatternGeometryKey();
        }

        private string MakePatternGeometryKey()
        {
            var c = CultureInfo.InvariantCulture;
            int choice = patternChoice;
            string tile = patternNone ? "none" : choice < PatternCount ? PatternKey(choice) : "-";
            Color32 pipe = PatternPipingColor;
            string path = patternFollow == 3 ? PatternPathGeometryKey().ToString(c) : "";
            return string.Join("/", new[] { patternFollow.ToString(c), patternCutoff.ToString(c), tile, patternPlacement.ToString(c), patternFlip ? "f" : "", patternFlipAlong ? "x" : "", patternMirror ? "m" : "", patternBlendEnds ? "b" : "",
                patternFitLoops ? "l" : "", patternMitre ? "t" : "", PatternCutsOut ? "c" : patternPainted ? "p" : "s", patternWidthMm.ToString(c), patternRepeat.ToString(c), patternPiping.ToString(c),
                patternPipingMm.ToString(c), (pipe.r | pipe.g << 8 | pipe.b << 16).ToString(c), path });
        }

        private int PatternPathGeometryKey()
        {
            unchecked
            {
                if (paintPath.Flat) return 5; // By Claude (0.50.238): a 2D path is not on the mesh
                int key = paintPath.Closed ? 1 : 2;
                key = key * 31 + (pathSmooth ? 1 : 0);
                foreach (var point in paintPath.Points) key = PatternPathPointKey(key, point);
                foreach (var segment in paintPath.Segments)
                {
                    key = key * 31 + segment.Bends.Count;
                    foreach (var bend in segment.Bends) key = PatternPathPointKey(key, bend);
                }
                key = key * 31 + (showMirror ? 1 : 0);
                if (!showMirror || !PaintRoot) return key;
                key = key * 31 + MirrorOrigin.GetHashCode();
                key = key * 31 + MirrorNormal.GetHashCode();
                if (PaintAcrossCheckedMeshes)
                {
                    foreach (var item in multiTargets)
                        if (BakeableMultiTarget(item)) key = PatternReceiverKey(key, item.Renderer, item.Slot, item.Surface);
                    var camera = Camera.main;
                    if (camera) key = key * 31 + camera.cullingMask;
                }
                else key = PatternReceiverKey(key, target, slot, surface);
                return key;
            }
        }

        private static int PatternPathPointKey(int key, PaintPathPoint point)
        {
            if (!point.Valid) return unchecked(key * 31);
            unchecked
            {
                key = key * 31 + point.World.GetHashCode();
                key = key * 31 + point.Outward.GetHashCode();
                key = key * 31 + point.Surface.GetHashCode();
                return key * 31 + point.Face;
            }
        }

        private static int PatternReceiverKey(int key, Renderer renderer, int index, TexturePaintSurface paintSurface)
        {
            unchecked
            {
                key = key * 31 + (renderer ? renderer.GetInstanceID() : 0);
                key = key * 31 + index;
                if (paintSurface == null || paintSurface.Surface == null) return key;
                key = key * 31 + paintSurface.Surface.GetHashCode();
                key = key * 31 + paintSurface.Surface.Revision;
                key = key * 31 + paintSurface.Scale.GetHashCode();
                key = key * 31 + paintSurface.Offset.GetHashCode();
                foreach (int face in paintSurface.SelectedFaces) key = key * 31 + face;
                return key;
            }
        }

        // By Claude (0.50.6): sliders that show the real value (one decimal for millimeters).
        private float PatternSlider(string label, float value, float minimum, float maximum, float step, string shown, string explanation, UiTheme theme)
        {
            GUILayout.Label(new GUIContent(label + ": " + shown, explanation));
            float moved = PaintSliderTrack(value, minimum, maximum, theme);
            if (moved == value) return value;
            return Mathf.Clamp(Mathf.Round(moved / step) * step, minimum, maximum);
        }

        private static string Mm(float mm) { return mm.ToString("0.#", CultureInfo.InvariantCulture) + " mm"; }

        private void DrawPatternBorderSettings(UiTheme theme)
        {
            theme.PrepareSlotStyles();
            if (!patternFilesKnown) RefreshPatternFiles();
            GUILayout.Label("Follow", theme.MeshDetail);
            patternFollow = GUILayout.Toolbar(Mathf.Clamp(patternFollow, 0, 3), PatternFollowContent, theme.BakeSetting);
            if (patternFollow == 0 && StitchTextureHasAlpha)
                patternCutoff = Mathf.Round(PaintSlider("Transparency cutoff", patternCutoff, 1, 99, "%",
                    "How see-through a part of the painted main texture may be and still count as cloth, where the border follows transparency (lace, cut-outs). The material's own alpha mask and cutoff are read from the material and always count.", theme, false));
            if (patternFollow == 0)
                GUILayout.Label("Also follows where the material's alpha mask or cutoff makes the cloth see-through.", theme.MeshDetail); // By Claude (0.50.23)
            if (patternFollow == 3)
                GUILayout.Label(paintPath.Flat ? "The band follows a path drawn on the model. The current path is in the 2D view." : paintPath.Points.Count < 2 ? "Draw a path on the model with the Path tool (Z) first; the band follows it." :
                    "The band follows the current path (" + paintPath.Points.Count + " points" + (paintPath.Closed ? ", closed" : "") + ").", theme.MeshDetail);

            GUILayout.Label("Pattern", theme.MeshDetail);
            int starters = PatternBorder.StarterNames.Length, pictures = PatternCount, count = 1 + pictures + 4, perRow = 6;
            for (int start = 0; start < count; start += perRow)
            {
                GUILayout.BeginHorizontal();
                for (int tileSlot = start; tileSlot < count && tileSlot < start + perRow; tileSlot++)
                {
                    int i = tileSlot - 1; // tile 0 is No pattern (By Claude, 0.50.8)
                    GUILayout.BeginVertical(GUILayout.Width(92));
                    if (i < 0)
                    {
                        if (GUILayout.Button(new GUIContent("lines only", NoPatternThumb(), "No pattern: bake only the piping lines, for example a drawn outline along the garment's edges for a cartoon look. The lines take the layer color below (one color, or a darker or lighter version of the cloth)."),
                            patternNone ? theme.SlotTileOn : theme.SlotTile)) { patternNone = true; if (patternPiping == 0) patternPiping = 1; }
                        GUILayout.Label("No pattern", theme.SlotName, GUILayout.Width(92));
                    }
                    else if (i < pictures)
                    {
                        string name = BorderPictureName(i);
                        if (GUILayout.Button(new GUIContent(i < starters ? "starter" : IsSessionPattern(i) ? "in memory" : "your file", PatternThumb(i), name + ": use this pattern. One picture is one repeat: left to right runs along the line, the bottom sits on the line."),
                            !patternNone && i == patternChoice ? theme.SlotTileOn : theme.SlotTile)) { patternChoice = i; patternNone = false; }
                        GUILayout.Label(name, theme.SlotName, GUILayout.Width(92));
                    }
                    else if (i == pictures)
                    {
                        if (GUILayout.Button(new GUIContent("Add files", theme.SlotPlus, "Open the border patterns folder. Put PNG or JPG pictures there (one repeat each: left to right along the line, the bottom on the line; PNG transparency lets the cloth show through), then press Refresh."), theme.SlotTileAdd))
                            Attempt(delegate { OpenFolderInExplorer(EnsurePatternFolder()); });
                        if (GUILayout.Button(new GUIContent("Refresh", "Look for new pictures in the border patterns folder."), theme.BakeSettingAction, GUILayout.Width(92))) Attempt(RefreshPatternFiles);
                    }
                    else if (i == pictures + 1)
                    {
                        if (GUILayout.Button(new GUIContent("From selection", theme.SlotStack, "Capture the selected area of this texture (Select area) as a new pattern, as it looks now. Paint one repeat as a horizontal strip, select it, then capture."), theme.SlotTileAdd))
                            Attempt(CapturePatternFromSelection);
                        GUILayout.Label("Capture", theme.SlotName, GUILayout.Width(92));
                    }
                    else if (i == pictures + 2)
                    {
                        if (GUILayout.Button(new GUIContent("Draw pattern", theme.SlotBrush, "Draw a seamless border on a transparent canvas or place a picture."), theme.SlotTileAdd))
                            Attempt(delegate { OpenBorderEditor(false); });
                        using (new EditingUi.ToolScope(!patternNone))
                            if (GUILayout.Button(new GUIContent("Edit pattern", "Edit a copy of the selected pattern. Saving creates a new file."), theme.BakeSettingAction, GUILayout.Width(92)))
                                Attempt(delegate { OpenBorderEditor(true); });
                    }
                    else
                    {
                        bool allowed = CanDeletePattern;
                        using (new EditingUi.ToolScope(allowed))
                            if (GUILayout.Button(new GUIContent("Delete pattern", theme.SlotDelete, allowed
                                ? "Remove the selected custom pattern after confirmation. Existing layers stay unchanged."
                                : "Select a custom pattern. Included patterns are protected."), allowed ? theme.SlotTileDelete : theme.SlotTileOff))
                                ConfirmPatternDeletion();
                        GUILayout.Label("Custom only", theme.SlotNameMuted, GUILayout.Width(92));
                    }
                    GUILayout.EndVertical();
                    GUILayout.Space(6);
                }
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
            }

            // The preview to scale, with a 1 cm ruler.
            Texture2D preview = PatternPreviewTexture();
            // By Claude (0.50.24): with Centred, the two flips sit right beside the preview. Whether the
            // preview and the flips take part in the layout is decided at the Layout event, so a click that
            // changes them never leaves the other events of that frame with a different layout.
            if (Event.current.type == EventType.Layout)
            {
                patternPreviewInLayout = preview != null;
                patternFlipsBeside = !patternNone && Mathf.Clamp(patternPlacement, 0, 2) == 1;
            }
            else if (!patternPreviewInLayout) preview = null;
            bool flipsBeside = patternFlipsBeside;
            if (preview)
            {
                if (flipsBeside) GUILayout.BeginHorizontal();
                float width = Mathf.Clamp(workChooserWidth - 92f - (flipsBeside ? 84f : 0f), 1f, preview.width);
                Rect shown = flipsBeside
                    ? GUILayoutUtility.GetRect(width, preview.height * (width / preview.width), GUILayout.Width(width))
                    : GUILayoutUtility.GetRect(1f, preview.height * (width / preview.width), GUILayout.ExpandWidth(true));
                shown.width = Mathf.Min(shown.width, width);
                float fit = shown.width / preview.width;
                shown.height = preview.height * fit;
                if (Event.current.type == EventType.Repaint)
                {
                    GUI.DrawTexture(shown, preview, ScaleMode.StretchToFill, false);
                    if (patternRulerStyle == null) patternRulerStyle = new GUIStyle(theme.MeshDetail);
                    patternRulerStyle.normal.textColor = patternPreviewLight ? new Color(.1f, .1f, .12f, 1f) : Color.white;
                    GUI.Label(new Rect(shown.xMax - 92 * fit, shown.yMax - 26 * fit, 80, 18), "1 cm", patternRulerStyle);
                }
                GUI.Label(shown, UiExplanations.Content(new GUIContent("", "Preview to scale: 12 cm of the border. The lighter side is the cloth, the dashed line is the edge, and the ruler marks 1 cm.")), GUIStyle.none);
                if (flipsBeside)
                {
                    GUILayout.Space(6);
                    GUILayout.BeginVertical(GUILayout.Width(76));
                    DrawPatternFlips(theme, true);
                    GUILayout.EndVertical();
                    GUILayout.FlexibleSpace();
                    GUILayout.EndHorizontal();
                }
            }
            else if (flipsBeside) { GUILayout.BeginHorizontal(); DrawPatternFlips(theme, false); GUILayout.FlexibleSpace(); GUILayout.EndHorizontal(); }
            GUILayout.BeginHorizontal();
            GUILayout.Label("To scale: 12 cm of the line. Lighter = the cloth side, dashed = the edge it follows.", theme.MeshDetail);
            GUILayout.FlexibleSpace();
            GUILayout.Label(new GUIContent("Background", "The preview's background. It only changes the preview, not the bake."), theme.MeshDetail, GUILayout.ExpandWidth(false));
            patternPreviewBack = GUILayout.Toolbar(Mathf.Clamp(patternPreviewBack, 0, 2), PatternBackContent, theme.BakeSetting, GUILayout.Width(210));
            GUILayout.EndHorizontal();

            bool none = patternNone;
            if (!none)
            {
                GUILayout.Label("Look", theme.MeshDetail);
                if (mode == 0) // By Claude (0.50.244): + Cut out on the Main texture
                {
                    int look = GUILayout.Toolbar(patternCutout ? 2 : patternPainted ? 0 : 1, new[] { PatternColorContent[0], PatternColorContent[1], PatternCutoutContent }, theme.BakeSetting);
                    patternCutout = look == 2; if (look != 2) patternPainted = look == 0;
                }
                else patternPainted = GUILayout.Toolbar(patternPainted ? 0 : 1, PatternColorContent, theme.BakeSetting) == 0;
            }

            if (!none || patternPiping == 2)
            {
                GUILayout.Label(none ? "Where the lines lie" : "Where the band lies", theme.MeshDetail);
                GUILayout.BeginHorizontal();
                patternPlacement = GUILayout.Toolbar(Mathf.Clamp(patternPlacement, 0, 2), PatternPlacementContent, theme.BakeSetting);
                // By Claude (0.50.24): with Centred the flips move beside the preview; otherwise they stay here.
                if (!none && !patternFlipsBeside) DrawPatternFlips(theme, false);
                GUILayout.EndHorizontal();
            }

            GUILayout.Label("Size", theme.MeshDetail);
            if (!none)
            {
                float repeatMm = patternWidthMm * PatternAspect() * patternRepeat / 100f;
                patternWidthMm = PatternSlider("Band width", patternWidthMm, 1, 40, patternWidthMm < 5 ? .1f : .5f, Mm(patternWidthMm),
                    "How wide the band is across the line, measured on the garment. The preview grows with it (it is drawn to scale).", theme);
                patternRepeat = PatternSlider("Repeat length", patternRepeat, 25, 300, 1, Mm(repeatMm) + " per repeat (" + Mathf.RoundToInt(patternRepeat) + "% of the picture's shape)",
                    "How long one repeat is along the line. 100% keeps the picture's own proportions; lower squeezes it, higher stretches it. A wider band makes repeats longer too, so the pattern keeps its shape.", theme);
            }
            else if (patternPiping == 2)
                patternWidthMm = PatternSlider("Distance between the lines", patternWidthMm, 1, 40, patternWidthMm < 5 ? .1f : .5f, Mm(patternWidthMm),
                    "How far apart the two lines are, measured on the garment.", theme);
            patternStrength = PatternSlider("Opacity", patternStrength, 10, 100, 1, Mathf.RoundToInt(patternStrength) + "%",
                none ? "How strongly the lines cover the cloth. You can also lower the new layer's opacity afterwards." : "How strongly the border covers the cloth. You can also lower the new layer's opacity afterwards.", theme);

            GUILayout.Label(none ? "Corners" : "Seams and corners", theme.MeshDetail);
            if (!none)
            {
                GUILayout.BeginHorizontal();
                patternMirror = GUILayout.Toggle(patternMirror, new GUIContent("Mirror every other repeat", "Flip every second repeat left to right. Any picture then joins seamlessly, and scrollwork becomes symmetric."));
                patternBlendEnds = GUILayout.Toggle(patternBlendEnds, new GUIContent("Blend the ends", "Fade each repeat's left and right ends into each other, for pictures that are almost seamless."));
                GUILayout.EndHorizontal();
            }
            GUILayout.BeginHorizontal();
            if (!none) patternFitLoops = GUILayout.Toggle(patternFitLoops, new GUIContent("Fit whole repeats on closed loops", "On a line that goes all the way around (a hem, a cut-out), adjust the repeat a little so it closes without a cut."));
            patternMitre = GUILayout.Toggle(patternMitre, new GUIContent("Mitre sharp corners", none ? "At sharp corners and line ends, cut the lines cleanly. Off: the lines round off around the corner." :
                "At sharp corners and line ends, cut the band cleanly like real trim. Off: the band fills around the corner."));
            GUILayout.EndHorizontal();

            GUILayout.Label(none ? "Lines" : "Piping (thin edging lines)", theme.MeshDetail);
            patternPiping = GUILayout.Toolbar(Mathf.Clamp(patternPiping, 0, 2), PatternPipingContent, theme.BakeSetting);
            if (none && patternPiping == 0) GUILayout.Label("With No pattern, choose On the line or Both sides: the lines are all that is baked.", theme.MeshDetail);
            if (patternPiping > 0)
            {
                patternPipingMm = PatternSlider(none ? "Line thickness" : "Piping thickness", patternPipingMm, .2f, 5, .1f, Mm(patternPipingMm),
                    none ? "How thick each line is, measured on the garment." : "How thick each piping line is, measured on the garment. It does not change with the band width.", theme);
                if (none) GUILayout.Label("The lines take the layer color below: one color, or From the texture for a darker (or lighter) version of the cloth, like an inked outline.", theme.MeshDetail);
                else if (patternPainted) PatternPipingColor = picker.Draw(PatternPipingColorId, "Piping color", PatternPipingColor, theme, "Display color");
                else GUILayout.Label("As a shape, the piping takes the pattern's color.", theme.MeshDetail);
            }
            GUILayout.Label("Sizes are measured on the mesh, so the band stays even on stretched UVs and the repeat continues across UV seams and checked meshes.", theme.MeshDetail);
        }

        // By Claude (0.50.24): Flip ↕ (the old Flip: the picture upside down across the band) and Flip ↔ (the
        // picture mirrored left to right, so it runs the other way along the line). Both change the bake.
        private void DrawPatternFlips(UiTheme theme, bool stacked)
        {
            GUILayoutOption size = stacked ? GUILayout.Width(76) : GUILayout.ExpandWidth(false);
            if (GUILayout.Button(new GUIContent("Flip ↕", patternFlip
                    ? "On: the picture is upside down across the band. Click to turn it back. The preview shows the result."
                    : "Turn the picture upside down across the band, so its top faces the other side of the line. With Centred, this swaps which half of the picture lies on the cloth side. The preview shows the result."),
                patternFlip ? theme.BakeSettingOn : theme.BakeSetting, size)) patternFlip = !patternFlip; // By Claude (0.50.64): Bake effects setting style
            if (GUILayout.Button(new GUIContent("Flip ↔", patternFlipAlong
                    ? "On: the picture is mirrored left to right. Click to turn it back. The preview shows the result."
                    : "Mirror the picture left to right, so it runs the other way along the line (arrows, waves or lettering then face the other way). The preview shows the result."),
                patternFlipAlong ? theme.BakeSettingOn : theme.BakeSetting, size)) patternFlipAlong = !patternFlipAlong;
        }

        private float PatternAspect()
        {
            try { return CurrentPatternTile().Aspect; }
            catch (Exception) { return 4f; }
        }

        // By Claude (0.50.6): 12 cm of a gently curved line at true size (4 pixels per mm). Each pixel's
        // place along and across the line comes straight from the circle (no search), and only the
        // pixels the band can reach are shaded. Redrawn only when a setting changed.
        private const int PreviewWidth = 480, PreviewHeight = 176; private const float PreviewPxPerMm = 4f;
        private Texture2D PatternPreviewTexture()
        {
            PatternTile tile;
            try { tile = CurrentPatternTile(); }
            catch (Exception) { return patternPreview; }
            Color32 tint = bakeColors[BakePattern];
            bool shape = !patternPainted || patternNone;
            string key = PatternGeometryKey() + (PatternCutsOut ? "|cut" : "") + "|" + (shape ? tint.r + "," + tint.g + "," + tint.b + (bakeFromTexture[BakePattern] ? "t" : "") : "") + "|b" + patternPreviewBack;
            if (patternPreview && key == patternPreviewKey) return patternPreview;
            if (Event.current.type != EventType.Repaint || Time.realtimeSinceStartup < patternPreviewAt) return patternPreview;
            patternPreviewAt = Time.realtimeSinceStartup + .1f;
            var s = PatternSettings();
            var prepared = PatternBorder.Prepare(new List<BorderLine>(), s, tile);
            const int W = PreviewWidth, H = PreviewHeight;
            float metersPerPx = .001f / PreviewPxPerMm, texel = metersPerPx;
            float period = Mathf.Max(.0005f, s.Width * tile.Aspect * Mathf.Max(.05f, s.RepeatScale));
            float lo = s.Placement == 0 ? 0 : s.Placement == 2 ? -s.Width : -s.Width * .5f, hi = lo + s.Width;
            float pipe = s.Piping > 0 ? s.PipingWidth * .5f + texel : texel;
            // Line row at the middle of the strip; the band (inside = below, toward the cloth) is kept in view.
            float bandTop = -hi / metersPerPx, bandBottom = -lo / metersPerPx; // rows relative to the line (down = inside)
            float lineRow = Mathf.Clamp(H * .5f - (bandTop + bandBottom) * .5f, 12f, H - 12f);
            const float R = 2400f; float cx = W * .5f, cy = lineRow + R;
            float reachPx = (Mathf.Max(Mathf.Abs(lo), Mathf.Abs(hi)) + pipe) / metersPerPx + 1;
            Color shapeColor = bakeFromTexture[BakePattern] ? new Color(.85f, .85f, .85f, 1f) : (Color)tint;
            // By Claude (0.50.8): the background contrasts with what is drawn (Auto), or as chosen.
            var used = new List<float>();
            if (!s.NoPattern) used.Add(Luminance(s.Painted ? tile.Average : shapeColor));
            if (s.Piping > 0) used.Add(Luminance(s.Painted ? s.PipingColor : shapeColor));
            int back = patternPreviewBack == 1 ? 2 : patternPreviewBack == 2 ? 0 : BestBackground(used);
            patternPreviewLight = back == 2;
            Color outside, cloth, dash = new Color(.2f, .75f, 1f, 1f);
            if (back == 2) { outside = new Color(.70f, .71f, .74f, 1f); cloth = new Color(.90f, .89f, .92f, 1f); }
            else if (back == 1) { outside = new Color(.36f, .37f, .40f, 1f); cloth = new Color(.52f, .51f, .55f, 1f); }
            else { outside = new Color(.09f, .1f, .14f, 1f); cloth = new Color(.25f, .23f, .33f, 1f); }
            Color ruler = back == 2 ? new Color(.1f, .1f, .12f, 1f) : Color.white;
            if (!patternPreview) patternPreview = new Texture2D(W, H, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            var pixels = new Color32[W * H];
            for (int y = 0; y < H; y++)
            {
                int row = (H - 1 - y) * W; // texture rows go bottom-up
                for (int x = 0; x < W; x++)
                {
                    float dx = x + .5f - cx, dy = y + .5f - cy, dist = Mathf.Sqrt(dx * dx + dy * dy);
                    float sdPx = R - dist; // positive = inside (toward the cloth, below the line)
                    Color under = sdPx >= 0 ? cloth : outside, c = under;
                    if (Mathf.Abs(sdPx) <= reachPx)
                    {
                        float alongPx = R * Mathf.Atan2(dx, -dy) + W * 2;
                        Color shade = PatternBorder.Shade(prepared, alongPx * metersPerPx, sdPx * metersPerPx, texel, period);
                        if (PatternCutsOut) shade = new Color(outside.r * shade.a, outside.g * shade.a, outside.b * shade.a, shade.a); // By Claude (0.50.244): holes show what is behind
                        else if (!s.Painted) shade = new Color(shapeColor.r * shade.a, shapeColor.g * shade.a, shapeColor.b * shade.a, shade.a);
                        c = shade + under * (1 - shade.a);
                        if (Mathf.Abs(sdPx) < .7f && ((int)(alongPx / 5f) & 1) == 0) c = Color.Lerp(c, dash, .7f);
                    }
                    pixels[row + x] = c;
                }
            }
            // The 1 cm ruler (bottom right).
            int rulerY = H - 8, rulerX1 = W - 12, rulerX0 = rulerX1 - Mathf.RoundToInt(10 * PreviewPxPerMm);
            for (int x = rulerX0; x <= rulerX1; x++) for (int t = 0; t < 2; t++) pixels[(H - 1 - (rulerY + t)) * W + x] = ruler;
            for (int t = -4; t < 2; t++) { pixels[(H - 1 - (rulerY + t)) * W + rulerX0] = ruler; pixels[(H - 1 - (rulerY + t)) * W + rulerX1] = ruler; }
            patternPreview.SetPixels32(pixels); patternPreview.Apply(false, false);
            patternPreviewKey = key;
            return patternPreview;
        }

        private static float Luminance(Color c) { return .2126f * c.r + .7152f * c.g + .0722f * c.b; }

        // 0 dark, 1 gray, 2 light. Dark and light colors together get gray (both stay visible);
        // only dark colors get light; everything else gets dark.
        private static int BestBackground(List<float> used)
        {
            bool dark = false, light = false, allDark = used.Count > 0;
            foreach (float l in used) { if (l < .3f) dark = true; if (l > .6f) light = true; if (l >= .45f) allDark = false; }
            return dark && light ? 1 : allDark ? 2 : 0;
        }

        // The No pattern tile: two thin lines (piping only).
        private Texture2D NoPatternThumb()
        {
            if (patternNoneThumb) return patternNoneThumb;
            const int W = 80, H = 30;
            patternNoneThumb = new Texture2D(W, H, TextureFormat.RGBA32, false, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear };
            var pixels = new Color32[W * H]; Color32 back = new Color32(19, 32, 51, 255), line = new Color32(231, 195, 90, 255);
            for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) pixels[y * W + x] = (y == 9 || y == 10 || y == 20 || y == 21) ? line : back;
            patternNoneThumb.SetPixels32(pixels); patternNoneThumb.Apply(false, false);
            return patternNoneThumb;
        }

        // ---- The bake ----

        // What the worker needs, taken on the game thread.
        private sealed class PatternJob
        {
            internal BorderSettings Settings; internal PatternTile Tile; internal int Follow; internal byte Cutoff;
            internal List<BorderLine> PathLines;
            internal Dictionary<BakePiece, int> PathReceivers;
        }

        private PatternJob MakePatternJob(List<BakePiece> pieces)
        {
            var job = new PatternJob { Settings = PatternSettings(), Follow = Mathf.Clamp(patternFollow, 0, 3), Cutoff = (byte)Mathf.Clamp(Mathf.RoundToInt(patternCutoff / 100f * 255), 1, 254) };
            job.Tile = CurrentPatternTile(); // By Claude (0.50.24): mirrored when Flip ↔ is on
            if (job.Follow == 3)
            {
                // Bake capture refreshed the receiving geometry this frame.
                patternKeyFrame = -1;
                if (paintPath.Flat) throw new InvalidOperationException("the band follows a path drawn on the model, and the current path is in the 2D view"); // By Claude (0.50.238)
                if (paintPath.Points.Count < 2) throw new InvalidOperationException("draw a path with the Path tool (Z) first");
                var dabs = new List<PathDab>();
                float step = Mathf.Max(job.Settings.Width / 4f, 1e-4f);
                if (!BuildSurfacePath(step, dabs) || dabs.Count < 2) throw new InvalidOperationException("the path could not be placed on the mesh");
                var line = new BorderLine { Closed = paintPath.Closed };
                if (line.Closed && (dabs[dabs.Count - 1].Hit.Point - dabs[0].Hit.Point).sqrMagnitude < 1e-12f) dabs.RemoveAt(dabs.Count - 1);
                for (int i = 0; i < dabs.Count; i++)
                {
                    Vector3 a = dabs[Math.Max(0, i - 1)].Hit.Point, b = dabs[Math.Min(dabs.Count - 1, i + 1)].Hit.Point, tangent = b - a;
                    Vector3 inward = Vector3.Cross(dabs[i].Hit.Normal, tangent);
                    line.Points.Add(dabs[i].Hit.Point); line.Inward.Add(inward.sqrMagnitude > 1e-14f ? inward.normalized : Vector3.zero);
                }
                job.PathLines = new List<BorderLine> { line };
                if (showMirror) AddMirroredPatternPath(job, pieces, dabs, line, Mathf.Max(step, PathRoughLength() / PathMaximumSamples));
            }
            return job;
        }

        private void AddMirroredPatternPath(PatternJob job, List<BakePiece> pieces, List<PathDab> dabs, BorderLine line, float step)
        {
            var receivers = new Dictionary<TexturePaintSurface, int>();
            var pieceReceivers = new Dictionary<BakePiece, int>();
            for (int i = 0; i < pieces.Count; i++)
            {
                var piece = pieces[i];
                if (!WorkMeshVisible(piece.Renderer) || (!bakeAsSelection && piece.Document.Layers.Count >= TexturePaintDocument.MaxLayers)) continue;
                var item = PaintAcrossCheckedMeshes ? FindMultiTarget(piece.Renderer, piece.Slot) : null;
                var candidate = PaintAcrossCheckedMeshes ? (item == null ? null : item.Surface) :
                    (piece.Renderer == target && piece.Slot == slot ? surface : null);
                if (candidate == null) continue;
                receivers[candidate] = i + 1;
                pieceReceivers.Add(piece, i + 1);
            }
            if (receivers.Count == 0) return;
            Func<TexturePaintSurface, TexturePaintSurface.Hit, bool> accepts = delegate(TexturePaintSurface candidate, TexturePaintSurface.Hit hit)
            {
                int receiver;
                return receivers.TryGetValue(candidate, out receiver) && PatternHitVisible(pieces[receiver - 1], hit);
            };
            Vector3 normal = MirrorNormal;
            var points = new PatternMirrorPoint[dabs.Count];
            for (int i = 0; i < points.Length; i++)
            {
                TexturePaintSurface owner;
                TexturePaintSurface.Hit hit;
                if (!MirrorDabHit(dabs[i].Hit, job.Settings.Width, out hit, out owner, accepts)) continue;
                points[i] = new PatternMirrorPoint
                {
                    Position = hit.Point,
                    Inward = PatternPathMirror.ReflectInward(line.Inward[i], normal, hit.Normal),
                    Receiver = receivers[owner]
                };
            }
            PatternPathMirror.AppendRuns(job.PathLines, points, line.Closed, Mathf.Max(step * 8f, .003f));
            if (job.PathLines.Count > 1) job.PathReceivers = pieceReceivers;
        }

        private static bool PatternHitVisible(BakePiece piece, TexturePaintSurface.Hit hit)
        {
            if (piece.Faces != null && !piece.Faces.Contains(hit.Face)) return false;
            if (piece.Cutout == null) return true;
            int at = hit.Face * 3;
            int a = piece.Triangles[at], b = piece.Triangles[at + 1], c = piece.Triangles[at + 2];
            Vector3 bary = PaintPathCurve.Barycentric(hit.Point, piece.Positions[a], piece.Positions[b], piece.Positions[c]);
            return piece.Cutout.IsVisible(a, b, c, bary.y, bary.z);
        }

        // Worker thread: the lines once for all textures, then every texture.
        private static void BakePatternTextures(BakeJob job, PatternJob pattern, Func<bool> cancel)
        {
            var lines = new List<BorderLine>();
            var allParts = new List<PatternBorder.MeshPart>();
            var faceOutlineParts = new List<PatternBorder.MeshPart>();
            var partsByPiece = new Dictionary<BakePiece, PatternBorder.MeshPart>();
            foreach (var texture in job.Textures)
                foreach (var piece in texture.Pieces)
                {
                    var part = PatternPart(piece, pattern);
                    if (pattern.Follow == 0) part.Receiver = allParts.Count + 1;
                    if (pattern.Follow == 1 && texture.Selection == null && piece.HasFaceSelection)
                        faceOutlineParts.Add(part);
                    allParts.Add(part);
                    partsByPiece.Add(piece, part);
                }
            if (pattern.Follow == 0 || pattern.Follow == 2) lines.AddRange(PatternBorder.MeshLines(allParts, pattern.Follow == 2, .0003f)); // By Claude (0.50.8): 0.3 mm
            if (pattern.Follow == 3 && pattern.PathLines != null) lines.AddRange(pattern.PathLines);
            if (pattern.Follow == 0 || pattern.Follow == 1)
                foreach (var texture in job.Textures)
                {
                    int w = texture.Width, h = texture.Height;
                    byte[] source = pattern.Follow == 0 ? texture.Alpha : texture.Selection;
                    // By Claude (0.50.23): Visible edge also follows what the material itself hides: an alpha
                    // mask, or the main texture's alpha under the shader's own cutoff (the same see-through
                    // information the bakes use), not only the painted main texture's transparency.
                    bool[] hidden = pattern.Follow == 0 ? CutoutHidden(texture, w, h, cancel) : null;
                    if (source == null && hidden == null) continue;
                    List<PatternBorder.MeshPart> parts; List<Vector2> scales, offsets; List<bool> repeats;
                    PatternParts(texture, partsByPiece, out parts, out scales, out offsets, out repeats);
                    var cloth = new bool[w * h];
                    foreach (var piece in texture.Pieces)
                    {
                        byte[] island; ushort[] density;
                        StitchEdges.Islands(piece.Positions, piece.UV, piece.Triangles, piece.Faces, w, h, piece.Scale, piece.Offset, piece.Repeat, out island, out density);
                        for (int i = 0; i < cloth.Length; i++) if (island[i] != 0) cloth[i] = true;
                    }
                    var region = new bool[w * h];
                    for (int i = 0; i < region.Length; i++)
                        region[i] = cloth[i] && (pattern.Follow == 0 ? (source == null || source[i] >= pattern.Cutoff) && (hidden == null || !hidden[i]) : source[i] != 0);
                    // By Claude (0.50.8): outlines only 2 pixels or more inside a UV piece, so the piece's own
                    // border (often partly transparent pixels) is never taken for a cut-out or selection edge.
                    var outlines = PatternBorder.Outlines(region, ShrinkCloth(cloth, w, h, 2), w, h, false);
                    var surfaceLines = PatternBorder.OutlinesOnMesh(outlines, new PatternBorder.FaceLocator(parts, scales, offsets, w, h));
                    if (pattern.Follow == 0)
                        foreach (var line in surfaceLines) line.Cutout = true;
                    lines.AddRange(surfaceLines);
                    if (cancel()) throw new OperationCanceledException();
                }
            // Face outlines can cross a UV split or two checked materials. Keep them separate from
            // pixel outlines, whose existing placement follows the texture's selected pixels.
            PatternBorder.Prepared faceBorder = null;
            if (faceOutlineParts.Count > 0)
            {
                var faceLines = PatternBorder.FaceSelectionLines(faceOutlineParts, .0003f, cancel);
                if (faceLines.Count > 0) faceBorder = PatternBorder.Prepare(faceLines, pattern.Settings, pattern.Tile);
            }
            if (lines.Count == 0 && faceBorder == null) throw new InvalidOperationException(pattern.Follow == 1 ? "the selected area has no border on the mesh" : pattern.Follow == 3 ? "the path could not be used" : "no edge was found to follow");
            var prepared = lines.Count == 0 ? null : PatternBorder.Prepare(lines, pattern.Settings, pattern.Tile);
            int done = 0;
            foreach (var texture in job.Textures)
            {
                var border = pattern.Follow == 1 && texture.Selection == null ? faceBorder : prepared;
                if (border == null) continue;
                List<PatternBorder.MeshPart> parts; List<Vector2> scales, offsets; List<bool> repeats;
                PatternParts(texture, partsByPiece, out parts, out scales, out offsets, out repeats);
                byte[] rgba;
                texture.Image = PatternBorder.Bake(border, parts, scales, offsets, repeats, texture.Width, texture.Height, 1f, out rgba, cancel);
                texture.Rgba = rgba;
                job.Progress = ++done / (float)job.Textures.Count * .95f;
            }
        }

        // By Claude (0.50.23): texture pixels the material hides on every face that covers them (alpha mask
        // or cutoff, from each piece's PaintCutout). Null when no piece has see-through information.
        // Strips of texture rows run on several threads; each pixel belongs to one strip.
        // By Claude (0.50.51, audit #11): a piece without see-through information is solid cloth wherever it
        // covers the texture. Its faces count as visible coverage, so a cutout mesh sharing texture space with
        // a solid mesh no longer leaves a false edge across the solid one.
        private static bool[] CutoutHidden(BakeTexture texture, int w, int h, Func<bool> cancel)
        {
            bool any = false;
            foreach (var piece in texture.Pieces) if (piece.Cutout != null) any = true;
            if (!any) return null;
            var covered = new bool[w * h]; var visible = new bool[w * h];
            int strip = BakeParallel.Strip(h), strips = (h + strip - 1) / strip;
            BakeParallel.For(strips, 1, delegate(int s)
            {
                int rowStart = s * strip, rowEnd = Math.Min(h, (s + 1) * strip);
                foreach (var piece in texture.Pieces)
                {
                    bool solid = piece.Cutout == null;
                    int faces = piece.Triangles.Length / 3;
                    for (int f = 0; f < faces; f++)
                    {
                        if ((f & 255) == 0 && cancel != null && cancel()) throw new OperationCanceledException();
                        if (piece.Faces != null && !piece.Faces.Contains(f)) continue;
                        int ia = piece.Triangles[f * 3], ib = piece.Triangles[f * 3 + 1], ic = piece.Triangles[f * 3 + 2];
                        Vector2 a = CutoutPixel(piece, ia, w, h), b = CutoutPixel(piece, ib, w, h), c = CutoutPixel(piece, ic, w, h);
                        float area = (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);
                        if (Mathf.Abs(area) < 1e-9f || float.IsNaN(area) || float.IsInfinity(area)) continue;
                        int x0 = Mathf.FloorToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x))), x1 = Mathf.CeilToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x)));
                        int y0 = Mathf.FloorToInt(Mathf.Min(a.y, Mathf.Min(b.y, c.y))), y1 = Mathf.CeilToInt(Mathf.Max(a.y, Mathf.Max(b.y, c.y)));
                        if ((long)(x1 - x0) * (y1 - y0) > 4L * w * h) continue;
                        if (!piece.Repeat) { x0 = Math.Max(x0, 0); y0 = Math.Max(y0, rowStart); x1 = Math.Min(x1, w); y1 = Math.Min(y1, rowEnd); }
                        if (y0 >= y1 || x0 >= x1) continue;
                        float e = -1e-4f * Mathf.Abs(area);
                        for (int y = y0; y < y1; y++)
                        {
                            int row = ((y % h) + h) % h;
                            if (row < rowStart || row >= rowEnd) continue;
                            for (int x = x0; x < x1; x++)
                            {
                                float px = x + .5f, py = y + .5f;
                                float wa = (b.x - px) * (c.y - py) - (b.y - py) * (c.x - px);
                                float wb = (c.x - px) * (a.y - py) - (c.y - py) * (a.x - px);
                                float wc = area - wa - wb;
                                if (area < 0) { wa = -wa; wb = -wb; wc = -wc; }
                                if (wa < e || wb < e || wc < e) continue;
                                float sum = wa + wb + wc;
                                int at = row * w + ((x % w) + w) % w;
                                covered[at] = true;
                                if (!visible[at] && (solid || piece.Cutout.IsVisible(ia, ib, ic, wb / sum, wc / sum))) visible[at] = true;
                            }
                        }
                    }
                }
            }, cancel);
            var hidden = new bool[w * h];
            for (int i = 0; i < hidden.Length; i++) hidden[i] = covered[i] && !visible[i];
            return hidden;
        }

        private static Vector2 CutoutPixel(BakePiece piece, int vertex, int w, int h)
        {
            Vector2 t = Vector2.Scale(piece.UV[vertex], piece.Scale) + piece.Offset;
            return new Vector2(t.x * w, t.y * h);
        }

        private static bool[] ShrinkCloth(bool[] cloth, int w, int h, int steps)
        {
            var current = cloth;
            for (int s = 0; s < steps; s++)
            {
                var next = new bool[current.Length];
                for (int y = 1; y < h - 1; y++)
                    for (int x = 1; x < w - 1; x++)
                    {
                        int i = y * w + x;
                        next[i] = current[i] && current[i - 1] && current[i + 1] && current[i - w] && current[i + w];
                    }
                current = next;
            }
            return current;
        }

        private static PatternBorder.MeshPart PatternPart(BakePiece piece, PatternJob pattern = null)
        {
            var part = new PatternBorder.MeshPart { Positions = piece.Positions, Triangles = piece.Triangles, Faces = piece.Faces, UV = piece.UV };
            if (pattern != null && pattern.PathReceivers != null && pattern.PathReceivers.TryGetValue(piece, out part.Receiver) && piece.Cutout != null)
                part.MirroredPixelVisible = piece.Cutout.IsVisible;
            return part;
        }

        private static void PatternParts(BakeTexture texture, Dictionary<BakePiece, PatternBorder.MeshPart> partsByPiece,
            out List<PatternBorder.MeshPart> parts, out List<Vector2> scales, out List<Vector2> offsets, out List<bool> repeats)
        {
            parts = new List<PatternBorder.MeshPart>(); scales = new List<Vector2>(); offsets = new List<Vector2>(); repeats = new List<bool>();
            foreach (var piece in texture.Pieces) { parts.Add(partsByPiece[piece]); scales.Add(piece.Scale); offsets.Add(piece.Offset); repeats.Add(piece.Repeat); }
        }

        // Layer tiles in the picture's own colors (As painted).
        private static Dictionary<int, byte[]> PatternTiles(float[] image, byte[] rgba, int w, int h, float strength, Func<int, int, bool> allows)
        {
            int size = TexturePaintDocument.TileSize, columns = (w + size - 1) / size;
            var tiles = new Dictionary<int, byte[]>();
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x; float o = image[i];
                    if (o <= 0) continue;
                    int cover = Mathf.Clamp(Mathf.RoundToInt(o * strength * 255), 0, 255);
                    if (cover == 0 || (allows != null && !allows(x, y))) continue;
                    int key = y / size * columns + x / size; byte[] tile;
                    if (!tiles.TryGetValue(key, out tile)) tiles[key] = tile = new byte[TexturePaintDocument.TileBytes];
                    int at = (y % size * size + x % size) * 8;
                    tile[at] = rgba[i * 4]; tile[at + 1] = rgba[i * 4 + 1]; tile[at + 2] = rgba[i * 4 + 2]; tile[at + 3] = 255;
                    tile[at + 4] = tile[at + 5] = tile[at + 6] = (byte)cover;
                }
            return tiles;
        }
    }
}
