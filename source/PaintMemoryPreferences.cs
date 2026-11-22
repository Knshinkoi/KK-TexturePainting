using BepInEx.Configuration;
using UnityEngine;
namespace ClothingFitPreview
{
    internal static class PaintMemoryPreferences
    {
        private static ConfigEntry<int> allowance;
        internal static void Initialize(ConfigFile config)
        {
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
