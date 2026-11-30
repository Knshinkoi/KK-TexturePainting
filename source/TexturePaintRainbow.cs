using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.154): Rainbow brush. The rainbow button at the top right of the brush color picker
    // (and of the double middle-click picker) makes the brush color glide around the color wheel at one
    // constant speed, changing direction at random moments (user: constant speed, random direction).
    // Saturation, Brightness and alpha stay as the user set them. It keeps running after Done, so strokes
    // come out in rainbow colors: every stroke reads the brush color again each frame. Session only.
    internal sealed partial class TexturePaintingPanel
    {
        internal const float RainbowTurnsPerSecond = .125f; // once around the wheel in 8 seconds
        internal const float RainbowTurnMin = 1.5f, RainbowTurnMax = 4f; // seconds between direction draws
        private bool rainbowBrush, rainbowWired;
        private int rainbowDirection = 1;
        private float rainbowHue, rainbowNextTurn;
        private Color rainbowLast;

        // Full-color brush targets only: Main texture (not its transparency), Skin overlay and Hair gloss.
        private bool RainbowApplies
        {
            get { return !IsNormalTarget && PaintColorPreferenceId == SharedInkPreference && (mode == 0 || mode == OverlayMode || mode == HairGlossMode); }
        }

        // speed: the Rainbow speed slider (By Claude, 0.50.155), 1 = RainbowTurnsPerSecond.
        internal static float RainbowStep(float hue, int direction, float seconds, float speed = 1f)
        {
            return Mathf.Repeat(hue + (direction < 0 ? -1f : 1f) * RainbowTurnsPerSecond * RainbowPreferences.Clamp(speed) * Mathf.Max(0f, seconds), 1f);
        }

        private void WireRainbow()
        {
            if (rainbowWired) return;
            rainbowWired = true;
            picker.RainbowOffered = delegate(string id, string context)
            {
                return RainbowApplies && (id == PaintColorPreferenceId || id == "cursor-popup") && context != "Alpha" && context != "Mask alpha";
            };
            picker.RainbowOn = delegate { return rainbowBrush; };
            picker.RainbowToggle = ToggleRainbow;
        }

        private void ToggleRainbow()
        {
            rainbowBrush = !rainbowBrush;
            if (!rainbowBrush) return;
            Color current = paintColor;
            float s, v;
            ColorWheelPicker.ToHSV(current, out rainbowHue, out s, out v);
            rainbowDirection = Random.value < .5f ? -1 : 1;
            rainbowNextTurn = Time.realtimeSinceStartup + Random.Range(RainbowTurnMin, RainbowTurnMax);
            rainbowLast = current;
        }

        private static bool NearColor(Color a, Color b)
        {
            return Mathf.Abs(a.r - b.r) < .002f && Mathf.Abs(a.g - b.g) < .002f && Mathf.Abs(a.b - b.b) < .002f && Mathf.Abs(a.a - b.a) < .002f;
        }

        private void TickRainbow(bool isActive)
        {
            WireRainbow();
            if (!rainbowBrush || !isActive || !RainbowApplies) return;
            Color current = paintColor;
            float h, s, v;
            ColorWheelPicker.ToHSV(current, out h, out s, out v);
            // A new hue picked on the wheel (or the eyedropper) becomes the rainbow's starting point.
            if (!NearColor(current, rainbowLast) && s > .02f && v > .02f) rainbowHue = h;
            float now = Time.realtimeSinceStartup;
            if (now >= rainbowNextTurn)
            {
                rainbowDirection = Random.value < .5f ? -1 : 1;
                rainbowNextTurn = now + Random.Range(RainbowTurnMin, RainbowTurnMax);
            }
            rainbowHue = RainbowStep(rainbowHue, rainbowDirection, Mathf.Min(Time.unscaledDeltaTime, .1f), RainbowPreferences.Speed);
            Color next = ColorWheelPicker.HSV(rainbowHue, s, v, current.a);
            paintColor = next;
            rainbowLast = next;
        }
    }
}
