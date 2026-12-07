using System;
using UnityEngine;
using BepInEx.Configuration;

namespace ClothingFitPreview
{
    internal static class PaintUndoShortcut
    {
        internal static ConfigEntry<bool> Preference;
        internal static bool Alternative
        {
            get { return Preference != null && Preference.Value; }
            set { if (Preference != null && Preference.Value != value) { Preference.Value = value; Reset(); } }
        }
        internal static string Label { get { return Alternative ? "Ctrl+Left Shift" : "Ctrl+Z"; } }
        // By Claude (0.50.211): the Shortcut guide's spelling of the chosen Undo shortcut.
        internal static string GuideKeys { get { return Alternative ? "Ctrl + Left Shift" : "Ctrl + Z"; } }
        internal static readonly GUIContent Option = new GUIContent("Alternative Undo shortcut (Ctrl + Left Shift)",
            "Hold Ctrl and tap Left Shift, or press both and release. Ctrl+Z is available to Studio.");
        private static readonly KeyCode[] Keys = (KeyCode[])Enum.GetValues(typeof(KeyCode));
        private static bool armed;
        private static int pendingFrame = -1;
        internal static void Reset() { armed = false; pendingFrame = -1; }

        internal static void Tick(bool active)
        {
            pendingFrame = -1;
            if (!active || !Alternative) { armed = false; return; }
            bool ctrl = Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl);
            bool both = ctrl && Input.GetKey(KeyCode.LeftShift);
            bool start = both && (Input.GetKeyDown(KeyCode.LeftControl) || Input.GetKeyDown(KeyCode.RightControl) || Input.GetKeyDown(KeyCode.LeftShift));
            if (!armed && !start) return;
            if (Input.mouseScrollDelta.y != 0 || Input.GetMouseButton(0) || Input.GetMouseButton(1) || Input.GetMouseButton(2))
            { armed = false; return; }
            if (start || Input.anyKeyDown)
                foreach (KeyCode key in Keys)
                    if (key != KeyCode.None && key <= KeyCode.Mouse6 && key != KeyCode.LeftControl && key != KeyCode.RightControl &&
                        key != KeyCode.LeftShift && (Input.GetKey(key) || Input.GetKeyDown(key)))
                    { armed = false; return; }
            if (armed && !both) pendingFrame = Time.frameCount;
            armed = both;
        }

        internal static bool Pending(Event e) { return e.type == EventType.Repaint && pendingFrame == Time.frameCount; }
        internal static bool Take(Event e)
        {
            if (Alternative)
            {
                if (!Pending(e)) return false;
                pendingFrame = -1;
                return true;
            }
            if (e.type != EventType.KeyDown || e.keyCode != KeyCode.Z || !e.control || e.shift || e.command || e.alt) return false;
            e.Use();
            return true;
        }
    }
}
