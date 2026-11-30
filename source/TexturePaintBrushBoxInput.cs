using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        // A press owns its view and modifiers until release. Raster work and
        // undo history both start only after the final box is known.
        private sealed class BrushBoxPress
        {
            internal TexturePaintDocument Document;
            internal Renderer Renderer;
            internal int Slot;
            internal Camera View;
            internal DragPaintSettings Paint;
            internal bool OnCanvas, Multi, Add, Remove;
            internal Vector2 Start, End;
        }
        private BrushBoxPress brushBoxPress;
        private bool dragPaintMode;
        private bool DragPainting { get { return dragPaintMode && tool == 0 && DragPaintSupported; } }
        private bool UsingBrushBox { get { return SelectingBrushBox || DragPainting; } }

        private void BeginBrushBox(Event e, int control, Camera view, bool onCanvas)
        {
            DragPaintSettings paint = DragPainting ? CaptureDragPaintSettings(onCanvas) : null;
            FlushSelectionRecord();
            brushBoxPress = new BrushBoxPress { Document = document, Renderer = target, Slot = slot,
                View = view, Paint = paint, OnCanvas = onCanvas, Multi = PaintAcrossCheckedMeshes,
                Add = e.control && !e.shift, Remove = e.shift, Start = e.mousePosition, End = e.mousePosition };
            canvasStroke = onCanvas;
            if (onCanvas) canvasSelection = true;
            gesture = true;
            finishStroke = false;
            paintHotControl = control;
            GUIUtility.hotControl = control;
        }

        private bool BrushBoxCanContinue(BrushBoxPress press, Event e)
        {
            return (press.Paint == null ? SelectingBrushBox : DragPainting) && active && enabled && CanEditTarget && textureGeometryReady &&
                press.Document == document && press.Renderer == target && press.Slot == slot &&
                press.Multi == PaintAcrossCheckedMeshes && GUIUtility.hotControl == paintHotControl &&
                !makerFraming && !UvEditing && !HasPendingConfirmation && !picker.IsOpen &&
                !e.alt && !AltKey.Held && !(e.rawType == EventType.KeyDown && e.keyCode == KeyCode.Escape);
        }

        private static Vector2 ClampBrushBoxPoint(Rect area, Vector2 point)
        {
            return new Vector2(Mathf.Clamp(point.x, area.xMin, area.xMax), Mathf.Clamp(point.y, area.yMin, area.yMax));
        }

        private static void UseBrushBoxEvent(Event e)
        {
            if (e.type != EventType.Used && e.type != EventType.Repaint && e.type != EventType.Layout)
                e.Use();
        }

        internal void CancelBrushBoxPress()
        {
            if (brushBoxPress == null) return;
            gesture = false;
            ReleasePaintControl();
        }

        private void ContinueBrushBox(Event e, Rect bounds, Rect image, bool viewAvailable)
        {
            var press = brushBoxPress;
            if (!viewAvailable || !BrushBoxCanContinue(press, e))
            {
                CancelBrushBoxPress();
                if (e.rawType == EventType.KeyDown && e.keyCode == KeyCode.Escape) UseBrushBoxEvent(e);
                return;
            }
            bool repaint = e.type == EventType.Repaint;
            bool drag = e.rawType == EventType.MouseDrag && e.button == 0;
            bool release = e.rawType == EventType.MouseUp && e.button == 0;
            if (!repaint && !drag && !release) return;
            if (bounds.width <= 0 || bounds.height <= 0) { CancelBrushBoxPress(); return; }
            press.End = press.Paint != null && press.OnCanvas ? e.mousePosition : ClampBrushBoxPoint(bounds, e.mousePosition);
            if (repaint && !Input.GetMouseButton(0)) release = true;
            if (release)
            {
                var start = ClampBrushBoxPoint(bounds, press.Start);
                CancelBrushBoxPress(); // Complete runs with the pointer released, and may queue work.
                if (press.OnCanvas)
                {
                    if (press.Paint != null)
                        Attempt(delegate { CompleteCanvasDragPaint(image, bounds, press.Start, press.End, press.Paint); });
                    else
                        Attempt(delegate { CompleteCanvasBrushBox(image, start, press.End, press.Add, press.Remove); });
                }
                else
                {
                    Vector2 min = Vector2.Min(start, press.End), max = Vector2.Max(start, press.End);
                    var box = Rect.MinMaxRect(min.x, min.y, max.x, max.y);
                    if ((start - press.End).sqrMagnitude < 25f)
                        box = new Rect(press.End.x, press.End.y, 0, 0);
                    if (press.Paint != null)
                        Attempt(delegate { CompleteModelDragPaint(press.View, box, press.Paint); });
                    else
                        Attempt(delegate { CompleteModelBrushBox(press.View, box, press.Add, press.Remove); });
                }
            }
            if (release || drag) UseBrushBoxEvent(e);
        }
    }
}
