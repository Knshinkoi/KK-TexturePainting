using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.141, 0.50.142): cards for the UV editor options and the Place image / Transform layer panel.
    // 0.50.142: rounded cards and buttons, line icons and on-states that match the chosen mockups.
    internal sealed partial class UiTheme
    {
        internal GUIStyle UvCard, UvCardImage, CardHeading, CardHeadingImage, CardImageButton, CardNote;
        internal GUIStyle CardButton, CardToggle, CardOn, CardLit, CardPlace, CardCancel, CardAxis;
        internal Texture2D CardPictureIcon, CardUndoIcon, CardRedoIcon, CardSpreadIcon, CardStackIcon, CardVertexIcon, CardIslandIcon, CardCenterIcon;

        internal void PrepareCardStyles()
        {
            if (UvCard != null) return;
            Color fill = Rgb(19, 32, 54), amber = Rgb(232, 170, 70), ink = Rgb(201, 211, 227);
            UvCard = PanelStyle(fill, Rgb(43, 64, 96), 5);
            UvCardImage = PanelStyle(fill, Rgb(110, 84, 36), 5);
            foreach (var card in new[] { UvCard, UvCardImage })
            {
                card.normal.background = card.hover.background = card.active.background = Rounded(fill, card == UvCard ? Rgb(43, 64, 96) : Rgb(110, 84, 36), 5);
                card.border = new RectOffset(6, 6, 6, 6);
                card.padding = new RectOffset(9, 9, 7, 9);
                card.margin = new RectOffset(3, 3, 2, 4);
            }
            CardHeading = new GUIStyle(Skin.label) { fontStyle = FontStyle.Bold, wordWrap = true };
            CardHeading.normal.textColor = Rgb(150, 166, 192);
            CardHeading.margin = new RectOffset(0, 0, 0, 4);
            CardHeadingImage = new GUIStyle(CardHeading);
            CardHeadingImage.normal.textColor = amber;
            CardNote = new GUIStyle(MeshDetail);
            CardNote.normal.textColor = Rgb(150, 166, 192);
            CardAxis = new GUIStyle(Skin.label) { alignment = TextAnchor.MiddleCenter, wordWrap = false };
            CardAxis.normal.textColor = Rgb(127, 143, 168);

            CardButton = CardButtonStyle(Rgb(22, 35, 58), Rgb(44, 61, 92), Rgb(90, 122, 170), ink);
            CardImageButton = CardButtonStyle(Rgb(22, 35, 58), Rgb(122, 95, 40), amber, ink);
            CardLit = CardButtonStyle(Rgb(74, 52, 16), Rgb(224, 160, 48), Rgb(250, 200, 110), Rgb(255, 226, 168));
            CardOn = CardButtonStyle(Rgb(58, 42, 72), Rgb(167, 122, 216), Rgb(200, 160, 240), Rgb(230, 214, 246));
            CardPlace = CardButtonStyle(Rgb(106, 58, 12), Rgb(224, 144, 42), Rgb(250, 184, 90), Rgb(255, 226, 184));
            CardCancel = CardButtonStyle(Rgb(74, 22, 28), Rgb(163, 58, 68), Rgb(220, 96, 108), Rgb(243, 184, 190));
            // Vertices / Islands: dark when off, pink when chosen (as the mockup).
            CardToggle = CardButtonStyle(Rgb(22, 35, 58), Rgb(44, 61, 92), Rgb(90, 122, 170), ink);
            var chosen = Rounded(Rgb(74, 42, 72), Rgb(200, 106, 168), 4);
            foreach (var state in new[] { CardToggle.onNormal, CardToggle.onHover, CardToggle.onActive, CardToggle.onFocused })
            { state.background = chosen; state.textColor = Rgb(242, 214, 234); }

            CardPictureIcon = Icon(new[] { 3, 5, 21, 5, 21, 19, 3, 19, 3, 5, -1, -1, 3, 16, 8, 11, 12, 15, 15, 12, 21, 18, -1, -1, 15, 8, 16, 9 }, amber);
            CardUndoIcon = Icon(new[] { 8, 5, 4, 9, 8, 13, -1, -1, 4, 9, 15, 9, 18, 10, 20, 13, 20, 16, 18, 19, 15, 20, 11, 20 }, ink);
            CardRedoIcon = Icon(new[] { 16, 5, 20, 9, 16, 13, -1, -1, 20, 9, 9, 9, 6, 10, 4, 13, 4, 16, 6, 19, 9, 20, 13, 20 }, ink);
            CardSpreadIcon = Icon(new[] { 4, 4, 10, 10, -1, -1, 20, 4, 14, 10, -1, -1, 4, 20, 10, 14, -1, -1, 20, 20, 14, 14, -1, -1,
                4, 9, 4, 4, 9, 4, -1, -1, 15, 4, 20, 4, 20, 9, -1, -1, 4, 15, 4, 20, 9, 20, -1, -1, 15, 20, 20, 20, 20, 15 }, ink);
            CardStackIcon = Icon(new[] { 12, 4, 20, 8, 12, 12, 4, 8, 12, 4, -1, -1, 4, 12, 12, 16, 20, 12, -1, -1, 4, 16, 12, 20, 20, 16 }, ink);
            CardVertexIcon = Icon(new[] { 12, 8, 15, 9, 16, 12, 15, 15, 12, 16, 9, 15, 8, 12, 9, 9, 12, 8 }, ink);
            CardIslandIcon = Icon(new[] { 5, 8, 12, 4, 19, 8, 17, 18, 7, 19, 5, 8 }, ink);
            CardCenterIcon = Icon(new[] { 12, 3, 12, 9, -1, -1, 12, 15, 12, 21, -1, -1, 3, 12, 9, 12, -1, -1, 15, 12, 21, 12 }, ink);
        }

        private GUIStyle CardButtonStyle(Color fill, Color line, Color hoverLine, Color text)
        {
            var style = new GUIStyle(WrappedButton) { imagePosition = ImagePosition.ImageLeft, alignment = TextAnchor.MiddleCenter };
            States(style, Rounded(fill, line, 4), Rounded(Color.Lerp(fill, Color.white, .06f), hoverLine, 4),
                Rounded(Color.Lerp(fill, Color.white, .14f), hoverLine, 4), text);
            style.border = new RectOffset(5, 5, 5, 5);
            style.padding = new RectOffset(8, 8, 5, 5);
            style.margin = new RectOffset(2, 2, 2, 2);
            return style;
        }

        // A rounded rectangle for 9-slice drawing: a 1 px outline and soft corners.
        private Texture2D Rounded(Color fill, Color line, int radius)
        {
            int size = radius * 2 + 3; float half = size * .5f;
            var texture = Texture(size, size);
            for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
            {
                float qx = Mathf.Max(Mathf.Abs(x + .5f - half) - (half - radius), 0f);
                float qy = Mathf.Max(Mathf.Abs(y + .5f - half) - (half - radius), 0f);
                float outside = Mathf.Sqrt(qx * qx + qy * qy) - radius; // <= 0 inside the shape
                float cover = Mathf.Clamp01(.5f - outside);
                Color c = outside > -1.2f ? line : fill;
                c.a *= cover;
                texture.SetPixel(x, y, c);
            }
            texture.filterMode = FilterMode.Bilinear; texture.wrapMode = TextureWrapMode.Clamp;
            texture.Apply();
            return texture;
        }
    }
}
