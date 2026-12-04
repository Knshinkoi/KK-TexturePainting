using System;
using System.Collections.Generic;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.84): the redesigned "3. Paint tools" section (from the approved mockup).
    // Tool tiles with icon, name and key in each tool's color; the controls grouped in cards
    // (brush, the tool's main settings, brush shape, stroke behavior, surface and engine);
    // the on/off options as chips; the main sliders in two columns. Every control keeps
    // its old behavior: the cards only regroup the existing drawing functions.
    internal sealed partial class TexturePaintingPanel
    {
        private float toolsWidth;
        private bool toolsTwoColumns = true, toolChips;

        internal static Color ToolAccent(int id)
        {
            switch (id)
            {
                case 0: return new Color(242 / 255f, 154 / 255f, 196 / 255f);
                case 1: return new Color(240 / 255f, 153 / 255f, 123 / 255f);
                case 4: return new Color(180 / 255f, 160 / 255f, 255 / 255f);
                case 5: return new Color(93 / 255f, 202 / 255f, 165 / 255f);
                case 2: return new Color(70 / 255f, 196 / 255f, 122 / 255f);
                case 3: return new Color(239 / 255f, 176 / 255f, 79 / 255f);
                case NormalsTool: return new Color(122 / 255f, 162 / 255f, 255 / 255f); // By Claude (0.46.0)
                case CloneTool: return new Color(196 / 255f, 222 / 255f, 110 / 255f); // By Claude (0.50.77)
                default: return new Color(82 / 255f, 214 / 255f, 231 / 255f);
            }
        }

        private static ToolbarGlyph ToolGlyph(int id)
        {
            switch (id)
            {
                case 0: return ToolbarGlyph.Paint;
                case 1: return ToolbarGlyph.Eraser;
                case 4: return ToolbarGlyph.Smear;
                case 5: return ToolbarGlyph.Blur;
                case 2: return ToolbarGlyph.Select;
                case 3: return ToolbarGlyph.Eyedropper;
                default: return ToolbarGlyph.Path;
            }
        }

        private static string ToolTitle(int id)
        {
            switch (id)
            {
                case 0: return "Paint"; case 1: return "Eraser"; case 4: return "Smear"; case 5: return "Blur";
                case 2: return "Select area"; case 3: return "Eyedropper"; case NormalsTool: return "Normals"; case CloneTool: return "Clone"; default: return "Path tool";
            }
        }

        private static readonly GUIContent CloneToolContent = new GUIContent("Clone   C", "Paint with texture copied from another spot. Ctrl+click the spot to copy from (on the model or in 2D view), then paint where it should go. Hides logos, stains and seams by painting the fabric next to them over them, extends patterns, or copies a detail. Works across checked meshes. Uses the brush size, opacity, flow and softness. Undo removes each stroke.");

        private void DrawPaintTools(UiTheme theme, bool uvChoiceAllowed)
        {
            theme.PrepareToolStyles();
            // Width from the window, never measured from this section (see 0.43.81).
            if (Event.current.type == EventType.Layout)
            {
                toolsWidth = Mathf.Max(0, workChooserWidth - 96 - 24);
                toolsTwoColumns = toolsWidth >= 420;
            }
            DrawToolChoice(theme);
            if (BakeDecisionPending) GUILayout.Label(FinishBakeFirst, theme.MeshDetail);
            using (new EditingUi.ToolScope(!BakeDecisionPending))
                DrawPaintToolOptions(theme, uvChoiceAllowed && !BakeDecisionPending);
        }

        private void DrawPaintToolOptions(UiTheme theme, bool uvChoiceAllowed)
        {
            DrawClearAllSelections(theme); // By Claude (0.50.113)
            Color accent = ToolAccent(tool);
            bool brushTool = BrushLikeTool;
            if (brushTool || tool == PathTool)
            {
                GUILayout.BeginVertical(theme.ToolCard(0, accent));
                DrawBrushSelector(theme);
                GUILayout.EndVertical();
            }
            if (!DragPainting) DrawPatternFill(theme); // By Claude (0.43.54): Seamless / Relief pattern fill (Paint tool)

            if (tool == PathTool)
            {
                GUILayout.BeginVertical(theme.ToolCard(0, accent));
                GUILayout.Label("Path", theme.ToolTitle(accent));
                DrawTextureChannelOptions(theme);
                DrawPathPanel(theme);
                DrawMirror(theme);
                GUILayout.EndVertical();
                GUILayout.BeginVertical(theme.ToolCard(1, accent));
                GUILayout.Label("Brush used along the path", theme.ToolTitle(accent));
                DrawPathBrushSettings(theme);
                GUILayout.EndVertical();
                return;
            }

            if (DragPainting)
            {
                GUILayout.BeginVertical(theme.ToolCard(1, accent));
                GUILayout.Label("Drag paint", theme.ToolTitle(accent));
                DrawTextureChannelOptions(theme);
                if (!PaintingMask) DrawPaintColorChoice(theme);
                PairBegin();
                DrawOpacitySlider(theme, "Stroke opacity");
                PairNext();
                DrawSoftnessSlider(theme, "Softness", false);
                PairEnd();
                GUILayout.Label("Drag a box on the model or the 2D texture. Release to paint. Esc cancels.", theme.MeshDetail);
                GUILayout.EndVertical();

                GUILayout.BeginVertical(theme.ToolCard(2, accent));
                GUILayout.Label("Stroke behavior", theme.ToolTitle(accent));
                DrawLiningChip(theme, accent);
                if (PaintAcrossCheckedMeshes)
                {
                    DrawMultiSelectionStatus(theme, accent);
                    DrawCheckedAlphaToggle();
                }
                else
                {
                    DrawColorSelectionRestriction(theme);
                    DrawFaceSelection(theme);
                }
                DrawContactPair(theme);
                GUILayout.EndVertical();
            }
            else if (brushTool)
            {
                GUILayout.BeginVertical(theme.ToolCard(1, accent));
                GUILayout.Label(ToolTitle(tool), theme.ToolTitle(accent));
                DrawTextureChannelOptions(theme);
                if (tool == CloneTool) DrawCloneOptions(theme); else DrawPaintColorChoice(theme); // By Claude (0.50.77)
                PairBegin();
                DrawBrushSizeSlider(theme, "Brush size");
                PairNext();
                DrawOpacitySlider(theme, tool == 4 ? "Smear strength" : tool == 5 ? "Blur strength" : "Stroke opacity");
                PairEnd();
                PairBegin();
                if (tool == 5) DrawBlurAmountSlider(theme); // By Claude (0.43.55)
                else if (tool != 4) DrawFlowSlider(theme, "Flow");
                else DrawSoftnessSlider(theme, "Softness", false);
                PairNext();
                if (tool != 4) DrawSoftnessSlider(theme, "Softness", false);
                PairEnd();
                DrawToolNote(theme);
                GUILayout.EndVertical();

                GUILayout.BeginVertical(theme.ToolCard(2, accent));
                GUILayout.Label("Brush shape", theme.ToolTitle(accent));
                toolChips = true;
                try { DrawBrushSettings(theme); } finally { toolChips = false; }
                GUILayout.EndVertical();

                GUILayout.BeginVertical(theme.ToolCard(2, accent));
                GUILayout.Label("Stroke behavior", theme.ToolTitle(accent));
                DrawStrokeChips(theme, accent);
                if (tool == CloneTool && CloneMainColor && cloneHeal) DrawHealSettings(theme);
                DrawSprayOptions(theme); // By Claude (0.43.96)
                toolChips = true;
                try { DrawPenPressure(theme); DrawWrapOptions(theme); } finally { toolChips = false; }
                if (PaintAcrossCheckedMeshes)
                {
                    DrawMultiSelectionStatus(theme, accent); // By Claude (0.43.87)
                    DrawMultiCoverageOptions();
                    DrawContactPair(theme);
                }
                else
                {
                    DrawColorSelectionRestriction(theme);
                    DrawContactPair(theme);
                    if (!PickingSelectionColor) DrawFaceSelection(theme);
                }
                GUILayout.EndVertical();
            }
            else if (tool == 2)
            {
                GUILayout.BeginVertical(theme.ToolCard(0, accent));
                GUILayout.Label("How to select", theme.ToolTitle(accent));
                DrawTextureChannelOptions(theme);
                if (PaintAcrossCheckedMeshes) DrawMultiSelectOptions(theme, accent); // By Claude (0.43.88)
                else DrawTextureSelectionOptions(theme);
                if (selectionMethod == 0 && !SelectingBrushBox) DrawBrushSizeSlider(theme, "Brush size");
                if (!PaintAcrossCheckedMeshes)
                {
                    if (PickingSelectionColor) DrawColorSelectionRestriction(theme);
                    else DrawFaceSelection(theme);
                }
                GUILayout.EndVertical();
                DrawSavedSelections(theme, accent); // By Claude (0.50.0)
                if (FillAcrossCheckedMaterials && !IsNormalTarget)
                {
                    GUILayout.BeginVertical(theme.ToolCard(1, accent));
                    GUILayout.Label("Fill the selected areas", theme.ToolTitle(accent));
                    DrawMultiFill(theme);
                    GUILayout.EndVertical();
                }
                else if (!PaintAcrossCheckedMeshes)
                {
                    GUILayout.BeginVertical(theme.ToolCard(1, accent));
                    GUILayout.Label(IsNormalTarget ? "Color" : "Fill the selection", theme.ToolTitle(accent));
                    DrawPaintColorChoice(theme);
                    if (!IsNormalTarget) DrawFillAction(theme);
                    GUILayout.EndVertical();
                }
                GUILayout.BeginVertical(theme.ToolCard(2, accent));
                GUILayout.Label("Brush reach", theme.ToolTitle(accent));
                if (PaintAcrossCheckedMeshes) DrawMultiCoverageOptions();
                DrawContactPair(theme);
                GUILayout.EndVertical();
            }
            else if (tool == NormalsTool) DrawNormalsPanel(theme, accent); // By Claude (0.46.0)
            else // Eyedropper
            {
                GUILayout.BeginVertical(theme.ToolCard(0, accent));
                GUILayout.Label("Picked color", theme.ToolTitle(accent));
                DrawToolNote(theme);
                DrawTextureChannelOptions(theme);
                DrawPaintColorChoice(theme);
                if (PaintAcrossCheckedMeshes) DrawMultiCoverageOptions();
                GUILayout.EndVertical();
            }

            GUILayout.BeginVertical(theme.ToolCard(2, accent));
            GUILayout.Label(PaintAcrossCheckedMeshes ? "Mirror and engine" : "Surface and engine", theme.ToolTitle(accent));
            if (PaintAcrossCheckedMeshes)
            {
                DrawMirror(theme); // By Claude (0.50.2): mirror painting across several meshes
                DrawGpuOptions(theme);
                DrawMultiStatus(theme);
            }
            else
            {
                // The UV choice is also useful while painting is off.
                bool toolsEnabled = GUI.enabled;
                GUI.enabled = uvChoiceAllowed;
                try { DrawUvChannelChoice(theme); }
                finally { GUI.enabled = toolsEnabled; }
                DrawMirror(theme);
                DrawGpuOptions(theme);
            }
            GUILayout.EndVertical();
        }

        private void DrawTextureChannelOptions(UiTheme theme)
        {
            if (HasPaintChannelChoice(mode)) DrawChannelChoice(theme);
            if (mode == 1) DrawAlphaUnlock();
        }

        // Two columns (one when narrow); each column stretches into the space left.
        private void PairBegin()
        {
            if (!toolsTwoColumns) return;
            GUILayout.BeginHorizontal();
            GUILayout.BeginVertical(GUILayout.MinWidth(Mathf.Floor((toolsWidth - 14) / 2)), GUILayout.ExpandWidth(true));
        }
        private void PairNext()
        {
            if (!toolsTwoColumns) return;
            GUILayout.EndVertical();
            GUILayout.Space(14);
            GUILayout.BeginVertical(GUILayout.MinWidth(Mathf.Floor((toolsWidth - 14) / 2)), GUILayout.ExpandWidth(true));
        }
        private void PairEnd()
        {
            if (!toolsTwoColumns) return;
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();
        }

        private void DrawContactPair(UiTheme theme)
        {
            DrawLining(theme);
            PairBegin();
            DrawBodyContactSlider(theme);
            PairNext();
            DrawMeshContactSlider(theme);
            PairEnd();
        }

        private bool Chip(bool value, string text, string tooltip, UiTheme theme, Color accent)
        {
            return GUILayout.Toggle(value, new GUIContent(" " + text, value ? theme.IconChipOn : theme.IconChipOff, tooltip), theme.ToolChip(accent), GUILayout.ExpandWidth(false));
        }

        private static readonly GUIContent[][] HealBlendChoices = {
            new GUIContent[] {
                new GUIContent("Normal", "Paint the healed color directly."),
                new GUIContent("Multiply", "Darken the destination with the healed color."),
                new GUIContent("Screen", "Lighten the destination with the healed color."),
                new GUIContent("Overlay", "Add strong contrast using the light and dark parts of the destination.")
            }, new GUIContent[] {
                new GUIContent("Soft light", "Add gentle light and shade using the healed color."),
                new GUIContent("Darken", "Keep the darker value from the healed color and the destination in each color channel."),
                new GUIContent("Lighten", "Keep the lighter value from the healed color and the destination in each color channel."),
                new GUIContent("Add", "Add the healed color to the destination for a brighter result.")
            }
        };

        private void DrawHealSettings(UiTheme theme)
        {
            GUILayout.Label(new GUIContent("Heal blend", "Choose how the healed pixels mix with the color already visible where you paint. This applies to new strokes."), theme.LayerSliderLabel);
            for (int row = 0; row < HealBlendChoices.Length; row++)
            {
                int selected = healBlend / 4 == row ? healBlend % 4 : -1;
                int picked = GUILayout.Toolbar(selected, HealBlendChoices[row]);
                if (picked >= 0 && picked != selected) healBlend = row * 4 + picked;
            }
            // By Claude (0.50.109): the same slider as the rest of the Paint tools card.
            healColorMatch = PaintSlider("Destination color match", healColorMatch * 100f, 0f, 100f, "%",
                "At 0% the copied detail keeps its source color. Increase this to match the color around the destination brush edge. The blend mode is applied afterward.", theme, false) / 100f;
        }

        // The stroke switches as chips, in rows that fit the window.
        private void DrawStrokeChips(UiTheme theme, Color accent)
        {
            int perRow = toolsWidth >= 560 || toolsWidth <= 0 ? 3 : 2, shown = 0;
            GUILayout.BeginHorizontal();
            Action next = delegate
            {
                shown++;
                if (shown % perRow == 0) { GUILayout.FlexibleSpace(); GUILayout.EndHorizontal(); GUILayout.BeginHorizontal(); }
            };
            if (brushShape == null)
            {
                bool smooth = Chip(PaintEdgePreferences.Smooth, "Smooth edges", "Blend the round brush edge across about one texture pixel. Turn off for a sharper edge. Fine round strokes on the model keep the brush width and use partial coverage where texture pixels are larger than the brush radius.", theme, accent);
                if (smooth != PaintEdgePreferences.Smooth) PaintEdgePreferences.Smooth = smooth;
                next();
            }
            wrapSurface = Chip(wrapSurface, "Wrap around surface", "Follow connected grooves and curves with round or image brushes, so the paint keeps going around folds and curved parts. More settings appear below while it is on. Starts off each game session.", theme, accent);
            next();
            bool pen = Chip(PenPressure.Enabled, "Pen pressure", "With a drawing tablet, pressing harder makes the brush bigger or stronger. A mouse always paints at full strength. Turn this off if your tablet behaves oddly.", theme, accent);
            if (pen != PenPressure.Enabled) { PenPressure.Enabled = pen; PenPressure.MarkChanged(); PenPressure.SetListening(pen && active); }
            next();
            stabilized = Chip(stabilized, "Steady strokes", "Smooth out a shaky hand: the stroke follows the pointer a little behind it.", theme, accent);
            next();
            bool line = Chip(straight, "Straight lines", "Paint straight lines from where the stroke started.", theme, accent);
            if (line != straight) { straight = line; if (line) sprayOn = false; }
            next();
            if (tool == CloneTool && CloneMainColor)
            {
                cloneHeal = Chip(cloneHeal, "Heal", "Copy the detail of the source and match the color around the edge of your brush. For a logo, make the brush wide enough to reach clean fabric around it.", theme, accent);
                next();
            }
            // By Claude (0.43.96): Spray, for Paint and Eraser.
            if (tool == 0 || tool == 1)
            {
                bool spray = Chip(sprayOn, "Spray", "Hold the click to keep spraying small copies of the current brush (any shape) at random spots inside the brush circle, like a spray can. Holding still keeps adding dots; moving sprays along the way. The Spray settings appear below. Turns Straight lines off.", theme, accent);
                if (spray != sprayOn) { sprayOn = spray; if (spray) straight = false; }
                next();
            }
            if (DrawLiningChip(theme, accent)) next(); // By Claude (0.50.94)
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
        }

        // The tool row as tiles: icon, name and key, in each tool's color.
        private void DrawToolChoice(UiTheme theme)
        {
            var ids = new List<int>(); var labels = new List<GUIContent>();
            if (PaintAcrossCheckedMeshes)
            {
                // By Claude (0.43.49): Eyedropper too (not for normal maps, as in single-mesh painting).
                for (int i = 0; i < MultiTools.Length; i++)
                {
                    if (IsNormalTarget && MultiToolIds[i] == 3) continue;
                    ids.Add(MultiToolIds[i]); labels.Add(MultiTools[i]);
                }
                // By Claude (0.43.88): Select area across the checked meshes (after Blur, as in normal painting).
                // Also for normal maps, with the geometry-based selection methods.
                {
                    int at = ids.IndexOf(5) + 1;
                    ids.Insert(at, 2);
                    labels.Insert(at, new GUIContent("Select area   S", IsNormalTarget ?
                        "Brush-select an area or select faces or UV islands on the checked meshes. Relief stays inside the selected areas and faces." :
                        "Brush-select an area, select faces or UV islands, or select by color. Painting stays inside the active selection on each checked mesh."));
                }
            }
            else
            {
                int[] order = { 0, 1, 4, 5, 2, 3 }; // By Claude (0.43.55): Blur after Smear
                GUIContent[] names = { new GUIContent("Paint   Q"), new GUIContent("Eraser   W"), new GUIContent("Smear   E"), new GUIContent("Blur   A"), SelectAreaToolContent(), new GUIContent("Eyedropper   D") };
                for (int i = 0; i < order.Length; i++)
                {
                    if (IsNormalTarget && order[i] == 3) continue;
                    ids.Add(order[i]); labels.Add(names[i]);
                }
            }
            if (PathToolAvailable) { ids.Add(PathTool); labels.Add(new GUIContent("Path tool   Z", "Click points on the model to draw straight lines between them, and drag the small diamond in the middle of a line to bend it into a curve. Then paint along the path or select the area inside it.")); }
            // By Claude (0.46.0): Normals (paint the direction surfaces face; body and face).
            if (NormalsToolAvailable) { ids.Add(NormalsTool); labels.Add(new GUIContent("Normals   X", "Paint the direction a surface faces to change how light falls on it. Paint on the 3D model. In multi-mesh editing, the brush works on the checked meshes and materials. Save your project to reopen the edits, or send them to the character to keep them after closing the project.")); }
            // By Claude (0.50.78): Clone is the last tile, right of Normals (user request).
            if (CloneToolAvailable) { ids.Add(CloneTool); labels.Add(CloneToolContent); }
            if (!ids.Contains(tool) || (IsNormalTarget && tool == 3)) tool = ids[0];
            GUILayout.BeginHorizontal();
            for (int i = 0; i < ids.Count; i++)
            {
                int id = ids[i];
                bool on = tool == id;
                // Select area lights up in its green while a selection limits painting (as before).
                bool lit = on || (id == 2 && AnySelectionLimitsPainting);
                Color accent = ToolAccent(id);
                string text = labels[i].text.Replace("✓  ", "");
                int split = text.LastIndexOf("   ", StringComparison.Ordinal);
                string name = split > 0 ? text.Substring(0, split) : text, key = split > 0 ? text.Substring(split + 3).Trim() : "";
                if (name == "Select area") name = "Select";
                if (name == "Path tool") name = "Path";
                string tip = !string.IsNullOrEmpty(labels[i].tooltip) ? labels[i].tooltip : UiExplanations.Content(labels[i]).tooltip;
                Rect tile = GUILayoutUtility.GetRect(48, 54, GUILayout.ExpandWidth(true));
                tile.x += 2; tile.width -= 4;
                if (GUI.Button(tile, new GUIContent("", tip), GUIStyle.none) && !on) tool = id;
                if (Event.current.type == EventType.Repaint)
                {
                    GUIStyle style = theme.ToolTile(accent, lit);
                    bool hover = tile.Contains(Event.current.mousePosition);
                    style.Draw(tile, hover, false, false, false);
                    Color before = GUI.color;
                    GUI.color = GUI.enabled ? Color.white : new Color(1, 1, 1, .45f);
                    Texture2D icon = id == NormalsTool ? theme.NormalsIcon() : id == CloneTool ? theme.CloneIcon() : ToolCursorBadge.ToolbarIcon(ToolGlyph(id)); // By Claude (0.46.0, 0.50.77)
                    if (icon) GUI.DrawTexture(new Rect(tile.center.x - 11, tile.y + 5, 22, 22), icon, ScaleMode.ScaleToFit);
                    GUI.color = before;
                    GUIStyle label = ToolTileLabel(on, accent);
                    ScaledWindowControls.Label(new Rect(tile.x, tile.y + 27, tile.width, 14), name, label);
                    if (key.Length > 0) ScaledWindowControls.Label(new Rect(tile.x, tile.y + 40, tile.width, 12), key, ToolTileKey);
                }
            }
            if (IsNormalTarget && !PaintAcrossCheckedMeshes)
            {
                bool available = GUI.enabled; GUI.enabled = false;
                GUILayout.Button(new GUIContent("Eyedropper", "Normal maps store directions, not paint colors. Use Strengthen detail or Weaken detail to adjust the existing relief."), GUILayout.Height(54));
                GUI.enabled = available;
            }
            GUILayout.EndHorizontal();
        }

        private GUIStyle toolTileLabel, toolTileLabelOn, toolTileKey;
        private GUIStyle ToolTileLabel(bool on, Color accent)
        {
            if (toolTileLabel == null)
            {
                toolTileLabel = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, wordWrap = false, clipping = TextClipping.Clip, padding = new RectOffset(), margin = new RectOffset() };
                toolTileLabel.fontSize = Mathf.Max(10, (GUI.skin.label.fontSize > 0 ? GUI.skin.label.fontSize : 13) - 1);
                toolTileLabel.normal.textColor = new Color(.80f, .84f, .90f);
                toolTileLabelOn = new GUIStyle(toolTileLabel) { fontStyle = FontStyle.Bold };
                toolTileLabelOn.normal.textColor = Color.white;
            }
            return on ? toolTileLabelOn : toolTileLabel;
        }
        private GUIStyle ToolTileKey
        {
            get
            {
                if (toolTileKey == null)
                {
                    toolTileKey = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, wordWrap = false, padding = new RectOffset(), margin = new RectOffset() };
                    toolTileKey.fontSize = Mathf.Max(9, (GUI.skin.label.fontSize > 0 ? GUI.skin.label.fontSize : 13) - 3);
                    toolTileKey.normal.textColor = new Color(.6f, .65f, .72f);
                }
                return toolTileKey;
            }
        }
    }
}
