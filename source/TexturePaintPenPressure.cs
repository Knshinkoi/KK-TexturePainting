using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    // By Claude (0.43.22): pen pressure in 3D and 2D painting and in Brush selection.
    internal sealed partial class TexturePaintingPanel
    {
        private float penStrokeLast = 1f;
        private bool penSettingsOpen;

        private void PenStrokeStart() { penStrokeLast = PenPressure.Current; }

        // Pressure at the start and end of one stroke segment. A click starts fresh;
        // Steady strokes also smooth the pressure.
        private void PenSegment(bool start, out float from, out float to)
        {
            float now = PenPressure.Current;
            if (start) penStrokeLast = now;
            else if (stabilized) now = Mathf.Lerp(penStrokeLast, now, .45f);
            from = penStrokeLast; to = now; penStrokeLast = now;
        }

        // Dab spacing follows the smaller size of the segment, so light strokes stay unbroken.
        private static float PenSpacingScale(float from, float to)
        { return Mathf.Min(PenPressure.SizeScale(from), PenPressure.SizeScale(to)); }

        private static void ApplyPen(ref PaintSample sample, float pressure)
        {
            sample.OpacityScale = Mathf.Max(.001f, PenPressure.OpacityScale(pressure));
            sample.FlowScale = Mathf.Max(.001f, PenPressure.FlowScale(pressure));
        }

        private void DrawPenPressure(UiTheme theme)
        {
            bool previous = GUI.enabled;
            GUILayout.BeginHorizontal();
            // By Claude (0.43.30): the toolbar has this switch as an icon in its first row.
            bool use = toolbarFlow || toolChips ? PenPressure.Enabled : // By Claude (0.43.84): a chip in the Paint tools card
                GUILayout.Toggle(PenPressure.Enabled, new GUIContent("Use pen pressure",
                "With a drawing tablet, pressing harder makes the brush bigger or stronger. A mouse always paints at full strength. Turn this off if your tablet behaves oddly."));
            if (use != PenPressure.Enabled) { PenPressure.Enabled = use; PenPressure.MarkChanged(); PenPressure.SetListening(use && active); }
            if (use) penSettingsOpen = GUILayout.Toggle(penSettingsOpen, new GUIContent("Settings", "Show what pen pressure changes and how it responds."), GUI.skin.button, GUILayout.Width(80));
            GUILayout.EndHorizontal();
            if (!use) return;
            if (DrawingMode) GUILayout.Label(SolidDrawing ? "Pen pressure controls opacity." : "Pen pressure controls stroke thickness.", theme.MeshDetail);
            GUILayout.Label(new GUIContent(PenPressure.Status, "The bar shows the pen pressure right now."), theme.MeshDetail);
            Rect bar = GUILayout.GetRect(10, 6, GUILayout.ExpandWidth(true));
            if (Event.current.type == EventType.Repaint)
            {
                Color old = GUI.color;
                GUI.color = new Color(1, 1, 1, .15f); GUI.DrawTexture(bar, Texture2D.whiteTexture);
                if (PenPressure.PenNear)
                {
                    GUI.color = new Color(.38f, .9f, .47f, .9f);
                    GUI.DrawTexture(new Rect(bar.x, bar.y, bar.width * PenPressure.Current, bar.height), Texture2D.whiteTexture);
                }
                GUI.color = old;
            }
            if (!penSettingsOpen) { GUI.enabled = previous; return; }
            if (!DrawingMode)
            {
                GUILayout.BeginHorizontal();
                bool size = GUILayout.Toggle(PenPressure.Size, new GUIContent("Size", "Pressing harder makes the brush bigger, up to Brush size. Also used by Brush selection."));
                bool strength = GUILayout.Toggle(PenPressure.Opacity, new GUIContent("Opacity", "Pressing harder makes the stroke more opaque, up to Stroke opacity."));
                bool flow = GUILayout.Toggle(PenPressure.Flow, new GUIContent("Flow", "Pressing harder builds up paint faster, up to Flow."));
                GUILayout.EndHorizontal();
                if (size != PenPressure.Size || strength != PenPressure.Opacity || flow != PenPressure.Flow)
                { PenPressure.Size = size; PenPressure.Opacity = strength; PenPressure.Flow = flow; PenPressure.MarkChanged(); }
            }
            float value;
            if (DrawingMode ? !SolidDrawing : PenPressure.Size)
            {
                value = PaintSlider("Smallest size", PenPressure.MinimumSize * 100, 0, 100, "%", "Brush size at the lightest touch, as a share of Brush size.", theme, false) / 100;
                if (value != PenPressure.MinimumSize) { PenPressure.MinimumSize = value; PenPressure.MarkChanged(); }
            }
            if (DrawingMode ? SolidDrawing : PenPressure.Opacity)
            {
                value = PaintSlider("Lowest opacity", PenPressure.MinimumOpacity * 100, 0, 100, "%", "Stroke opacity at the lightest touch, as a share of Stroke opacity.", theme, false) / 100;
                if (value != PenPressure.MinimumOpacity) { PenPressure.MinimumOpacity = value; PenPressure.MarkChanged(); }
            }
            if (!DrawingMode && PenPressure.Flow)
            {
                value = PaintSlider("Lowest flow", PenPressure.MinimumFlow * 100, 0, 100, "%", "Flow at the lightest touch, as a share of Flow.", theme, false) / 100;
                if (value != PenPressure.MinimumFlow) { PenPressure.MinimumFlow = value; PenPressure.MarkChanged(); }
            }
            GUILayout.Label(new GUIContent("Pressure response: " + (PenPressure.Curve < .95f ? "soft" : PenPressure.Curve > 1.05f ? "firm" : "even") + " (" + PenPressure.Curve.ToString("0.0") + ")",
                "Soft (left) reacts strongly to light touches. Firm (right) needs a harder press for the same result."));
            value = GUILayout.HorizontalSlider(PenPressure.Curve, .2f, 4f, theme.Skin.horizontalSlider, theme.Skin.horizontalSliderThumb);
            if (Mathf.Abs(value - PenPressure.Curve) > .001f) { PenPressure.Curve = value; PenPressure.MarkChanged(); }
            GUI.enabled = previous;
        }
    }
}
