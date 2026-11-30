using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.109): styles and icons for layer masks and Clip to layer below.
    internal sealed partial class UiTheme
    {
        internal GUIStyle LayerToolOn, LayerMaskPanel, LayerMaskHint, LayerClipMark;
        internal Texture2D IconMask, IconMaskOn, IconClip, IconClipOn;
        internal static readonly Color ClipBlue = new Color(140f / 255f, 195f / 255f, 240f / 255f, 1f);

        private void PrepareMaskStyles()
        {
            Color muted = Rgb(110, 120, 138);
            Color chosenFill = Rgb(47, 111, 158), chosenLine = Rgb(140, 195, 240);
            LayerToolOn = new GUIStyle(LayerTool);
            States(LayerToolOn, Bordered(chosenFill, chosenLine, 1), Bordered(Rgb(58, 126, 176), Rgb(170, 214, 248), 1), Bordered(Rgb(66, 138, 190), Rgb(190, 226, 252), 1), Color.white);
            LayerMaskPanel = Panel(Bordered(Rgb(16, 24, 39), Rgb(108, 127, 168), 1), new RectOffset(9, 9, 7, 8), new RectOffset(0, 0, 6, 4));
            LayerMaskHint = new GUIStyle(LayerCaption); LayerMaskHint.wordWrap = true;
            LayerClipMark = new GUIStyle(Skin.label); LayerClipMark.normal.textColor = ClipBlue; LayerClipMark.alignment = TextAnchor.MiddleCenter;
            LayerClipMark.fontStyle = FontStyle.Bold; LayerClipMark.padding = new RectOffset(0, 0, 0, 0); LayerClipMark.margin = new RectOffset(0, 2, 4, 2);
            // A sheet with a round window: the mask.
            int[] mask = { 4,4, 20,4, 20,20, 4,20, 4,4, -1,-1, 12,7, 16,8, 17,12, 16,16, 12,17, 8,16, 7,12, 8,8, 12,7 };
            IconMask = Icon(mask, muted);
            IconMaskOn = Icon(mask, Color.white);
            // An arrow turning down-right into the layer below: clipping.
            int[] clip = { 6,4, 6,14, 18,14, -1,-1, 14,10, 18,14, 14,18 };
            IconClip = Icon(clip, muted);
            IconClipOn = Icon(clip, Color.white);
        }
    }
}
