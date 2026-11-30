using System;
using System.Runtime.InteropServices;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.38.0). Hold the right mouse button over the model or the 2D
    // view to adjust the brush without moving the pointer:
    //   left/right  -> stroke opacity (smear strength for Smear)
    //   up/down     -> softness  (0.39.0: swapped with flow)
    //   wheel       -> flow
    // The first clear movement chooses opacity or softness until release.
    // The pointer is returned to where the button was pressed every frame, so it
    // stays in place; the system pointer is hidden meanwhile to avoid flicker.
    internal sealed partial class TexturePaintingPanel
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct CursorPoint
        {
            public int X, Y;
        }
        [DllImport("user32.dll")] private static extern bool GetCursorPos(out CursorPoint point);
        [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);

        private const float BrushAdjustPerPixel = .0025f, BrushAdjustAxisPixels = 40f, BrushAdjustWheelStep = .05f;
        private bool brushAdjusting, brushAdjustIn2D, brushAdjustCursorWasVisible;
        private bool brushAdjustContext;
        private int brushAdjustAxis, brushAdjustShown; // axis: 0 undecided, 1 horizontal, 2 vertical; shown: 0 opacity, 1 flow, 2 softness
        private CursorPoint brushAdjustAnchor;
        private Vector2 brushAdjustLabelAt, brushAdjustTravel;
        private GUIStyle brushAdjustStyle;

        private bool BrushAdjustTool
        {
            get
            {
                return tool == 0 || tool == 1 || tool == 4 || tool == 5 || tool == CloneTool;
            }
        }

        // Right-button brush settings and middle-button texture settings share
        // the same dead zone, sensitivity, pointer anchor and cancellation.
        private bool BeginBrushAdjust(Event e, bool in2D)
        {
            bool contextual = e.button == 2;
            if (contextual && (ContextualBrushSetting == 0 || (in2D && !Input.GetKey(KeyCode.LeftShift))))
                return false;
            if (brushAdjusting || e.type != EventType.MouseDown || (e.button != 1 && !contextual) || e.alt ||
                AltKey.Held ||
                (!contextual && !BrushAdjustTool) || !enabled || !CanEditTarget || gesture || canvasStroke || picker.IsOpen || HasPendingConfirmation)
                return false;
            try
            {
                if (!GetCursorPos(out brushAdjustAnchor))
                    return false;
            }
            catch (Exception) { return false; }
            brushAdjustContext = contextual;
            brushAdjusting = true;
            brushAdjustIn2D = in2D;
            brushAdjustAxis = 0;
            brushAdjustShown = 0;
            brushAdjustTravel = Vector2.zero;
            brushAdjustLabelAt = e.mousePosition;
            brushAdjustCursorWasVisible = Cursor.visible;
            Cursor.visible = false;
            GUIUtility.keyboardControl = 0;
            e.Use();
            return true;
        }

        // While adjusting, mouse events belong to the adjustment so the wheel does
        // not also resize the brush or scroll the window.
        private bool ConsumeBrushAdjustEvent(Event e)
        {
            if (!brushAdjusting || e == null)
                return false;
            if (e.isMouse || e.type == EventType.ScrollWheel)
                e.Use();
            return true;
        }

        private void EndBrushAdjust()
        {
            if (!brushAdjusting)
                return;
            brushAdjusting = false;
            try
            {
                SetCursorPos(brushAdjustAnchor.X, brushAdjustAnchor.Y);
            }
            catch (Exception) { }
            Cursor.visible = brushAdjustCursorWasVisible;
        }

        // Runs once per frame from Tick.
        private void UpdateBrushAdjust()
        {
            if (!brushAdjusting)
                return;
            if (!active || !enabled || !CanEditTarget || (!brushAdjustContext && !BrushAdjustTool) || UvEditing || !Input.GetMouseButton(brushAdjustContext ? 2 : 1) ||
                (brushAdjustContext && (ContextualBrushSetting == 0 || brushAdjustIn2D && !Input.GetKey(KeyCode.LeftShift))) ||
                AltKey.Held)
            {
                EndBrushAdjust();
                return;
            }
            CursorPoint now;
            try
            {
                if (!GetCursorPos(out now))
                {
                    EndBrushAdjust();
                    return;
                }
                if (now.X != brushAdjustAnchor.X || now.Y != brushAdjustAnchor.Y)
                    SetCursorPos(brushAdjustAnchor.X, brushAdjustAnchor.Y);
            }
            catch (Exception) { EndBrushAdjust(); return; }
            float dx = now.X - brushAdjustAnchor.X, dy = brushAdjustAnchor.Y - now.Y; // up is positive
            if (quickTracking && brushAdjustContext && (brushAdjustAxis != 0 || (brushAdjustTravel + new Vector2(dx, dy)).sqrMagnitude >= 25f))
                quickDragged = true;
            if (brushAdjustAxis == 0)
            {
                brushAdjustTravel += new Vector2(dx, dy);
                // 0.39.0: a deliberate movement picks the setting; the travel used
                // to decide does not change the value, so it starts exactly where it was.
                if (Mathf.Abs(brushAdjustTravel.x) >= BrushAdjustAxisPixels || Mathf.Abs(brushAdjustTravel.y) >= BrushAdjustAxisPixels)
                    brushAdjustAxis = brushAdjustContext ? (Mathf.Abs(brushAdjustTravel.y) >= BrushAdjustAxisPixels ? 2 : 0) : Mathf.Abs(brushAdjustTravel.x) >= Mathf.Abs(brushAdjustTravel.y) ? 1 : 2;
                dx = dy = 0;
            }
            if (brushAdjustContext)
            {
                if (brushAdjustAxis == 2 && dy != 0)
                    AdjustContextualBrush(dy * BrushAdjustPerPixel);
                return;
            }
            if (brushAdjustAxis == 1 && dx != 0)
            {
                opacity = Mathf.Clamp01(opacity + dx * BrushAdjustPerPixel);
                brushAdjustShown = 0;
            }
            else if (brushAdjustAxis == 2 && dy != 0)
            {
                softness = Mathf.Clamp(softness + dy * BrushAdjustPerPixel, 0f, 2f);
                brushAdjustShown = 2;
            }
            float wheel = Input.mouseScrollDelta.y;
            if (wheel != 0 && !DragPainting)
            {
                if (tool != 4 && tool != 5)
                    flow = Mathf.Clamp(flow + Mathf.Sign(wheel) * BrushAdjustWheelStep, .01f, 1f);
                brushAdjustShown = 1;
            }
        }

        // Only the contextual target control, not stroke opacity or a hidden color channel.
        private int ContextualBrushSetting
        {
            get
            {
                if (DragPainting && PaintingMask) return 0;
                if (tool == 5) return 4; // By Claude (0.43.57): middle-drag up/down changes Blur amount
                if (IsNormalTarget)
                    return tool == 0 ? 1 : 0;
                if (UsesOriginalBrushColors || (tool != 0 && tool != 2 && tool != 3))
                    return 0;
                return mode == 0 && mainTransparency ? 2 : mode == 1 && !unlockAlphaColors ? 3 : 0;
            }
        }
        private string ContextualBrushSettingName
        {
            get
            {
                switch (ContextualBrushSetting)
                {
                    case 1: return "Relief strength";
                    case 2: return "Target opacity";
                    case 3: return "Mask visibility";
                    case 4: return "Blur amount";
                    default: return null;
                }
            }
        }

        private void AdjustContextualBrush(float delta)
        {
            int setting = ContextualBrushSetting;
            if (setting == 1)
            {
                normalRelief = Mathf.Clamp(normalRelief + delta, 0, 2);
                ConfigureNormalDocument();
            }
            else if (setting == 2)
            {
                Color value = paintColor;
                value.a = Mathf.Clamp01(value.a + delta);
                paintColor = value;
            }
            else if (setting == 3)
            {
                float value = Mathf.Clamp01(paintColor.r + delta);
                paintColor = new Color(value, value, value, value);
            }
            else if (setting == 4)
                blurAmount = Mathf.Clamp(blurAmount + delta * 40f, 1f, 16f); // about 10 px of movement per step
        }
        private string ContextualBrushText()
        {
            if (ContextualBrushSetting == 1)
                return "Relief strength: " + Mathf.RoundToInt(normalRelief * 100) + "%";
            if (ContextualBrushSetting == 4)
                return "Blur amount: " + BlurRadius + " px";
            float value = ContextualBrushSetting == 2 ? paintColor.a : paintColor.r;
            return (ContextualBrushSetting == 2 ? "Target opacity: " : "Mask visibility: ") + Mathf.RoundToInt(value * 100) + "% opaque";
        }
        private string BrushAdjustText()
        {
            if (brushAdjustContext)
                return ContextualBrushText();
            if (brushAdjustShown == 2)
                return "Brush softness: " + Mathf.RoundToInt(softness * 100) + "%";
            if (brushAdjustShown == 1)
                return tool == 4 ? "Smear does not use flow" : tool == 5 ? "Blur does not use flow" : "Brush flow: " + Mathf.RoundToInt(flow * 100) + "%";
            return (tool == 4 ? "Smear strength: " : tool == 5 ? "Blur strength: " : "Brush opacity: ") + Mathf.RoundToInt(opacity * 100) + "%";
        }

        // in2D: drawn by the 2D view (window coordinates); otherwise by the scene overlay.
        private void DrawBrushAdjustLabel(bool in2D)
        {
            if (!brushAdjusting || brushAdjustIn2D != in2D || Event.current == null || Event.current.type != EventType.Repaint)
                return;
            if (brushAdjustStyle == null)
            {
                brushAdjustStyle = new GUIStyle(GUI.skin.box) { fontSize = 13, alignment = TextAnchor.MiddleLeft, wordWrap = false };
                brushAdjustStyle.normal.textColor = Color.white;
                brushAdjustStyle.padding = new RectOffset(8, 8, 4, 4);
            }
            var content = new GUIContent(BrushAdjustText());
            Vector2 size = brushAdjustStyle.CalcSize(content);
            Rect rect = new Rect(brushAdjustLabelAt.x + 18, brushAdjustLabelAt.y - size.y - 6, size.x, size.y);
            Color previous = GUI.color;
            try
            {
                GUI.color = Color.white;
                GUI.Box(rect, content, brushAdjustStyle);
                GUI.Box(rect, content, brushAdjustStyle);
            }
            finally { GUI.color = previous; }
        }
    }
}
