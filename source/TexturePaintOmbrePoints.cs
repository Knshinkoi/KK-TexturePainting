using System;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class OmbrePin
        {
            internal Renderer Renderer;
            internal int Slot, Face, A, B, C;
            internal Vector3 Barycentric;
        }

        private readonly OmbrePin[] ombrePins = new OmbrePin[2];
        private static readonly GUIContent[] OmbrePlacementModes = {
            new GUIContent("Garment direction", "Fade one color in along a garment axis."),
            new GUIContent("Two points on model", "Pick the start and end of a two-color gradient directly on the model.")
        };
        private Color ombreFirstColor = new Color(.16f, .72f, .92f);
        private Color ombreLastColor = new Color(.62f, .28f, .9f);
        private bool ombreTwoPoints;
        private int ombreSettingsFrame = -3;
        private int ombreArmed = -1, ombreDragging = -1, ombreHotControl, ombrePinRevision;

        private void ResetOmbrePoints()
        {
            CancelOmbrePick();
            ombrePins[0] = ombrePins[1] = null;
            ombrePinRevision++;
        }

        private void CancelOmbrePick()
        {
            ombreArmed = ombreDragging = -1;
            if (ombreHotControl != 0 && GUIUtility.hotControl == ombreHotControl) GUIUtility.hotControl = 0;
            ombreHotControl = 0;
        }

        private void DrawOmbreSettings(UiTheme theme)
        {
            bool two = GUILayout.Toolbar(ombreTwoPoints ? 1 : 0, OmbrePlacementModes, theme.BakeSetting) == 1;
            if (two != ombreTwoPoints) { CancelOmbrePick(); ombreTwoPoints = two; }
            if (two)
            {
                ombreSettingsFrame = Time.frameCount;
                bool before = GUI.enabled;
                GUI.enabled = before && enabled && !Busy && !gesture && !document.IsNormalMap && !UvEditing && placement == null;
                GUILayout.BeginHorizontal();
                DrawOmbrePickButton(0, "start", theme);
                DrawOmbrePickButton(1, "end", theme);
                GUILayout.EndHorizontal();
                GUI.enabled = before;
                GUILayout.Label(!enabled ? "Turn editing on to place the points." : ombreArmed >= 0 ?
                    "Click the fabric to place the " + (ombreArmed == 0 ? "start" : "end") + " point. Backspace cancels." :
                    "Drag a point on the model to move it. Beyond either point, its color stays solid.", theme.MeshDetail);
                ombreFirstColor = picker.Draw("texture-paint-ombre-first", "Start color", ombreFirstColor, theme, "Display color");
                ombreLastColor = picker.Draw("texture-paint-ombre-last", "End color", ombreLastColor, theme, "Display color");
            }
            else
            {
                ombreAxis = GUILayout.Toolbar(Mathf.Clamp(ombreAxis, 0, 2), OmbreAxisContent, theme.BakeSetting);
                ombreStart = Mathf.Round(PaintSlider("Fade starts at", ombreStart, 0, 100, "%", "Where the color starts to appear, from the start of the direction (0%) to its end (100%).", theme, false));
                ombreEnd = Mathf.Round(PaintSlider("Full color at", ombreEnd, 0, 100, "%", "Where the color reaches full strength.", theme, false));
            }
            ombreStrength = Mathf.Round(PaintSlider("Strength", ombreStrength, 10, 100, "%", "How strongly the gradient covers the texture underneath.", theme, false));
            if (!two) ombreFlip = GUILayout.Toggle(ombreFlip, new GUIContent("Reverse the direction", "Put the color at the start of the direction instead (for example at the top instead of the bottom)."));
        }

        private void DrawOmbrePickButton(int index, string name, UiTheme theme)
        {
            bool armed = ombreArmed == index;
            if (GUILayout.Button(new GUIContent(armed ? "Cancel picking " + name : "Pick " + name + " on model",
                "Click here, then click a visible part of the garment to place the " + name + " color."),
                armed ? theme.BakeSettingOn : theme.BakeSettingAction))
                ombreArmed = armed ? -1 : index;
        }

        private bool TryOmbrePoint(int index, out Vector3 point)
        {
            point = Vector3.zero;
            var pin = ombrePins[index];
            if (pin == null || !pin.Renderer) return false;
            TexturePaintSurface owner = null;
            if (!PaintAcrossCheckedMeshes)
            {
                if (target == pin.Renderer && slot == pin.Slot) owner = surface;
            }
            else
                foreach (var item in multiTargets)
                    if (item.Renderer == pin.Renderer && item.Slot == pin.Slot && item.Visible)
                    { owner = item.Surface; break; }
            if (owner == null || owner.Positions == null || owner.Triangles == null) return false;
            int i = pin.Face * 3;
            if (i < 0 || i + 2 >= owner.Triangles.Length ||
                owner.Triangles[i] != pin.A || owner.Triangles[i+1] != pin.B || owner.Triangles[i+2] != pin.C)
                return false;
            point = pin.Barycentric.x * owner.Positions[pin.A] + pin.Barycentric.y * owner.Positions[pin.B] + pin.Barycentric.z * owner.Positions[pin.C];
            return true;
        }

        private bool TryOmbreAxis(out Vector3 axis, out float first, out float last)
        {
            Vector3 start, end;
            first = last = 0; axis = Vector3.zero;
            if (!TryOmbrePoint(0, out start) || !TryOmbrePoint(1, out end)) return false;
            return BakeMore.TryTwoPointAxis(start, end, out axis, out first, out last);
        }

        private bool PlaceOmbrePoint(Camera camera, Vector2 mouse, int index)
        {
            TexturePaintSurface.Hit hit;
            if (!camera || !PickVisibleSelectionPoint(camera, mouse, out hit)) return false;
            var owner = PaintAcrossCheckedMeshes ? multiHitSurface : surface;
            Renderer renderer = target; int material = slot;
            if (PaintAcrossCheckedMeshes)
            {
                var item = multiTargets.Find(t => t.Surface == owner);
                if (item == null) return false;
                renderer = item.Renderer; material = item.Slot;
            }
            int i = hit.Face * 3;
            if (owner == null || owner.Triangles == null || owner.Positions == null || i < 0 || i + 2 >= owner.Triangles.Length) return false;
            var pin = ombrePins[index] ?? new OmbrePin();
            pin.Renderer = renderer; pin.Slot = material; pin.Face = hit.Face;
            pin.A = owner.Triangles[i]; pin.B = owner.Triangles[i + 1]; pin.C = owner.Triangles[i + 2];
            pin.Barycentric = Barycentric(hit.Point, owner.Positions[pin.A], owner.Positions[pin.B], owner.Positions[pin.C]);
            ombrePins[index] = pin;
            ombrePinRevision++;
            return true;
        }

        private bool OmbrePinOnScreen(int index, Camera camera, out Vector2 screen)
        {
            Vector3 point;
            screen = Vector2.zero;
            if (!TryOmbrePoint(index, out point)) return false;
            var projected = camera.WorldToScreenPoint(point);
            screen = new Vector2(projected.x, Screen.height - projected.y);
            return projected.z > 0;
        }

        private int NearestOmbreHandle(Camera camera, Vector2 mouse)
        {
            int nearest = -1; float radiusSquared = 12f * 12f;
            for (int i = 0; i < 2; i++)
            {
                Vector2 marker;
                if (!OmbrePinOnScreen(i, camera, out marker)) continue;
                float d = (mouse - marker).sqrMagnitude;
                if (d < radiusSquared) { radiusSquared = d; nearest = i; }
            }
            return nearest;
        }

        private bool OmbreHandlesActive
        {
            get { return bakeOpen && bakeEffect == BakeOmbre && ombreTwoPoints && bakeJob == null && enabled && CanEditTarget &&
                InProjectWork && textureGeometryReady && !pickingScreenColor && !HasPendingConfirmation &&
                (layersFloating ? layersFloatVisible && !layersFloatMinimized : layersSection) && Time.frameCount - ombreSettingsFrame <= 1 &&
                !UvEditing && placement == null && !picker.IsOpen && !Busy && !gesture && !multiHistory.IsOpen; }
        }

        private bool HandleOmbrePoints(Event e, int control)
        {
            if (!OmbreHandlesActive || inputSuspended || AltKey.Held)
            {
                if (ombreDragging >= 0) CancelOmbrePick();
                return false;
            }
            if (ombreDragging >= 0 && (e.rawType == EventType.MouseUp || e.type == EventType.Ignore || GUIUtility.hotControl != ombreHotControl))
            {
                CancelOmbrePick();
                if (e.type == EventType.MouseUp) e.Use();
                return true;
            }
            if (TextureTextFocused() || (GUIUtility.hotControl != 0 && GUIUtility.hotControl != ombreHotControl)) return false;
            if (ombreArmed >= 0 && CancelKey.Pressed(e)) { CancelOmbrePick(); e.Use(); return true; }
            if (e.button != 0 || (e.type != EventType.MouseDown && e.type != EventType.MouseDrag)) return false;
            if (PointerOverPaintUi(e.mousePosition)) return ombreDragging >= 0;
            Camera camera = Camera.main;
            if (!camera) return false;
            if (e.type == EventType.MouseDrag)
            {
                if (ombreDragging < 0) return false;
                PlaceOmbrePoint(camera, e.mousePosition, ombreDragging);
            }
            else if (ombreArmed >= 0)
            {
                int picked = ombreArmed;
                if (PlaceOmbrePoint(camera, e.mousePosition, picked))
                    ombreArmed = picked == 0 && ombrePins[1] == null ? 1 : -1;
                else Message("Click a visible part of the painting target.");
            }
            else
            {
                int handle = NearestOmbreHandle(camera, e.mousePosition);
                if (handle < 0) return false;
                ombreDragging = handle;
                GUIUtility.hotControl = ombreHotControl = control;
            }
            e.Use();
            return true;
        }

        private bool DrawOmbrePoints(Camera camera, Vector2 mouse)
        {
            if (!OmbreHandlesActive || !camera) return false;
            Vector2 a, b;
            bool first = OmbrePinOnScreen(0, camera, out a), last = OmbrePinOnScreen(1, camera, out b);
            if (first && last) DrawOmbreGuideLine(a, b, 0);
            if (first && !OmbreHandleUnderWindow(a)) DrawOmbreHandle(a, ombreFirstColor, false);
            if (last && !OmbreHandleUnderWindow(b)) DrawOmbreHandle(b, ombreLastColor, true);
            return !PointerOverPaintUi(mouse) && !AltKey.Held && (ombreArmed >= 0 || ombreDragging >= 0 || NearestOmbreHandle(camera, mouse) >= 0);
        }

        private bool OmbreHandleUnderWindow(Vector2 point)
        {
            Rect handle = new Rect(point.x - 10f, point.y - 10f, 20f, 20f);
            return handle.Overlaps(floatingLayersBounds) || handle.Overlaps(floatingToolsBounds) ||
                handle.Overlaps(ReferenceOverlay.InteractiveBounds);
        }

        // Line() already clips the main window, checklist and toolbar. The model guide
        // can span the entire screen, so split around the detached windows as well.
        private void DrawOmbreGuideLine(Vector2 a, Vector2 b, int window)
        {
            if (window == 3) { Line(a, b, Color.white, 1); return; }
            Rect bounds = window == 0 ? floatingLayersBounds : window == 1 ? floatingToolsBounds : ReferenceOverlay.InteractiveBounds;
            Vector2 d = b - a;
            float low, high;
            if (bounds.width <= 0 || !CrossesPanel(a, d, bounds, 1, out low, out high))
            {
                DrawOmbreGuideLine(a, b, window + 1);
                return;
            }
            if (low > 0) DrawOmbreGuideLine(a, a + low * d, window + 1);
            if (high < 1) DrawOmbreGuideLine(a + high * d, b, window + 1);
        }

        private void DrawOmbreHandle(Vector2 position, Color color, bool end)
        {
            Circle(position, 8, Color.black, 4);
            Circle(position, 8, color, 2);
            Line(position + Vector2.left * 4, position + Vector2.right * 4, Color.white, 2);
            if (end) Line(position + Vector2.up * 4, position + Vector2.down * 4, Color.white, 2);
        }
    }
}
