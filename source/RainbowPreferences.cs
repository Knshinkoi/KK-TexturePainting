using BepInEx.Configuration;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.155): the Rainbow brush speed, remembered between sessions. 1x = once around the
    // color wheel in 8 seconds; the slider beside the wheel goes from 0.25x (32 s) to 4x (2 s).
    internal static class RainbowPreferences
    {
        internal const float MinimumSpeed = .25f, MaximumSpeed = 4f;
        private static ConfigEntry<float> speed;

        internal static void Initialize(ConfigFile config)
        {
            speed = config.Bind("Painting", "RainbowBrushSpeed", 1f, "Rainbow brush speed in the color picker: 1 = once around the color wheel in 8 seconds (0.25 to 4).");
        }

        internal static float Speed
        {
            get { return Clamp(speed == null ? 1f : speed.Value); }
            set { if (speed != null) speed.Value = Clamp(value); }
        }

        internal static float Clamp(float value)
        {
            if (float.IsNaN(value) || float.IsInfinity(value)) return 1f;
            return Mathf.Clamp(value, MinimumSpeed, MaximumSpeed);
        }

        // Slider position (0 = top, fast; 1 = bottom, slow) on a doubling scale, so 1x sits in the middle.
        internal static float FromFraction(float fraction)
        {
            float value = Mathf.Pow(2f, 2f - 4f * Mathf.Clamp01(fraction));
            value = Mathf.Round(value * 20f) / 20f; // steps of 0.05x
            if (Mathf.Abs(value - 1f) < .06f) value = 1f; // easy to get back to the normal speed
            return Clamp(value);
        }

        internal static float ToFraction(float value)
        {
            return Mathf.Clamp01((2f - Mathf.Log(Clamp(value), 2f)) / 4f);
        }

        internal static string Label(float value)
        {
            return Clamp(value).ToString(value < 1f ? "0.##" : "0.#", System.Globalization.CultureInfo.InvariantCulture) + "×";
        }
    }
}
