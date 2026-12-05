namespace ClothingFitPreview
{
    internal static class PaintGameTarget
    {
#if KKS

        // Sunshine samples display-authored interface artwork in linear color space.
        internal const bool LinearUiTextures = false;
        internal const string Maker = "KoikatsuSunshine";
        internal const string ModPrefix = "KKS_";
        internal const string Sideloader = "KKS_Sideloader";
        internal const string MonoRuntime = "mono-2.0-bdwgc.dll";
#else

        internal const bool LinearUiTextures = true;
        internal const string Maker = "Koikatu";
        internal const string ModPrefix = "KK_";
        internal const string Sideloader = "Sideloader";
        internal const string MonoRuntime = "mono.dll";
#endif
    }
}
