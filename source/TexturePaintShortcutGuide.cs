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
            UnityEngine.GUILayout.Label(keys, shortcutKeyStyle, UnityEngine.GUILayout.Width(250));
            UnityEngine.GUILayout.Label(action, shortcutTextStyle);
            UnityEngine.GUILayout.EndHorizontal();
        }

        private void DrawShortcutGuide(UiTheme theme)
        {
            EnsureShortcutStyles(theme);
            GUILayout.BeginVertical(theme.OptionPanel);
            bool many = PaintAcrossCheckedMeshes;

            ShortcutGroup("Tools", "Press with the pointer over the model, the 2D view or this window (not while typing in a text box).");
            ShortcutRow("Q", "Paint");
            ShortcutRow("W", "Eraser");
            ShortcutRow("E", "Smear" + (many ? "  (one mesh only)" : ""));
            ShortcutRow("A", "Blur");
            ShortcutRow("S", "Select area"); // By Claude (0.43.89): every method works across meshes
            ShortcutRow("D", "Eyedropper");
            ShortcutRow("Z", "Path tool");
            ShortcutRow("X", "Normals (paint the direction surfaces face)"); // By Claude (0.46.0)

            ShortcutGroup("Undo", null);
            ShortcutRow("Ctrl + Z", "Undo");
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
            UnityEngine.GUILayout.Label("Right-click shortcuts work with Paint, Eraser, Smear and Blur.", shortcutNoteStyle);

            ShortcutGroup("Camera and 2D view", null);
            ShortcutRow("Hold Left Alt", "Move the game camera (painting pauses while held)");
            ShortcutRow("Left Alt + mouse wheel", "2D view: zoom");
            ShortcutRow("Double middle-click", "Click twice within one second over the model or the 2D image to open the current paint color or mask value at the pointer. Click outside the picker to close it.");
            ShortcutRow("Middle click + drag", "2D view: pan");

            ShortcutGroup("Path tool (Z)", null);
            ShortcutRow("Click the model", "Add a point");
            ShortcutRow("Drag a point or diamond", "Move the point, or bend its line");
            ShortcutRow("Click the first point", "Close the path");
            ShortcutRow("Shift + click a point", "Delete the point");
            ShortcutRow("Shift + click a diamond", "Straighten its line");
            ShortcutRow("Backspace", "Remove the last point");
            ShortcutRow("Ctrl + Z / Ctrl + Y", "Undo / redo path changes (after Stroke path, Ctrl + Z undoes the stroke first)");

            if (many)
            {
                // By Claude (0.43.88): Select area across the checked meshes.
                ShortcutGroup("Select area (S)", null);
                ShortcutRow("Shift + start dragging", "Brush selection: switch between painting and erasing the area");
                ShortcutRow("Click or drag a box", "Faces or UV islands: replace the selection on the checked meshes");
                ShortcutRow("Ctrl + click or drag a box", "Faces or UV islands: add to the selection");
                ShortcutRow("Shift + click or drag a box", "Faces or UV islands: remove from the selection");
                if (!IsNormalTarget)
                {
                    ShortcutRow("Click a color", "Select by color: replace the selection");
                    ShortcutRow("Ctrl + click a color", "Select by color: add to the selection");
                    ShortcutRow("Shift + click a color", "Select by color: remove from the selection");
                }
            }
            if (!many)
            {
                ShortcutGroup("Select area (S)", null);
                ShortcutRow("Shift + start dragging", "Brush selection: switch between painting and erasing the area");
                ShortcutRow("Click or drag a box", "Faces or UV islands: replace the selection");
                ShortcutRow("Ctrl + click or drag a box", "Faces or UV islands: add to the selection");
                ShortcutRow("Shift + click or drag a box", "Faces or UV islands: remove from the selection");
                ShortcutRow("Click a color", "Select by color: replace the selection");
                ShortcutRow("Ctrl + click a color", "Select by color: add to the selection");
                ShortcutRow("Shift + click a color", "Select by color: remove from the selection");

                ShortcutGroup("Placing an image", null);
                ShortcutRow("Enter", "Place the image");
                ShortcutRow("Backspace", "Cancel");
                ShortcutRow("Shift + drag a corner", "Resize and keep proportions");
                ShortcutRow("Shift + drag the round handle", "Rotate in 15° steps");
                ShortcutRow("S", "Select area, to change the selection while placing");

                ShortcutGroup("UV editor", null);
                ShortcutRow("Ctrl + click a corner", "Add it to the selection, or remove it");
                ShortcutRow("Shift + click a corner", "Remove it from the selection");
                ShortcutRow("Backspace", "Cancel the current drag");
                ShortcutRow("Ctrl + Z / Ctrl + Y", "Undo / redo UV changes");
            }

            ShortcutGroup("Brush editor", null);
            ShortcutRow("Ctrl + Z / Ctrl + Y", "Undo / redo brush edits (drawing, warp, clear, text or image)");
            ShortcutRow("Shift + mouse wheel", "Draw / erase / warp size");

            ShortcutGroup("Anywhere", null);
            ShortcutRow("Backspace", "Close an open color picker");
            UnityEngine.GUILayout.Label("While this window is open, other plugins' shortcuts on these keys are paused (setting: HoldBackOtherPluginShortcuts).", shortcutNoteStyle);
            GUILayout.EndVertical();
        }
    }
}
