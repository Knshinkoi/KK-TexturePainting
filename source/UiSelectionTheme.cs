using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.113): a selection method that holds a selection is drawn in Select area's green;
    // Clear all selections is dim while there is nothing to clear.
    internal sealed partial class UiTheme
    {
        internal static readonly Color SelectHeldGreen = new Color(70f / 255f, 196f / 255f, 122f / 255f, 1f);
        private GUIStyle selectionHeldButton, clearAllDim;
        // Palette by place: blue, muted yellow, purple, teal. Pattern fill rows use it by place; the
        // selection method row picks by method (SelectionMethodButton, By Claude 0.50.211).
        private static readonly Color[] selectionCategoryAccents = {
            Rgb(110,149,190), Rgb(193,159,111), Rgb(165,140,188), Rgb(102,169,150)
        };
        private readonly GUIStyle[] selectionCategoryButtons = new GUIStyle[selectionCategoryAccents.Length];

        // By Claude (0.50.211): the selection method row pairs its colors. Brush selection (0) and
        // Select by color (2) share the muted yellow; Face (1) and UV island (3) share the purple.
        internal GUIStyle SelectionMethodButton(int method)
        {
            return SelectionCategoryButton(method == 0 || method == 2 ? 1 : 2);
        }

        internal GUIStyle SelectionCategoryButton(int index)
        {
            if (selectionCategoryButtons[index] != null) return selectionCategoryButtons[index];
            Color accent = selectionCategoryAccents[index];
            Color fill = Color.Lerp(Rgb(18,28,43), accent, .34f);
            Color border = Color.Lerp(Rgb(42,59,78), accent, .72f);
            GUIStyle style = new GUIStyle(Skin.button);
            States(style, Bordered(fill, border, 1),
                Bordered(Color.Lerp(fill, accent, .12f), accent, 1),
                Bordered(Color.Lerp(fill, accent, .22f), Color.Lerp(accent, Color.white, .18f), 1),
                Color.Lerp(accent, Color.white, .60f));
            style.border = new RectOffset(1,1,1,1);
            return selectionCategoryButtons[index] = style;
        }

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
