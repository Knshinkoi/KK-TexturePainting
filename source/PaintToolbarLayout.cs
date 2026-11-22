using System;
using BepInEx.Configuration;

namespace ClothingFitPreview
{
    // By Claude (0.43.27): the saved "paint tools in a toolbar" choice and the
    // toolbar's wrapping rule. Groups keep their left-to-right order. When a
    // line is full, the next whole group starts a new line; a group is never
    // split and never overlaps another. Spare width goes to groups that can grow.
    internal static class PaintToolbar
    {
        private static ConfigEntry<bool> detachedEntry;
        // By Claude (0.45.0): the Paint tools section in its own window, its place and width.
        private static ConfigEntry<bool> floatingEntry;
        private static ConfigEntry<float> floatingXEntry, floatingYEntry, floatingWidthEntry;
        private static ConfigEntry<bool> floatingProportionalEntry;
        private static ConfigEntry<float> floatingScaleEntry, floatingHeightLimitEntry;
        // By Claude (0.50.20): the Layers section in its own window, like the Paint tools window.
        private static ConfigEntry<bool> layersFloatEntry, layersFloatProportionalEntry;
        private static ConfigEntry<float> layersFloatXEntry, layersFloatYEntry, layersFloatWidthEntry, layersFloatScaleEntry, layersFloatHeightLimitEntry;

        internal static void Initialize(ConfigFile config)
        {
            detachedEntry = config.Bind("Paint toolbar", "Detached", false,
                "Show the texture painting tools in a toolbar at the bottom of the screen instead of inside the main window.");
            floatingEntry = config.Bind("Paint tools window", "Detached", false, "Show the Paint tools section in its own window.");
            floatingXEntry = config.Bind("Paint tools window", "X", -1f, "Left edge of the Paint tools window (pixels; -1 = beside the main window).");
            floatingYEntry = config.Bind("Paint tools window", "Y", -1f, "Top edge of the Paint tools window (pixels; -1 = beside the main window).");
            floatingWidthEntry = config.Bind("Paint tools window", "Width", 0f, "Layout width of the Paint tools window before scaling (0 = the main window's width).");
            floatingProportionalEntry = config.Bind("Paint tools window", "ScaleProportionally", false,
                "Have the corner grip scale the floating Paint tools layout as a whole.");
            floatingScaleEntry = config.Bind("Paint tools window", "Scale", 1f,
                new ConfigDescription("Size of the floating Paint tools window and its controls.",
                    new AcceptableValueRange<float>(WindowScaleMath.MinimumScale, WindowScaleMath.MaximumScale)));
            floatingHeightLimitEntry = config.Bind("Paint tools window", "LayoutHeightLimit", 0f,
                "Layout height limit carried over from a proportional drag of a scrolling window (0 = fit content).");
            layersFloatEntry = config.Bind("Layers window", "Detached", false, "Show the Layers section in its own window.");
            layersFloatXEntry = config.Bind("Layers window", "X", -1f, "Left edge of the Layers window (pixels; -1 = beside the main window).");
            layersFloatYEntry = config.Bind("Layers window", "Y", -1f, "Top edge of the Layers window (pixels; -1 = beside the main window).");
            layersFloatWidthEntry = config.Bind("Layers window", "Width", 0f, "Layout width of the Layers window before scaling (0 = the main window's width).");
            layersFloatProportionalEntry = config.Bind("Layers window", "ScaleProportionally", false,
                "Have the corner grip scale the floating Layers layout as a whole.");
            layersFloatScaleEntry = config.Bind("Layers window", "Scale", 1f,
                new ConfigDescription("Size of the floating Layers window and its controls.",
                    new AcceptableValueRange<float>(WindowScaleMath.MinimumScale, WindowScaleMath.MaximumScale)));
            layersFloatHeightLimitEntry = config.Bind("Layers window", "LayoutHeightLimit", 0f,
                "Layout height limit carried over from a proportional drag of a scrolling window (0 = fit content).");
        }

        internal static bool LayersFloating
        {
            get { return layersFloatEntry != null && layersFloatEntry.Value; }
            set { if (layersFloatEntry != null && layersFloatEntry.Value != value) layersFloatEntry.Value = value; }
        }
        internal static float LayersFloatX { get { return layersFloatXEntry == null ? -1f : layersFloatXEntry.Value; } set { if (layersFloatXEntry != null && layersFloatXEntry.Value != value) layersFloatXEntry.Value = value; } }
        internal static float LayersFloatY { get { return layersFloatYEntry == null ? -1f : layersFloatYEntry.Value; } set { if (layersFloatYEntry != null && layersFloatYEntry.Value != value) layersFloatYEntry.Value = value; } }
        internal static float LayersFloatWidth { get { return layersFloatWidthEntry == null ? 0f : layersFloatWidthEntry.Value; } set { if (layersFloatWidthEntry != null && layersFloatWidthEntry.Value != value) layersFloatWidthEntry.Value = value; } }
        internal static bool LayersFloatProportional
        {
            get { return layersFloatProportionalEntry != null && layersFloatProportionalEntry.Value; }
            set { if (layersFloatProportionalEntry != null && layersFloatProportionalEntry.Value != value) layersFloatProportionalEntry.Value = value; }
        }
        internal static float LayersFloatScale
        {
            get { return layersFloatScaleEntry == null ? 1f : layersFloatScaleEntry.Value; }
            set { if (layersFloatScaleEntry != null && layersFloatScaleEntry.Value != value) layersFloatScaleEntry.Value = value; }
        }
        internal static float LayersFloatHeightLimit
        {
            get { return layersFloatHeightLimitEntry == null ? 0f : layersFloatHeightLimitEntry.Value; }
            set { if (layersFloatHeightLimitEntry != null && layersFloatHeightLimitEntry.Value != value) layersFloatHeightLimitEntry.Value = value; }
        }

        internal static bool FloatingTools
        {
            get { return floatingEntry != null && floatingEntry.Value; }
            set { if (floatingEntry != null && floatingEntry.Value != value) floatingEntry.Value = value; }
        }
        internal static float FloatingX { get { return floatingXEntry == null ? -1f : floatingXEntry.Value; } set { if (floatingXEntry != null && floatingXEntry.Value != value) floatingXEntry.Value = value; } }
        internal static float FloatingY { get { return floatingYEntry == null ? -1f : floatingYEntry.Value; } set { if (floatingYEntry != null && floatingYEntry.Value != value) floatingYEntry.Value = value; } }
        internal static float FloatingWidth { get { return floatingWidthEntry == null ? 0f : floatingWidthEntry.Value; } set { if (floatingWidthEntry != null && floatingWidthEntry.Value != value) floatingWidthEntry.Value = value; } }
        internal static bool FloatingProportional
        {
            get { return floatingProportionalEntry != null && floatingProportionalEntry.Value; }
            set { if (floatingProportionalEntry != null && floatingProportionalEntry.Value != value) floatingProportionalEntry.Value = value; }
        }
        internal static float FloatingScale
        {
            get { return floatingScaleEntry == null ? 1f : floatingScaleEntry.Value; }
            set { if (floatingScaleEntry != null && floatingScaleEntry.Value != value) floatingScaleEntry.Value = value; }
        }
        internal static float FloatingHeightLimit
        {
            get { return floatingHeightLimitEntry == null ? 0f : floatingHeightLimitEntry.Value; }
            set { if (floatingHeightLimitEntry != null && floatingHeightLimitEntry.Value != value) floatingHeightLimitEntry.Value = value; }
        }

        internal static bool Detached
        {
            get { return detachedEntry != null && detachedEntry.Value; }
            set { if (detachedEntry != null && detachedEntry.Value != value) detachedEntry.Value = value; }
        }

        // minimum/maximum/grow describe each group; gap is the space between two
        // groups on the same line. Fills line[i] and width[i]; returns the line count.
        internal static int Flow(int count, float[] minimum, float[] maximum, float[] grow, float gap, float available, int[] line, float[] width)
        {
            if (count <= 0) return 0;
            available = Math.Max(1f, available);
            int lines = 0, start = 0;
            float used = 0;
            for (int i = 0; i < count; i++)
            {
                float need = minimum[i] + (i > start ? gap : 0);
                if (i > start && used + need > available)
                {
                    Spread(start, i, minimum, maximum, grow, gap, available, width);
                    lines++; start = i; used = 0; need = minimum[i];
                }
                line[i] = lines;
                used += need;
            }
            Spread(start, count, minimum, maximum, grow, gap, available, width);
            return lines + 1;
        }

        private static void Spread(int start, int end, float[] minimum, float[] maximum, float[] grow, float gap, float available, float[] width)
        {
            float spare = available - gap * (end - start - 1);
            for (int i = start; i < end; i++) { width[i] = minimum[i]; spare -= minimum[i]; }
            // A few passes hand leftover width on once a group reaches its maximum.
            for (int pass = 0; pass < 4 && spare > .5f; pass++)
            {
                float weights = 0;
                for (int i = start; i < end; i++) if (grow[i] > 0 && width[i] < maximum[i]) weights += grow[i];
                if (weights <= 0) break;
                float given = 0;
                for (int i = start; i < end; i++)
                {
                    if (grow[i] <= 0 || width[i] >= maximum[i]) continue;
                    float add = Math.Min(spare * grow[i] / weights, maximum[i] - width[i]);
                    width[i] += add; given += add;
                }
                spare -= given;
                if (given <= .01f) break;
            }
        }
    }
}
