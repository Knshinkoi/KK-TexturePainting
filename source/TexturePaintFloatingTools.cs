using System;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    // By Claude (0.45.0): the whole "3. Paint tools" section in its own floating window,
    // with exactly the same cards and controls as in the main window (the same drawing code).
    // Drag it by its title and use its own corner grip to resize or scale.
    // It blocks model input under its visible screen bounds like the main window.
    // Different from the experimental toolbar, which rearranges the tools into rows.
    internal sealed partial class TexturePaintingPanel
    {
        private const int FloatingToolsWindowId = 0x4346508;
        private const float FloatingTitle = 22f, FloatingFooter = 27f, FloatingMinWidth = 380f;
        private const float FloatingScreenMargin = 8f, FloatingMinimizedSize = 42f, FloatingTitleActionsWidth = 152f; // By Claude (0.50.283): + the search button
        private const int FloatingRestoreTipWindowId = 0x434650C;
        private const string FloatingToolsRestoreHint = "Click to restore Paint tools. Drag to move this icon.";
        private const string FloatingLayersRestoreHint = "Click to restore Layers. Drag to move this icon.";
        private enum FloatingWindowRequest { None, Detach, Dock, Minimize, Restore }
        private string floatingRestoreTip, floatingRestoreTipPending;
        private Vector2 floatingRestoreTipPoint;
        internal Rect floatingToolsBounds;
        private bool toolsFloating, floatingLoaded, floatingVisible, floatingDirty;
        private bool floatingMinimized;
        private FloatingWindowRequest floatingRequest;
        private float floatingX = -1f, floatingY = -1f, floatingWidth, floatingContentHeight = 300f;
        private float floatingScale = 1f, floatingHeightLimit;
        private bool floatingProportional;
        private Vector2 floatingScroll;
        private readonly ColorWheelPicker.HostClip floatingPickerHost = new ColorWheelPicker.HostClip();
        private bool drawingFloatingTools;
        private int floatingPointer;
        private bool floatingMoving, floatingDragScales;
        private Vector2 floatingPointerStart;
        private Rect floatingStartLayout;
        private float floatingStartScale;

        internal bool FloatingToolsVisible { get { return floatingVisible; } }
        internal bool FloatingPointerActive { get { return floatingPointer != 0 || iconWindow == FloatingToolsWindowId; } }

        // Called by the plugin at each Layout event, before any window is drawn.
        internal void UpdateFloatingToolsFrame(bool hostShowsPainting, float mainX, float mainY, float mainWidth)
        {
            floatingRestoreTip = floatingRestoreTipPending;
            floatingRestoreTipPending = null;
            if (!floatingLoaded)
            {
                floatingLoaded = true;
                toolsFloating = PaintToolbar.FloatingTools;
                floatingX = PaintToolbar.FloatingX; floatingY = PaintToolbar.FloatingY; floatingWidth = PaintToolbar.FloatingWidth;
                floatingProportional = PaintToolbar.FloatingProportional;
                floatingScale = WindowScaleMath.SanitizeScale(PaintToolbar.FloatingScale);
                floatingHeightLimit = PaintToolbar.FloatingHeightLimit;
            }
            var request = floatingRequest; floatingRequest = FloatingWindowRequest.None;
            if (request == FloatingWindowRequest.Detach)
            {
                toolsFloating = true;
                floatingMinimized = false;
                if (toolbarDetached) toolbarRequest = 2; // one place for the tools at a time
                if (floatingWidth < FloatingMinWidth) floatingWidth = Mathf.Max(FloatingMinWidth, mainWidth);
                // By Claude (0.50.227): every undock opens right beside the main window (the right side unless the
                // floating Layers window is there), never where it was before it was docked, so it can't get lost
                // (user request). Size and scale are still remembered.
                bool layersRight = layersFloating && layersFloatX >= mainX + mainWidth;
                floatingX = BesideMainWindowX(mainX, mainWidth, floatingWidth * floatingScale, Screen.width, layersRight);
                floatingY = mainY;
                floatingDirty = true;
            }
            else if (request == FloatingWindowRequest.Dock)
            {
                toolsFloating = false;
                floatingMinimized = false;
                floatingDirty = true;
            }
            else if (request == FloatingWindowRequest.Minimize)
            {
                Rect at = FloatingToolsRect(Screen.width, Screen.height);
                floatingX = at.x; floatingY = at.y;
                floatingMinimized = true;
                FinishFloatingPointer();
                picker.Close();
                GUIUtility.keyboardControl = 0;
            }
            else if (request == FloatingWindowRequest.Restore) floatingMinimized = false;
            floatingVisible = hostShowsPainting && toolsFloating && PaintToolsReady;
            if (iconWindow == FloatingToolsWindowId && (!floatingVisible || (!Input.GetMouseButton(0) && !Input.GetMouseButtonUp(0)))) ReleaseIcon();
            if (floatingPointer != 0 && (!floatingVisible || !Input.GetMouseButton(0))) FinishFloatingPointer();
            // Save once the mouse button is up (not on every frame of a drag).
            if (floatingDirty && !Input.GetMouseButton(0))
            {
                floatingDirty = false;
                PaintToolbar.FloatingTools = toolsFloating;
                PaintToolbar.FloatingX = floatingX; PaintToolbar.FloatingY = floatingY; PaintToolbar.FloatingWidth = floatingWidth;
                PaintToolbar.FloatingProportional = floatingProportional;
                PaintToolbar.FloatingScale = floatingScale;
                PaintToolbar.FloatingHeightLimit = floatingHeightLimit;
            }
        }

        internal Rect FloatingToolsRect(int screenWidth, int screenHeight)
        {
            if (!floatingVisible) return new Rect();
            if (floatingMinimized) return FitIcon(floatingX, floatingY, screenWidth, screenHeight);
            Rect expanded = FitFloatingToolsRect(floatingX, floatingY, floatingWidth, FloatingNaturalHeight, floatingHeightLimit,
                floatingScale, new Vector2(screenWidth, screenHeight));
            return expanded;
        }

        private float FloatingNaturalHeight { get { return Mathf.Max(120f, floatingContentHeight + FloatingTitle + FloatingFooter + 10f); } }

        internal static Rect FitFloatingToolsRect(float x, float y, float layoutWidth, float naturalHeight,
            float heightLimit, float scale, Vector2 screen)
        {
            float width = Mathf.Min(Mathf.Max(FloatingMinWidth, layoutWidth) * scale, Mathf.Max(1f, screen.x - FloatingScreenMargin));
            if (heightLimit > 0) naturalHeight = Mathf.Min(naturalHeight, heightLimit);
            float height = Mathf.Min(Mathf.Max(120f, naturalHeight) * scale, Mathf.Max(1f, screen.y - FloatingScreenMargin));
            x = Mathf.Clamp(x, 0f, Mathf.Max(0f, screen.x - width));
            y = Mathf.Clamp(y, 0f, Mathf.Max(0f, screen.y - height));
            return new Rect(x, y, width, height);
        }

        // By Claude (0.50.227): left edge for a window of `width` right beside the main window: on its right
        // when that fits and is free, else on its left, else whichever side fits, else at the screen's right edge.
        internal static float BesideMainWindowX(float mainX, float mainWidth, float width, float screenWidth, bool rightTaken)
        {
            const float gap = 6f;
            float right = mainX + mainWidth + gap, left = mainX - width - gap;
            bool rightFits = right + width <= screenWidth, leftFits = left >= 0f;
            if (rightFits && (!rightTaken || !leftFits)) return right;
            if (leftFits) return left;
            return Mathf.Max(0f, screenWidth - width);
        }

        internal static Rect FitFloatingMinimizedRect(Rect expanded)
        {
            float side = Mathf.Min(FloatingMinimizedSize, Mathf.Min(expanded.width, expanded.height));
            return new Rect(expanded.x, expanded.y, side, side);
        }

        private int iconWindow, iconControl;
        private bool iconDragged;
        private Vector2 iconDown, iconOrigin;

        private static Rect FitIcon(float x, float y, float width, float height)
        {
            float size = Mathf.Min(FloatingMinimizedSize, Mathf.Min(width, height));
            return new Rect(Mathf.Clamp(x, 0, width - size), Mathf.Clamp(y, 0, height - size), size, size);
        }

        private void ReleaseIcon()
        {
            if (iconControl != 0 && GUIUtility.hotControl == iconControl) GUIUtility.hotControl = 0;
            iconControl = iconWindow = 0;
        }

        private void HandleMinimizedIcon(Rect bounds, int windowId, Action restore)
        {
            Event e = Event.current;
            Vector2 pointer = GUIUtility.GUIToScreenPoint(e.mousePosition);
            int control = GUIUtility.GetControlID(windowId, FocusType.Passive);
            if (e.type == EventType.MouseDown && e.button == 0 && bounds.Contains(pointer) && GUIUtility.hotControl == 0)
            {
                iconWindow = windowId;
                GUIUtility.hotControl = iconControl = control;
                iconDown = pointer;
                iconOrigin = bounds.position;
                iconDragged = false;
                e.Use();
            }
            if (iconWindow != windowId || iconControl != control) return;
            if (e.type == EventType.MouseDrag || (e.rawType == EventType.MouseUp && e.button == 0))
            {
                Vector2 delta = pointer - iconDown;
                if (delta.sqrMagnitude >= 25f) iconDragged = true;
                if (iconDragged)
                {
                    Rect at = FitIcon(iconOrigin.x + delta.x, iconOrigin.y + delta.y, Screen.width, Screen.height);
                    if (windowId == FloatingToolsWindowId) { floatingX = at.x; floatingY = at.y; floatingDirty = true; }
                    else { layersFloatX = at.x; layersFloatY = at.y; layersFloatDirty = true; }
                }
                if (e.rawType == EventType.MouseUp)
                {
                    ReleaseIcon();
                    if (!iconDragged && bounds.Contains(pointer)) restore();
                }
                if (e.type != EventType.Used) e.Use();
            }
        }

        private void DrawFloatingMinimizedWindow(UiTheme theme, Rect bounds, int windowId, Texture2D icon,
            GUIStyle windowStyle, string hint, Action restore)
        {
            GUI.Window(windowId, bounds, delegate(int id)
            {
                Rect square = new Rect(0, 0, bounds.width, bounds.height);
                Rect button = square.width > 8f ? new Rect(3f, 1f, square.width - 4f, square.height - 2f) : square;
                ScaledWindowControls.Label(button, UiExplanations.Content(new GUIContent(string.Empty, hint)), GUI.skin.button);
                HandleMinimizedIcon(bounds, windowId, restore);
                if (Event.current.type != EventType.Repaint) return;
                float size = Mathf.Min(30f, Mathf.Max(0f, square.width - 8f));
                if (icon && size > 0f)
                    GUI.DrawTexture(new Rect((square.width - size) * .5f, (square.height - size) * .5f, size, size),
                        icon, ScaleMode.ScaleToFit, true);
                string tip = UiExplanations.ReadyToolbarTip(square);
                if (tip == null) return;
                floatingRestoreTipPending = tip;
                floatingRestoreTipPoint = GUIUtility.GUIToScreenPoint(Event.current.mousePosition);
            }, GUIContent.none, windowStyle);
            if (floatingRestoreTip == hint && bounds.Contains(Event.current.mousePosition))
                UiExplanations.DrawFloatingTip(FloatingRestoreTipWindowId, theme, hint, floatingRestoreTipPoint);
        }

        private static void DrawFloatingWindowActions(float width, string panel, int section, ref FloatingWindowRequest request)
        {
            if (ScaledWindowControls.Button(new Rect(width - 120, 2, 24, 18), UiExplanations.Content(new GUIContent("—",
                "Minimize this detached window to an icon. Click the icon to restore it."))))
                request = FloatingWindowRequest.Minimize;
            if (ScaledWindowControls.Button(new Rect(width - 92, 2, 86, 18), new GUIContent("Dock back",
                "Put the " + panel + " back into the main window (section " + section + ") and close this window.")))
                request = FloatingWindowRequest.Dock;
        }

        internal void DrawFloatingTools(UiTheme theme, Rect bounds, bool interactionAllowed)
        {
            if (!floatingVisible || bounds.width <= 0) return;
            floatingToolsBounds = bounds;
            if (floatingMinimized)
            {
                DrawFloatingMinimizedWindow(theme, bounds, FloatingToolsWindowId, ToolCursorBadge.ToolbarIcon(ToolbarGlyph.Paint),
                    theme.PaintToolsWindow, FloatingToolsRestoreHint, delegate { floatingRequest = FloatingWindowRequest.Restore; });
                return;
            }
            float scale = floatingScale;
            Rect layout = new Rect(bounds.x, bounds.y, bounds.width / scale, bounds.height / scale), moved;
            Vector2 screenPointer = GUIUtility.GUIToScreenPoint(Event.current.mousePosition);
            Matrix4x4 matrix = GUI.matrix;
            float previousTextScale = ScaledWindowText.Scale;
            try
            {
                ScaledWindowText.Scale = Mathf.Min(scale, 1f);
                if (scale != 1f) GUIUtility.ScaleAroundPivot(new Vector2(scale, scale), layout.position);
                moved = GUI.Window(FloatingToolsWindowId, layout, delegate(int id)
                {
                    drawingFloatingTools = true;
                    try
                    {
                        using (new ColorWheelPicker.HostScope(floatingPickerHost))
                            DrawFloatingToolsWindow(theme, layout, scale, screenPointer, interactionAllowed);
                    }
                    finally { drawingFloatingTools = false; }
                }, "Paint tools", theme.PaintToolsWindow);
            }
            finally
            {
                ScaledWindowText.Scale = previousTextScale;
                GUI.matrix = matrix;
            }
            if (scale == 1f && floatingPointer == 0 &&
                (Mathf.Abs(moved.x - bounds.x) > .5f || Mathf.Abs(moved.y - bounds.y) > .5f))
            { floatingX = moved.x; floatingY = moved.y; floatingDirty = true; }
            floatingToolsBounds = FloatingToolsRect(Screen.width, Screen.height);
        }

        private void DrawFloatingToolsWindow(UiTheme theme, Rect layout, float scale, Vector2 screenPointer, bool interactionAllowed)
        {
            UiExplanations.BeginDetachedWindow(UiExplanations.DetachedTools, new Rect(0, 0, layout.width, layout.height), interactionAllowed);
            bool before = GUI.enabled;
            GUI.enabled = true;
            DrawFloatingWindowActions(layout.width, "paint tools", 3, ref floatingRequest);
            DrawFinderTitleButton(theme, layout, scale); // By Claude (0.50.283)
            OptionHighlight.At(OptionPlace.Tools);
            GUI.enabled = before;
            // The tools use the window's width for their columns, exactly as in the main window.
            float mainWidth = workChooserWidth;
            workChooserWidth = layout.width;
            try
            {
                GUILayout.BeginArea(new Rect(6, FloatingTitle + 2, layout.width - 12, layout.height - FloatingTitle - FloatingFooter - 8));
                floatingScroll = GUILayout.BeginScrollView(floatingScroll, false, true);
                OptionHighlight.BeginScroll();
                GUILayout.BeginVertical();
                GUI.enabled = before && interactionAllowed && !Busy && !gesture && !HasPendingConfirmation;
                bool uvChoiceAllowed = GUI.enabled;
                using (new EditingUi.ToolScope(enabled)) DrawPaintTools(theme, uvChoiceAllowed);
                GUI.enabled = before && interactionAllowed;
                DrawShortcutFoldout(theme);
                GUI.enabled = before;
                GUILayout.EndVertical();
                // The window fits its contents (measured now, used from the next frame).
                if (Event.current.type == EventType.Repaint) floatingContentHeight = GUILayoutUtility.GetLastRect().height + 4f;
                GUILayout.EndScrollView();
                OptionHighlight.EndScroll(ref floatingScroll, Event.current.type == EventType.Repaint ? GUILayoutUtility.GetLastRect().height : 0f);
                ColorWheelPicker.SetHostClip(GUILayoutUtility.GetLastRect());
                GUILayout.EndArea();
            }
            finally { workChooserWidth = mainWidth; GUI.enabled = before; }
            DrawFloatingScaleControls(theme, layout, scale, screenPointer, interactionAllowed);
            Rect local = new Rect(0, 0, layout.width, layout.height);
            if (local.Contains(Event.current.mousePosition)) UiExplanations.DrawPopup(local, theme, UiExplanations.DetachedTools);
            if (scale == 1f && floatingPointer == 0) GUI.DragWindow(new Rect(0, 0, layout.width - FloatingTitleActionsWidth, FloatingTitle));
        }

        private void DrawFloatingScaleControls(UiTheme theme, Rect layout, float scale, Vector2 screenPointer, bool interactionAllowed)
        {
            float y = layout.height - 23;
            Rect toggle = new Rect(layout.width - 289, y, 166, 21);
            string percent = Mathf.RoundToInt(scale * 100) + "%";
            bool before = GUI.enabled;
            GUI.enabled = before && interactionAllowed;
            bool proportion = ScaledWindowControls.Toggle(toggle, floatingProportional, UiExplanations.Content(new GUIContent("Scale proportionally",
                "Drag the bottom-right corner to size this panel's text, tools and previews together. Turn this off to change the space available for the tools. The panel remembers its own scale.")));
            if (proportion != floatingProportional) { floatingProportional = proportion; floatingDirty = true; }
            GUI.enabled = before && interactionAllowed && scale != 1f;
            if (ScaledWindowControls.Button(new Rect(layout.width - 120, y, 94, 20),
                UiExplanations.Content(new GUIContent("Reset to 100%", "Restore the floating Paint tools panel to its normal scale."))))
            {
                floatingScale = 1f; floatingHeightLimit = 0f; floatingDirty = true;
            }
            GUI.enabled = before;
            if (scale != 1f) ScaledWindowControls.Label(new Rect(toggle.x - 42, y, 42, 21), percent, theme.MeshDetail);
            Rect grip = new Rect(layout.width - 22, layout.height - 22, 22, 22);
            ScaledWindowControls.Label(grip, UiExplanations.Content(new GUIContent("◢", floatingProportional
                ? "Drag to scale this window and all its controls together."
                : "Drag sideways to change how much room the tools have.")));
            HandleFloatingPointer(layout, scale, grip, screenPointer, interactionAllowed);
        }

        private void HandleFloatingPointer(Rect layout, float scale, Rect grip, Vector2 screenPointer, bool interactionAllowed)
        {
            int control = GUIUtility.GetControlID(0x434657, FocusType.Passive);
            Event e = Event.current;
            EventType type = e.GetTypeForControl(control);
            if (type == EventType.MouseDown && e.button == 0 && GUIUtility.hotControl == 0 && interactionAllowed)
            {
                bool resize = grip.Contains(e.mousePosition);
                bool move = scale != 1f && new Rect(0, 0, layout.width - FloatingTitleActionsWidth, FloatingTitle).Contains(e.mousePosition);
                if (!resize && !move) return;
                floatingMoving = move;
                floatingDragScales = resize && floatingProportional;
                floatingPointerStart = screenPointer;
                floatingStartLayout = layout;
                floatingStartScale = scale;
                floatingPointer = control;
                GUIUtility.hotControl = control;
                GUI.BringWindowToFront(FloatingToolsWindowId);
                e.Use();
            }
            else if (floatingPointer == control && type == EventType.MouseDrag && GUIUtility.hotControl == control)
            {
                Vector2 delta = screenPointer - floatingPointerStart;
                if (floatingMoving)
                {
                    floatingX = floatingStartLayout.x + delta.x;
                    floatingY = floatingStartLayout.y + delta.y;
                    Rect clamped = FloatingToolsRect(Screen.width, Screen.height);
                    floatingX = clamped.x; floatingY = clamped.y;
                }
                else if (floatingDragScales)
                {
                    floatingWidth = floatingStartLayout.width;
                    if (floatingStartLayout.height + .5f < FloatingNaturalHeight) floatingHeightLimit = floatingStartLayout.height;
                    floatingScale = WindowScaleMath.DragScale(floatingStartLayout.size, delta, floatingStartScale,
                        new Vector2(Screen.width + 10f - FloatingScreenMargin, Screen.height + 10f - FloatingScreenMargin));
                }
                else
                {
                    float maximum = Mathf.Max(FloatingMinWidth, (Screen.width - FloatingScreenMargin) / scale);
                    floatingWidth = Mathf.Clamp(floatingStartLayout.width + delta.x / scale, FloatingMinWidth, maximum);
                    floatingHeightLimit = 0f;
                }
                floatingDirty = true;
                e.Use();
            }
            else if (floatingPointer == control && (type == EventType.MouseUp || type == EventType.Ignore))
            {
                FinishFloatingPointer();
                if (type == EventType.MouseUp) e.Use();
            }
        }

        internal void FinishFloatingPointer()
        {
            if (floatingPointer == 0) return;
            if (GUIUtility.hotControl == floatingPointer) GUIUtility.hotControl = 0;
            floatingPointer = 0;
        }

        // In the main window while the tools float, and the button that detaches them.
        private void DrawFloatingToolsNote(UiTheme theme)
        {
            GUILayout.BeginHorizontal();
            string status = !PaintToolsReady ? "The paint tools open in their own window when a texture is chosen."
                : floatingMinimized ? "The paint tools window is minimized." : "The paint tools are in their own window.";
            GUILayout.Label(status, theme.MeshDetail);
            GUILayout.FlexibleSpace();
            bool before = GUI.enabled; GUI.enabled = true;
            if (floatingMinimized && PaintToolsReady &&
                GUILayout.Button(new GUIContent("Restore", FloatingToolsRestoreHint), GUILayout.ExpandWidth(false)))
                floatingRequest = FloatingWindowRequest.Restore;
            if (GUILayout.Button(new GUIContent("Dock back", "Put the paint tools back into this section and close their window."), GUILayout.ExpandWidth(false)))
                floatingRequest = FloatingWindowRequest.Dock;
            GUI.enabled = before;
            GUILayout.EndHorizontal();
        }

        private void DrawFloatButton(UiTheme theme)
        {
            bool before = GUI.enabled; GUI.enabled = true;
            if (GUILayout.Button(new GUIContent("Detach as a window",
                    "Move this section into its own window. It opens right beside this window each time. Drag its title to move it, and use the corner grip to resize it or scale the controls together. Use the title bar’s minimize button to tuck it away. Dock back puts the tools here again."),
                theme.WrappedButton, GUILayout.Height(30)))
                floatingRequest = FloatingWindowRequest.Detach;
            GUI.enabled = before;
        }
    }
}
