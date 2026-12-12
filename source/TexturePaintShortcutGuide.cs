using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.67): "Shortcut guide" replaces the old Painting guide text. Every
    // keyboard and mouse shortcut of texture painting, grouped, as a two-column table
    // (what to press | what it does). Plain labels: rows are drawn with Unity's own
    // layout so they do not pick up unrelated hover explanations.
    internal sealed partial class TexturePaintingPanel
    {
        private GUIStyle shortcutKeyStyle, shortcutTextStyle, shortcutGroupStyle, shortcutNoteStyle;
        private bool allShortcuts;
        private static readonly string[] ShortcutViews = { "Current tool", "All shortcuts" };
        private const string MainPaintShortcutHint = "Switch between Paint color and Paint transparency on the Main texture. Each further quick tap switches back. Uses the Paint tool.";

        private void DrawShortcutFoldout(UiTheme theme)
        {
            if (GUILayout.Button(new GUIContent((showHelp ? "▼  " : "▶  ") + "Shortcut guide", "Show shortcuts for the current tool, or browse the full guide."))) showHelp = !showHelp;
            if (showHelp) DrawShortcutGuide(theme);
        }

        private void EnsureShortcutStyles(UiTheme theme)
        {
            if (shortcutKeyStyle != null) return;
            shortcutKeyStyle = new GUIStyle(theme.MeshDetail) { richText = true, wordWrap = true, fontStyle = FontStyle.Bold };
            shortcutKeyStyle.normal.textColor = new Color(1f, .62f, .18f, 1f);
            shortcutTextStyle = new GUIStyle(theme.MeshDetail) { richText = true, wordWrap = true };
            shortcutGroupStyle = new GUIStyle(theme.MeshDetail) { fontStyle = FontStyle.Bold, wordWrap = true };
            shortcutGroupStyle.normal.textColor = new Color(.62f, .86f, 1f, 1f);
            shortcutGroupStyle.margin = new RectOffset(4, 4, 10, 2);
            shortcutNoteStyle = new GUIStyle(theme.MeshDetail) { wordWrap = true, fontStyle = FontStyle.Italic };
        }

        private void ShortcutGroup(string title, string note)
        {
            UnityEngine.GUILayout.Label(title, shortcutGroupStyle);
            if (note != null) UnityEngine.GUILayout.Label(note, shortcutNoteStyle);
        }

        private void ShortcutRow(string keys, string action)
        {
            UnityEngine.GUILayout.BeginHorizontal();
            UnityEngine.GUILayout.Label(keys, shortcutKeyStyle, UnityEngine.GUILayout.Width(Mathf.Clamp(workChooserWidth * .31f, 95f, 250f)));
            UnityEngine.GUILayout.Label(action, shortcutTextStyle);
            UnityEngine.GUILayout.EndHorizontal();
        }

        private void DrawCurrentShortcuts()
        {
            if (UvEditing)
            {
                ShortcutGroup(uvPickIsland ? "UV editor · Islands" : "UV editor · Vertices", null);
                if (uvPickIsland)
                {
                    ShortcutRow("Hover over the model", "Highlight the UV island in both views");
                    ShortcutRow("Click the model or a vertex in 2D", "Select its entire UV island");
                }
                else
                {
                    ShortcutRow("Click a vertex or drag from empty space", "Select vertices");
                    ShortcutRow("Ctrl + click / Ctrl + box", "Toggle a vertex / add vertices");
                    ShortcutRow("Shift + click or box", "Remove vertices from the selection");
                }
                ShortcutRow("Backspace", "Cancel the current UV drag");
                ShortcutRow(PaintUndoShortcut.GuideKeys + " / Ctrl + Y", "Undo / redo UV edits");
            }
            else if (Placing) DrawPlacementShortcuts();
            else if (PlacingGridStart) // By Claude (0.50.213)
            {
                ShortcutGroup("Placing the grid start", null);
                ShortcutRow("Click the model", "Put a corner of a grid cell there (the middle of a hexagon)");
                ShortcutRow("Backspace", "Stop placing");
            }
            else if (BrushEditorOpen)
            {
                ShortcutGroup("Brush editor", null);
                ShortcutRow(PaintUndoShortcut.GuideKeys + " / Ctrl + Y", "Undo / redo brush edits");
                if (editorTab != 1) ShortcutRow("Left Shift + scroll wheel", editorTab == 2 ? "Brush size" : "Warp size");
                return;
            }
            else if (!enabled)
            {
                ShortcutGroup(ToolTitle(tool), "Turn editing on to use the painting shortcuts.");
            }
            else
            {
                ShortcutGroup(ToolTitle(tool), null);
                if (tool == 0) ShortcutRow("Q twice within one second", "Freehand with the round brush");
                if (mode == 0 && (tool == 0 || tool == 1)) ShortcutRow("W twice within one second", MainPaintShortcutHint);
                if (tool == CloneTool)
                {
                    bool model = HasModelCloneSource();
                    bool canvas = clonePinInTexture && clonePinDocument == document && document != null;
                    if (pickingCloneSource) ShortcutRow("Click", "Choose the source on the model or in the 2D view");
                    else if (model || canvas)
                        ShortcutRow("Drag to clone", model && canvas ? "Copy on the model or in the 2D view" : model ? "Copy on the model" : "Copy in the 2D view");
                    string sourceHint = model || canvas ? "Choose a new source" : "Choose the spot to copy from on the model or in the 2D view";
                    if (cloneLayerOnly) sourceHint = "Pick a spot on the selected layer. You can then paint onto another layer.";
                    ShortcutRow("Ctrl + click", sourceHint);
                }
                else if (tool == PathTool) DrawPathShortcuts();
                else if (tool == 2)
                {
                    if (SelectingBrushBox)
                    {
                        ShortcutRow("Drag a box", "Replace the pixel selection");
                        ShortcutRow("Ctrl / Shift + drag", "Add pixels to / remove pixels from the selection");
                    }
                    else if (selectionMethod == 0) ShortcutRow("Shift + start dragging", "Switch between adding and erasing the brush selection");
                    else if (selectionMethod == 2)
                    {
                        ShortcutRow("Click a color", "Select matching pixels, or remove them if already selected");
                        ShortcutRow("Ctrl + click / Shift + click", "Add to / remove from the color selection");
                    }
                    else
                    {
                        ShortcutRow("Click or drag a box", SelectingUvIslands ? "Select UV islands" : "Select mesh faces");
                        ShortcutRow("Ctrl / Shift while selecting", "Add to / remove from the selection");
                    }
                }
                else if (tool == NormalsTool)
                {
                    ShortcutRow(normalsPickArmed && normalsMode == 0 && normalsSource == 1 ? "Click on the model" : "Drag on the model",
                        normalsPickArmed && normalsMode == 0 && normalsSource == 1 ? "Pick a surface direction" : "Brush the mesh normals");
                    if (normalsMode == 0 && normalsSource == 1 && normalsHasPicked)
                        ShortcutRow("Drag the arrow tip", "Aim the picked direction");
                    if (normalsMode == 0 && normalsSource == SpherizeSource)
                        ShortcutRow("Drag the centre dot / a ring", "Move / rotate the sphere");
                }
                else if (tool == 3)
                {
                    ShortcutRow("Click in 3D", eyedropperScreenColorOnly
                        ? "Pick the displayed color, including lighting"
                        : "Pick the texture color on a painting target or the displayed color elsewhere");
                    ShortcutRow("Click the 2D canvas", "Pick the texture color or channel value under the pointer");
                }
                else if (DrawingMode) ShortcutRow("Left mouse", DrawingHelp);
                else if (Spraying) ShortcutRow("Hold left mouse", "Spray dots inside the brush circle, even when the pointer stays still");
                else ShortcutRow("Left drag", "Apply the current brush on the model or in the 2D view");

                if (tool == NormalsTool)
                    ShortcutRow("Wheel on model", "Change brush size");
                else if (!SolidDrawing && (BrushAdjustTool || (tool == 2 && selectionMethod == 0 && !SelectingBrushBox)))
                    ShortcutRow("Wheel on model / Shift + wheel in 2D", "Change brush size");
                if (BrushAdjustTool)
                {
                    ShortcutRow("Right drag horizontally", tool == 4 ? "Smear strength" : tool == 5 ? "Blur strength" : "Stroke opacity");
                    if (BrushUsesSoftness) ShortcutRow("Right drag vertically", "Softness");
                    if (!SolidDrawing && tool != 4 && tool != 5) ShortcutRow("Hold right button + wheel", "Flow");
                }
                string action = ContextualBrushSettingName;
                if (action != null)
                {
                    ShortcutRow("Middle drag vertically on model", action);
                    ShortcutRow("Left Shift + middle drag vertically in 2D", action);
                }
                if (QuickColorAvailable) ShortcutRow("Double middle-click", "Open the current color or mask picker at the pointer");
                if (tool != PathTool) ShortcutRow(PaintUndoShortcut.GuideKeys + " / Ctrl + Y", tool == NormalsTool ? "Undo / redo normal edits" : "Undo / redo edits");
                ShortcutRow("F / V", "Select the layer above / below"); // By Claude (0.50.109)
                ShortcutRow("Hold Left Alt", "Move the game camera");
            }
            ShortcutGroup("2D navigation", null);
            ShortcutRow("Left Alt + wheel", "Zoom the texture view");
            ShortcutRow("Middle drag", "Pan the texture view");
        }

        private void DrawShortcutGuide(UiTheme theme)
        {
            EnsureShortcutStyles(theme);
            GUILayout.BeginVertical(theme.OptionPanel);
            allShortcuts = GUILayout.Toolbar(allShortcuts ? 1 : 0, ShortcutViews) == 1;
            if (!allShortcuts)
            {
                DrawCurrentShortcuts();
                GUILayout.EndVertical();
                return;
            }

            ShortcutGroup("Tools", "Press with the pointer over the model, the 2D view or this window (not while typing in a text box).");
            ShortcutRow("Q", "Paint");
            ShortcutRow("Q twice within one second", "Freehand with the round brush");
            ShortcutRow("W", "Eraser");
            ShortcutRow("W twice within one second", MainPaintShortcutHint);
            ShortcutRow("E", "Smear");
            ShortcutRow("A", "Blur");
            ShortcutRow("S", "Select area"); // By Claude (0.43.89): every method works across meshes
            ShortcutRow("D", "Eyedropper");
            ShortcutRow("Z", "Path tool");
            ShortcutRow("X", "Normals (paint the direction surfaces face)"); // By Claude (0.46.0)
            ShortcutRow("C", "Clone (paint with texture copied from another spot)"); // By Claude (0.50.77)
            ShortcutRow("Ctrl + click", "With Clone: set the spot to copy from (model or 2D view)");

            ShortcutGroup("Layers", "Press with the pointer over the model, the 2D view or this window (not while typing in a text box)."); // By Claude (0.50.109)
            ShortcutRow("F", "Select the layer above (its name shows at the bottom of the screen)");
            ShortcutRow("V", "Select the layer below");
            ShortcutRow("F / V with layer linking on", "Step through linked layers that have a match on another checked mesh.");

            ShortcutGroup("Undo", null);
            ShortcutRow(PaintUndoShortcut.GuideKeys, "Undo"); // By Claude (0.50.211): the chosen Undo shortcut
            ShortcutRow("Ctrl + Y", "Redo");

            ShortcutGroup("Brush size", null);
            ShortcutRow("Mouse wheel", "Over the model: bigger or smaller brush");
            ShortcutRow("Shift + mouse wheel", "Over the 2D view: bigger or smaller brush");

            ShortcutGroup("Slider shortcuts", "Hold the button and move the mouse; the pointer stays in place. The first clear movement picks the slider until you let go.");
            ShortcutRow("Hold right click + move the mouse horizontally", "Stroke opacity  (Smear strength / Blur strength with those tools)");
            ShortcutRow("Hold right click + move the mouse vertically", "Softness");
            ShortcutRow("Hold right click + scroll the wheel", "Flow  (not used by Smear and Blur)");
            ShortcutRow("Hold middle click + move the mouse vertically", "Depends on the tool and texture:\n• Blur: Blur amount\n• Normal map, Paint: Relief strength\n• Main texture with transparency: Target opacity\n• Alpha mask: Mask visibility");
            ShortcutRow("In the 2D view", "Hold Left Shift as well for the middle-click shortcut.");
            UnityEngine.GUILayout.Label("Right-click shortcuts work with Paint, Eraser, Smear, Blur and Clone.", shortcutNoteStyle);

            ShortcutGroup("Camera and 2D view", null);
            ShortcutRow("Hold Left Alt", "Move the game camera (painting pauses while held)");
            ShortcutRow("Left Alt + mouse wheel", "2D view: zoom");
            ShortcutRow("Double middle-click", "Click twice within one second over the model or the 2D image to open the current paint color or mask value at the pointer. Click outside the picker to close it.");
            ShortcutRow("Middle click + drag", "2D view: pan");

            ShortcutGroup("Path tool (Z)", null);
            DrawPathShortcuts();

            ShortcutGroup("Select area (S)", null);
            ShortcutRow("Shift + start dragging", "Brush selection: switch between painting and erasing the area");
            ShortcutRow("Click or drag a box", "Drag selection, Faces or UV islands: replace the selection");
            ShortcutRow("Ctrl + click or drag a box", "Add pixels, faces or UV islands to the selection");
            ShortcutRow("Shift + click or drag a box", "Remove pixels, faces or UV islands from the selection");
            ShortcutRow("Click a color", "Select matching pixels, or remove them if already selected");
            ShortcutRow("Ctrl + click a color", "Add to the color selection");
            ShortcutRow("Shift + click a color", "Remove from the color selection");

            DrawPlacementShortcuts();

            ShortcutGroup("UV editor (one mesh)", null);
            ShortcutRow("Ctrl + click a corner", "Toggle that vertex in the selection");
            ShortcutRow("Shift + click a corner", "Remove it from the selection");
            ShortcutRow("Backspace", "Cancel the current drag");
            ShortcutRow(PaintUndoShortcut.GuideKeys + " / Ctrl + Y", "Undo / redo UV changes");

            ShortcutGroup("Brush editor", null);
            ShortcutRow(PaintUndoShortcut.GuideKeys + " / Ctrl + Y", "Undo / redo brush edits (drawing, warp, clear, text or image)");
            ShortcutRow("Shift + mouse wheel", "Draw / erase / warp size");

            ShortcutGroup("Anywhere", null);
            ShortcutRow("Backspace", "Close an open color picker");
            UnityEngine.GUILayout.Label("While this window is open, other plugins' shortcuts on these keys are paused (setting: HoldBackOtherPluginShortcuts).", shortcutNoteStyle);
            GUILayout.EndVertical();
        }

        private void DrawPathShortcuts()
        {
            ShortcutRow("Click the model", "Add a point");
            ShortcutRow("Drag a point or diamond", "Move the point, or bend its line");
            ShortcutRow("Click the first point", "Close the path");
            ShortcutRow("Shift + click a point", "Delete the point");
            ShortcutRow("Shift + click a diamond", "Straighten its line");
            ShortcutRow("Backspace", "Remove the last point");
            ShortcutRow(PaintUndoShortcut.GuideKeys + " / Ctrl + Y", "Undo / redo path changes (after Stroke path, " + PaintUndoShortcut.GuideKeys + " undoes the stroke first)");
        }

        private void DrawPlacementShortcuts()
        {
            if (Projecting) // By Claude (0.50.167)
            {
                ShortcutGroup("Projecting an image onto the model", null);
                ShortcutRow("Drag the image on the model", "Move it (with the Select tool: drag its round center)");
                ShortcutRow("Drag a corner", "Resize; Shift keeps proportions");
                ShortcutRow("Drag the round handle", "Rotate; Shift snaps to 15° steps");
                ShortcutRow("Hold Left Alt", "Move the camera; the image stays on the model");
                ShortcutRow("Enter", "Place on new layers");
                ShortcutRow("Backspace", "Cancel");
                ShortcutRow("S", "Select area, to change the selection while placing");
                return;
            }
            ShortcutGroup("Placing an image", null);
            ShortcutRow("Enter", "Apply the placement");
            ShortcutRow("Backspace", "Cancel");
            ShortcutRow("Shift + drag a corner", "Resize and keep proportions");
            ShortcutRow("Shift + drag the round handle", "Rotate in 15° steps");
            ShortcutRow("S", "Select area, to change the selection while placing");
        }
    }
}
