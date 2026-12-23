using BepInEx.Configuration;
using UnityEngine;

namespace ClothingFitPreview
{
    public sealed partial class Plugin
    {
        private ConfigEntry<bool> proportionalResize;
        private ConfigEntry<float> savedWindowScale;
        private float windowScale = 1f, resizeStartScale;
        private bool resizeProportionally, resetWindowScaleRequested;
        private bool scaledTitleDragging;
        private Vector2 titleDragStart, titleWindowStart;
        private int scaledTitleControl;

        private Rect WindowOnScreen { get { return WindowScaleMath.ToScreenRect(window, windowScale); } }
        private Vector2 MainScreenSize { get { return new Vector2(Screen.width, Screen.height); } }

        private void InitializeWindowScale()
        {
            proportionalResize = Config.Bind("Appearance", "ScaleWindowProportionally", false,
                "Make the main window's corner grip scale the layout instead of changing how much room it has.");
            savedWindowScale = Config.Bind("Appearance", "MainWindowScale", 1f,
                new ConfigDescription("Scale of the Texture Painting window and its controls.",
                    new AcceptableValueRange<float>(WindowScaleMath.MinimumScale, WindowScaleMath.MaximumScale)));
            windowScale = WindowScaleMath.SanitizeScale(savedWindowScale.Value);
        }

        private void DrawMainWindow()
        {
            GUI.WindowFunction draw = minimized ? (GUI.WindowFunction)DrawMinimized : Draw;
            string title = minimized ? string.Empty : DisplayTitle;
            GUIStyle style = solidUI.Value ? theme.SolidWindow : theme.TransparentWindow;
            if (windowScale == 1f)
            {
                window = GUI.Window(0x4346501, window, draw, title, style);
                return;
            }

            // Scale only the main window. Its origin stays in screen pixels,
            // and all the width thresholds and preview controls keep layout units.
            Matrix4x4 previous = GUI.matrix;
            float previousTextScale = ScaledWindowText.Scale;
            try
            {
                ScaledWindowText.Scale = Mathf.Min(windowScale, 1f);
                GUIUtility.ScaleAroundPivot(new Vector2(windowScale, windowScale), window.position);
                GUI.Window(0x4346501, window, draw, title, style);
            }
            finally
            {
                ScaledWindowText.Scale = previousTextScale;
                GUI.matrix = previous;
            }
        }

        private void DrawScaleControls()
        {
            string percent = Mathf.RoundToInt(windowScale * 100) + "%";
            Rect toggle = new Rect(window.width - 289, window.height - 23, 166, 21);
            bool scale = ScaledWindowControls.Toggle(toggle, proportionalResize.Value, UiExplanations.Content(new GUIContent("Scale proportionally",
                "Drag the bottom-right corner to resize the text, controls, and preview together. At " + percent +
                " now. Turn this off to change the available space instead. Your scale is remembered.")));
            OptionHighlight.Seen("Scale proportionally", toggle); // By Claude (0.50.283)
            OptionHighlight.Seen("Reset to 100%", new Rect(window.width - 120, window.height - 23, 94, 20));
            if (scale != proportionalResize.Value) proportionalResize.Value = scale;
            bool before = GUI.enabled;
            GUI.enabled = before && windowScale != 1f;
            if (ScaledWindowControls.Button(new Rect(window.width - 120, window.height - 23, 94, 20),
                UiExplanations.Content(new GUIContent("Reset to 100%", "Return the main window and its controls to their original scale."))))
                resetWindowScaleRequested = true;
            GUI.enabled = before;
            if (windowScale != 1f)
                ScaledWindowControls.Label(new Rect(toggle.x - 42, toggle.y, 42, toggle.height), percent, theme.MeshDetail);
            ScaledWindowControls.Label(new Rect(window.width - 22, window.height - 22, 20, 20),
                UiExplanations.Content(new GUIContent("◢", proportionalResize.Value
                    ? "Drag to make this window and its controls larger or smaller together."
                    : "Drag to change the width and height available to the controls.")));
        }

        private void HandleResize()
        {
            Event e = Event.current;
            resizeControl = GUIUtility.GetControlID(0x434652, FocusType.Passive);
            Rect grip = WindowScaleMath.LocalToScreenRect(window,
                new Rect(window.width - 22, window.height - 22, 22, 22), windowScale);
            if (!minimized && e.type == EventType.MouseDown && e.button == 0 &&
                GUIUtility.hotControl == 0 && grip.Contains(e.mousePosition))
            {
                resizing = true;
                resizeMouse = e.mousePosition;
                resizeSize = window.size;
                resizeStartScale = windowScale;
                resizeProportionally = proportionalResize.Value;
                GUIUtility.hotControl = resizeControl;
                CameraInputGuard.Set(this, true);
                e.Use();
            }
            if (resizing && e.type == EventType.MouseDrag)
            {
                Vector2 delta = e.mousePosition - resizeMouse;
                if (resizeProportionally)
                    windowScale = WindowScaleMath.DragScale(resizeSize, delta, resizeStartScale, MainScreenSize);
                else window.size = resizeSize + delta / windowScale;
                ClampWindow();
                e.Use();
            }
            if (resizing && (e.type == EventType.MouseUp || e.type == EventType.Ignore))
            {
                FinishMainResize();
                if (e.type != EventType.Ignore) e.Use();
            }
        }

        private void FinishMainResize()
        {
            if (!resizing) return;
            if (GUIUtility.hotControl == resizeControl) GUIUtility.hotControl = 0;
            if (resizeProportionally && savedWindowScale.Value != windowScale) savedWindowScale.Value = windowScale;
            windowDrag = resizing = false;
        }

        private void HandleScaledTitleDrag()
        {
            // Native title dragging is kept at 100%. At other scales, work
            // with the physical pointer so moving the pivot never feeds back
            // into the drag distance.
            if (windowScale == 1f && !scaledTitleDragging) return;
            Event e = Event.current;
            scaledTitleControl = GUIUtility.GetControlID(0x434654, FocusType.Passive);
            Rect title = WindowScaleMath.LocalToScreenRect(window,
                new Rect(0, 0, window.width - (minimized ? 124 : 74), minimized ? 24 : 22), windowScale);
            if (e.type == EventType.MouseDown && e.button == 0 && GUIUtility.hotControl == 0 &&
                title.Contains(e.mousePosition) && !paintToolbar.Contains(e.mousePosition) &&
                !paintToolbarPopup.Contains(e.mousePosition) && !floatingPaintTools.Contains(e.mousePosition) &&
                !attachedChecklist.Contains(e.mousePosition) && !customSlotsWindow.Contains(e.mousePosition) && !OptionFinderRect.Contains(e.mousePosition))
            {
                titleDragStart = e.mousePosition;
                titleWindowStart = window.position;
                scaledTitleDragging = windowDrag = true;
                GUIUtility.hotControl = scaledTitleControl;
                GUI.BringWindowToFront(0x4346501);
                CameraInputGuard.Set(this, true);
                e.Use();
            }
            if (!scaledTitleDragging) return;
            if (e.type == EventType.MouseDrag)
            {
                window.position = titleWindowStart + (e.mousePosition - titleDragStart);
                ClampWindow();
                e.Use();
            }
            else if (e.type == EventType.MouseUp || e.type == EventType.Ignore)
            {
                FinishScaledTitleDrag();
                if (e.type != EventType.Ignore) e.Use();
            }
        }

        private void FinishScaledTitleDrag()
        {
            if (!scaledTitleDragging) return;
            if (GUIUtility.hotControl == scaledTitleControl) GUIUtility.hotControl = 0;
            scaledTitleDragging = windowDrag = false;
        }

        private void ResetMainWindowScale()
        {
            resetWindowScaleRequested = false;
            windowScale = 1f;
            savedWindowScale.Value = 1f;
            ClampWindow();
            SyncInputShield();
        }
    }
}
