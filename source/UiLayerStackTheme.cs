using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.114): the layer stack header with its arrows.
    internal sealed partial class UiTheme
    {
        internal static readonly Color LayerStackOrange = new Color(240f / 255f, 162f / 255f, 58f / 255f, 1f);
        private GUIStyle layerStackArrow, layerStackLabel, layerStackLabelOn, layerStackTitle, layerStackTitleMuted, layerStackDetail, layerStackIcon;
        private Texture2D iconStackPrevious, iconStackNext;

        private void PrepareLayerStackStyles()
        {
            if (layerStackArrow != null) return;
            layerStackArrow = new GUIStyle(Skin.button);
            States(layerStackArrow, Bordered(Rgb(26, 36, 51), Rgb(51, 67, 90), 1), Bordered(Rgb(34, 48, 68), Rgb(90, 112, 146), 1), Bordered(Rgb(46, 62, 88), Rgb(140, 166, 204), 1), Rgb(201, 211, 224));
            layerStackArrow.border = new RectOffset(1, 1, 1, 1); layerStackArrow.padding = new RectOffset(4, 4, 4, 4);
            layerStackArrow.margin = new RectOffset(0, 0, 2, 4); layerStackArrow.imagePosition = ImagePosition.ImageOnly; layerStackArrow.alignment = TextAnchor.MiddleCenter;
            layerStackLabel = Panel(Bordered(Rgb(26, 36, 51), Rgb(51, 67, 90), 1), new RectOffset(6, 6, 4, 4), new RectOffset(4, 4, 2, 4));
            layerStackLabelOn = Panel(Bordered(Rgb(42, 32, 20), LayerStackOrange, 1), new RectOffset(6, 6, 3, 3), new RectOffset(4, 4, 2, 4));
            layerStackTitle = new GUIStyle(Skin.label); layerStackTitle.alignment = TextAnchor.MiddleCenter; layerStackTitle.fontStyle = FontStyle.Bold;
            layerStackTitle.normal.textColor = Color.white; layerStackTitle.wordWrap = false; layerStackTitle.clipping = TextClipping.Clip;
            layerStackTitle.padding = new RectOffset(0, 0, 0, 0); layerStackTitle.margin = new RectOffset(0, 0, 0, 0);
            layerStackTitleMuted = new GUIStyle(LayerCaption); layerStackTitleMuted.alignment = TextAnchor.MiddleCenter;
            layerStackDetail = new GUIStyle(LayerCaption); layerStackDetail.alignment = TextAnchor.MiddleCenter; layerStackDetail.normal.textColor = Rgb(185, 169, 143);
            layerStackDetail.wordWrap = false; layerStackDetail.clipping = TextClipping.Clip; layerStackDetail.margin = new RectOffset(0, 0, 0, 0); layerStackDetail.padding = new RectOffset(0, 0, 0, 0);
            // By Claude (0.50.115): a garment icon in the header, like the Painting targets tiles.
            layerStackIcon = Panel(Bordered(Rgb(31, 24, 16), Rgb(107, 86, 54), 1), new RectOffset(3, 3, 3, 3), new RectOffset(2, 0, 0, 0));
            layerStackIcon.imagePosition = ImagePosition.ImageOnly; layerStackIcon.alignment = TextAnchor.MiddleCenter;
            iconStackPrevious = Icon(new[] { 15, 5, 8, 12, 15, 19 }, Rgb(220, 228, 240));
            iconStackNext = Icon(new[] { 9, 5, 16, 12, 9, 19 }, Rgb(220, 228, 240));
        }

        internal GUIStyle LayerStackArrow { get { PrepareLayerStackStyles(); return layerStackArrow; } }
        internal GUIStyle LayerStackLabel { get { PrepareLayerStackStyles(); return layerStackLabel; } }
        internal GUIStyle LayerStackLabelOn { get { PrepareLayerStackStyles(); return layerStackLabelOn; } }
        internal GUIStyle LayerStackTitle { get { PrepareLayerStackStyles(); return layerStackTitle; } }
        internal GUIStyle LayerStackTitleMuted { get { PrepareLayerStackStyles(); return layerStackTitleMuted; } }
        internal GUIStyle LayerStackDetail { get { PrepareLayerStackStyles(); return layerStackDetail; } }
        internal GUIStyle LayerStackIcon { get { PrepareLayerStackStyles(); return layerStackIcon; } }
        internal Texture2D IconStackPrevious { get { PrepareLayerStackStyles(); return iconStackPrevious; } }
        internal Texture2D IconStackNext { get { PrepareLayerStackStyles(); return iconStackNext; } }
    }
}
