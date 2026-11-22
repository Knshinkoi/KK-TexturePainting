using System.Runtime.InteropServices;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.41.18). Unity on Windows can lose track of the Alt key
    // (it then reports Alt as released while it is held, until the next click
    // in the game). Asking Windows directly avoids that, so Alt + wheel zoom in
    // the 2D view and Alt camera moves keep working.
    internal static class AltKey
    {
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] private static extern System.IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(System.IntPtr window, out uint processId);
        private const int VK_MENU = 0x12;
        private static uint ownProcess;

        internal static bool Held
        {
            get
            {
                if (Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt)) return true;
                Event e = Event.current;
                if (e != null && e.alt) return true;
                try
                {
                    // Only while the game window is the active window.
                    if (ownProcess == 0) ownProcess = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
                    uint foreground;
                    GetWindowThreadProcessId(GetForegroundWindow(), out foreground);
                    if (foreground != ownProcess) return false;
                    return (GetAsyncKeyState(VK_MENU) & 0x8000) != 0;
                }
                catch { return false; }
            }
        }
    }
}
