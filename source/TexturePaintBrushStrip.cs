using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    // Paint tools brush picker: the current brush preview sits on the left, a
    // thin button beside it opens a sideways-scrolling strip of brush thumbnails.
    // Hovering a thumbnail shows that brush in the preview; clicking selects it.
    internal sealed partial class TexturePaintingPanel
    {
        private const float BrushRowHeight = 120f, BrushPreviewWidth = 120f, BrushToggleWidth = 18f;
        private const float BrushTile = 46f, BrushTileGap = 4f;
        private Vector2 brushStripScroll;
        private readonly Dictionary<string, Texture2D> brushThumbnails = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> brushThumbnailFailures = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private Texture2D sessionMotifThumbnail;
        private TextureBrushShape sessionMotifThumbnailSource;

        // Pressing Q twice within a second returns to the round brush and clears
        // Flip brush. Key repeat while Q is held down does not count as a press.
        private float lastPaintShortcut = -10f;
        private bool roundBrushRequested;
        private void NotePaintShortcut()
        {
            if (!Input.GetKeyDown(KeyCode.Q)) return;
            float now = Time.realtimeSinceStartup;
            if (now - lastPaintShortcut < RapidToolPressSeconds) { roundBrushRequested = true; lastPaintShortcut = -10f; }
            else lastPaintShortcut = now;
        }

        // Applied from Tick, between GUI passes, like wheel brush cycling: the
        // brush row changes its controls and must not switch inside one pass.
        private void ApplyRoundBrushRequest(bool allowed)
        {
            if (!roundBrushRequested) return;
            roundBrushRequested = false;
            if (!allowed) return;
            // By Claude (0.39.0): also leaves Straight-line strokes.
            try { ChooseBrush(0); SetBrushFlipped(false); straight = false; }
            catch (Exception ex) { Message("Could not select brush: " + ex.Message); }
        }

        // By Claude (0.50.22): the built-in shapes first, then the session brush, then files.
        private int BrushTileCount { get { return BuiltInShapeCount + (sessionMotif == null ? 0 : 1) + brushFiles.Length; } }
        // Tile order matches the picker choices (every choice after Round, in order).
        private int TileChoice(int tile) { return tile + 1; }
        private readonly Texture2D[] builtInShapeThumbnails = new Texture2D[BuiltInShapes.Names.Length];

        // Brush changes from this row add or remove the Save button, so they
        // apply at the next Layout event instead of inside the click's pass.
        private int pendingBrushChoice = -1;
        private bool pendingBrushDelete, toggleDragPaint;

        // By Claude (0.39.0): Delete removes the selected brush right away and
        // returns to the round brush. A brush file is deleted from the brushes
        // folder; the unsaved brush made this session is only removed from the strip.
        private void DeleteCurrentBrush()
        {
            int current = CurrentBrushChoice();
            if (current <= 0) return;
            if (IsBuiltInShapeChoice(current)) { Message("Built-in shapes come with the plugin and can't be deleted."); return; } // By Claude (0.50.22)
            if (current >= FileChoiceStart)
            {
                string path = brushFiles[current - FileChoiceStart];
                string label = BrushFileLabel(path);
                ChooseBrush(0);
                try { if (File.Exists(path)) File.Delete(path); }
                finally { RefreshBrushFiles(); }
                Message("Deleted brush " + label + ".");
            }
            else
            {
                string label = sessionMotifName;
                ChooseBrush(0);
                sessionMotif = null; sessionMotifSaved = false;
                DisposeBrushThumbnails();
                Message("Removed brush " + label + " from the list.");
            }
        }

        private void DrawBrushSelector(UiTheme theme)
        {
            Event e = Event.current;
            if (toggleDragPaint && e.type == EventType.Layout)
            {
                toggleDragPaint = false;
                if (tool == 0 && DragPaintSupported)
                    dragPaintMode = !dragPaintMode;
            }
            if (pendingBrushChoice >= 0 && e.type == EventType.Layout)
            {
                int choice = pendingBrushChoice; pendingBrushChoice = -1;
                if (choice < FileChoiceStart + brushFiles.Length) Attempt(delegate { ChooseBrush(choice); });
            }
            if (pendingBrushDelete && e.type == EventType.Layout)
            {
                pendingBrushDelete = false;
                Attempt(DeleteCurrentBrush);
            }
            Rect row = GUILayoutUtility.GetRect(BrushPreviewWidth, BrushRowHeight, GUILayout.ExpandWidth(true));
            Rect previewArea = new Rect(row.x, row.y, BrushPreviewWidth, BrushRowHeight);
            Rect toggle = new Rect(previewArea.xMax + 4, row.y + 2, BrushToggleWidth, BrushRowHeight - 4);
            Rect strip = new Rect(toggle.xMax + 6, row.y, Mathf.Max(0, row.xMax - toggle.xMax - 6), BrushRowHeight);

            Rect thumbnail = new Rect(previewArea.center.x - 58, previewArea.y + 2, 116, 116);
            GUI.Label(thumbnail, new GUIContent("", "The current brush: its shape, proportions, rotation, flip and stroke opacity. Scroll over it to cycle brushes (Round, the built-in shapes, then your brushes). Hover a brush in the strip to preview it here."), GUIStyle.none);
            if (e.type == EventType.ScrollWheel && e.delta.y != 0 && GUIUtility.hotControl == 0 && PointerOverBrushControl(thumbnail))
            {
                int direction = e.delta.y > 0 ? 1 : -1;
                e.Use();
                queuedBrushSteps = Mathf.Clamp(queuedBrushSteps + direction, -32, 32);
            }

            if (GUI.Button(toggle, new GUIContent(brushList ? "◀" : "▶", brushList ? "Hide the brushes." : "Show the brushes: the built-in shapes first, then yours. Hover one to preview it, click to use it."), theme.WrappedButton))
            {
                brushList = !brushList;
                if (brushList) Attempt(RefreshBrushFiles);
            }

            int hovered = -1;
            if (brushList) hovered = DrawBrushStrip(strip, theme, e);

            if (e.type == EventType.Repaint) DrawHoveredBrushPreview(previewArea, hovered, theme);

            GUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent("Round brush", "Return to the round brush in one click. Keeps your size, opacity and softness. Shortcut: press Q twice quickly."),
                brushShape == null && !DragPainting ? theme.SubTabSelected : theme.WrappedButton, GUILayout.Height(30), GUILayout.ExpandWidth(true)))
                pendingBrushChoice = 0;
            if (tool == 0 && DragPaintSupported && GUILayout.Button(new GUIContent("Drag paint",
                "Drag a box on the model or the 2D texture. Release to paint it once with the current paint value, stroke opacity and softness. Press Esc while dragging to cancel."),
                DragPainting ? theme.SubTabSelected : theme.WrappedButton, GUILayout.Height(30), GUILayout.ExpandWidth(true)))
                toggleDragPaint = true;
            // By Claude (0.43.73): Edit brush sits beside Round brush (the floating toolbar has its own).
            if (!toolbarPopupDrawing) DrawEditBrushButton(GUILayout.Width(tool == 0 && DragPaintSupported ? 75 : 90), GUILayout.Height(30));
            theme.PrepareToolStyles(); // By Claude (0.43.84): compact buttons with icons
            bool flipEnabled = GUI.enabled;
            GUI.enabled = flipEnabled && !DragPainting;
            if (GUILayout.Button(new GUIContent(" Flip", theme.IconFlip, "Mirror the brush left to right, as if seen in a mirror. Stays on when you change brushes; pressing Q twice quickly turns it off."),
                brushFlipped ? theme.SubTabSelected : theme.LayerTool, GUILayout.ExpandWidth(false), GUILayout.Height(30)))
                Attempt(delegate { SetBrushFlipped(!brushFlipped); });
            GUI.enabled = flipEnabled;
            if (GUILayout.Button(new GUIContent(theme.IconReset, "Refresh: read the painting brushes folder again, for example after adding PNG files."), theme.LayerTool, GUILayout.Width(34), GUILayout.Height(30)))
                Attempt(RefreshBrushFiles);
            if (GUILayout.Button(new GUIContent(theme.IconFolder, "Open folder: open the painting brushes folder. Add grayscale or colored PNG files there to use them as brushes."), theme.LayerTool, GUILayout.Width(34), GUILayout.Height(30)))
                Attempt(delegate { Directory.CreateDirectory(PluginOutputPaths.PaintingBrushes); System.Diagnostics.Process.Start(PluginOutputPaths.PaintingBrushes); });
            bool canDelete = !DragPainting && brushShape != null && !IsBuiltInShape(brushShape); // By Claude (0.50.22)
            bool deleteEnabled = GUI.enabled;
            GUI.enabled = deleteEnabled && canDelete;
            if (GUILayout.Button(new GUIContent(theme.IconDelete, "Delete: " + (canDelete
                    ? (brushShape == sessionMotif ? "Remove this brush from the list. It was made this session; a copy you saved stays in the brushes folder." : "Delete this brush's image from the brushes folder right away and return to the round brush. This cannot be undone.")
                    : brushShape != null ? "Built-in shapes come with the plugin and can't be deleted." : "The round brush cannot be deleted.")),
                canDelete ? theme.LayerToolDanger : theme.LayerTool, GUILayout.Width(34), GUILayout.Height(30)))
                pendingBrushDelete = true;
            GUI.enabled = deleteEnabled;
            GUILayout.EndHorizontal();
            if (!DragPainting && sessionMotif != null && brushShape == sessionMotif && !sessionMotifSaved &&
                GUILayout.Button(new GUIContent("Save this brush", "Save the brush you just tried to the painting brushes folder. It will be available the next time you start the game.")))
                Attempt(SaveEquippedMotif);
        }

        private int DrawBrushStrip(Rect view, UiTheme theme, Event e)
        {
            if (view.width < BrushTile) return -1;
            if (!brushFilesKnown) Attempt(RefreshBrushFiles);
            int count = BrushTileCount;
            if (count == 0)
            {
                ScaledWindowControls.Label(view, "Add a grayscale or colored PNG to the brushes folder, or save a brush from a color selection.", theme.MeshDetail);
                return -1;
            }
            int columns = (count + 1) / 2;
            float contentWidth = BrushTileGap + columns * (BrushTile + BrushTileGap);
            float maxScroll = Mathf.Max(0, contentWidth - view.width);
            bool over = view.Contains(e.mousePosition) && PointerOverBrushControl(view);
            brushStripScroll.x = Mathf.Clamp(brushStripScroll.x, 0, maxScroll);
            brushStripScroll.y = 0;
            int hovered = -1, current = DragPainting ? -1 : CurrentBrushChoice();
            bool loadedOne = false;
            Rect content = new Rect(0, 0, contentWidth, BrushTileGap * 3 + BrushTile * 2);
            // Never show a vertical bar: two rows always fit above the sideways scrollbar.
            brushStripScroll = GUI.BeginScrollView(view, brushStripScroll, content, false, false, GUI.skin.horizontalScrollbar, GUIStyle.none);
            try
            {
                for (int tile = 0; tile < count; tile++)
                {
                    int column = tile / 2, rowIndex = tile % 2;
                    Rect cell = new Rect(BrushTileGap + column * (BrushTile + BrushTileGap), BrushTileGap + rowIndex * (BrushTile + BrushTileGap), BrushTile, BrushTile);
                    int choice = TileChoice(tile);
                    bool builtIn = IsBuiltInShapeChoice(choice);
                    string path = choice >= FileChoiceStart ? brushFiles[choice - FileChoiceStart] : null;
                    string name = builtIn ? BuiltInShapes.Names[choice - 1] : path != null ? BrushFileLabel(path) : sessionMotifName;
                    if (GUI.Button(cell, new GUIContent("", name + (builtIn ? "  ·  Built-in shape" : path == null ? "  ·  Last created" : IsColorBrushFile(path) ? "  ·  Original colors" : "")),
                        choice == current ? theme.SubTabSelected : theme.WrappedButton))
                        pendingBrushChoice = choice;
                    if (over && cell.Contains(e.mousePosition)) hovered = choice;
                    // Only decode and draw tiles in view; the rest load as you scroll.
                    if (e.type != EventType.Repaint || cell.xMax < brushStripScroll.x || cell.x > brushStripScroll.x + view.width) continue;
                    Texture2D image = builtIn ? BuiltInShapeThumbnail(choice - 1, ref loadedOne) : path == null ? SessionMotifThumbnail() : BrushThumbnail(path, ref loadedOne);
                    Rect inner = new Rect(cell.x + 4, cell.y + 4, cell.width - 8, cell.height - 8);
                    if (image) GUI.DrawTexture(inner, image, ScaleMode.ScaleToFit);
                    else ScaledWindowControls.Label(inner, brushThumbnailFailures.Contains(path ?? "") ? "!" : "…", theme.MeshDetail);
                }
            }
            finally { GUI.EndScrollView(false); }
            return hovered;
        }

        private void DrawHoveredBrushPreview(Rect area, int hovered, UiTheme theme)
        {
            if (DragPainting && hovered < 0)
            {
                Rect box = new Rect(area.x + 15, area.y + 19, area.width - 30, area.height - 51);
                OutlineCanvasRect(box.min, box.max, Color.white);
                ScaledWindowControls.Label(new Rect(area.x + 4, box.yMax + 4, area.width - 8, 22), "Drag paint", theme.MeshDetail);
                return;
            }
            TextureBrushShape shape = brushShape;
            string caption = brushShape == null ? "Round" : brushShapeName;
            string path = hovered >= FileChoiceStart ? brushFiles[hovered - FileChoiceStart] : null;
            if (path != hoverBrushFile) { hoverBrushFile = path; hoverBrush = null; hoverBrushError = null; readHoverAt = Time.realtimeSinceStartup + .1f; }
            if (path != null && path != activeBrushFile)
            {
                if (hoverBrush == null && hoverBrushError == null && Time.realtimeSinceStartup >= readHoverAt)
                {
                    try { hoverBrush = ReadBrushShape(path, true); }
                    catch (Exception ex) { hoverBrushError = ex.Message; }
                }
                caption = BrushFileLabel(path);
                if (hoverBrush == null)
                {
                    ScaledWindowControls.Label(area, hoverBrushError ?? ("Previewing " + caption + "…"), theme.MeshDetail);
                    return;
                }
                shape = hoverBrush;
            }
            else if (IsBuiltInShapeChoice(hovered)) { shape = BuiltInShape(hovered - 1); caption = BuiltInShapes.Names[hovered - 1]; } // By Claude (0.50.22)
            else if (hovered == MotifChoice && sessionMotif != null) { shape = sessionMotif; caption = sessionMotifName; }
            DrawSettingsBrushPreview(area, shape, caption, theme);
        }

        // Thumbnails are decoded lazily, one new file per repaint, so opening a
        // large brushes folder never stalls a frame for long.
        private Texture2D BrushThumbnail(string path, ref bool loadedOne)
        {
            Texture2D image;
            if (brushThumbnails.TryGetValue(path, out image)) return image;
            if (loadedOne || brushThumbnailFailures.Contains(path)) return null;
            loadedOne = true;
            try { image = MakeStripThumbnail(ReadBrushShape(path, true)); brushThumbnails[path] = image; }
            catch (Exception) { brushThumbnailFailures.Add(path); }
            return image;
        }

        // By Claude (0.50.22): built-in shape thumbnails, made one per repaint like file thumbnails.
        private Texture2D BuiltInShapeThumbnail(int index, ref bool loadedOne)
        {
            if (builtInShapeThumbnails[index]) return builtInShapeThumbnails[index];
            if (loadedOne) return null;
            loadedOne = true;
            return builtInShapeThumbnails[index] = MakeStripThumbnail(BuiltInShape(index));
        }

        private Texture2D SessionMotifThumbnail()
        {
            if (sessionMotif == null) return null;
            if (sessionMotifThumbnailSource != sessionMotif || !sessionMotifThumbnail)
            {
                if (sessionMotifThumbnail) UnityEngine.Object.Destroy(sessionMotifThumbnail);
                sessionMotifThumbnail = MakeStripThumbnail(sessionMotif);
                sessionMotifThumbnailSource = sessionMotif;
            }
            return sessionMotifThumbnail;
        }

        private static Texture2D MakeStripThumbnail(TextureBrushShape shape)
        {
            const int size = 64;
            var pixels = new Color32[size * size];
            var filter = shape.PrepareFilter(Mathf.Max(shape.Width, shape.Height) / (float)size);
            for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
            {
                byte r = 255, g = 255, b = 255;
                float u = (x + .5f) / (size * .5f) - 1, v = (y + .5f) / (size * .5f) - 1;
                float coverage = shape.HasColors ? filter.SampleColor(u, v, out r, out g, out b) : filter.Sample(u, v);
                pixels[y * size + x] = new Color32(r, g, b, (byte)Mathf.RoundToInt(255 * coverage));
            }
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false, true);
            try
            {
                texture.hideFlags = HideFlags.HideAndDontSave; texture.wrapMode = TextureWrapMode.Clamp;
                texture.SetPixels32(pixels); texture.Apply(false, true);
                return texture;
            }
            catch { UnityEngine.Object.Destroy(texture); throw; }
        }

        private void DisposeBrushThumbnails()
        {
            foreach (var image in brushThumbnails.Values) if (image) UnityEngine.Object.Destroy(image);
            brushThumbnails.Clear(); brushThumbnailFailures.Clear();
            if (sessionMotifThumbnail) UnityEngine.Object.Destroy(sessionMotifThumbnail);
            sessionMotifThumbnail = null; sessionMotifThumbnailSource = null;
            for (int i = 0; i < builtInShapeThumbnails.Length; i++) { if (builtInShapeThumbnails[i]) UnityEngine.Object.Destroy(builtInShapeThumbnails[i]); builtInShapeThumbnails[i] = null; }
        }
    }
}
