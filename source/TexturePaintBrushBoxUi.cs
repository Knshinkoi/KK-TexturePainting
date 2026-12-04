using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        // One screen-space mask belongs to the gesture. A hit from any graphic blocks
        // the texel, so depth sorting and allocating a RaycastResult for every hit are
        // unnecessary. Unusual raycasters still get their ordinary Unity query.
        private sealed class BoxUiGraphic
        {
            internal Graphic Graphic;
            internal Camera Camera;
            internal Rect Bounds, Solid;
            internal bool CheckFilters;
        }

        private static Rect BoxUiIntersection(Rect a, Rect b)
        {
            float x = Mathf.Max(a.xMin, b.xMin), y = Mathf.Max(a.yMin, b.yMin);
            return new Rect(x,y,Mathf.Max(0,Mathf.Min(a.xMax,b.xMax)-x),Mathf.Max(0,Mathf.Min(a.yMax,b.yMax)-y));
        }

        private static Rect BoxUiInset(Rect rect,float amount)
        {
            return new Rect(rect.xMin+amount,rect.yMin+amount,Mathf.Max(0,rect.width-2*amount),Mathf.Max(0,rect.height-2*amount));
        }

        private static Rect BoxUiToGui(Rect rect,int screenHeight,Vector2 shift)
        {
            return new Rect(rect.xMin-shift.x,screenHeight+shift.y-rect.yMax,rect.width,rect.height);
        }

        // RelativeMouseAt can remap coordinates or discard the half-pixel on some
        // Windows display configurations. A box crossing displays uses Unity itself.
        private static bool BoxUiDisplay(Rect area,int height,out Vector2 shift,out int display)
        {
            shift = Vector2.zero; display = -1;
            for (int i = 0; i < 4; i++)
            {
                Vector2 p = new Vector2((i & 1) == 0 ? area.xMin+.5f : area.xMax-.5f,
                    height-((i & 2) == 0 ? area.yMin+.5f : area.yMax-.5f));
                Vector3 native = Display.RelativeMouseAt(p);
                int index = native == Vector3.zero ? -1 : (int)native.z;
                Vector2 offset = index == -1 ? Vector2.zero : (Vector2)native-p;
                if (i == 0) { shift = offset; display = index; }
                else if (display != index || offset != shift) return false;
            }
            return display <= 0;
        }

        // Outer bounds include a small margin for native edge rounding. Only the
        // interior of a proven axis-aligned rectangle is eligible for direct fill.
        // Other pixels retain Unity's own RectangleContainsScreenPoint edge rule.
        private static bool BoxUiRect(RectTransform rect, Camera cam, int height, Vector2 shift,
            Vector3[] corners, out Rect outer, out Rect solid)
        {
            rect.GetWorldCorners(corners);
            float left = float.PositiveInfinity, top = left, right = float.NegativeInfinity, bottom = right;
            for (int i = 0; i < 4; i++)
            {
                Vector3 p = corners[i];
                if (cam)
                {
                    p = cam.WorldToScreenPoint(p);
                    if (!(p.z > cam.nearClipPlane)) { outer = solid = new Rect(); return false; }
                }
                p.x -= shift.x; p.y = height+shift.y-p.y;
                if (float.IsNaN(p.x) || float.IsNaN(p.y) || float.IsInfinity(p.x) || float.IsInfinity(p.y))
                { outer = solid = new Rect(); return false; }
                corners[i] = p;
                left = Mathf.Min(left,p.x); right = Mathf.Max(right,p.x);
                top = Mathf.Min(top,p.y); bottom = Mathf.Max(bottom,p.y);
            }
            var bounds = Rect.MinMaxRect(left,top,right,bottom);
            outer = BoxUiInset(bounds,-1f);
            bool aligned = corners[0].x == corners[1].x && corners[1].y == corners[2].y &&
                corners[2].x == corners[3].x && corners[3].y == corners[0].y;
            solid = aligned ? BoxUiInset(bounds,1f) : new Rect();
            return true;
        }

        // Match the filters Graphic.Raycast applies up to the first sorting canvas.
        // A custom Graphic override owns that entire decision; do not prune it by
        // a CanvasGroup or mask that its override might intentionally ignore.
        private static bool BoxUiFilters(BoxUiGraphic item, int height, Vector2 shift, Vector3[] corners, List<Component> parts,
            Dictionary<Type,bool> standardGraphics)
        {
            var kind = item.Graphic.GetType();
            if (kind != typeof(Image) && kind != typeof(RawImage) && kind != typeof(Text))
            {
                bool standard;
                if (!standardGraphics.TryGetValue(kind,out standard))
                {
                    var method = kind.GetMethod("Raycast",new[] { typeof(Vector2), typeof(Camera) });
                    standardGraphics.Add(kind,standard = method != null && method.DeclaringType == typeof(Graphic));
                }
                if (!standard) { item.CheckFilters = true; item.Solid = new Rect(); return true; }
            }
            bool ignoreGroups = false;
            for (var node = item.Graphic.transform; node; node = node.parent)
            {
                bool stop = false;
                node.GetComponents(parts);
                foreach (var part in parts)
                {
                    var canvas = part as Canvas;
                    if (canvas && canvas.overrideSorting) stop = true;
                    var filter = part as ICanvasRaycastFilter;
                    if (filter == null) continue;
                    var group = part as CanvasGroup;
                    if (group)
                    {
                        if (ignoreGroups) continue;
                        if (!filter.IsRaycastLocationValid(Vector2.zero,item.Camera)) return false;
                        ignoreGroups = group.ignoreParentGroups;
                        continue;
                    }
                    if (part.GetType() == typeof(Image))
                    {
                        var image = (Image)part;
                        if (image.alphaHitTestMinimumThreshold <= 0f) continue;
                        if (image.alphaHitTestMinimumThreshold > 1f) return false;
                        if (!image.overrideSprite && !image.sprite) continue;
                    }
                    if (part.GetType() == typeof(Mask) || part.GetType() == typeof(RectMask2D))
                    {
                        if (!((Behaviour)part).isActiveAndEnabled) continue;
                        Rect outer, inner;
                        if (BoxUiRect((RectTransform)part.transform,item.Camera,height,shift,corners,out outer,out inner))
                        {
                            item.Bounds = BoxUiIntersection(item.Bounds,outer);
                            item.Solid = BoxUiIntersection(item.Solid,inner);
                            item.CheckFilters = true; // Unity resolves the mask's remaining edge pixels.
                            continue;
                        }
                    }
                    item.CheckFilters = true;
                    item.Solid = new Rect();
                }
                if (stop) break;
            }
            return true;
        }

        private struct BoxUiSpan
        {
            internal int Left, Right, Bottom, Top;
        }

        private sealed class BoxUiRaycastArea
        {
            internal GraphicRaycaster Owner;
            internal readonly List<BoxUiSpan> Spans = new List<BoxUiSpan>();
        }

        private static void AddBoxUiSpan(ModelBrushBox box, Rect rect, List<BoxUiSpan> spans)
        {
            if (rect.width <= 0 || rect.height <= 0) return;
            var span = new BoxUiSpan {
                Left = Mathf.Max(0,Mathf.CeilToInt(rect.xMin-.5f)-box.UiLeft), Right = Mathf.Min(box.UiWidth,Mathf.CeilToInt(rect.xMax-.5f)-box.UiLeft),
                Top = Mathf.Max(0,Mathf.CeilToInt(rect.yMin-.5f)-box.UiTop), Bottom = Mathf.Min(box.UiHeight,Mathf.CeilToInt(rect.yMax-.5f)-box.UiTop) };
            if (span.Left < span.Right && span.Top < span.Bottom) spans.Add(span);
        }

        private static void FillBoxUiSpans(ModelBrushBox box,List<BoxUiSpan> spans)
        {
            if (spans.Count == 0) return;
            // Several full-size children often overlap one Maker panel. Write each
            // covered pixel once, even if many such graphics share its rectangle.
            spans.Sort((a,b) => a.Left.CompareTo(b.Left));
            var row = new byte[box.UiWidth];
            for (int x = 0; x < row.Length; x++) row[x] = 2;
            for (int y = 0; y < box.UiHeight; y++)
            {
                int end = 0;
                foreach (var span in spans)
                {
                    if (y < span.Top || y >= span.Bottom || span.Right <= end) continue;
                    int start = Math.Max(end,span.Left);
                    Buffer.BlockCopy(row,0,box.Ui,y*box.UiWidth+start,span.Right-start);
                    end = span.Right;
                    if (end == box.UiWidth) break;
                }
            }
        }

        private IEnumerable<int> BuildBoxUiSnapshot(ModelBrushBox box)
        {
            var editor = new[] { inputWindow, checklistBounds, customSlotBounds, toolbarBounds, toolbarPopupBounds,
                floatingToolsBounds, floatingLayersBounds, ReferenceOverlay.InteractiveBounds };
            var spans = new List<BoxUiSpan>();
            foreach (var rect in editor) AddBoxUiSpan(box,rect,spans);
            var system = EventSystem.current;
            if (!system) { FillBoxUiSpans(box,spans); yield break; }

            int height = Screen.height;
            var boxRect = new Rect(box.UiLeft,box.UiTop,box.UiWidth,box.UiHeight);
            Vector2 shift; int display;
            bool mapped = BoxUiDisplay(boxRect,height,out shift,out display);
            var unusual = new List<BoxUiRaycastArea>();
            var items = new List<BoxUiGraphic>();
            var corners = new Vector3[4];
            var parts = new List<Component>();
            var standardGraphics = new Dictionary<Type,bool>();
            foreach (var caster in PaintUiRaycasters())
            {
                if (!caster || !caster.IsActive()) continue;
                var canvas = caster.GetComponent<Canvas>(); var cam = caster.eventCamera;
                var kind = caster.GetType();
                var custom = kind != typeof(GraphicRaycaster) &&
                    kind.GetMethod("Raycast",new[] { typeof(PointerEventData),typeof(List<RaycastResult>) }).DeclaringType != typeof(GraphicRaycaster);
                var exact = new BoxUiRaycastArea { Owner = caster };
                if (!mapped || custom || !canvas || (cam && cam.targetTexture) || (cam ? cam.targetDisplay : canvas.targetDisplay) != 0)
                { AddBoxUiSpan(box,boxRect,exact.Spans); unusual.Add(exact); continue; }
                bool physics = canvas.renderMode != RenderMode.ScreenSpaceOverlay && caster.blockingObjects != GraphicRaycaster.BlockingObjects.None;
                var viewport = BoxUiToGui(cam ? cam.pixelRect : new Rect(0,0,Screen.width,height),height,shift);
                var graphics = GraphicRegistry.GetGraphicsForCanvas(canvas);
                for (int g = 0; g < graphics.Count; g++)
                {
                    var graphic = graphics[g];
                    if (!graphic || !graphic.isActiveAndEnabled || graphic.depth == -1 || !graphic.raycastTarget || graphic.canvasRenderer.cull) continue;
                    if (caster.ignoreReversedGraphics && Vector3.Dot(cam ? cam.transform.forward : Vector3.forward,graphic.transform.forward) <= 0f) continue;
                    Rect outer,inner;
                    if (!BoxUiRect(graphic.rectTransform,cam,height,shift,corners,out outer,out inner))
                    {
                        // If a quad crosses the camera plane, its corners do not
                        // bound the projected hit shape. Ask the original raycaster.
                        exact.Spans.Clear(); AddBoxUiSpan(box,boxRect,exact.Spans); break;
                    }
                    var item = new BoxUiGraphic { Graphic = graphic, Camera = cam,
                        Bounds = BoxUiIntersection(BoxUiIntersection(boxRect,outer),BoxUiInset(viewport,-1f)),
                        Solid = BoxUiIntersection(inner,BoxUiInset(viewport,1f)) };
                    if (item.Bounds.width <= 0 || item.Bounds.height <= 0 || !BoxUiFilters(item,height,shift,corners,parts,standardGraphics)) continue;
                    // Physics may obscure a graphic, but cannot create a hit outside
                    // its own rectangle. Run this exact caster only inside that union.
                    if (physics) { AddBoxUiSpan(box,item.Bounds,exact.Spans); continue; }
                    AddBoxUiSpan(box,item.Solid,spans);
                    if (item.Bounds.width > 0 && item.Bounds.height > 0) items.Add(item);
                }
                if (exact.Spans.Count != 0) unusual.Add(exact);
            }

            FillBoxUiSpans(box,spans);
            int work = 0;
            foreach (var item in items)
            {
                var graphic = item.Graphic;
                if (!graphic) continue;
                var cam = item.Camera;
                Rect viewport = cam ? cam.pixelRect : new Rect(0,0,Screen.width,height);
                int x0 = Mathf.CeilToInt(item.Bounds.xMin-.5f), x1 = Mathf.CeilToInt(item.Bounds.xMax-.5f);
                int y0 = Mathf.CeilToInt(item.Bounds.yMin-.5f), y1 = Mathf.CeilToInt(item.Bounds.yMax-.5f);
                int innerLeft = Math.Max(x0,Mathf.CeilToInt(item.Solid.xMin-.5f)), innerRight = Math.Min(x1,Mathf.CeilToInt(item.Solid.xMax-.5f));
                for (int y = y0; y < y1; y++)
                {
                    bool skipInterior = y+.5f >= item.Solid.yMin && y+.5f < item.Solid.yMax && innerLeft < innerRight;
                    for (int x = x0, at = (y-box.UiTop)*box.UiWidth+x0-box.UiLeft; x < x1; x++,at++)
                    {
                        if (skipInterior && x == innerLeft) { at += innerRight-x-1; x = innerRight-1; continue; }
                        if (box.Ui[at] == 2) continue;
                        var p = new Vector2(x+.5f+shift.x,height-y-.5f+shift.y);
                        if (p.x >= viewport.xMin && p.x <= viewport.xMax && p.y >= viewport.yMin && p.y <= viewport.yMax &&
                            RectTransformUtility.RectangleContainsScreenPoint(graphic.rectTransform,p,cam) &&
                            (!item.CheckFilters || graphic.Raycast(p,cam))) box.Ui[at] = 2;
                        if (++work >= 256) { work = 0; yield return 1; }
                    }
                }
            }
            if (unusual.Count == 0) yield break;
            var pointer = new PointerEventData(system);
            var hits = new List<RaycastResult>();
            foreach (var area in unusual)
            {
                area.Spans.Sort((a,b) => a.Left.CompareTo(b.Left));
                for (int y = 0; y < box.UiHeight; y++)
                {
                    int end = 0;
                    foreach (var span in area.Spans)
                    {
                        if (y < span.Top || y >= span.Bottom || span.Right <= end) continue;
                        int start = Math.Max(end,span.Left);
                        end = span.Right;
                        for (int x = start, at = y*box.UiWidth+start; x < end; x++,at++)
                        {
                            if (box.Ui[at] == 2) continue;
                            if (!area.Owner || !area.Owner.IsActive()) break;
                            pointer.Reset(); pointer.position = new Vector2(box.UiLeft+x+.5f,height-box.UiTop-y-.5f);
                            hits.Clear(); area.Owner.Raycast(pointer,hits);
                            if (hits.Count != 0) box.Ui[at] = 2;
                            // Give the frame budget back after each expensive probe.
                            yield return 1;
                        }
                    }
                }
            }
        }
    }
}
