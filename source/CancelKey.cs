﻿using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.68): the key that cancels or closes things in Clothing Fit is
    // Backspace. Escape is not used anywhere, because Escape can close the game.
    // Backspace only counts when no text box has the keyboard, so typing is never
    // mistaken for a cancel.
    internal static class CancelKey
    {
        internal static bool Pressed(Event e)
        {
            return e != null && e.type == EventType.KeyDown && e.keyCode == KeyCode.Backspace && GUIUtility.keyboardControl == 0;
        }
    }
}
