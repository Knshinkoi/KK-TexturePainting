using System;
using System.Diagnostics;
using System.Reflection;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (2026-12-23): single-channel views and drawn lines already hold the exact colors to show.
    // Sunshine's interface converts every picture it draws, so gray 128 in them came out as 188. Its Unity has
    // a switch for that conversion; it is off only between Begin and End. Koikatu's interface does not convert,
    // so the calls are left out of the Koikatu build.
    internal static class StoredColorPictures
    {
        private static readonly PropertyInfo Conversion = typeof(GUIUtility).GetProperty("manualTex2SRGBEnabled",
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, typeof(bool), Type.EmptyTypes, null);
        private static readonly object On = true, Off = false;
        private static bool stopped;

        [Conditional("KKS")]
        internal static void Begin(bool stored)
        {
            if (!stored || stopped || Conversion == null || !(bool)Conversion.GetValue(null, null)) return;
            Conversion.SetValue(null, Off, null);
            stopped = true;
        }

        // Always call this in a finally block: with the switch left off, the whole interface would be too dark.
        [Conditional("KKS")]
        internal static void End()
        {
            if (!stopped) return;
            stopped = false;
            Conversion.SetValue(null, On, null);
        }
    }
}
