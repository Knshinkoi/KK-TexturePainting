using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    // By Claude (0.43.22): pen pressure in 3D and 2D painting and in Brush selection.
    internal sealed partial class TexturePaintingPanel
    {
        private float penStrokeLast = 1f;
        private bool penSettingsOpen;

        private StrokeStabilizer follower;
        private static bool stabilized
        {
            get { return PenPressure.Stabilize; }
            set { if (PenPressure.Stabilize != value) { PenPressure.Stabilize = value; PenPressure.MarkChanged(); } }
        }
        private static bool SmoothingStroke { get { return stabilized && PenPressure.Stabilization > 0; } }
        private void PenStrokeStart(Vector2 point)
        {
            penStrokeLast = PenPressure.Current;
            follower.Begin(point, penStrokeLast, StrokeStabilizer.Now);
        }
        private Vector2 FollowStroke(Vector2 point)
        {
            return SmoothingStroke ? follower.Follow(point, PenPressure.Current, PenPressure.Stabilization, StrokeStabilizer.Now) : point;
        }

        // Pressure at the start and end of one stroke segment. A click starts fresh;
        // Stay in sync with the pointer. On release keep the last drawing
        // pressure so the pen lifting cannot produce a full-size final dot.
        private void PenSegment(bool start, out float from, out float to)
        {
            float now = SmoothingStroke && !StraightStroke ? follower.Pressure : PenPressure.Current;
            if (start) penStrokeLast = now;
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

        private const string StabilizerTip = "Smooth small hand movements by letting the brush follow a little behind your mouse or pen.";
        private void DrawPenPressure(UiTheme theme)
        {
            bool toolbar = toolbarFlow && !toolChips;
            Color accent = ToolAccent(tool);
            if (!DrawingMode && (!toolbar || toolbarStrokeIcons > 0))
            {
                if (!toolbar) stabilized = Chip(stabilized, "Stroke stabilizer", StabilizerTip, theme, accent);
                if (stabilized)
                {
                    int amount = Mathf.RoundToInt(PaintSlider("Stabilization", PenPressure.Stabilization, 0, 100, "%",
                        "At 0% the brush follows immediately. Increase this to smooth out wobbles. Try 45% to start.", theme, false));
                    if (amount != PenPressure.Stabilization) { PenPressure.Stabilization = amount; PenPressure.MarkChanged(); }
                    GUILayout.Label("Higher values smooth shaky lines but add more delay.", theme.MeshDetail);
                }
            }
            if (toolbar && !PenPressure.Enabled) return;
            GUILayout.BeginHorizontal();
            bool use = toolbar || Chip(PenPressure.Enabled, "Pen pressure", PenPressureTip, theme, accent);
            if (use != PenPressure.Enabled) { PenPressure.Enabled = use; PenPressure.MarkChanged(); PenPressure.SetListening(use && active); }
            if (use) penSettingsOpen = GUILayout.Toggle(penSettingsOpen, new GUIContent("Settings", "Show what pen pressure changes and how it responds."), GUI.skin.button, GUILayout.Width(80));
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            if (!use) return;
            if (DrawingMode) GUILayout.Label(SolidDrawing ?
                (PenPressure.Opacity ? "Pressure changes opacity." : "Opacity stays fixed. Enable Opacity in Settings to use pressure.") :
                (PenPressure.Size ? "Pressure changes line thickness." : "Line thickness stays fixed. Enable Size in Settings to use pressure."), theme.MeshDetail);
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
            if (!penSettingsOpen) return;
            GUILayout.Label("Pressure affects", theme.LayerSliderLabel);
            bool size = PenPressure.Size, strength = PenPressure.Opacity, flow = PenPressure.Flow;
            GUILayout.BeginHorizontal();
            if (!SolidDrawing)
                size = GUILayout.Toggle(size, new GUIContent("Size", "Press lightly for a thinner stroke. The Brush size slider sets the largest size. This also controls spray dot size and brush selection."));
            if (!DrawingMode || SolidDrawing)
                strength = GUILayout.Toggle(strength, new GUIContent("Opacity", "Press lightly for a fainter mark. Turn this off to keep your chosen opacity even on thin lines."));
            if (!DrawingMode)
                flow = GUILayout.Toggle(flow, new GUIContent("Flow", "Press harder to build up paint faster as you draw over the same spot."));
            GUILayout.EndHorizontal();
            if (size != PenPressure.Size || strength != PenPressure.Opacity || flow != PenPressure.Flow)
            {
                PenPressure.Size = size; PenPressure.Opacity = strength; PenPressure.Flow = flow; PenPressure.MarkChanged();
            }
            float value;
            if (!SolidDrawing && PenPressure.Size)
            {
                value = PaintSlider("Smallest size", PenPressure.MinimumSize * 100, 0, 100, "%", "Brush size at the lightest touch, as a share of Brush size.", theme, false) / 100;
                if (value != PenPressure.MinimumSize) { PenPressure.MinimumSize = value; PenPressure.MarkChanged(); }
            }
            if ((!DrawingMode || SolidDrawing) && PenPressure.Opacity)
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
            if (GUILayout.Button(new GUIContent("Reset pressure settings", "Restore size only, a 5% minimum size and an even response for all tools. This leaves the stroke stabilizer alone.")))
                PenPressure.ResetPressure();
        }
    }
}
