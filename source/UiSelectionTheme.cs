using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.113): a selection method that holds a selection is drawn in Select area's green;
    // Clear all selections is dim while there is nothing to clear.
    internal sealed partial class UiTheme
    {
        internal static readonly Color SelectHeldGreen = new Color(70f / 255f, 196f / 255f, 122f / 255f, 1f);
        private GUIStyle selectionHeldButton, clearAllDim;

        internal GUIStyle SelectionHeldButton
        {
            get
            {
                if (selectionHeldButton != null) return selectionHeldButton;
                Color fill = Color.Lerp(Rgb(18, 28, 43), SelectHeldGreen, .28f);
                selectionHeldButton = new GUIStyle(Skin.button);
                States(selectionHeldButton, Bordered(fill, SelectHeldGreen, 1), Bordered(Color.Lerp(fill, SelectHeldGreen, .12f), Color.Lerp(SelectHeldGreen, Color.white, .3f), 1),
                    Bordered(Color.Lerp(fill, SelectHeldGreen, .25f), Color.Lerp(SelectHeldGreen, Color.white, .4f), 1), Rgb(200, 245, 220));
                selectionHeldButton.border = new RectOffset(1, 1, 1, 1);
                return selectionHeldButton;
            }
        }

        internal GUIStyle ClearAllDim
        {
            get
            {
                if (clearAllDim != null) return clearAllDim;
                clearAllDim = new GUIStyle(DangerWrappedButton);
                States(clearAllDim, Bordered(Rgb(29, 26, 34), Rgb(66, 46, 54), 1), Bordered(Rgb(34, 29, 39), Rgb(84, 58, 68), 1), Bordered(Rgb(34, 29, 39), Rgb(84, 58, 68), 1), Rgb(118, 106, 116));
                return clearAllDim;
            }
        }
    }
}
