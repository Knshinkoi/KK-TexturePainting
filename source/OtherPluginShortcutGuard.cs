using System;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.64): while the Clothing Fit window is open, other plugins' keyboard
    // shortcuts that use the same keys as Clothing Fit's own shortcuts are held back, so
    // pressing P (Path tool), Backspace, Q/W/E/... does not also start another plugin
    // (for example a POV toggle). Only BepInEx shortcuts (KeyboardShortcut settings) are
    // affected; shortcuts with other keys or extra modifier keys work as usual, and
    // Clothing Fit's own window shortcut is never held back.
    internal static class OtherPluginShortcutGuard
    {
        internal static volatile bool WindowOpen;
        internal static bool Enabled = true;
        internal static string Problem;

        // Keys Clothing Fit uses alone: texture painting Q W E A S D Z (0.43.65 layout) and
        // Backspace; weight painting Q W E A S D Z X C F G V M (0.43.66: Drag V, Mirror M).
        // B, P, R and T are no longer Clothing Fit keys, so other plugins keep them.
        private static readonly KeyCode[] PlainKeys = {
            KeyCode.Q, KeyCode.W, KeyCode.E,
            KeyCode.A, KeyCode.S, KeyCode.D, KeyCode.F, KeyCode.G, KeyCode.Z, KeyCode.X, KeyCode.C,
            KeyCode.V, KeyCode.M, KeyCode.Backspace };

        // By Claude (0.47.3): a lookup table instead of Array.IndexOf, which boxes each KeyCode in
        // this Mono version (this check runs for every plugin shortcut, several times a frame).
        private static readonly bool[] Plain = MakePlain();
        private static bool[] MakePlain()
        {
            var table = new bool[1024];
            foreach (KeyCode key in PlainKeys) if ((int)key >= 0 && (int)key < table.Length) table[(int)key] = true;
            return table;
        }
        private static bool IsPlain(KeyCode key) { int k = (int)key; return k >= 0 && k < Plain.Length && Plain[k]; }
        private static readonly FieldInfo AllKeys = typeof(KeyboardShortcut).GetField("_allKeys", BindingFlags.Instance | BindingFlags.NonPublic);

        // True when this shortcut would fire on one of Clothing Fit's own key presses.
        internal static bool Conflicts(KeyCode main, KeyCode[] modifiers)
        {
            if (main == KeyCode.None) return false;
            int count = modifiers == null ? 0 : modifiers.Length;
            if (count == 0) return IsPlain(main);
            // Ctrl+Z and Ctrl+Y are Undo and Redo.
            if (count == 1 && (modifiers[0] == KeyCode.LeftControl || modifiers[0] == KeyCode.RightControl))
                return (main == KeyCode.Z && !PaintUndoShortcut.Alternative) || main == KeyCode.Y;
            return false;
        }

        internal static bool Blocks(KeyboardShortcut shortcut)
        {
            if (!WindowOpen || !Enabled) return false;
            // Most shortcuts use other keys: answered without reading their modifiers
            // (which would create garbage on every check).
            KeyCode main = shortcut.MainKey;
            if (main != KeyCode.Y && !IsPlain(main)) return false;
            // By Claude (0.47.3): read the keys in place (no list or array copies per check).
            KeyCode[] keys = AllKeys == null ? null : AllKeys.GetValueDirect(__makeref(shortcut)) as KeyCode[];
            if (keys != null && keys.Length > 0 && keys[0] == main)
            {
                int count = keys.Length - 1;
                if (count == 0) return IsPlain(main);
                if (count == 1 && (keys[1] == KeyCode.LeftControl || keys[1] == KeyCode.RightControl)) return (main == KeyCode.Z && !PaintUndoShortcut.Alternative) || main == KeyCode.Y;
                return false;
            }
            var modifiers = new System.Collections.Generic.List<KeyCode>(shortcut.Modifiers);
            return Conflicts(main, modifiers.ToArray());
        }

        internal static void Install()
        {
            try
            {
                var harmony = new Harmony("codex.koikatsu.texturepainting.shortcutguard");
                var prefix = new HarmonyMethod(typeof(OtherPluginShortcutGuard).GetMethod("HoldBackPrefix", BindingFlags.Static | BindingFlags.NonPublic));
                foreach (string name in new[] { "IsDown", "IsPressed", "IsUp" })
                {
                    MethodInfo method = typeof(KeyboardShortcut).GetMethod(name, BindingFlags.Instance | BindingFlags.Public, null, Type.EmptyTypes, null);
                    if (method == null) throw new MissingMethodException("KeyboardShortcut." + name);
                    harmony.Patch(method, prefix);
                }
            }
            catch (Exception ex) { Problem = ex.Message; }
        }

        private static bool HoldBackPrefix(ref KeyboardShortcut __instance, ref bool __result)
        {
            try
            {
                if (!Blocks(__instance)) return true;
                __result = false;
                return false;
            }
            catch (Exception) { return true; }
        }
    }
}
