using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.283): "Find an option" (user request). Typing lists matching options with where they are;
    // clicking one opens its section, scrolls to it and outlines it. It never changes the option itself.
    // The text field is in a small window of its own, so the list can lie over the controls below it.
    internal sealed partial class TexturePaintingPanel
    {
        private const int OptionFinderWindowId = 0x4346510;
        private const string OptionFinderField = "KKTP.FindOption";
        private const int FinderRows = 6;
        private const float FinderPad = 6f, FinderWidth = 340f, FinderSuggestFor = 180f;
        private bool finderOpen, finderFromTools, finderFocus;
        private string finderQuery = "", finderNote;
        private Rect finderBoxMain, finderBoxTools, finderBounds; // where the list opens, for each place it can open from
        private float finderClosedAt = -10f, finderFieldHeight = 24f;
        private int finderTotal;
        private OptionEntry finderWanted;
        private readonly List<OptionEntry> finderResults = new List<OptionEntry>();
        private readonly List<string> finderNeeds = new List<string>();
        private readonly List<float> finderHeights = new List<float>();
        private string finderHeading;
        private float finderHeadingHeight;
        private PaintBlock finderBlock;
        private float finderBlockAt = -1000f;
        private GUIStyle finderName, finderPath, finderNeed, finderHint, finderButton;
        private Texture2D finderIcon;
        private UiTheme finderStylesFor;

        internal Rect OptionFinderBounds { get { return finderBounds; } }
        internal bool OptionNeedsMainWindow; // the plugin restores its minimized window when this is set

        // The reason shown beside the pointer: its option is offered first while the search box is empty.
        private void RememberBlock(PaintBlock reason) { if (reason.Found) { finderBlock = reason; finderBlockAt = Time.realtimeSinceStartup; } }

        // ---- The search box in the main window, and the button in a floating window's title
        internal Rect DrawOptionSearchBox(UiTheme theme)
        {
            PrepareFinderStyles(theme);
            var content = new GUIContent("      Find an option", "Type what you're looking for, such as see-through, seam or tablet. Clicking a result shows you where the option is. It doesn't change it.");
            Rect box = GUILayoutUtility.GetRect(content, finderButton, GUILayout.Height(24f), GUILayout.MinWidth(130f), GUILayout.ExpandWidth(true));
            bool before = GUI.enabled;
            GUI.enabled = before && !HasPendingConfirmation;
            if (ScaledWindowControls.Button(box, content, finderButton)) OpenFinder(false);
            GUI.enabled = before;
            DrawFinderIcon(new Rect(box.x + 7f, box.y + 5f, 14f, 14f));
            return box;
        }
        internal void PlaceOptionSearchBox(Rect screen) { if (Event.current.type == EventType.Repaint) finderBoxMain = screen; }

        private void DrawFinderTitleButton(UiTheme theme, Rect window, float scale)
        {
            PrepareFinderStyles(theme);
            Rect button = new Rect(window.width - 148f, 2f, 24f, 18f);
            if (GUI.Button(button, new GUIContent("", "Find an option: type what you're looking for and see where it is."))) OpenFinder(true);
            DrawFinderIcon(new Rect(button.x + 6f, button.y + 3f, 12f, 12f));
            if (Event.current.type == EventType.Repaint) finderBoxTools = WindowScaleMath.LocalToScreenRect(window, button, scale);
        }

        private void DrawFinderIcon(Rect at)
        {
            if (Event.current.type != EventType.Repaint) return;
            if (!finderIcon) finderIcon = PaintFinderIcon();
            Color before = GUI.color; GUI.color = new Color(.66f, .78f, .94f, GUI.enabled ? 1f : .45f);
            GUI.DrawTexture(at, finderIcon, ScaleMode.ScaleToFit);
            GUI.color = before;
        }

        private void OpenFinder(bool fromTools)
        {
            // The click that closed it was on the same button: leave it closed.
            if (finderOpen || Time.realtimeSinceStartup - finderClosedAt < .35f) return;
            finderFromTools = fromTools; finderQuery = ""; finderNote = null;
            finderOpen = finderFocus = true;
        }

        private void CloseFinder()
        {
            if (!finderOpen) return;
            finderOpen = finderFocus = false; finderBounds = new Rect(); finderClosedAt = Time.realtimeSinceStartup;
            finderNote = null;
            // Shortcuts and painting wait while a text field is in use.
            GUIUtility.keyboardControl = 0;
        }

        // Called before the windows are drawn. The click itself still reaches what is under it.
        internal void HandleOptionFinderClick()
        {
            if (finderOpen && Event.current.type == EventType.MouseDown && !finderBounds.Contains(Event.current.mousePosition)) CloseFinder();
        }

        // Once per frame, at Layout and before any window, so every event of the frame agrees on what is open.
        internal void UpdateOptionFinder(UiTheme theme, bool mainVisible)
        {
            ApplyFoundOption();
            OptionEntry missing = OptionHighlight.Tick();
            if (missing != null && !HasPendingConfirmation)
            {
                finderFromTools = !mainVisible; finderOpen = finderFocus = true; finderQuery = missing.Name;
                finderNote = "“" + missing.Name + "” isn't shown right now. " + (missing.Missing ?? (toolbarDetached && missing.Place == OptionPlace.Tools ?
                    "The toolbar shows fewer options: click Dock back there to see them all." : "It depends on the tool, the stroke type and the texture you chose."));
            }
            if (finderOpen && (theme == null || HasPendingConfirmation || (finderFromTools ? !floatingVisible || floatingMinimized : !mainVisible))) CloseFinder();
            if (!finderOpen) { finderBounds = new Rect(); return; }
            PrepareFinderStyles(theme);
            FindOptions();
            MeasureFinder();
        }

        private void FindOptions()
        {
            finderHeading = null;
            if (finderQuery.Trim().Length > 0)
            {
                finderTotal = OptionIndex.Search(finderQuery, finderResults, FinderRows);
                if (finderTotal == 0) finderHeading = "Nothing found. Try a simpler word.";
            }
            else
            {
                finderResults.Clear();
                if (Time.realtimeSinceStartup - finderBlockAt < FinderSuggestFor) Suggest(OptionIndex.InBlock(finderBlock.Title, finderBlock.Fix));
                Suggest(OptionIndex.InStatus(message));
                finderTotal = finderResults.Count;
                finderHeading = finderTotal > 0 ? "From the last message:" : "Type what you're looking for, such as see-through, seam or tablet.";
            }
            finderNeeds.Clear();
            foreach (OptionEntry entry in finderResults) finderNeeds.Add(OptionIndex.NeedText(OptionBlockedBy(entry)));
        }
        private void Suggest(OptionEntry entry) { if (entry != null && !finderResults.Contains(entry)) finderResults.Add(entry); }

        private static string FinderPathText(OptionEntry entry) { return "in " + entry.Section; }

        private void MeasureFinder()
        {
            finderFieldHeight = Mathf.Ceil(Mathf.Max(24f, finderHint.CalcHeight(new GUIContent("Hg"), 100f) + 6f));
            Rect finderBox = finderFromTools ? finderBoxTools : finderBoxMain;
            float width = Mathf.Min(finderFromTools ? FinderWidth : Mathf.Max(FinderWidth, finderBox.width + 2f * FinderPad), Screen.width);
            float inner = width - 2f * FinderPad - 16f, height = FinderPad + finderFieldHeight + 5f;
            if (finderNote != null) height += finderNeed.CalcHeight(new GUIContent(finderNote), inner) + 6f;
            finderHeadingHeight = finderHeading == null ? 0f : finderHint.CalcHeight(new GUIContent(finderHeading), inner) + 4f;
            height += finderHeadingHeight;
            finderHeights.Clear();
            for (int i = 0; i < finderResults.Count; i++)
            {
                float row = finderName.CalcHeight(new GUIContent(finderResults[i].Name), inner) + finderPath.CalcHeight(new GUIContent(FinderPathText(finderResults[i])), inner) + 8f;
                if (finderNeeds[i] != null) row += finderNeed.CalcHeight(new GUIContent(finderNeeds[i]), inner);
                finderHeights.Add(row); height += row + 2f;
            }
            if (finderTotal > finderResults.Count) height += 20f;
            height += FinderPad - 2f;
            float x = finderFromTools ? finderBox.xMax - width : finderBox.x - FinderPad, y = finderFromTools ? finderBox.yMax + 3f : finderBox.y - FinderPad;
            finderBounds = new Rect(Mathf.Clamp(x, 0f, Mathf.Max(0f, Screen.width - width)), Mathf.Clamp(y, 0f, Mathf.Max(0f, Screen.height - height)), width, height);
        }

        internal void DrawOptionFinder(UiTheme theme)
        {
            if (!finderOpen || finderBounds.width <= 0f) return;
            GUI.Window(OptionFinderWindowId, finderBounds, delegate(int id) { DrawFinderContents(theme); }, GUIContent.none, theme.CustomSlotWindow);
            GUI.BringWindowToFront(OptionFinderWindowId);
            if (finderFocus && Event.current.type == EventType.Repaint) GUI.FocusWindow(OptionFinderWindowId);
        }

        private void DrawFinderContents(UiTheme theme)
        {
            if (!finderOpen) return;
            Event e = Event.current;
            if (e.type == EventType.KeyDown)
            {
                if ((e.keyCode == KeyCode.Return || e.keyCode == KeyCode.KeypadEnter) && finderResults.Count > 0) { e.Use(); PickOption(finderResults[0]); return; }
                if (e.keyCode == KeyCode.Backspace && finderQuery.Length == 0) { e.Use(); CloseFinder(); return; }
            }
            float width = finderBounds.width, inner = width - 2f * FinderPad, y = FinderPad;
            bool repaint = e.type == EventType.Repaint;
            Rect field = new Rect(FinderPad, y, inner - 28f, finderFieldHeight);
            GUI.SetNextControlName(OptionFinderField);
            string typed = GUI.TextField(field, finderQuery, 60);
            if (typed != finderQuery) { finderQuery = typed; finderNote = null; }
            if (repaint && finderQuery.Length == 0) GUI.Label(new Rect(field.x + 8f, field.y + 3f, field.width - 10f, field.height - 4f), "Find an option", finderHint);
            if (GUI.Button(new Rect(width - FinderPad - 22f, y + (finderFieldHeight - 20f) * .5f, 22f, 20f), new GUIContent("x", "Close the search."), theme.CustomSlotClose)) { CloseFinder(); return; }
            if (finderFocus && repaint)
            {
                GUI.FocusControl(OptionFinderField);
                if (GUI.GetNameOfFocusedControl() == OptionFinderField) finderFocus = false;
            }
            y += finderFieldHeight + 5f;
            float text = inner - 16f;
            if (finderNote != null)
            {
                float h = finderNeed.CalcHeight(new GUIContent(finderNote), text);
                GUI.Label(new Rect(FinderPad + 8f, y, text, h), finderNote, finderNeed);
                y += h + 6f;
            }
            if (finderHeading != null) { GUI.Label(new Rect(FinderPad + 8f, y, text, finderHeadingHeight), finderHeading, finderHint); y += finderHeadingHeight; }
            for (int i = 0; i < finderResults.Count && i < finderHeights.Count; i++)
            {
                OptionEntry entry = finderResults[i];
                Rect row = new Rect(FinderPad, y, inner, finderHeights[i]);
                if (GUI.Button(row, GUIContent.none, theme.CustomSlotRow)) { PickOption(entry); return; }
                if (repaint)
                {
                    float line = y + 4f, h = finderName.CalcHeight(new GUIContent(entry.Name), text);
                    GUI.Label(new Rect(row.x + 8f, line, text, h), entry.Name, finderName); line += h;
                    string path = FinderPathText(entry); h = finderPath.CalcHeight(new GUIContent(path), text);
                    GUI.Label(new Rect(row.x + 8f, line, text, h), path, finderPath); line += h;
                    if (finderNeeds[i] != null) GUI.Label(new Rect(row.x + 8f, line, text, finderNeed.CalcHeight(new GUIContent(finderNeeds[i]), text)), finderNeeds[i], finderNeed);
                }
                y += finderHeights[i] + 2f;
            }
            if (finderTotal > finderResults.Count)
                GUI.Label(new Rect(FinderPad + 8f, y, text, 18f), "+ " + (finderTotal - finderResults.Count) + " more. Add a word to narrow it down.", finderHint);
        }

        // ---- Going to the option
        private void PickOption(OptionEntry entry)
        {
            // An option that isn't shown yet leads to the one that has to be changed first.
            for (int step = 0; step < 4; step++)
            {
                OptionNeed need = OptionBlockedBy(entry);
                if (need == OptionNeed.None) { CloseFinder(); finderWanted = entry; return; }
                OptionEntry first = OptionIndex.Named(OptionIndex.NeedLeadsTo(need) ?? "");
                if (first == null || first == entry) { finderNote = OptionIndex.NeedText(need) + "."; return; }
                entry = first;
            }
        }

        private OptionNeed OptionBlockedBy(OptionEntry entry)
        {
            OptionPlace place = entry.Place;
            if (place == OptionPlace.Projects || (place == OptionPlace.Window && entry.Need != OptionNeed.Project)) return OptionNeed.None;
            if (!ProjectOpen) return OptionNeed.Project;
            if (place == OptionPlace.Window || place == OptionPlace.Project) return OptionNeed.None;
            if (!PaintRoot) return OptionNeed.Character;
            bool painting = place == OptionPlace.Tools || place == OptionPlace.Editing;
            if (UvEditing && (painting || place == OptionPlace.Layers || place == OptionPlace.Save)) return OptionNeed.UvClosed;
            if (painting && (document == null || (!PaintAcrossCheckedMeshes && (Empty2DViewMessage != null || (MultiMeshPainting && !HasCheckedPaintFocus))))) return OptionNeed.Texture;
            if (place == OptionPlace.Layers && (document == null || Empty2DViewMessage != null)) return OptionNeed.Texture;
            switch (entry.Need)
            {
                case OptionNeed.Several: return PaintAcrossCheckedMeshes ? OptionNeed.None : MultiMeshPainting ? OptionNeed.SeveralChecked : OptionNeed.Several;
                case OptionNeed.Mirror: return showMirror ? OptionNeed.None : OptionNeed.Mirror;
                case OptionNeed.Pen: return PenPressure.Enabled ? OptionNeed.None : OptionNeed.Pen;
                case OptionNeed.NotNormalMap: return IsNormalTarget ? OptionNeed.NotNormalMap : OptionNeed.None;
                case OptionNeed.RoundBrush: return brushShape == null ? OptionNeed.None : OptionNeed.RoundBrush;
                case OptionNeed.LayerMask: return document != null && document.MaskOf(document.OwnerIndex(document.ActiveLayer)) == null ? OptionNeed.LayerMask : OptionNeed.None;
                case OptionNeed.MainTexture: return mode == 0 ? OptionNeed.None : OptionNeed.MainTexture;
                case OptionNeed.Docked: return toolbarDetached ? OptionNeed.Docked : OptionNeed.None;
                default: return OptionNeed.None;
            }
        }

        private void ApplyFoundOption()
        {
            if (finderWanted == null) return;
            if (HasPendingConfirmation) { finderWanted = null; return; }
            if (Busy || gesture || canvasStroke) return; // after the stroke being painted
            OptionEntry entry = finderWanted; finderWanted = null;
            OptionPlace place = entry.Place;
            if (place == OptionPlace.Projects && InProjectWork)
            { ResetLibraryMenus(); RestoreEditingVisibility(); StopEditing(); workTab = false; savedProjects = null; } // as the Projects tab does
            else if (place != OptionPlace.Projects && (place != OptionPlace.Window || entry.Need == OptionNeed.Project) && !InProjectWork && ProjectOpen) workTab = true;
            bool main = true;
            switch (place)
            {
                case OptionPlace.Targets: wardrobeExpanded = true; break;
                case OptionPlace.View: targetSection = true; if (entry.Name != "2D view") showInspect = true; break;
                case OptionPlace.Layers:
                    if (layersFloating) { main = false; if (layersFloatMinimized) layersFloatRequest = FloatingWindowRequest.Restore; }
                    else layersSection = true;
                    break;
                case OptionPlace.Tools:
                    if (toolsFloating) { main = false; if (floatingMinimized) floatingRequest = FloatingWindowRequest.Restore; }
                    else if (toolbarDetached) { main = false; if (toolbarMinimized) toolbarRequest = 3; }
                    else toolsSection = true;
                    if (!OptionIndex.ShownWith(entry, tool)) tool = OptionIndex.ToolOf(entry.Tools[0]);
                    break;
                case OptionPlace.Save: saveSection = true; break;
            }
            switch (entry.Fold)
            {
                case OptionFold.Falloff: if (!showFalloff) { showFalloff = true; falloffPoint = -1; } break;
                case OptionFold.Engine: showGpuOptions = true; break;
                case OptionFold.Pattern: showPatternFill = true; break;
                case OptionFold.MirrorPlane: mirrorSection = true; break;
                case OptionFold.PenSettings: penSettingsOpen = true; break;
                case OptionFold.SelectionDisplay: selectionLookOpen = true; break;
                case OptionFold.Bake: if (!bakeOpen && document != null) OpenLayerPanel(2); break;
                case OptionFold.Reference: ReferenceOverlay.ShowControls(); break;
                case OptionFold.Memory: garmentMemoryExpanded = true; break;
                case OptionFold.Storage: projectFoldersExpanded = true; break;
                case OptionFold.Paths: PathListPreferences.Open = true; break; // By Claude (0.50.289)
            }
            if (main) OptionNeedsMainWindow = true;
            OptionHighlight.Start(entry);
        }

        // ---- Looks
        private void PrepareFinderStyles(UiTheme theme)
        {
            if (finderStylesFor == theme && finderName != null) return;
            finderStylesFor = theme;
            GUIStyle label = theme.Skin.label;
            int size = label.fontSize > 0 ? label.fontSize : 13;
            finderName = new GUIStyle(label) { fontStyle = FontStyle.Bold, wordWrap = true, fontSize = size, alignment = TextAnchor.UpperLeft, padding = new RectOffset(), margin = new RectOffset() };
            finderName.normal.textColor = new Color(.93f, .95f, .98f);
            finderPath = new GUIStyle(finderName) { fontStyle = FontStyle.Normal, fontSize = Mathf.Max(10, size - 1) };
            finderPath.normal.textColor = new Color(.62f, .74f, .90f);
            finderNeed = new GUIStyle(finderPath); finderNeed.normal.textColor = new Color(.95f, .74f, .36f);
            finderHint = new GUIStyle(finderPath); finderHint.normal.textColor = new Color(.64f, .70f, .78f);
            finderButton = new GUIStyle(theme.Skin.button) { alignment = TextAnchor.MiddleLeft, fontStyle = FontStyle.Normal, wordWrap = false, clipping = TextClipping.Clip, fontSize = size };
            finderButton.normal.textColor = new Color(.64f, .70f, .78f);
        }

        // A white magnifier, 32 × 32, tinted where it is drawn.
        private static Texture2D PaintFinderIcon()
        {
            const int size = 32;
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float px = x + .5f, py = size - y - .5f;
                    float ring = Mathf.Abs(Mathf.Sqrt((px - 13f) * (px - 13f) + (py - 13f) * (py - 13f)) - 9f) - 1.9f;
                    float along = Mathf.Clamp((px + py - 40f) * .5f, 0f, 8.5f), hx = px - 20f - along, hy = py - 20f - along;
                    float handle = Mathf.Sqrt(hx * hx + hy * hy) - 2.3f;
                    pixels[y * size + x] = new Color32(255, 255, 255, (byte)(255f * Mathf.Clamp01(.5f - Mathf.Min(ring, handle))));
                }
            var icon = new Texture2D(size, size, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            icon.SetPixels32(pixels); icon.Apply(false, true);
            return icon;
        }

        private void DisposeOptionFinder()
        {
            OptionHighlight.Stop(); finderOpen = false; finderBounds = new Rect(); finderWanted = null;
            if (finderIcon) UnityEngine.Object.Destroy(finderIcon);
            finderIcon = null;
        }
    }
}
