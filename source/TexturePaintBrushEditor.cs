using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private BrushWarpEditor brushEditor;
        private Rect brushEditorWindow = new Rect(80, 60, 740, 720);
        private string editorName = "Edited brush", editorText = "", editorFont = "Arial";
        private bool editorBold, editorItalic;
        private float editorSpacing, editorLineSpacing = 1.2f, editorSize = 60, editorStrength = .3f, editorSoftness = .5f;
        private bool editorFontsOpen; private string editorFontSearch = ""; private Vector2 editorFontScroll; private int editorAlignment;
        private int nextEditorTab=-1;
        private int editorMode, editorTab, editorMouse; private Vector2 editorLast;
        private float editorCurve; private bool editorRenderText;
        // By Claude (0.50.24): the text preview follows the Text tab by itself. The settings it was last drawn
        // with, typed text waiting for a short pause, and when text was last drawn (one Undo step per burst).
        private string editorTextKey, editorTextTyped; private float editorTextDueAt = -1f, editorTextDrawnAt = -10f;
        private string[] editorFonts; private int editorFontIndex; private Vector2 editorScroll;
        internal Rect BrushEditorBounds
        {
            get
            {
                return brushEditorWindow;
            }
        }
        internal bool BrushEditorOpen
        {
            get
            {
                return brushEditor != null;
            }
        }
        private void OpenBrushEditor()
        {
            if (Busy || gesture)
                return;
            CloseBrushEditor();
            brushEditor = new BrushWarpEditor(brushShape);
            editorName = brushShapeName + " edited";
            if (editorTab==2) LeaveDrawSettings();
            editorTab = 0;
            nextEditorTab=-1;
            editorDrawVisited = false;
            editorSelection = new Rect();
            editorHasCurve = false;
            nextArtworkTool = null;
            draftChanged = false;
            editorDraggingShape = false;
            editorMouse = 0;
            editorRenderText = false;
            editorCurve = 0;
            editorFonts = GdiTextBrush.Fonts();
            editorFontIndex = Math.Max(0, Array.IndexOf(editorFonts, editorFont));
            // By Claude (0.50.24): nothing is drawn until a text setting changes, so opening the editor keeps the artwork.
            editorTextKey = EditorTextKey(); editorTextTyped = editorText; editorTextDueAt = -1f; editorTextDrawnAt = -10f;
        }

        // By Claude (0.50.24): everything the text preview is drawn from.
        private string EditorTextKey()
        {
            string font = editorFonts != null && editorFonts.Length > 0 ? editorFonts[Mathf.Clamp(editorFontIndex, 0, editorFonts.Length - 1)] : editorFont;
            return string.Join("\u0001", new[] { editorText ?? "", font ?? "", editorBold ? "b" : "", editorItalic ? "i" : "", editorAlignment.ToString(),
                editorSpacing.ToString("R", System.Globalization.CultureInfo.InvariantCulture), editorLineSpacing.ToString("R", System.Globalization.CultureInfo.InvariantCulture),
                editorCurve.ToString("R", System.Globalization.CultureInfo.InvariantCulture) });
        }

        // By Claude (0.50.24): after the Text tab's controls. Typing waits for a short pause (so a word is
        // drawn once, not per letter); font, bold, italic, alignment, spacing and curve update at once.
        private void FollowEditorText()
        {
            string key = EditorTextKey();
            float now = Time.realtimeSinceStartup;
            if (key != editorTextKey)
            {
                editorTextKey = key;
                bool typed = editorText != editorTextTyped;
                editorTextTyped = editorText;
                if (typed) editorTextDueAt = now + .15f; else { editorTextDueAt = -1f; editorRenderText = true; }
            }
            if (editorTextDueAt >= 0 && now >= editorTextDueAt) { editorTextDueAt = -1f; editorRenderText = true; }
        }
        private void CloseBrushEditor()
        {
            if (brushEditor != null)
                brushEditor.Dispose();
            brushEditor = null;
            ClearFontSamples();
            editorPicker.Close();
            if (editorMouse != 0 && GUIUtility.hotControl == editorMouse)
                GUIUtility.hotControl = 0;
            editorMouse = 0;
        }
        private readonly ColorWheelPicker.HostClip brushEditorPickerHost = new ColorWheelPicker.HostClip();

        internal void DrawBrushEditor(UiTheme theme, bool explanations)
        {
            if (brushEditor == null)
                return;
            brushEditorWindow.width = Mathf.Min(editorTab == 2 ? 880 : 740, Screen.width - 20);
            brushEditorWindow.height = Mathf.Min(760, Screen.height - 20);
            brushEditorWindow.x = Mathf.Clamp(brushEditorWindow.x, 10, Mathf.Max(10, Screen.width - brushEditorWindow.width - 10));
            brushEditorWindow.y = Mathf.Clamp(brushEditorWindow.y, 10, Mathf.Max(10, Screen.height - brushEditorWindow.height - 10));
            brushEditorWindow = GUI.ModalWindow(0x43464245, brushEditorWindow, delegate (int id)
            {
                UiExplanations.BeginFrame(explanations, false, 5, new Rect(0, 0, brushEditorWindow.width, brushEditorWindow.height), 1);
                using (new ColorWheelPicker.HostScope(brushEditorPickerHost)) DrawBrushEditorWindow(theme);
            }, "Edit brush", theme.SolidWindow);
        }
        private static string EditorNavigationHint(int tab)
        {
            const string navigation = "Left Alt + wheel: zoom · Middle-drag: pan";
            if (tab == 2) return "Left shift + scroll wheel: brush size · " + navigation;
            if (tab == 0) return "Left shift + scroll wheel: warp size · " + navigation;
            return navigation;
        }

        private void DrawBrushEditorWindow(UiTheme theme)
        {
            // By Claude (0.43.73): Ctrl+Z / Ctrl+Y undo and redo brush edits (drawing, warp, clear,
            // image or text replacement), unless a text box is being typed in.
            Event key = Event.current;
            if (GUIUtility.keyboardControl == 0 && editorMouse == 0)
            {
                if (PaintUndoShortcut.Take(key)) ArtworkUndo(false);
                else if (key.type == EventType.KeyDown && key.control && !key.shift && !key.alt && !key.command && key.keyCode == KeyCode.Y)
                { ArtworkUndo(true); key.Use(); }
            }
            // By Claude (0.43.75): Shift + mouse wheel changes the draw / erase / warp size.
            if (key.type == EventType.ScrollWheel && key.shift && !key.control && !key.alt)
            {
                float step = Mathf.Max(1f, editorSize * .1f), wheel = key.delta.y != 0 ? key.delta.y : key.delta.x;
                editorSize = Mathf.Clamp(editorSize - Mathf.Sign(wheel) * step, 1f, brushEditor.MaximumDiameter);
                key.Use();
            }
            editorScroll = GUILayout.BeginScrollView(editorScroll);
            int previousTab=editorTab;
            if (Event.current.type==EventType.Layout && nextEditorTab>=0)
            {
                if (editorTab==2) LeaveDrawSettings();
                editorTab=nextEditorTab; nextEditorTab=-1;
                if (editorTab==2) EnterDrawSettings();
            }
            if (editorTab==2) GUILayout.BeginHorizontal();
            GUILayout.Label(new GUIContent("Brush name", "Name for the new brush file. Saving always creates a separate copy."),GUILayout.ExpandWidth(false));
            editorName = GUILayout.TextField(editorName);
            if (editorTab==2) GUILayout.EndHorizontal();
            int requestedTab = GUILayout.Toolbar(editorTab, new[] { new GUIContent("Warp", "Deform a copy of the current brush."), new GUIContent("Text", "Create or change multiline text. Existing warp is kept."), new GUIContent("Draw", "Draw a new brush or load an image. Drawing and Warp share the same artwork.") });
            if (requestedTab!=editorTab) nextEditorTab=requestedTab;
            if (previousTab != editorTab)
            {
                EndArtworkEdit();
                editorPicker.Close();
                // By Claude (0.50.24): text still waiting for its pause is drawn when leaving the Text tab.
                if (editorTextDueAt >= 0) { editorTextDueAt = -1f; editorRenderText = true; }
            }
            if (editorTab == 2 && !editorDrawVisited)
            {
                editorDrawVisited = true;
                if (!brushEditor.HasHistory)
                {
                    brushEditor.Checkpoint();
                    brushEditor.ClearArtwork();
                }
            }
            if (editorTab == 1)
            {
                GUILayout.Label(new GUIContent("Text", "Enter one or more lines and choose a font. The preview below updates as you type and whenever you change a text setting. Your warp is retained."));
                editorText = UnityEngine.GUILayout.TextArea(editorText, GUILayout.Height(65));
                UiExplanations.HintLastControl();
                if (GUILayout.Button(new GUIContent(editorFontsOpen ? "" : editorFonts[editorFontIndex] + "  ▼", "Choose an installed font. Hover a name to preview Sample text above the search box; click to select it."), GUILayout.Height(26)))
                    editorFontsOpen = !editorFontsOpen;
                Rect fontBar = GUILayoutUtility.GetLastRect();
                if (editorFontsOpen)
                {
                    int hoveredFont = -1;
                    GUILayout.Label(new GUIContent("Find font", "Type part of a font name to narrow the list."));
                    editorFontSearch = GUILayout.TextField(editorFontSearch);
                    editorFontScroll = GUILayout.BeginScrollView(editorFontScroll, GUILayout.Height(110));
                    for (int i = 0; i < editorFonts.Length; i++)
                        if (editorFonts[i].IndexOf(editorFontSearch, StringComparison.CurrentCultureIgnoreCase) >= 0)
                        {
                            if (GUILayout.Button(new GUIContent(editorFonts[i], "Hover to preview this font above Find font. Click to select it; the text preview updates by itself.")))
                            {
                                editorFontIndex = i;
                                editorFontsOpen = false;
                            }
                            if (Event.current.type == EventType.Repaint && GUILayoutUtility.GetLastRect().Contains(Event.current.mousePosition))
                                hoveredFont = i;
                        }
                    GUILayout.EndScrollView();
                    if (!GUILayoutUtility.GetLastRect().Contains(Event.current.mousePosition))
                        hoveredFont = -1;
                    DrawFontSample(fontBar, hoveredFont >= 0 && editorFontsOpen ? editorFonts[hoveredFont] : null);
                }
                editorAlignment = GUILayout.Toolbar(editorAlignment, new[] { new GUIContent("Left", "Align text lines to the left."), new GUIContent("Center", "Center each line of text."), new GUIContent("Right", "Align text lines to the right.") });
                editorFont = editorFonts[editorFontIndex];
                GUILayout.BeginHorizontal();
                editorBold = GUILayout.Toggle(editorBold, new GUIContent("Bold", "Use bold lettering."));
                editorItalic = GUILayout.Toggle(editorItalic, new GUIContent("Italic", "Use italic lettering."));
                GUILayout.EndHorizontal();
                editorSpacing = PaintSlider("Letter spacing", editorSpacing, -5, 30, " px", "Space between letters before fitting the text into the brush.", theme);
                editorLineSpacing = PaintSlider("Line spacing", editorLineSpacing, .5f, 3, " ×", "Space between lines of text.", theme);
                float curve = PaintSlider("Text curve", editorCurve, -360, 360, "°", "Bend the text upward or downward. Zero is straight; either end makes a full circle. Multiple lines form separate nested arcs. Updates the preview as you adjust it.", theme, false);
                if (curve != editorCurve)
                    editorCurve = curve;
                if (GUILayout.Button(new GUIContent("Reset curve", "Make the text straight again. Keeps your words, font and spacing.")))
                    editorCurve = 0;
                GUILayout.Label(new GUIContent("The preview updates by itself as you type or change a setting.",
                    "Your words, font, bold, italic, alignment, spacing and curve are applied to the brush right away (typing waits for a short pause). Earlier Warp edits are kept. " + PaintUndoShortcut.Label + ", outside the text box, goes back one burst of typing at a time."), theme.MeshDetail);
                FollowEditorText(); // By Claude (0.50.24): replaces the Update text preview button
            }
            else if (editorTab == 2)
                DrawBrushDrawingOptions(theme);
            else
            {
                editorMode = GUILayout.Toolbar(editorMode, new[] { new GUIContent("Push", "Drag artwork with the pointer."), new GUIContent("Grow", "Expand artwork under the brush. Outward arrows beside the pointer identify Grow; the circle shows the affected area."), new GUIContent("Shrink", "Contract artwork under the brush. Inward arrows beside the pointer identify Shrink; the circle shows the affected area."), new GUIContent("Swirl ↻", "Twist clockwise."), new GUIContent("Swirl ↺", "Twist counterclockwise."), new GUIContent("Restore", "Remove distortion locally, revealing the unwarped artwork."), new GUIContent("Smooth", "Soften differences in the distortion.") });
                editorSize = PaintSlider("Warp size", editorSize, 4, brushEditor.MaximumDiameter, " px", "Width of the circle in artwork pixels. The maximum follows the canvas size and can cover the whole brush.", theme, false);
                editorStrength = PaintSlider("Warp strength", editorStrength * 100, 1, 100, "%", "How strongly each movement deforms the artwork.", theme, false) / 100;
                editorSoftness = PaintSlider("Warp softness", editorSoftness * 100, 0, 100, "%", "Fade the deformation toward the brush edge.", theme, false) / 100;
                GUILayout.Label(new GUIContent("Hold and move mouse", "Hold the left mouse button and move over the artwork to deform it. Holding still adds no deformation. One drag is one Undo step."), theme.MeshDetail);
                GUILayout.BeginHorizontal();
                if (GUILayout.Button(new GUIContent("Undo warp", "Undo the last drawing, warp or canvas change.")))
                    brushEditor.Undo(false);
                if (GUILayout.Button(new GUIContent("Redo warp", "Restore the last undone brush edit.")))
                    brushEditor.Undo(true);
                if (GUILayout.Button(new GUIContent("Reset warp", "Remove warps made since the last drawing stroke or image replacement. Drawing keeps earlier warps in the artwork; use Undo to go back further.")))
                {
                    brushEditor.Checkpoint();
                    brushEditor.Reset();
                }
                GUILayout.EndHorizontal();
            }
            if (editorRenderText && Event.current.type == EventType.Repaint)
            {
                editorRenderText = false;
                editorDrawVisited = true;
                // By Claude (0.50.24): the first text drawn after a pause can be undone as one step.
                if (Time.realtimeSinceStartup - editorTextDrawnAt > 1.5f) brushEditor.Checkpoint();
                editorTextDrawnAt = Time.realtimeSinceStartup;
                Attempt(delegate
                {
                    brushEditor.SetText(editorText, editorFont, editorBold, editorItalic, editorSpacing, editorLineSpacing, editorAlignment, editorCurve);
                });
            }
            if (editorTab == 2) GUILayout.BeginHorizontal();
            float viewHeight=editorTab==2 ? Mathf.Clamp(brushEditorWindow.height-301,210,480) : 280;
            Rect view = GUILayoutUtility.GetRect(80,viewHeight,GUILayout.ExpandWidth(true));
            // Allocate on every event before repaint-only drawing groups.
            int control = GUIUtility.GetControlID(0x43465750, FocusType.Passive);
            GUI.Box(view, GUIContent.none);
            brushEditor.Navigate(view, Event.current);
            if (editorTab==2) PreviewArtworkDraft();
            brushEditor.Draw(view);
            var e = Event.current;
            if (editorTab == 2) HandleArtwork(view,control);
            else if (editorTab == 0 && !editorPicker.IsOpen && e.type == EventType.MouseDown && e.button == 0 && !Input.GetKey(KeyCode.LeftAlt) && view.Contains(e.mousePosition))
            {
                editorMouse = control;
                GUIUtility.hotControl = control;
                brushEditor.Checkpoint();
                editorLast = brushEditor.Point(view, e.mousePosition);
                e.Use();
            }
            if (editorTab == 0 && editorMouse == control && GUIUtility.hotControl == control)
            {
                if (e.type == EventType.MouseDrag && e.button == 0 && editorTab != 1 && !Input.GetKey(KeyCode.LeftAlt))
                {
                    var p = brushEditor.Point(view, e.mousePosition);
                    brushEditor.Warp(p, editorLast, editorSize, editorStrength, editorSoftness, editorMode);
                    editorLast = p;
                    e.Use();
                }
                if (e.rawType == EventType.MouseUp)
                {
                    editorMouse = 0;
                    GUIUtility.hotControl = 0;
                    e.Use();
                }
            }
            if (editorTab==2)
            {
                DrawArtworkPreview(theme);
                GUILayout.EndHorizontal();
            }
            if (!editorPicker.IsOpen && (editorTab!=2 || Freehand))
                DrawWarpCursor(view);
            string navigation = EditorNavigationHint(editorTab);
            string gesture = editorTab == 2 ? ArtworkHint() :
                editorTab == 0 ? "Drag inside the circle to warp the artwork." : "Use Text curve to bend the lettering.";
            string help = gesture + " " + navigation + ". Scroll without modifiers to move through the options.";
            if (editorTab != 1) help += " The canvas adds transparent padding as artwork approaches the edge.";
            GUI.Label(view, new GUIContent("", help), GUIStyle.none);
            GUILayout.Label(new GUIContent(editorTab==2 ? gesture+"  ·  "+navigation : navigation, help), theme.MeshDetail);
            if (brushEditor.Limit)
                GUILayout.Label("Canvas limit reached (2048 pixels). You can keep editing inside the canvas; artwork beyond its edge is clipped.", theme.MeshDetail);
            GUILayout.EndScrollView();
            ColorWheelPicker.SetHostClip(GUILayoutUtility.GetLastRect());
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent("Save new brush and equip", "Save a new PNG without replacing any existing brush, equip it, and close."), theme.PendingWrappedButton))
                Attempt(delegate
                {
                    FinishBrushEditor(true);
                });
            if (GUILayout.Button(new GUIContent("Equip without saving", "Use this edited brush for this session and close. Existing files are kept.")))
                Attempt(delegate
                {
                    FinishBrushEditor(false);
                });
            if (GUILayout.Button(new GUIContent("Cancel", "Discard this editor's changes and keep the previously equipped brush."), theme.DangerWrappedButton))
                CloseBrushEditor();
            GUILayout.EndHorizontal();
            UiExplanations.DrawPopup(new Rect(0, 0, brushEditorWindow.width, brushEditorWindow.height), theme, 1);
            GUI.DragWindow(new Rect(0, 0, brushEditorWindow.width, 22));
        }
        private void FinishBrushEditor(bool save)
        {
            byte[] rgba = brushEditor.Render();
            int size = brushEditor.Size;
            bool colors = brushEditor.Colors;
            string name = MotifName(editorName);
            if (save)
                WriteMotifBrush(size, rgba, colors, name);
            var shape = new TextureBrushShape(size, size, rgba, colors);
            InstallBrushShape(shape, name);
            sessionMotif = shape;
            sessionMotifName = name;
            sessionMotifSaved = save;
            brushAspect = 1;
            tool = 0;
            RefreshBrushFiles();
            CloseBrushEditor();
        }
    }
}
