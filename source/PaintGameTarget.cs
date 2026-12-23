namespace ClothingFitPreview
{
    internal static class PaintGameTarget
    {
#if KKS

        // Sunshine samples display-authored interface artwork in linear color space.
        // By Claude (2026-12-23): use this for every color picture shown in our windows. A raw one shows gray 128 as 188 here.
        internal const bool LinearUiTextures = false;
        // By Claude (2026-12-23): real colors for the raw texture on the model. The 2D view already shows them in Sunshine.
        internal static readonly bool TrueColorPreview = true;
        internal const string Maker = "KoikatsuSunshine";
        internal const string ModPrefix = "KKS_";
        internal const string Sideloader = "KKS_Sideloader";
        internal const string MonoRuntime = "mono-2.0-bdwgc.dll";
#else

        internal const bool LinearUiTextures = true;
        // By Claude (0.50.292): real colors in the 2D view and on the model.
        internal static readonly bool TrueColorPreview = true;
        internal const string Maker = "Koikatu";
        internal const string ModPrefix = "KK_";
        internal const string Sideloader = "Sideloader";
        internal const string MonoRuntime = "mono.dll";
#endif
    }
}
