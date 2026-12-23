using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.30, replaces the 0.43.27 toolbar): the detachable Paint
    // toolbar. It sits at the bottom of the screen and has two rows.
    //   Row 1: tools, color and recent colors, size/opacity/flow/softness,
    //          brush picture and stroke switches, active layer, Undo/Redo and
    //          the editing switch.
    //   Row 2: the options for the chosen tool and texture. These are the main
    //          window's own option pieces, drawn through UiFlow, so they are
    //          always the same options and simply flow left to right.
    // Every control is placed at a computed position (no automatic layout), so
    // the toolbar cannot grow by itself. Its height is capped at a third of the
    // screen; past that, row 2 scrolls. Narrow screens first get a compact
    // row 1, then whole groups move to the next line in the same order.
    // While the toolbar is shown, these tools are not drawn in the main window.
    internal sealed partial class TexturePaintingPanel
    {
        private const int PaintToolbarWindowId = 0x4346505, PaintToolbarTipWindowId = 0x4346506, PaintToolbarPopupWindowId = 0x4346507;
        private const float ToolbarTitle = 24f, ToolbarPad = 10f, ToolbarGroupGap = 15f, ToolbarLineGap = 4f;

        private enum ToolbarGroup { Tools, Color, Sliders, Brush, Layer, History, Editing }
        private enum ToolbarPart
        {
            Channels, AlphaUnlock, PaintColor, SelectionOptions, PenPressure, BrushSettings, Wrap, ToolNote,
            MultiCoverage, MultiContact, MultiStatus, ColorRestriction, Faces, Fill, UvChannel, Mirror, Gpu, Lining
        }

        internal Rect toolbarBounds, toolbarPopupBounds;
        private bool toolbarDetached, toolbarLoaded, toolbarMinimized, toolbarVisible, toolbarCompact, toolbarInteraction;
        private bool toolbarFalloff; // By Claude (0.50.277): the curve button beside Softness
        private bool toolbarFlow, toolbarPopupDrawing; // true while row 2 / the drop-down panel is being drawn
        private int toolbarRequest; // 1 detach, 2 dock back, 3 minimize or restore
        private float toolbarFromBottom = 4f;
        // Decided once per frame (at the Layout event) and used by every event of that frame.
        private int toolbarTool, toolbarToolCount, toolbarSliderCount, toolbarStrokeIcons, toolbarRow1Lines = 1, toolbarLayerRows;
        private bool toolbarMulti, toolbarFillShown, toolbarColorShown, toolbarRecentShown, toolbarSliderSize, toolbarMirrorIcon, toolbarPenIcon, toolbarHasLayer;
        private bool toolbarRow2Scrolls;
        private float toolbarRow2Height, toolbarRow2Measured;
        private Vector2 toolbarScroll;
        private readonly List<ToolbarGroup> toolbarGroups = new List<ToolbarGroup>();
        private readonly List<ToolbarPart> toolbarParts = new List<ToolbarPart>();
        private readonly float[] toolbarMin = new float[16], toolbarMax = new float[16], toolbarGrow = new float[16], toolbarWidth = new float[16];
        private readonly int[] toolbarLine = new int[16];
        // Drop-down panel above the toolbar: 0 none, 1 color picker, 2 brushes, 3 layers.
        private int toolbarPopup, toolbarPopupWanted, toolbarLayerRequest, toolbarLayerIndex;
        private float toolbarPopupContentHeight; // By Claude (0.43.31): decided at Layout, fixed for the frame.
        private Vector2 toolbarPopupScroll;
        private Rect toolbarPopupAnchor;
        private readonly List<Color> toolbarRecent = new List<Color>();
        private UiTheme toolbarStyleTheme;
        private GUIStyle toolbarIconStyle, toolbarIconSelected, toolbarNameStyle, toolbarTextButton, toolbarCenterLabel, toolbarToolLabel;
        private string toolbarTip, toolbarPendingTip;
        private Vector2 toolbarTipPoint, toolbarPendingTipPoint;
        private static string[] toolbarToolHints;

        // Row 1 tool buttons, in order. Fill is an action, not a tool.
        // By Claude (0.43.62): Path tool (6) last.
        private static readonly int[] ToolbarToolIds = { 0, 1, 4, 5, -1, 2, 3, 6 };
        private static readonly ToolbarGlyph[] ToolbarToolGlyphs = { ToolbarGlyph.Paint, ToolbarGlyph.Eraser, ToolbarGlyph.Smear, ToolbarGlyph.Blur, ToolbarGlyph.Fill, ToolbarGlyph.Select, ToolbarGlyph.Eyedropper, ToolbarGlyph.Path };
        private static readonly string[] ToolbarToolNames = { "Paint", "Erase", "Smear", "Blur", "Fill", "Select", "Pick", "Path" };
        private static readonly string[] ToolbarToolLabels = { "Paint   Q", "Eraser   W", "Smear   E", "Blur   A", null, "Select area   S", "Eyedropper   D", "Path tool   Z" };

        private bool PaintToolsReady
        {
            get
            {
                return !disposed && InProjectWork && character && document != null && !UvEditing &&
                    (PaintAcrossCheckedMeshes || (MultiMeshPainting ? HasCheckedPaintFocus : (bool)target));
            }
        }
        internal bool PaintToolbarVisible { get { return toolbarVisible; } }
        private bool ToolbarContains(Vector2 point) { return finderBounds.Contains(point) || customSlotBounds.Contains(point) || toolbarBounds.Contains(point) || toolbarPopupBounds.Contains(point) || floatingToolsBounds.Contains(point) || floatingLayersBounds.Contains(point) || ReferenceOverlay.InteractiveBounds.Contains(point); } // By Claude (0.45.0): and the floating Paint tools; 0.50.20: and the floating Layers; 0.50.24: and the unlocked reference picture
        private bool ToolbarOverlaps(Rect rect)
        {
            return (customSlotBounds.width > 0 && customSlotBounds.Overlaps(rect)) || (toolbarBounds.width > 0 && toolbarBounds.Overlaps(rect)) || (toolbarPopupBounds.width > 0 && toolbarPopupBounds.Overlaps(rect));
        }
        private float ToolbarRowHeight { get { return toolbarCompact ? 38f : 46f; } }

        // ---------------------------------------------------------------- frame

        // Called by the plugin at each Layout event, before any window is drawn.
        internal void UpdatePaintToolbarFrame(bool hostShowsPainting, int screenWidth, int screenHeight)
        {
            if (Event.current == null || Event.current.type != EventType.Layout) return;
            if (!toolbarLoaded) { toolbarLoaded = true; toolbarDetached = PaintToolbar.Detached; }
            int request = toolbarRequest; toolbarRequest = 0;
            if (request == 1 || request == 2)
            {
                toolbarDetached = request == 1;
                PaintToolbar.Detached = toolbarDetached;
                if (toolbarDetached && toolsFloating) { toolsFloating = false; floatingDirty = true; } // By Claude (0.45.0): one place at a time
                if (picker.IsOpen) picker.Close();
                toolbarScroll = Vector2.zero; toolbarPopupWanted = 0;
            }
            else if (request == 3) toolbarMinimized = !toolbarMinimized;
            toolbarVisible = hostShowsPainting && toolbarDetached && PaintToolsReady;
            toolbarTip = toolbarVisible ? toolbarPendingTip : null;
            toolbarTipPoint = toolbarPendingTipPoint;
            toolbarPendingTip = null;
            if (!toolbarVisible || toolbarMinimized)
            {
                if (picker.PopupOpen) picker.Close();
                toolbarPopup = toolbarPopupWanted = 0; toolbarLayerRequest = 0;
                toolbarPopupBounds = new Rect();
                if (!toolbarVisible) return;
            }
            ApplyToolbarLayerRequest();
            ApplyDrawingChoice();
            LatchToolbarState();
            float available = Mathf.Max(200f, screenWidth - 8f) - 2f * ToolbarPad;
            toolbarCompact = false;
            toolbarRow1Lines = FillToolbarGroups(available);
            if (toolbarRow1Lines > 1) { toolbarCompact = true; toolbarRow1Lines = FillToolbarGroups(available); }
            FillToolbarParts();
            // Height: row 2 gets what is left under the one-third cap, at least one line.
            float room = Mathf.Max(UiFlow.LineHeight, screenHeight / 3f - ToolbarFixedHeight);
            bool tooTall = toolbarRow2Measured > room + .5f;
            // With a scroll bar the row is narrower and can only get taller, so this cannot flip back and forth.
            toolbarRow2Scrolls = tooTall;
            toolbarRow2Height = toolbarParts.Count == 0 ? 0f : Mathf.Clamp(toolbarRow2Measured, UiFlow.LineHeight, room);
            UpdateToolbarPopup(screenWidth, screenHeight);
        }

        private float ToolbarRow1Height { get { return toolbarRow1Lines * ToolbarRowHeight + (toolbarRow1Lines - 1) * ToolbarLineGap; } }
        private float ToolbarFixedHeight { get { return ToolbarTitle + 6f + ToolbarRow1Height + 9f + 8f; } }

        internal Rect PaintToolbarRect(int screenWidth, int screenHeight)
        {
            if (!toolbarVisible) return new Rect();
            float height = toolbarMinimized ? ToolbarTitle + 4f :
                ToolbarTitle + 6f + ToolbarRow1Height + (toolbarParts.Count > 0 ? 9f + toolbarRow2Height : 0f) + 8f;
            height = Mathf.Min(height, Mathf.Max(40f, screenHeight - 8f));
            float bottom = Mathf.Clamp(toolbarFromBottom, 0f, Mathf.Max(0f, screenHeight - height));
            return new Rect(4f, screenHeight - height - bottom, Mathf.Max(200f, screenWidth - 8f), height);
        }

        private bool toolbarSolid, toolbarBucket, toolbarSoftness;

        private void LatchToolbarState()
        {
            toolbarTool = tool; toolbarMulti = PaintAcrossCheckedMeshes;
            toolbarHasLayer = document != null && document.Layers.Count > 0 && Empty2DViewMessage == null;
            toolbarLayerRows = document != null ? document.Layers.Count : 0;
            toolbarFillShown = !IsNormalTarget && (!toolbarMulti || CheckedFillMode);
            toolbarToolCount = (toolbarMulti ? MultiTools.Length : 6) + (toolbarFillShown ? 1 : 0) + (PathToolAvailable ? 1 : 0);
            toolbarColorShown = HasPaintColorChoice && PlainPaintColor;
            toolbarRecentShown = toolbarColorShown && PlainColorLabel == "Paint color";
            toolbarSolid = SolidDrawing;
            toolbarBucket = toolbarSolid && drawMode == DrawMode.Bucket;
            toolbarSliderSize = !toolbarSolid && tool != 3 && (tool != 2 || (selectionMethod == 0 && !SelectingBrushBox));
            toolbarSoftness = BrushUsesSoftness;
            toolbarFalloff = toolbarSoftness && (FalloffApplies || tool == NormalsTool) && tool != 2 && tool != 3;
            toolbarSliderCount = toolbarSliderSize ? 1 : 0;
            if (tool != 3 && tool != 2)
                toolbarSliderCount += 1 + (toolbarSoftness ? 1 : 0) + (tool == 4 || toolbarSolid ? 0 : 1);
            toolbarMirrorIcon = true; // By Claude (0.50.2): the mirror works across several meshes too
            toolbarStrokeIcons = DrawingTool ? (DrawingMode ? 0 : 1) : (tool == 4 || tool == 5 ? 2 : 0);
            toolbarPenIcon = !toolbarBucket && tool != 2 && tool != 3;
            if (toolbarFillShown && !toolbarMulti) SyncFaceRestriction();
        }

        private int FillToolbarGroups(float available)
        {
            toolbarGroups.Clear();
            toolbarGroups.Add(ToolbarGroup.Tools);
            if (toolbarColorShown) toolbarGroups.Add(ToolbarGroup.Color);
            if (toolbarSliderCount > 0) toolbarGroups.Add(ToolbarGroup.Sliders);
            toolbarGroups.Add(ToolbarGroup.Brush);
            if (toolbarHasLayer) toolbarGroups.Add(ToolbarGroup.Layer);
            toolbarGroups.Add(ToolbarGroup.History);
            toolbarGroups.Add(ToolbarGroup.Editing);
            for (int i = 0; i < toolbarGroups.Count; i++)
            {
                float min, max = 0f, grow = 0f;
                switch (toolbarGroups[i])
                {
                    case ToolbarGroup.Tools: min = toolbarToolCount * ((toolbarCompact ? 36f : 52f) + 3f) - 3f; break;
                    case ToolbarGroup.Color: min = 46f + (toolbarRecentShown ? 8f + (toolbarCompact ? 2 : 4) * 20f - 3f : 0f); break;
                    case ToolbarGroup.Sliders:
                        min = toolbarSliderCount * (toolbarCompact ? 88f : 120f) + (toolbarSliderCount - 1) * 14f;
                        max = toolbarSliderCount * 300f + (toolbarSliderCount - 1) * 14f; grow = 3f; break;
                    case ToolbarGroup.Brush:
                        int icons = (toolbarMirrorIcon ? 1 : 0) + toolbarStrokeIcons + (toolbarPenIcon ? 1 : 0);
                        min = 46f + (icons > 0 ? 8f + icons * 33f - 3f : 0f); break;
                    case ToolbarGroup.Layer: min = (toolbarCompact ? 130f : 190f) + 36f; max = 340f; grow = 1f; break;
                    case ToolbarGroup.History: min = 66f + (toolbarCompact ? 30f : 156f); break;
                    default: min = toolbarCompact ? 64f : 160f; break; // Editing, kept at the right edge
                }
                toolbarMin[i] = min; toolbarMax[i] = Math.Max(min, max); toolbarGrow[i] = grow;
            }
            return PaintToolbar.Flow(toolbarGroups.Count, toolbarMin, toolbarMax, toolbarGrow, ToolbarGroupGap, available, toolbarLine, toolbarWidth);
        }

        // The same conditions, in the same order, as DrawPaintTools in the main window.
        private void FillToolbarParts()
        {
            toolbarParts.Clear();
            if (HasPaintChannelChoice(mode)) toolbarParts.Add(ToolbarPart.Channels);
            if (mode == 1) toolbarParts.Add(ToolbarPart.AlphaUnlock);
            if (HasPaintColorChoice && !toolbarColorShown) toolbarParts.Add(ToolbarPart.PaintColor);
            if (tool == 2 && !toolbarMulti) toolbarParts.Add(ToolbarPart.SelectionOptions); // By Claude (0.43.88): multi-mesh selecting is in the main window
            if (LiningTool) toolbarParts.Add(ToolbarPart.Lining);
            if (tool != 3 && tool != 2)
            {
                if (toolbarPenIcon) toolbarParts.Add(ToolbarPart.PenPressure);
                if (!toolbarSolid || StretchDrawing) toolbarParts.Add(ToolbarPart.BrushSettings);
                toolbarParts.Add(ToolbarPart.Wrap);
            }
            if (HasToolNote) toolbarParts.Add(ToolbarPart.ToolNote);
            if (PaintAcrossCheckedMeshes)
            {
                toolbarParts.Add(ToolbarPart.MultiCoverage);
                toolbarParts.Add(ToolbarPart.MultiContact);
                toolbarParts.Add(ToolbarPart.Gpu);
                toolbarParts.Add(ToolbarPart.MultiStatus);
                return;
            }
            if (DrawingTool) toolbarParts.Add(ToolbarPart.MultiContact);
            if (PickingSelectionColor || tool == 0 || tool == 1 || tool == 4 || tool == 5) toolbarParts.Add(ToolbarPart.ColorRestriction);
            if (!PickingSelectionColor && tool != 3) toolbarParts.Add(ToolbarPart.Faces);
            if (tool == 2 && !IsNormalTarget && !toolbarMulti) toolbarParts.Add(ToolbarPart.Fill);
            toolbarParts.Add(ToolbarPart.UvChannel);
            toolbarParts.Add(ToolbarPart.Mirror);
            toolbarParts.Add(ToolbarPart.Gpu);
        }

        // ---------------------------------------------------------------- window

        internal void DrawPaintToolbar(UiTheme theme, Rect bounds, bool interactionAllowed)
        {
            if (!toolbarVisible || bounds.width <= 0) return;
            toolbarBounds = bounds;
            toolbarInteraction = interactionAllowed;
            EnsureToolbarStyles(theme);
            Rect moved = GUI.Window(PaintToolbarWindowId, bounds, delegate(int id) { DrawToolbarWindow(theme); }, "Paint tools", theme.SolidWindow);
            if (Math.Abs(moved.y - bounds.y) > .5f)
                toolbarFromBottom = Mathf.Max(0f, Screen.height - moved.y - bounds.height);
            if (toolbarPopup != 0 && toolbarPopupBounds.width > 0) DrawToolbarPopup(theme);
        }

        private void DrawToolbarWindow(UiTheme theme)
        {
            OptionHighlight.At(OptionPlace.Tools); // By Claude (0.50.283)
            float width = toolbarBounds.width, height = toolbarBounds.height;
            bool repaint = Event.current.type == EventType.Repaint;
            if (repaint)
            {
                Color previous = GUI.color; GUI.color = new Color(.59f, .64f, .71f, 1f);
                for (int i = 0; i < 2; i++) for (int j = 0; j < 3; j++)
                    GUI.DrawTexture(new Rect(10 + i * 6, 6 + j * 5, 3, 3), Texture2D.whiteTexture);
                GUI.color = previous;
            }
            if (GUI.Button(new Rect(width - 66, 3, 28, 19), UiExplanations.Content(new GUIContent(toolbarMinimized ? "▲" : "—",
                toolbarMinimized ? "Show the paint tools again." : "Make the toolbar small. Painting keeps working; the main window is not changed.")), toolbarTextButton))
                toolbarRequest = 3;
            if (ToolbarIconButton(new Rect(width - 34, 3, 28, 19), ToolbarGlyph.Dock, "Dock back: put the paint tools back into the main window and close this toolbar.", false))
                toolbarRequest = 2;
            if (toolbarMinimized)
            {
                if (repaint) GUI.Label(new Rect(28, 2, 200, 20), enabled ? "Editing on" : "Editing off", toolbarNameStyle);
            }
            else
            {
                if (repaint) GUI.Box(new Rect(4, ToolbarTitle, width - 8, height - ToolbarTitle - 4), GUIContent.none, theme.MeshPanel);
                bool before = GUI.enabled;
                GUI.enabled = before && toolbarInteraction && !Busy && !gesture && !HasPendingConfirmation;
                if (!PaintToolsReady || toolbarGroups.Count == 0)
                    GUI.Label(new Rect(ToolbarPad, ToolbarTitle + 8, width - 2 * ToolbarPad, 24), "Choose a texture in the main window to paint.", theme.MeshDetail);
                else
                {
                    Rect row1 = new Rect(ToolbarPad, ToolbarTitle + 6f, width - 2 * ToolbarPad, ToolbarRow1Height);
                    DrawToolbarRow1(theme, row1);
                    if (toolbarParts.Count > 0)
                    {
                        if (repaint) ToolbarRule(new Rect(row1.x, row1.yMax + 4f, row1.width, 1f));
                        DrawToolbarRow2(theme, new Rect(row1.x, row1.yMax + 9f, row1.width, toolbarRow2Height));
                    }
                }
                GUI.enabled = before;
            }
            GUI.DragWindow(new Rect(0, 0, width - 72, 22));
            NoteToolbarTip(new Rect(0, 0, width, height));
        }

        private static void ToolbarDrawIcon(Rect rect, ToolbarGlyph glyph)
        {
            Texture2D picture = ToolCursorBadge.ToolbarIcon(glyph);
            if (!picture) return;
            Color previous = GUI.color;
            if (!GUI.enabled) GUI.color = new Color(previous.r, previous.g, previous.b, previous.a * .4f);
            GUI.DrawTexture(rect, picture, ScaleMode.ScaleToFit, true);
            GUI.color = previous;
        }

        // A button with one of the toolbar pictures centered in it.
        private bool ToolbarIconButton(Rect rect, ToolbarGlyph glyph, string hint, bool selected)
        {
            bool clicked = GUI.Button(rect, UiExplanations.Content(new GUIContent("", hint)), selected ? toolbarIconSelected : toolbarIconStyle);
            if (Event.current.type == EventType.Repaint)
            {
                float size = Mathf.Min(24f, Mathf.Min(rect.width, rect.height) - 4f);
                ToolbarDrawIcon(new Rect(rect.center.x - size * .5f, rect.center.y - size * .5f, size, size), glyph);
            }
            return clicked;
        }

        private static void ToolbarRule(Rect rect)
        {
            Color previous = GUI.color;
            GUI.color = new Color(.16f, .26f, .4f, 1f);
            GUI.DrawTexture(rect, Texture2D.whiteTexture);
            GUI.color = previous;
        }

        // Shown from the next frame, so every event of a frame agrees on it.
        private void NoteToolbarTip(Rect local)
        {
            if (Event.current.type != EventType.Repaint) return;
            string tip = UiExplanations.ReadyToolbarTip(local);
            if (tip == null) return;
            toolbarPendingTip = tip;
            toolbarPendingTipPoint = GUIUtility.GUIToScreenPoint(Event.current.mousePosition);
        }

        // ---------------------------------------------------------------- row 1

        private void DrawToolbarRow1(UiTheme theme, Rect area)
        {
            float rowHeight = ToolbarRowHeight, x = area.x, y = area.y;
            int line = 0;
            for (int i = 0; i < toolbarGroups.Count; i++)
            {
                if (toolbarLine[i] != line) { line = toolbarLine[i]; x = area.x; y += rowHeight + ToolbarLineGap; }
                float groupX;
                if (toolbarGroups[i] == ToolbarGroup.Editing) groupX = Math.Max(x, area.xMax - toolbarWidth[i]);
                else
                {
                    if (i > 0 && toolbarLine[i - 1] == line)
                    {
                        if (Event.current.type == EventType.Repaint) ToolbarRule(new Rect(x + ToolbarGroupGap * .5f, y + 3f, 1f, rowHeight - 6f));
                        x += ToolbarGroupGap;
                    }
                    groupX = x;
                }
                Rect rect = new Rect(groupX, y, toolbarWidth[i], rowHeight);
                switch (toolbarGroups[i])
                {
                    case ToolbarGroup.Tools: using (new EditingUi.ToolScope(enabled)) DrawToolbarTools(rect); break;
                    case ToolbarGroup.Color: using (new EditingUi.ToolScope(enabled)) DrawToolbarColor(theme, rect); break;
                    case ToolbarGroup.Sliders: using (new EditingUi.ToolScope(enabled)) DrawToolbarSliders(theme, rect); break;
                    case ToolbarGroup.Brush: using (new EditingUi.ToolScope(enabled)) DrawToolbarBrush(rect); break;
                    case ToolbarGroup.Layer: using (new EditingUi.ToolScope(!BakeDecisionPending)) DrawToolbarLayer(rect); break;
                    case ToolbarGroup.History: DrawToolbarHistory(rect); break;
                    case ToolbarGroup.Editing: DrawToolbarEditing(theme, rect); break;
                }
                x = groupX + toolbarWidth[i];
            }
        }

        private void DrawToolbarTools(Rect rect)
        {
            if (toolbarToolHints == null)
            {
                toolbarToolHints = new string[ToolbarToolLabels.Length];
                for (int i = 0; i < ToolbarToolLabels.Length; i++)
                    if (ToolbarToolLabels[i] != null)
                        toolbarToolHints[i] = UiExplanations.Explain(ToolbarToolLabels[i]) ?? ToolbarToolLabels[i].Replace("   ", " · ");
            }
            float buttonWidth = toolbarCompact ? 36f : 52f, x = rect.x;
            for (int i = 0; i < ToolbarToolIds.Length; i++)
            {
                int id = ToolbarToolIds[i];
                if (toolbarMulti && id >= 0 && id != PathTool && Array.IndexOf(MultiToolIds, id) < 0) continue;
                if (id == PathTool && !PathToolAvailable) continue; // By Claude (0.43.62)
                if (id < 0 && !toolbarFillShown) continue;
                Rect button = new Rect(x, rect.y, buttonWidth, rect.height);
                x += buttonWidth + 3f;
                bool available = GUI.enabled, selected = id >= 0 && tool == id;
                string hint, name = ToolbarToolNames[i];
                if (id < 0)
                {
                    // Fill: the same action and conditions as the Fill button in the main window.
                    bool pixels = document != null && document.HasColorRestriction;
                    hint = pixels && restrict ? "Fill the pixels that are inside both the selected faces and the selected area with the current color. Uses the opacity slider; Undo is available." :
                        restrict ? "Fill the selected faces with the current paint color on the active layer. Uses the opacity slider; Undo is available." :
                        pixels ? "Fill the selected area (from Brush selection or Select by color) on the active layer. Uses the opacity slider; Undo is available." :
                        "Nothing is selected, so this fills the whole material with the current paint color. Uses the opacity slider; Undo is available. Fill opacity and Preserve texture detail are shown with the Select tool.";
                    GUI.enabled = available && document != null && (!restrict || (surface != null && surface.SelectedFaces.Count > 0)) &&
                        (!document.HasColorRestriction || document.ColorSelectionCount > 0);
                    if (FillAcrossCheckedMaterials)
                    {
                        hint = CheckedFillHelp;
                        GUI.enabled = available && CheckedFillMode && !Busy && !gesture && !multiHistory.IsOpen && multiTargets.Exists(HasFillSelection);
                    }
                    if (BakeDecisionPending) { GUI.enabled = false; hint = FinishBakeFirst; }
                }
                else
                {
                    hint = id == PathTool ? toolbarToolHints[i] : toolbarMulti ? MultiTools[Math.Max(0, Array.IndexOf(MultiToolIds, id))].tooltip : id == 2 ? SelectAreaToolContent().tooltip : toolbarToolHints[i];
                    if (id == 2 && AnySelectionLimitsPainting) name = "✓ " + name;
                    if (id == 3 && IsNormalTarget)
                    {
                        GUI.enabled = false;
                        hint = "Normal maps store directions, not paint colors. Use Strengthen detail or Weaken detail to adjust the existing relief.";
                    }
                }
                bool clicked = GUI.Button(button, UiExplanations.Content(new GUIContent("", hint)), selected ? toolbarIconSelected : toolbarIconStyle);
                if (OptionHighlight.On) OptionHighlight.Seen("Tool " + id, button); // By Claude (0.50.283)
                if (Event.current.type == EventType.Repaint)
                {
                    // The picture and name are drawn at exact sizes, so they look the same on every screen.
                    if (toolbarCompact) ToolbarDrawIcon(new Rect(button.center.x - 13f, button.center.y - 13f, 26f, 26f), ToolbarToolGlyphs[i]);
                    else
                    {
                        ToolbarDrawIcon(new Rect(button.center.x - 13f, button.y + 3f, 26f, 26f), ToolbarToolGlyphs[i]);
                        GUI.Label(new Rect(button.x, button.yMax - 17f, button.width, 15f), name, toolbarToolLabel);
                    }
                }
                if (clicked)
                {
                    if (id < 0) Attempt(delegate { BeginFill(); });
                    else { tool = id; if (IsNormalTarget && tool == 3) tool = 0; }
                }
                GUI.enabled = available;
            }
        }

        private void DrawToolbarColor(UiTheme theme, Rect rect)
        {
            float swatchHeight = Math.Min(40f, rect.height);
            Rect swatch = new Rect(rect.x, rect.y + (rect.height - swatchHeight) * .5f, 44f, swatchHeight);
            paintColor = picker.DrawAt(swatch, PaintColorPreferenceId, PlainColorLabel, paintColor, theme, PlainColorContext);
            if (OptionHighlight.On) OptionHighlight.Seen("Paint color", swatch); // By Claude (0.50.283)
            if (!toolbarRecentShown) return;
            EnsureToolbarRecent();
            int columns = toolbarCompact ? 2 : 4;
            float cellHeight = (rect.height - 8f) * .5f, top = rect.y + 3f;
            for (int i = 0; i < columns * 2 && i < toolbarRecent.Count; i++)
            {
                Rect cell = new Rect(rect.x + 54f + (i % columns) * 20f, top + (i / columns) * (cellHeight + 2f), 17f, cellHeight);
                Color color = toolbarRecent[i];
                if (GUI.Button(cell, UiExplanations.Content(new GUIContent("", "A recent color. Click to paint with it again. Colors you paint with are added here.")), GUIStyle.none))
                {
                    color.a = paintColor.a;
                    paintColor = color; ColorPreferences.Set(PaintColorPreferenceId, color);
                }
                if (Event.current.type == EventType.Repaint) ColorWheelPicker.DrawSwatch(cell, new Color(color.r, color.g, color.b, 1f));
            }
        }

        private void EnsureToolbarRecent()
        {
            if (toolbarRecent.Count > 0) return;
            toolbarRecent.Add(Color.white); toolbarRecent.Add(new Color(.08f, .08f, .1f, 1f));
            toolbarRecent.Add(new Color(.84f, .15f, .18f, 1f)); toolbarRecent.Add(new Color(.2f, .45f, .9f, 1f));
            toolbarRecent.Add(new Color(.98f, .82f, .3f, 1f)); toolbarRecent.Add(new Color(.3f, .72f, .4f, 1f));
            toolbarRecent.Add(new Color(.96f, .6f, .78f, 1f)); toolbarRecent.Add(new Color(.55f, .36f, .8f, 1f));
        }

        // Called when a stroke or fill starts: remember the color for the recent swatches.
        private void NoteToolbarColor()
        {
            if (!toolbarDetached || !PlainPaintColor || PlainColorLabel != "Paint color" || (tool != 0 && tool != 2)) return;
            if (rainbowBrush && RainbowApplies) return; // By Claude (0.50.154): rainbow strokes would fill the recent colors
            EnsureToolbarRecent();
            Color32 used = paintColor;
            for (int i = 0; i < toolbarRecent.Count; i++)
            {
                Color32 other = toolbarRecent[i];
                if (other.r == used.r && other.g == used.g && other.b == used.b) { toolbarRecent.RemoveAt(i); break; }
            }
            toolbarRecent.Insert(0, new Color(paintColor.r, paintColor.g, paintColor.b, 1f));
            while (toolbarRecent.Count > 8) toolbarRecent.RemoveAt(toolbarRecent.Count - 1);
        }

        private void DrawToolbarSliders(UiTheme theme, Rect rect)
        {
            if (toolbarSliderCount <= 0) return;
            float each = (rect.width - (toolbarSliderCount - 1) * 14f) / toolbarSliderCount, x = rect.x, y = rect.y + (rect.height - UiFlow.LineHeight) * .5f;
            int shown = toolbarTool;
            if (toolbarSliderSize)
            {
                UiFlow.NextSlider(new Rect(x, y, each, UiFlow.LineHeight), true);
                DrawBrushSizeSlider(theme, toolbarCompact ? "Size" : "Brush size"); x += each + 14f;
            }
            if (shown == 2 || shown == 3) return;
            UiFlow.NextSlider(new Rect(x, y, each, UiFlow.LineHeight), true);
            DrawOpacitySlider(theme, shown == 4 ? (toolbarCompact ? "Strength" : "Smear strength") : shown == 5 ? (toolbarCompact ? "Strength" : "Blur strength") : "Opacity"); x += each + 14f;
            if (shown == 5)
            {
                // By Claude (0.43.55): Blur has no flow; its amount takes that place.
                UiFlow.NextSlider(new Rect(x, y, each, UiFlow.LineHeight), true);
                DrawBlurAmountSlider(theme); x += each + 14f;
            }
            else if (shown != 4 && !toolbarSolid)
            {
                UiFlow.NextSlider(new Rect(x, y, each, UiFlow.LineHeight), true);
                DrawFlowSlider(theme, "Flow"); x += each + 14f;
            }
            if (!toolbarSoftness) return;
            float falloffWidth = toolbarFalloff ? 38f : 0f;
            UiFlow.NextSlider(new Rect(x, y, each - falloffWidth, UiFlow.LineHeight), true);
            DrawSoftnessSlider(theme, toolbarCompact ? "Soft" : "Softness", true);
            if (!toolbarFalloff) return;
            Rect button = new Rect(x + each - 32f, rect.y + (rect.height - 30f) * .5f, 32f, 30f);
            if (GUI.Button(button, UiExplanations.Content(new GUIContent("", "Falloff: " + BrushFalloff.Edited.Name + ". Choose how the paint fades inside the soft edge of the brush.")),
                toolbarPopup == 4 ? toolbarIconSelected : toolbarIconStyle)) { falloffPoint = -1; ToggleToolbarPopup(4, button); }
            if (OptionHighlight.On) OptionHighlight.Seen("Falloff", button); // By Claude (0.50.283)
            if (Event.current.type == EventType.Repaint) DrawFalloffIcon(new Rect(button.x + 4f, button.y + 9f, 24f, 12f));
        }

        private void ToggleToolbarPopup(int kind, Rect anchor)
        {
            if (picker.PopupOpen) picker.Close();
            toolbarPopupWanted = toolbarPopupWanted == kind ? 0 : kind;
            Vector2 corner = GUIUtility.GUIToScreenPoint(new Vector2(anchor.x, anchor.y));
            toolbarPopupAnchor = new Rect(corner.x, corner.y, anchor.width, anchor.height);
        }

        private void DrawToolbarBrush(Rect rect)
        {
            Rect thumb = new Rect(rect.x, rect.y + (rect.height - Math.Min(46f, rect.height)) * .5f, 46f, Math.Min(46f, rect.height));
            if (GUI.Button(thumb, UiExplanations.Content(new GUIContent("", "The current brush. Click to choose a brush or painting mode.")),
                toolbarPopup == 2 ? toolbarIconSelected : toolbarIconStyle))
                ToggleToolbarPopup(2, thumb);
            if (Event.current.type == EventType.Repaint)
            {
                Texture picture = brushShape == null ? (Texture)ToolCursorBadge.ToolbarRoundBrush() : brushColorPreview ? (Texture)brushColorPreview : brushShapePreview;
                Color previous = GUI.color;
                if (!GUI.enabled) GUI.color = new Color(1f, 1f, 1f, .45f);
                if (picture) GUI.DrawTexture(new Rect(thumb.x + 6f, thumb.y + 5f, thumb.width - 18f, thumb.height - 10f), picture, ScaleMode.ScaleToFit);
                GUI.color = previous;
                GUI.Label(new Rect(thumb.xMax - 14f, thumb.yMax - 17f, 13f, 15f), toolbarPopup == 2 ? "▲" : "▼", toolbarCenterLabel);
            }
            float x = thumb.xMax + 8f, y = rect.y + (rect.height - 30f) * .5f;
            if (toolbarMirrorIcon)
            {
                if (ToolbarIconButton(new Rect(x, y, 30f, 30f), ToolbarGlyph.Mirror, MirrorActionsHelp + " The plane settings appear below while it is on.", showMirror))
                    showMirror = !showMirror;
                x += 33f;
            }
            if (toolbarStrokeIcons > 0)
            {
                if (ToolbarIconButton(new Rect(x, y, 30f, 30f), ToolbarGlyph.Steady, "Stroke stabilizer. " + StabilizerTip, stabilized))
                    stabilized = !stabilized;
                x += 33f;
            }
            if (toolbarStrokeIcons > 1)
            {
                if (ToolbarIconButton(new Rect(x, y, 30f, 30f), ToolbarGlyph.Straight, "Draw from the start of the stroke to the point where you release the mouse.", straight))
                {
                    straight = !straight;
                }
                x += 33f;
            }
            if (toolbarPenIcon)
            {
                bool use = PenPressure.Enabled;
                if (ToolbarIconButton(new Rect(x, y, 30f, 30f), ToolbarGlyph.Pen, PenPressureTip, use))
                {
                    use = !use;
                    PenPressure.Enabled = use; PenPressure.MarkChanged(); PenPressure.SetListening(use && active);
                }
            }
        }

        private void SelectToolbarLayer(int index)
        {
            if (document == null || index < 0 || index >= document.Layers.Count) return;
            document.EndStroke(); document.ActiveLayer = index;
            if (document.Companion != null) document.Companion.ActiveLayer = index;
            rename = document.Layers[index].Name;
        }

        // Layer changes run at the next Layout event, never in the middle of drawing.
        private void ApplyToolbarLayerRequest()
        {
            int request = toolbarLayerRequest, index = toolbarLayerIndex;
            toolbarLayerRequest = 0;
            if (request == 0 || document == null || Busy || gesture || BakeDecisionPending) return;
            TexturePaintDocument current = document;
            Attempt(delegate
            {
                if (request == 3) AddLayerFromControls();
                else if (index >= 0 && index < current.Layers.Count)
                {
                    if (request == 1) SelectToolbarLayer(index);
                    else current.SetLayerVisible(index, !current.Layers[index].Visible);
                }
            });
        }

        private void DrawToolbarLayer(Rect rect)
        {
            TexturePaintDocument current = document;
            if (current == null || current.Layers.Count == 0) return;
            int index = Mathf.Clamp(current.OwnerIndex(current.ActiveLayer), 0, current.Layers.Count - 1); // By Claude (0.50.109): a mask shows as its layer
            TexturePaintLayer layer = current.Layers[index];
            float y = rect.y + (rect.height - 30f) * .5f;
            Rect box = new Rect(rect.x, y, rect.width - 36f, 30f);
            Rect eye = new Rect(box.x, box.y, 30f, 30f), name = new Rect(box.x + 31f, box.y, box.width - 31f, 30f);
            if (ToolbarIconButton(eye, layer.Visible ? ToolbarGlyph.Eye : ToolbarGlyph.EyeHidden, layer.Visible ? "Hide the active layer without deleting its paint." : "Show the active layer again.", false))
            { toolbarLayerRequest = 2; toolbarLayerIndex = index; }
            string text = layer.Name + (current.ActiveIsMask ? " · mask" : "") + (layer.Locked ? " · locked" : "");
            if (!toolbarCompact) text += "    " + (index + 1) + " of " + current.Layers.Count;
            if (GUI.Button(name, UiExplanations.Content(new GUIContent("", "The active layer: new paint goes here. Click to choose another layer from a list above the toolbar. Rename, lock, opacity and order stay in the main window under Layers.")),
                toolbarPopup == 3 ? toolbarIconSelected : toolbarTextButton))
                ToggleToolbarPopup(3, box);
            if (Event.current.type == EventType.Repaint)
            {
                GUI.Label(new Rect(name.x + 8f, name.y, name.width - 26f, name.height), text, toolbarNameStyle);
                GUI.Label(new Rect(name.xMax - 18f, name.y + 7f, 14f, 16f), toolbarPopup == 3 ? "▲" : "▼", toolbarCenterLabel);
            }
            if (ToolbarIconButton(new Rect(rect.xMax - 30f, y, 30f, 30f), ToolbarGlyph.Add, "Add a new empty layer on top and make it the active layer.", false))
                toolbarLayerRequest = 3;
        }

        private void DrawToolbarHistory(Rect rect)
        {
            float y = rect.y + (rect.height - 30f) * .5f;
            bool actions = GUI.enabled;
            GUI.enabled = actions && CanMultiUndo;
            if (ToolbarIconButton(new Rect(rect.x, y, 30f, 30f), ToolbarGlyph.Undo, "Undo the last change (" + PaintUndoShortcut.Label + "), including selection changes.", false)) Attempt(MultiUndo);
            GUI.enabled = actions && CanMultiRedo;
            if (ToolbarIconButton(new Rect(rect.x + 33f, y, 30f, 30f), ToolbarGlyph.Redo, "Redo the change you undid (Ctrl+Y).", false)) Attempt(MultiRedo);
            GUI.enabled = actions;
            Rect option = new Rect(rect.x + 66f, y, rect.width - 66f, 30f);
            PaintUndoShortcut.Alternative = GUI.Toggle(option, PaintUndoShortcut.Alternative,
                toolbarCompact ? new GUIContent("", PaintUndoShortcut.Option.text) : PaintUndoShortcut.Option);

        }

        private void DrawToolbarEditing(UiTheme theme, Rect rect)
        {
            Rect button = new Rect(rect.x, rect.y + (rect.height - 30f) * .5f, rect.width, 30f);
            bool before = GUI.enabled;
            if (PaintTargetsHidden)
            {
                GUI.enabled = false;
                GUI.Button(button, UiExplanations.Content(new GUIContent(toolbarCompact ? "Hidden" : "OFF — Mesh is hidden", "Painting is paused while the mesh is hidden. If editing was on, it resumes when the mesh becomes visible.")), toolbarTextButton);
            }
            else if (MultiMeshPainting && !PaintAcrossCheckedMeshes && !HasCheckedPaintFocus)
            {
                GUI.enabled = false;
                GUI.Button(button, UiExplanations.Content(new GUIContent(toolbarCompact ? "OFF" : "OFF — Choose a mesh", "Check a visible material slot in the main window to paint on the character.")), toolbarTextButton);
            }
            else if (PaintSourceBlocked)
            {
                GUI.enabled = false;
                GUI.Button(button, UiExplanations.Content(new GUIContent(toolbarCompact ? "OFF" : "OFF — Material changed", paintSourceNotice)), toolbarTextButton);
            }
            else
            {
                bool next = EditingUi.ToggleEditingAt(button, enabled, toolbarCompact);
                if (next != enabled) ApplyEditingChoice(next);
            }
            GUI.enabled = before;
        }

        // ---------------------------------------------------------------- row 2

        private void DrawToolbarRow2(UiTheme theme, Rect view)
        {
            bool scrolls = toolbarRow2Scrolls;
            float flowWidth = view.width - (scrolls ? 18f : 0f);
            if (scrolls) toolbarScroll = GUI.BeginScrollView(view, toolbarScroll, new Rect(0, 0, flowWidth, Math.Max(toolbarRow2Measured, view.height)), false, true);
            else GUI.BeginGroup(view);
            if (scrolls) OptionHighlight.BeginScroll(); // By Claude (0.50.283)
            float used = 0f;
            toolbarFlow = true;
            UiFlow.Begin(2f, 0f, flowWidth - 6f);
            try
            {
                GUILayout.Label(new GUIContent(ToolbarRowTitle, "The options for the chosen tool and texture. They change the same way as in the main window."), theme.Heading);
                for (int i = 0; i < toolbarParts.Count; i++)
                {
                    UiFlow.Separator();
                    ToolbarPart part = toolbarParts[i];
                    using (new EditingUi.ToolScope(!BakeDecisionPending && (enabled || part == ToolbarPart.UvChannel))) DrawToolbarPart(theme, part);
                }
            }
            finally
            {
                used = UiFlow.End();
                toolbarFlow = false;
                if (scrolls) GUI.EndScrollView(); else GUI.EndGroup();
                if (scrolls) OptionHighlight.EndScroll(ref toolbarScroll, view.height);
            }
            if (Event.current.type == EventType.Repaint) toolbarRow2Measured = used;
        }

        private string ToolbarRowTitle
        {
            get
            {
                switch (toolbarTool)
                {
                    case 1: return "Eraser";
                    case 2: return "Select area";
                    case 3: return "Eyedropper";
                    case 4: return "Smear";
                    default: return "Brush";
                }
            }
        }

        private void DrawToolbarPart(UiTheme theme, ToolbarPart part)
        {
            if (document == null) return;
            switch (part)
            {
                case ToolbarPart.Channels: DrawChannelChoice(theme); break;
                case ToolbarPart.AlphaUnlock: DrawAlphaUnlock(); break;
                case ToolbarPart.PaintColor: DrawPaintColorChoice(theme); break;
                case ToolbarPart.SelectionOptions: DrawTextureSelectionOptions(theme); break;
                case ToolbarPart.PenPressure: DrawPenPressure(theme); break;
                case ToolbarPart.BrushSettings: DrawBrushSettings(theme); break;
                case ToolbarPart.Wrap:
                    if ((DrawingMode && toolbarSoftness) || (Spraying && brushShape == null))
                    {
                        bool smooth = GUILayout.Toggle(PaintEdgePreferences.Smooth, new GUIContent("Smooth edges", "Blend edges across about one texture pixel. Turn off for a sharper edge."));
                        if (smooth != PaintEdgePreferences.Smooth) PaintEdgePreferences.Smooth = smooth;
                    }
                    DrawWrapOptions(theme);
                    break;
                case ToolbarPart.ToolNote: DrawToolNote(theme); break;
                case ToolbarPart.Lining: DrawLiningChip(theme, ToolAccent(toolbarTool)); DrawLining(theme); break;
                case ToolbarPart.MultiCoverage: DrawMultiCoverageOptions(); break;
                case ToolbarPart.MultiContact: DrawMultiContactOptions(theme); break;
                case ToolbarPart.MultiStatus: DrawMultiStatus(theme); break;
                case ToolbarPart.ColorRestriction: DrawColorSelectionRestriction(theme); break;
                case ToolbarPart.Faces: DrawFaceSelection(theme); break;
                case ToolbarPart.Fill: DrawFillAction(theme); break;
                case ToolbarPart.UvChannel: DrawUvChannelChoice(theme); break;
                case ToolbarPart.Mirror: DrawMirror(theme); break;
                case ToolbarPart.Gpu: DrawGpuOptions(theme); break;
            }
        }

        // ---------------------------------------------------------------- drop-down panel

        private void UpdateToolbarPopup(int screenWidth, int screenHeight)
        {
            if (toolbarMinimized) { toolbarPopup = 0; toolbarPopupBounds = new Rect(); return; }
            if (picker.PopupOpen) toolbarPopupWanted = 0;
            int kind = picker.PopupOpen ? 1 : toolbarPopupWanted;
            if (kind == 3 && !toolbarHasLayer) kind = toolbarPopupWanted = 0;
            if (kind == 4 && !toolbarFalloff) kind = toolbarPopupWanted = 0;
            if (kind != toolbarPopup) { toolbarPopup = kind; toolbarPopupScroll = Vector2.zero; }
            if (kind == 0) { toolbarPopupBounds = new Rect(); toolbarPopupContentHeight = 0f; return; }
            // By Claude (0.43.31): the panel's content height is worked out here, at
            // the Layout event, the same way in every event of the frame. The window
            // is then drawn at exactly this size, so it appears at its final place at
            // once and never resizes or jumps while opening.
            float desired = ToolbarPopupContentHeight(kind);
            toolbarPopupContentHeight = desired;
            Rect anchor = kind == 1 ? picker.PopupAnchor : toolbarPopupAnchor;
            float width = Mathf.Min(kind == 1 ? 310f : kind == 2 ? 780f : kind == 4 ? 440f : 330f, screenWidth - 8f);
            Rect bar = PaintToolbarRect(screenWidth, screenHeight);
            float above = bar.y - 8f, below = screenHeight - bar.yMax - 8f;
            bool placeBelow = desired > above && below > above;
            float height = Mathf.Clamp(desired, 60f, Mathf.Max(60f, placeBelow ? below : above));
            float x = Mathf.Clamp(anchor.x, 4f, Mathf.Max(4f, screenWidth - width - 4f));
            float y = placeBelow ? bar.yMax + 4f : bar.y - 4f - height;
            toolbarPopupBounds = new Rect(x, y, width, height);
        }

        // Fixed, known heights so the panel never has to measure itself: the brush
        // strip is two rows, the color body and the layer rows are fixed heights.
        private float ToolbarPopupContentHeight(int kind)
        {
            if (kind == 1)
            {
                string context = picker.PopupContext;
                bool alphaOnly = context == "Alpha" || context == "Mask alpha";
                bool guidance = context == "Line mask" || context == "Detail mask" || context == "Clothing color mask"
                    || context == "Clothing color mask 4" || context == "Material ColorMask";
                return (alphaOnly ? 222f : 518f) + (guidance ? 28f : 0f);
            }
            if (kind == 2)
            {
                bool save = sessionMotif != null && brushShape == sessionMotif && !sessionMotifSaved;
                float height = 214f + (save ? 36f : 0f);
                if (toolbarTool == 0 || toolbarTool == 1)
                {
                    float modeWidth = Mathf.Min(780f, Screen.width - 8f) - 36f;
                    height += PaintModeTilesHeight(modeWidth);
                    if (Spraying) height += 36f + (modeWidth >= 420 ? 3 : 6) * 72f;
                    if (DrawingMode)
                    {
                        if (drawMode == DrawMode.Bucket) height += modeWidth >= 420 ? 72f : 144f;
                        if (drawMode == DrawMode.Curve) height += 60f;
                        if (ClosedDrawing) height += InlineDrawingHelp(modeWidth) ? 36f : 64f;
                        if (StretchDrawing) height += 32f;
                        if (!preferGpu) height += 32f;
                    }
                }
                return height;
            }
            if (kind == 4) return 34f + FalloffEditorHeight + 14f;
            return 34f + Math.Max(1, toolbarLayerRows) * 30f + 34f + 30f + 14f; // layers: title, rows, add, note
        }

        // Called by the plugin for every event, before the windows: a click
        // outside the brush or layer panel closes it (the color picker closes itself).
        internal void HandleToolbarPopupClick()
        {
            Event e = Event.current;
            if (e == null || e.type != EventType.MouseDown || toolbarPopup < 2) return;
            if (!toolbarPopupBounds.Contains(e.mousePosition) && !toolbarPopupAnchor.Contains(e.mousePosition)) toolbarPopupWanted = 0;
        }

        private void DrawToolbarPopup(UiTheme theme)
        {
            Rect bounds = toolbarPopupBounds;
            int kind = toolbarPopup;
            // By Claude (0.43.31): a fixed-size window, not an auto-growing one, so
            // it cannot flash a thin strip on the first frame or jump as it settles.
            GUI.Window(PaintToolbarPopupWindowId, bounds, delegate(int id) { DrawToolbarPopupWindow(theme, kind, bounds); }, GUIContent.none, theme.SolidWindow);
            if (kind == 1) picker.SetPopupBounds(bounds);
            GUI.BringWindowToFront(PaintToolbarPopupWindowId);
        }

        private void DrawToolbarPopupWindow(UiTheme theme, int kind, Rect bounds)
        {
            bool before = GUI.enabled;
            GUI.enabled = before && toolbarInteraction && !Busy && !gesture && !HasPendingConfirmation;
            toolbarPopupDrawing = true;
            Rect inner = new Rect(6f, 6f, bounds.width - 12f, bounds.height - 12f);
            // If the content is taller than the room above the toolbar (small screen),
            // it scrolls instead of resizing the window.
            bool scroll = toolbarPopupContentHeight > inner.height + .5f;
            GUILayout.BeginArea(inner);
            if (scroll) toolbarPopupScroll = GUILayout.BeginScrollView(toolbarPopupScroll, GUILayout.Width(inner.width), GUILayout.Height(inner.height));
            try
            {
                if (kind == 1)
                {
                    GUILayout.Label(picker.PopupLabel ?? "Color", theme.Heading);
                    picker.DrawPopupBody(theme);
                }
                else if (kind == 2)
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label("Brushes", theme.Heading, GUILayout.ExpandWidth(true));
                    using (new EditingUi.ToolScope(enabled)) DrawEditBrushButton(GUILayout.Width(110), GUILayout.Height(26));
                    if (GUILayout.Button(new GUIContent("Close", "Close the brush list. Your brush is kept."), GUILayout.Width(70), GUILayout.Height(26))) toolbarPopupWanted = 0;
                    GUILayout.EndHorizontal();
                    using (new EditingUi.ToolScope(enabled))
                    {
                        DrawBrushSelector(theme);
                        if (toolbarTool == 0 || toolbarTool == 1)
                        {
                            float savedWidth = toolsWidth;
                            bool savedColumns = toolsTwoColumns;
                            toolsWidth = bounds.width - 36f;
                            toolsTwoColumns = toolsWidth >= 420;
                            try { DrawDrawingTools(theme); DrawSprayOptions(theme); }
                            finally { toolsWidth = savedWidth; toolsTwoColumns = savedColumns; }
                        }
                    }
                }
                else if (kind == 3) using (new EditingUi.ToolScope(!BakeDecisionPending)) DrawToolbarLayerList(theme);
                else if (kind == 4) // By Claude (0.50.277)
                {
                    GUILayout.Label("Falloff: " + BrushFalloff.Edited.Name, theme.Heading);
                    using (new EditingUi.ToolScope(enabled)) DrawFalloffEditor(theme);
                }
            }
            finally
            {
                if (scroll) GUILayout.EndScrollView();
                GUILayout.EndArea();
                toolbarPopupDrawing = false; GUI.enabled = before;
            }
            NoteToolbarTip(new Rect(0, 0, bounds.width, bounds.height));
        }

        private void DrawToolbarLayerList(UiTheme theme)
        {
            theme.PrepareLayerStyles();
            GUILayout.Label("Layers", theme.Heading);
            TexturePaintDocument current = document;
            // The row count was fixed at the start of this frame.
            for (int i = toolbarLayerRows - 1; i >= 0; i--)
            {
                TexturePaintLayer layer = current != null && i < current.Layers.Count ? current.Layers[i] : null;
                if (layer != null && layer.IsMask) continue; // By Claude (0.50.109): masks belong to their layer's row
                GUILayout.BeginHorizontal();
                if (GUILayout.Button(new GUIContent("", layer != null && !layer.Visible ? "Show this layer again." : "Hide this layer without deleting its paint."),
                    toolbarIconStyle, GUILayout.Width(32), GUILayout.Height(26)))
                { toolbarLayerRequest = 2; toolbarLayerIndex = i; }
                if (Event.current.type == EventType.Repaint)
                {
                    Rect eye = GUILayoutUtility.GetLastRect();
                    ToolbarDrawIcon(new Rect(eye.center.x - 11f, eye.center.y - 11f, 22f, 22f), layer == null || layer.Visible ? ToolbarGlyph.Eye : ToolbarGlyph.EyeHidden);
                }
                bool activeLayer = current != null && current.OwnerIndex(current.ActiveLayer) == i;
                if (GUILayout.Button(new GUIContent(layer == null ? string.Empty : layer.Name + (layer.Locked ? " · locked" : ""), "Make this the active layer: new paint goes here."),
                    activeLayer ? theme.SubTabSelected : theme.WrappedButton, GUILayout.Height(26), GUILayout.ExpandWidth(true)))
                { toolbarLayerRequest = 1; toolbarLayerIndex = i; }
                DrawLinkedLayerBadge(layer, theme);
                if (layer != null && !layer.IsOriginal) DrawLayerOriginBadges(layer, theme);
                GUILayout.EndHorizontal();
            }
            if (GUILayout.Button(new GUIContent("Add layer", AddLayerControlHint))) toolbarLayerRequest = 3;
            GUILayout.Label("Rename, lock, opacity and order are in the main window under Layers.", theme.MeshDetail);
        }

        // ---------------------------------------------------------------- main window pieces

        // Main window, while the toolbar is shown: one box instead of the editing switch.
        private void DrawToolbarNotice(UiTheme theme)
        {
            GUILayout.BeginHorizontal(theme.MeshPanel);
            Rect picture = GUILayoutUtility.GetRect(24, 24, GUILayout.Width(24), GUILayout.Height(24));
            if (Event.current.type == EventType.Repaint) ToolbarDrawIcon(picture, ToolbarGlyph.Detach);
            GUILayout.Label(new GUIContent("Paint tools are in the toolbar below", "Editing on or off, the tools, Undo and Redo are in the toolbar at the bottom of the screen. Dock back puts them in this window again."),
                theme.Heading, GUILayout.ExpandWidth(true));
            bool before = GUI.enabled; GUI.enabled = true;
            if (GUILayout.Button(new GUIContent("Dock back", "Put the paint tools back into this window and close the toolbar."),
                theme.SubTabSelected, GUILayout.Width(120), GUILayout.Height(26)))
                toolbarRequest = 2;
            GUI.enabled = before;
            GUILayout.EndHorizontal();
            GUILayout.Label(enabled ? "Hold Alt to move the camera. Clothing dynamic bones are paused while editing." : "Hold Alt to move the camera.");
        }

        private void DrawToolbarSectionNote(UiTheme theme)
        {
            if (tool == PathTool && document != null)
            {
                using (new EditingUi.ToolScope(enabled))
                {
                    DrawPathPanel(theme);
                    DrawPathBrushSettings(theme);
                }
                return;
            }
            GUILayout.Label("The paint tools are in the toolbar at the bottom of the screen. The options there change with the tool and texture, the same way they did here.", theme.MeshDetail);
        }

        private void DrawDetachButton(UiTheme theme)
        {
            GUILayout.BeginHorizontal(); // By Claude (0.45.0): next to Detach as a window
            DrawFloatButton(theme);
            bool before = GUI.enabled; GUI.enabled = true;
            if (GUILayout.Button(new GUIContent("Move paint tools to a toolbar (experimental)", // (experimental) By Claude (0.43.33)
                    "Show the paint tools in a toolbar at the bottom of the screen, so you can paint with less of the main window in the way. The main window can still be minimized on its own. Dock back returns them here."),
                theme.WrappedButton, GUILayout.Height(30)))
                toolbarRequest = 1;
            GUI.enabled = before;
            GUILayout.EndHorizontal();
        }

        // The explanation for a toolbar control appears in a small window near
        // the pointer, because the toolbar itself is too short to hold it.
        internal void DrawPaintToolbarExplanation(UiTheme theme)
        {
            if (toolbarVisible) UiExplanations.DrawFloatingTip(PaintToolbarTipWindowId,theme,toolbarTip,toolbarTipPoint);
        }

        private void EnsureToolbarStyles(UiTheme theme)
        {
            if (toolbarStyleTheme == theme && toolbarIconStyle != null) return;
            toolbarStyleTheme = theme;
            int normalSize = theme.Skin.button.fontSize > 0 ? theme.Skin.button.fontSize : (theme.Skin.font && theme.Skin.font.fontSize > 0 ? theme.Skin.font.fontSize : 13);
            toolbarIconStyle = ToolbarButtonStyle(theme.WrappedButton, ImagePosition.ImageOnly, 0);
            toolbarIconSelected = ToolbarButtonStyle(theme.SubTabSelected, ImagePosition.ImageOnly, 0);
            toolbarTextButton = ToolbarButtonStyle(theme.WrappedButton, ImagePosition.ImageLeft, 0);
            toolbarTextButton.padding = new RectOffset(4, 4, 2, 2);
            toolbarNameStyle = new GUIStyle(theme.Skin.label) { alignment = TextAnchor.MiddleLeft, wordWrap = false, clipping = TextClipping.Clip };
            toolbarCenterLabel = new GUIStyle(theme.Skin.label) { alignment = TextAnchor.MiddleCenter, wordWrap = false, clipping = TextClipping.Overflow, fontSize = Math.Max(8, normalSize - 3) };
            toolbarCenterLabel.padding = new RectOffset();
            toolbarToolLabel = new GUIStyle(toolbarCenterLabel) { fontSize = Math.Max(10, normalSize - 2) };
        }

        private static GUIStyle ToolbarButtonStyle(GUIStyle source, ImagePosition position, int fontSize)
        {
            var style = new GUIStyle(source) { imagePosition = position, wordWrap = false, alignment = TextAnchor.MiddleCenter, fixedHeight = 0, fixedWidth = 0, margin = new RectOffset(0, 0, 0, 0) };
            style.padding = position == ImagePosition.ImageAbove ? new RectOffset(2, 2, 5, 3) : new RectOffset(5, 5, 5, 5);
            style.clipping = TextClipping.Clip;
            if (fontSize > 0) style.fontSize = fontSize;
            return style;
        }
    }
}
