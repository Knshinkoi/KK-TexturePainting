using BepInEx.Configuration;
namespace ClothingFitPreview
{
    // By Claude (0.43.34): "Smooth brush edges". On by default. The CPU and GPU
    // painting paths both read this, so single- and multi-mesh strokes match.
    internal static class PaintEdgePreferences
    {
        private static ConfigEntry<bool> smooth;
        internal static void Initialize(ConfigFile config)
        {
            smooth = config.Bind("Painting", "SmoothBrushEdges", true, "Blend the edge of the round brush over about one texture pixel, like image editors do, so small and hard brushes paint soft lines instead of jagged steps.");
        }
        internal static bool Smooth
        {
            get { return smooth == null || smooth.Value; }
            set { if (smooth != null) smooth.Value = value; }
        }
    }
}
