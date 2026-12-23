using System;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    // By Claude (0.50.20): the whole "2. Layers" section in its own floating window, built like the
    // floating Paint tools window (0.45.0, with Codex's proportional scaling): the same drawing code as
    // in the main window, drag by the title, Dock back, a corner grip that resizes or, with Scale
    // proportionally, scales the whole panel, Reset to 100%. Position, width, scale and the choice are
    // saved. It protects the model and the game's UI under it like the other Clothing Fit windows.
    internal sealed partial class TexturePaintingPanel
    {
        private const int FloatingLayersWindowId = 0x4346509;
        internal Rect floatingLayersBounds;
        private bool layersFloating, layersFloatLoaded, layersFloatVisible, layersFloatDirty;
        private bool layersFloatMinimized;
        private FloatingWindowRequest layersFloatRequest;
        private float layersFloatX = -1f, layersFloatY = -1f, layersFloatWidth, layersFloatContentHeight = 300f;
        private float layersFloatScale = 1f, layersFloatHeightLimit;
        private bool layersFloatProportional;
        private Vector2 layersFloatScroll;
        private readonly ColorWheelPicker.HostClip layersFloatPickerHost = new ColorWheelPicker.HostClip();
        private int layersFloatPointer;
        private bool layersFloatMoving, layersFloatDragScales;
        private Vector2 layersFloatPointerStart;
        private Rect layersFloatStartLayout;
        private float layersFloatStartScale;

        internal bool FloatingLayersVisible { get { return layersFloatVisible; } }
        internal bool FloatingLayersPointerActive { get { return layersFloatPointer != 0 || iconWindow == FloatingLayersWindowId; } }
        private bool LayersWindowReady { get { return !disposed && InProjectWork && character && (MultiMeshPainting || target) && !UvEditing; } }

        // Called by the plugin at each Layout event, before any window is drawn.
        internal void UpdateFloatingLayersFrame(bool hostShowsPainting, float mainX, float mainY, float mainWidth)
        {
            if (!layersFloatLoaded)
            {
                layersFloatLoaded = true;
                layersFloating = PaintToolbar.LayersFloating;
                layersFloatX = PaintToolbar.LayersFloatX; layersFloatY = PaintToolbar.LayersFloatY; layersFloatWidth = PaintToolbar.LayersFloatWidth;
                layersFloatProportional = PaintToolbar.LayersFloatProportional;
                layersFloatScale = WindowScaleMath.SanitizeScale(PaintToolbar.LayersFloatScale);
                layersFloatHeightLimit = PaintToolbar.LayersFloatHeightLimit;
            }
            var request = layersFloatRequest; layersFloatRequest = FloatingWindowRequest.None;
            if (request == FloatingWindowRequest.Detach)
            {
                layersFloating = true;
                layersFloatMinimized = false;
                if (layersFloatWidth < FloatingMinWidth) layersFloatWidth = Mathf.Max(FloatingMinWidth, mainWidth);
                // By Claude (0.50.227): every undock opens right beside the main window, on the other side from the
                // floating Paint tools window when there is room, never where it was before it was docked (user
                // request). Size and scale are still remembered.
                bool toolsRight = toolsFloating && floatingX >= mainX + mainWidth;
                layersFloatX = BesideMainWindowX(mainX, mainWidth, layersFloatWidth * layersFloatScale, Screen.width, toolsRight);
                layersFloatY = mainY;
                layersFloatDirty = true;
            }
            else if (request == FloatingWindowRequest.Dock)
            {
                layersFloating = false;
                layersFloatMinimized = false;
                layersFloatDirty = true;
            }
            else if (request == FloatingWindowRequest.Minimize)
            {
                Rect at = FloatingLayersRect(Screen.width, Screen.height);
                layersFloatX = at.x; layersFloatY = at.y;
                layersFloatMinimized = true;
                FinishFloatingLayersPointer();
                picker.Close();
                GUIUtility.keyboardControl = 0;
            }
            else if (request == FloatingWindowRequest.Restore) layersFloatMinimized = false;
            layersFloatVisible = hostShowsPainting && layersFloating && LayersWindowReady;
            if (iconWindow == FloatingLayersWindowId && (!layersFloatVisible || (!Input.GetMouseButton(0) && !Input.GetMouseButtonUp(0)))) ReleaseIcon();
            if (layersFloatPointer != 0 && (!layersFloatVisible || !Input.GetMouseButton(0))) FinishFloatingLayersPointer();
            // Save once the mouse button is up (not on every frame of a drag).
            if (layersFloatDirty && !Input.GetMouseButton(0))
            {
                layersFloatDirty = false;
                PaintToolbar.LayersFloating = layersFloating;
                PaintToolbar.LayersFloatX = layersFloatX; PaintToolbar.LayersFloatY = layersFloatY; PaintToolbar.LayersFloatWidth = layersFloatWidth;
                PaintToolbar.LayersFloatProportional = layersFloatProportional;
                PaintToolbar.LayersFloatScale = layersFloatScale;
                PaintToolbar.LayersFloatHeightLimit = layersFloatHeightLimit;
            }
        }

        internal Rect FloatingLayersRect(int screenWidth, int screenHeight)
        {
            if (!layersFloatVisible) return new Rect();
            if (layersFloatMinimized) return FitIcon(layersFloatX, layersFloatY, screenWidth, screenHeight);
            Rect expanded = FitFloatingToolsRect(layersFloatX, layersFloatY, layersFloatWidth, LayersFloatNaturalHeight, layersFloatHeightLimit,
                layersFloatScale, new Vector2(screenWidth, screenHeight));
            return expanded;
        }

        private float LayersFloatNaturalHeight { get { return Mathf.Max(120f, layersFloatContentHeight + FloatingTitle + FloatingFooter + 10f); } }

        internal void DrawFloatingLayers(UiTheme theme, Rect bounds, bool interactionAllowed)
        {
            if (!layersFloatVisible || bounds.width <= 0) return;
            floatingLayersBounds = bounds;
            if (layersFloatMinimized)
            {
                theme.PrepareLayerStyles();
                DrawFloatingMinimizedWindow(theme, bounds, FloatingLayersWindowId, theme.IconCombine,
                    theme.PaintLayersWindow, FloatingLayersRestoreHint, delegate { layersFloatRequest = FloatingWindowRequest.Restore; });
                return;
            }
            float scale = layersFloatScale;
            Rect layout = new Rect(bounds.x, bounds.y, bounds.width / scale, bounds.height / scale), moved;
            Vector2 screenPointer = GUIUtility.GUIToScreenPoint(Event.current.mousePosition);
            Matrix4x4 matrix = GUI.matrix;
            float previousTextScale = ScaledWindowText.Scale;
            try
            {
                ScaledWindowText.Scale = Mathf.Min(scale, 1f);
                if (scale != 1f) GUIUtility.ScaleAroundPivot(new Vector2(scale, scale), layout.position);
                moved = GUI.Window(FloatingLayersWindowId, layout, delegate(int id)
                {
                    using (new ColorWheelPicker.HostScope(layersFloatPickerHost))
                        DrawFloatingLayersWindow(theme, layout, scale, screenPointer, interactionAllowed);
                }, "Layers", theme.PaintLayersWindow);
            }
            finally
            {
                ScaledWindowText.Scale = previousTextScale;
                GUI.matrix = matrix;
            }
            if (scale == 1f && layersFloatPointer == 0 &&
                (Mathf.Abs(moved.x - bounds.x) > .5f || Mathf.Abs(moved.y - bounds.y) > .5f))
            { layersFloatX = moved.x; layersFloatY = moved.y; layersFloatDirty = true; }
            floatingLayersBounds = FloatingLayersRect(Screen.width, Screen.height);
        }

        private void DrawFloatingLayersWindow(UiTheme theme, Rect layout, float scale, Vector2 screenPointer, bool interactionAllowed)
        {
            UiExplanations.BeginDetachedWindow(UiExplanations.DetachedLayers, new Rect(0, 0, layout.width, layout.height), interactionAllowed);
            bool before = GUI.enabled;
            GUI.enabled = true;
            DrawFloatingWindowActions(layout.width, "layers", 2, ref layersFloatRequest);
            OptionHighlight.At(OptionPlace.Layers); // By Claude (0.50.283)
            GUI.enabled = before;
            // The layer columns use the window's width, exactly as in the main window.
            float mainWidth = workChooserWidth;
            workChooserWidth = layout.width;
            try
            {
                GUILayout.BeginArea(new Rect(6, FloatingTitle + 2, layout.width - 12, layout.height - FloatingTitle - FloatingFooter - 8));
                layersFloatScroll = GUILayout.BeginScrollView(layersFloatScroll, false, true);
                OptionHighlight.BeginScroll();
                GUILayout.BeginVertical();
                GUI.enabled = before && interactionAllowed && !Busy && !gesture && !HasPendingConfirmation;
                bool hasViewedTexture = document != null && Empty2DViewMessage == null;
                if (hasViewedTexture) DrawPaintLayers(theme);
                else GUILayout.Label("Choose a checked material to work on its layers.", theme.MeshDetail);
                GUI.enabled = before;
                GUILayout.EndVertical();
                // The window fits its contents (measured now, used from the next frame).
                if (Event.current.type == EventType.Repaint) layersFloatContentHeight = GUILayoutUtility.GetLastRect().height + 4f;
                GUILayout.EndScrollView();
                OptionHighlight.EndScroll(ref layersFloatScroll, Event.current.type == EventType.Repaint ? GUILayoutUtility.GetLastRect().height : 0f);
                ColorWheelPicker.SetHostClip(GUILayoutUtility.GetLastRect());
                GUILayout.EndArea();
            }
            finally { workChooserWidth = mainWidth; GUI.enabled = before; }
            DrawFloatingLayersScaleControls(theme, layout, scale, screenPointer, interactionAllowed);
            Rect local = new Rect(0, 0, layout.width, layout.height);
            if (local.Contains(Event.current.mousePosition)) UiExplanations.DrawPopup(local, theme, UiExplanations.DetachedLayers);
            if (scale == 1f && layersFloatPointer == 0) GUI.DragWindow(new Rect(0, 0, layout.width - FloatingTitleActionsWidth, FloatingTitle));
        }

        private void DrawFloatingLayersScaleControls(UiTheme theme, Rect layout, float scale, Vector2 screenPointer, bool interactionAllowed)
        {
            float y = layout.height - 23;
            Rect toggle = new Rect(layout.width - 289, y, 166, 21);
            string percent = Mathf.RoundToInt(scale * 100) + "%";
            bool before = GUI.enabled;
            GUI.enabled = before && interactionAllowed;
            bool proportion = ScaledWindowControls.Toggle(toggle, layersFloatProportional, UiExplanations.Content(new GUIContent("Scale proportionally",
                "Drag the bottom-right corner to size this panel's text, layer rows and controls together. Turn this off to change the space available for the layers. The panel remembers its own scale.")));
            if (proportion != layersFloatProportional) { layersFloatProportional = proportion; layersFloatDirty = true; }
            GUI.enabled = before && interactionAllowed && scale != 1f;
            if (ScaledWindowControls.Button(new Rect(layout.width - 120, y, 94, 20),
                UiExplanations.Content(new GUIContent("Reset to 100%", "Restore the floating Layers panel to its normal scale."))))
            {
                layersFloatScale = 1f; layersFloatHeightLimit = 0f; layersFloatDirty = true;
            }
            GUI.enabled = before;
            if (scale != 1f) ScaledWindowControls.Label(new Rect(toggle.x - 42, y, 42, 21), percent, theme.MeshDetail);
            Rect grip = new Rect(layout.width - 22, layout.height - 22, 22, 22);
            ScaledWindowControls.Label(grip, UiExplanations.Content(new GUIContent("◢", layersFloatProportional
                ? "Drag to scale this window and all its controls together."
                : "Drag sideways to change how much room the layers have.")));
            HandleFloatingLayersPointer(layout, scale, grip, screenPointer, interactionAllowed);
        }

        private void HandleFloatingLayersPointer(Rect layout, float scale, Rect grip, Vector2 screenPointer, bool interactionAllowed)
        {
            int control = GUIUtility.GetControlID(0x434659, FocusType.Passive);
            Event e = Event.current;
            EventType type = e.GetTypeForControl(control);
            if (type == EventType.MouseDown && e.button == 0 && GUIUtility.hotControl == 0 && interactionAllowed)
            {
                bool resize = grip.Contains(e.mousePosition);
                bool move = scale != 1f && new Rect(0, 0, layout.width - FloatingTitleActionsWidth, FloatingTitle).Contains(e.mousePosition);
                if (!resize && !move) return;
                layersFloatMoving = move;
                layersFloatDragScales = resize && layersFloatProportional;
                layersFloatPointerStart = screenPointer;
                layersFloatStartLayout = layout;
                layersFloatStartScale = scale;
                layersFloatPointer = control;
                GUIUtility.hotControl = control;
                GUI.BringWindowToFront(FloatingLayersWindowId);
                e.Use();
            }
            else if (layersFloatPointer == control && type == EventType.MouseDrag && GUIUtility.hotControl == control)
            {
                Vector2 delta = screenPointer - layersFloatPointerStart;
                if (layersFloatMoving)
                {
                    layersFloatX = layersFloatStartLayout.x + delta.x;
                    layersFloatY = layersFloatStartLayout.y + delta.y;
                    Rect clamped = FloatingLayersRect(Screen.width, Screen.height);
                    layersFloatX = clamped.x; layersFloatY = clamped.y;
                }
                else if (layersFloatDragScales)
                {
                    layersFloatWidth = layersFloatStartLayout.width;
                    if (layersFloatStartLayout.height + .5f < LayersFloatNaturalHeight) layersFloatHeightLimit = layersFloatStartLayout.height;
                    layersFloatScale = WindowScaleMath.DragScale(layersFloatStartLayout.size, delta, layersFloatStartScale,
                        new Vector2(Screen.width + 10f - FloatingScreenMargin, Screen.height + 10f - FloatingScreenMargin));
                }
                else
                {
                    float maximum = Mathf.Max(FloatingMinWidth, (Screen.width - FloatingScreenMargin) / scale);
                    layersFloatWidth = Mathf.Clamp(layersFloatStartLayout.width + delta.x / scale, FloatingMinWidth, maximum);
                    layersFloatHeightLimit = 0f;
                }
                layersFloatDirty = true;
                e.Use();
            }
            else if (layersFloatPointer == control && (type == EventType.MouseUp || type == EventType.Ignore))
            {
                FinishFloatingLayersPointer();
                if (type == EventType.MouseUp) e.Use();
            }
        }

        internal void FinishFloatingLayersPointer()
        {
            if (layersFloatPointer == 0) return;
            if (GUIUtility.hotControl == layersFloatPointer) GUIUtility.hotControl = 0;
            layersFloatPointer = 0;
        }

        // In the main window: the note while the layers float, and the button that detaches them.
        private void DrawFloatingLayersNote(UiTheme theme)
        {
            GUILayout.BeginHorizontal();
            string status = !LayersWindowReady ? "The layers open in their own window when a texture is chosen."
                : layersFloatMinimized ? "The layers window is minimized." : "The layers are in their own window.";
            GUILayout.Label(status, theme.MeshDetail);
            GUILayout.FlexibleSpace();
            bool before = GUI.enabled; GUI.enabled = true;
            if (layersFloatMinimized && LayersWindowReady &&
                GUILayout.Button(new GUIContent("Restore", FloatingLayersRestoreHint), GUILayout.ExpandWidth(false)))
                layersFloatRequest = FloatingWindowRequest.Restore;
            if (GUILayout.Button(new GUIContent("Dock back", "Put the layers back into this section and close their window."), GUILayout.ExpandWidth(false)))
                layersFloatRequest = FloatingWindowRequest.Dock;
            GUI.enabled = before;
            GUILayout.EndHorizontal();
        }

        private void DrawLayersFloatButton(UiTheme theme)
        {
            bool before = GUI.enabled; GUI.enabled = true;
            if (GUILayout.Button(new GUIContent("Detach as a window",
                    "Move the Layers section into its own window, so the layers stay in view next to the model. It opens right beside this window each time. Drag its title to move it, and use the corner grip to resize it or scale the controls together. Use the title bar’s minimize button to tuck it away. Dock back puts the layers here again."),
                theme.WrappedButton, GUILayout.Height(30)))
                layersFloatRequest = FloatingWindowRequest.Detach;
            GUI.enabled = before;
        }
    }
}
