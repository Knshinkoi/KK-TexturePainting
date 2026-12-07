using BepInEx.Configuration;
using UnityEngine;
namespace ClothingFitPreview
{
    internal static class PaintMemoryPreferences
    {
        private static ConfigEntry<int> allowance;
        internal static readonly int[] MaskPresets = { 128, 256, 512 };
        private static ConfigEntry<int> maskLimit;
        // By Claude (0.50.225): 0 (the default) means "the size recommended for this graphics card", so every
        // user starts there and it follows the card if the game moves to another PC (user request). A size the
        // card cannot hold in one DirectX 11 buffer is never used.
        internal static int MaskChoiceMiB { get { return maskLimit == null ? 0 : maskLimit.Value; } }
        internal static int MaskLimitMiB
        {
            get
            {
                int memory = GraphicsMemoryMiB, chosen = MaskChoiceMiB;
                return chosen <= 0 ? RecommendedMaskMiB(memory) : System.Math.Min(chosen, SafeMaskMiB(memory));
            }
        }
        internal static void SetMaskLimit(int mib) { if (maskLimit != null) maskLimit.Value = mib; }

        // Dedicated graphics memory the game reports, in MiB; 0 or less when unknown.
        internal static int GraphicsMemoryMiB { get { return SystemInfo.graphicsMemorySize; } }

        // Cards report a little less than their size (an 8 GB card can say 8031 MB): round to whole GB.
        internal static int NominalMiB(int memory)
        {
            return memory >= 1024 ? (int)System.Math.Round(memory / 1024.0) * 1024 : memory;
        }

        // DirectX 11 lets one buffer use 128 MB, or a quarter of the card's memory when that is more.
        internal static int SafeMaskMiB(int memory)
        {
            return memory > 0 ? System.Math.Max(128, memory / 4) : int.MaxValue;
        }

        internal static bool MaskPresetSafe(int preset, int memory) { return preset <= SafeMaskMiB(memory); }

        // The largest preset that is at most 1/16 of the card's memory (masks are held once per painted
        // texture, inside the painting allowance of 1/4), and never below 128 MB. Unknown memory: 128 MB.
        internal static int RecommendedMaskMiB(int memory)
        {
            int best = MaskPresets[0];
            if (memory <= 0) return best;
            long nominal = NominalMiB(memory);
            foreach (int preset in MaskPresets)
                if (preset * 16L <= nominal && MaskPresetSafe(preset, memory) && preset > best) best = preset;
            return best;
        }

        internal static void Initialize(ConfigFile config)
        {
            // By Claude (0.50.225): a new key, so everyone starts on the recommended size. The earlier
            // "GpuMaskLimitMiB" (0.50.221-0.50.224) saved 128 for everyone who never chose, so it is no longer read.
            maskLimit = config.Bind("Painting", "GpuMaskSpaceMiB", 0, new ConfigDescription(
                "Maximum combined transparency mask size for GPU painting, in MiB. 0 = recommended for this graphics card (about 1/16 of its memory, at least 128).",
                new AcceptableValueList<int>(0, 128, 256, 512)));
            allowance = config.Bind("Painting", "GpuMemoryAllowanceMiB", 0, "GPU painting allowance in MiB. Zero selects 25% of reported VRAM, capped at 4096 MiB; unknown VRAM uses 512 MiB. This is not free-memory measurement.");
        }
        internal static int Automatic
        {
            get
            {
                return SystemInfo.graphicsMemorySize > 0 ? System.Math.Max(1, System.Math.Min(4096, SystemInfo.graphicsMemorySize / 4)) : 512;
            }
        }
        internal static int MiB
        {
            get
            {
                return allowance == null || allowance.Value <= 0 ? Automatic : System.Math.Max(64, System.Math.Min(65536, allowance.Value));
            }
        }
        internal static void Set(int value)
        {
            if (allowance != null)
                allowance.Value = value;
        }
        internal static long Bytes
        {
            get
            {
                return (long)MiB * 1024 * 1024;
            }
        }
    }
}
