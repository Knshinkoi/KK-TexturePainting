using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private const int QuickColorWindowId = 0x434650D;
        private Vector2 quickDown, quickLastPoint, quickAnchor, quickScroll;
        private float quickFirstTime = -1f, quickDownTime;
        private bool quickTracking, quickCanvas, quickLastCanvas, quickDragged, quickPending;
        private TexturePaintDocument quickDocument;
        private string quickContext, quickPreference;
        private int quickTool;

        private string MaskPickerContext
        { get { return IsMaterialMaskTarget || MixedMaskSwatches ? "Material ColorMask" : RedMaskUsesFourthColor ? "Clothing color mask 4" : "Clothing color mask"; } }
        private bool QuickLockedMask { get { return mode == 1 && !unlockAlphaColors; } }
        private string QuickPickerContext { get { return QuickLockedMask ? "Alpha" : mode == 4 ? MaskPickerContext : PlainColorContext; } }

        private bool QuickColorAvailable
        {
            get
            {
                if (!InProjectWork || !IsEditing || Busy || gesture || canvasStroke || UvEditing || makerFraming ||
                    HasPendingConfirmation || placement != null || IsNormalTarget || MirrorPositioning) return false;
                int brushTool = tool == PathTool ? pathStrokeTool : tool;
                if (brushTool == 2 || brushTool == 3) return true;
                bool original = PaintAcrossCheckedMeshes && MultiPaintsMainColor ? brushShape != null && brushShape.HasColors : OriginalColorBrush;
                return brushTool == 0 && !original;
            }
        }

        private void ResetQuickClicks()
        {
            quickTracking = quickPending = quickDragged = false;
            quickFirstTime = -1f;
            quickDocument = null;
        }

        private static bool QuickPointerEvent(Event e)
        {
            return e.button == 2 && (e.rawType == EventType.MouseDown || e.rawType == EventType.MouseUp || e.rawType == EventType.MouseDrag);
        }

        private void ObserveQuickClick(Event e, bool canvas, bool inside)
        {
            float now = Time.realtimeSinceStartup;
            Vector2 point = GUIUtility.GUIToScreenPoint(e.mousePosition);
            if (e.type == EventType.MouseDown && inside)
            {
                if (e.alt || e.control || e.shift || e.command || AltKey.Held || picker.IsOpen || !QuickColorAvailable ||
                    GUIUtility.hotControl != 0 || TextureTextFocused()) { ResetQuickClicks(); return; }
                string context = QuickPickerContext;
                if (quickDocument != document || quickContext != context || quickTool != tool || quickPreference != PaintColorPreferenceId)
                    quickFirstTime = -1f;
                quickDocument = document;
                quickContext = context;
                quickPreference = PaintColorPreferenceId;
                quickTool = tool;
                quickTracking = true;
                quickDragged = false;
                quickCanvas = canvas;
                quickDown = point;
                quickDownTime = now;
                return;
            }
            if (!quickTracking || canvas != quickCanvas) return;
            quickDragged |= (point - quickDown).sqrMagnitude >= 25f || e.alt || e.shift || e.command || e.control || AltKey.Held;
            if (e.rawType != EventType.MouseUp) return;
            quickTracking = false;
            if (!inside || quickDragged || now - quickDownTime >= 1f || !QuickColorAvailable)
            { ResetQuickClicks(); return; }
            if (quickFirstTime >= 0f && now - quickFirstTime < 1f && canvas == quickLastCanvas &&
                (point - quickLastPoint).sqrMagnitude <= 36f)
            {
                quickAnchor = point;
                quickScroll = Vector2.zero;
                quickPending = true;
                quickFirstTime = -1f;
                return;
            }
            quickFirstTime = quickDownTime;
            quickLastPoint = point;
            quickLastCanvas = canvas;
        }

        private Rect CursorColorRect()
        {
            bool alpha = quickContext == "Alpha" || quickContext == "Mask alpha";
            float w = Mathf.Min(294f, Screen.width), h = Mathf.Min(alpha ? 195f : 480f, Screen.height);
            return new Rect(Mathf.Clamp(quickAnchor.x, 0f, Screen.width - w),
                Mathf.Clamp(quickAnchor.y + 3f, 0f, Screen.height - h), w, h);
        }

        // An outside press dismisses this modal. Shield that press from the game's UI as well.
        internal Rect QuickColorBounds { get { return picker.CursorPopupOpen ? new Rect(0, 0, Screen.width, Screen.height) : new Rect(); } }

        private bool DismissQuickColorPress(EventType eventType, Rect card, Vector2 pointer)
        {
            if (eventType != EventType.MouseDown || card.Contains(pointer)) return false;
            picker.Close();
            ResetQuickClicks();
            return true;
        }

        internal void DrawQuickColor(UiTheme theme, bool allowed)
        {
            if (!quickPending && !picker.CursorPopupOpen)
            {
                if (quickDocument != null && (!allowed || !InProjectWork || quickDocument != document ||
                    Time.realtimeSinceStartup - quickDownTime >= 1f)) ResetQuickClicks();
                return;
            }
            if (!allowed || !QuickColorAvailable || quickDocument != document || quickContext != QuickPickerContext ||
                quickTool != tool || quickPreference != PaintColorPreferenceId)
            {
                if (picker.CursorPopupOpen) picker.Close();
                ResetQuickClicks();
                return;
            }
            if (picker.CursorPopupOpen && CancelKey.Pressed(Event.current))
            {
                picker.Close();
                ResetQuickClicks();
                Event.current.Use();
                return;
            }
            Rect bounds = CursorColorRect();
            if (quickPending)
            {
                if (Event.current.type != EventType.Layout) return;
                quickPending = false;
                Color value = paintColor;
                if (QuickLockedMask) value = new Color(value.r, value.r, value.r, value.r);
                picker.OpenCursorPopup(value, bounds);
            }
            // The modal must receive presses over the whole viewport, including other IMGUI windows.
            // Only the picker card is painted. Bounds and the pointer share the modal's top-left origin.
            string title = QuickLockedMask ? "Mask visibility" : mode == 4 ? "Mask value" : PlainColorLabel;
            GUI.ModalWindow(QuickColorWindowId, QuickColorBounds, delegate(int id)
            {
                Event e = Event.current;
                if (DismissQuickColorPress(e.rawType, bounds, e.mousePosition))
                {
                    if (e.type != EventType.Used) e.Use();
                    return;
                }
                GUI.Box(bounds, title, GUI.skin.window);
                GUILayout.BeginArea(new Rect(bounds.x + 6f, bounds.y + 22f, bounds.width - 12f, bounds.height - 28f));
                quickScroll = GUILayout.BeginScrollView(quickScroll);
                Color value = picker.DrawCursorPopup(bounds, quickContext, theme, paintColor); // By Claude (0.50.154): follows the rainbow
                paintColor = QuickLockedMask ? new Color(value.a, value.a, value.a, value.a) : value;
                GUILayout.EndScrollView();
                GUILayout.EndArea();
            }, GUIContent.none, GUIStyle.none);
            if (picker.CursorPopupOpen) GUI.BringWindowToFront(QuickColorWindowId);
        }
    }
}
