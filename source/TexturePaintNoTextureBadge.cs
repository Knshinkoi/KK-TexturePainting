using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.242): user request. When the material has no image in the slot shown in 2D, the
    // plugin shows a stand-in preview in the slot's starting color. A red "No texture" label now sits in
    // the middle of it, until something is painted there.
    internal sealed partial class TexturePaintingPanel
    {
        private GUIStyle noTextureBadgeStyle, noTextureHintStyle;
        private static readonly Color NoTextureRed = new Color(1f, .33f, .33f, 1f);

        private bool ShownSlotHasNoImage()
        {
            if (document == null || !target || mode == ClothingMaskMode || IsOverlayProperty(document.Property)) return false;
            foreach (var layer in document.Layers) if (layer.Tiles.Count != 0) return false; // painted: the label would be in the way
            Material material = LookupOriginalMaskMaterial(target, slot);
            if (!material || !material.HasProperty(document.Property)) return false;
            // By Claude (0.50.250): the game's undress alpha masks (the body's alpha mask above all) are
            // real pictures here: with no custom mask they are the base shown in 2D (user report). Only an
            // empty slot (or the game's plain black/white stand-in) or our own temporary image counts.
            Texture texture = AssignedPaintTexture(material, document.Property);
            return !texture || OwnPreviewImage(texture);
        }

        private void DrawNoTextureBadge(Rect viewport, Rect image)
        {
            if (Event.current.type != EventType.Repaint || !ShownSlotHasNoImage()) return;
            Rect visible = Rect.MinMaxRect(Mathf.Max(viewport.xMin, image.xMin), Mathf.Max(viewport.yMin, image.yMin),
                Mathf.Min(viewport.xMax, image.xMax), Mathf.Min(viewport.yMax, image.yMax));
            if (visible.width < 80 || visible.height < 30) return;
            if (noTextureBadgeStyle == null)
            {
                noTextureBadgeStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, fontSize = 16, wordWrap = false };
                noTextureBadgeStyle.normal.textColor = NoTextureRed;
                // By Claude (0.50.245): a second, smaller line under the title (user request).
                noTextureHintStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 12, wordWrap = false };
                noTextureHintStyle.normal.textColor = new Color(1f, .72f, .72f, 1f);
            }
            var content = new GUIContent("No texture");
            var hint = new GUIContent("Start painting to create one");
            Vector2 size = noTextureBadgeStyle.CalcSize(content), hintSize = noTextureHintStyle.CalcSize(hint);
            float width = Mathf.Max(size.x, hintSize.x) + 32, height = size.y + hintSize.y + 14;
            if (visible.width < width + 8 || visible.height < height + 8) return;
            Rect box = new Rect(Mathf.Round(visible.center.x - width * .5f), Mathf.Round(visible.center.y - height * .5f), width, height);
            Color old = GUI.color;
            try
            {
                GUI.color = new Color(.04f, .05f, .07f, .8f);
                GUI.DrawTexture(box, Texture2D.whiteTexture);
                GUI.color = new Color(NoTextureRed.r, NoTextureRed.g, NoTextureRed.b, .85f);
                GUI.DrawTexture(new Rect(box.x, box.y, box.width, 1), Texture2D.whiteTexture);
                GUI.DrawTexture(new Rect(box.x, box.yMax - 1, box.width, 1), Texture2D.whiteTexture);
                GUI.DrawTexture(new Rect(box.x, box.y, 3, box.height), Texture2D.whiteTexture);
                GUI.DrawTexture(new Rect(box.xMax - 3, box.y, 3, box.height), Texture2D.whiteTexture);
            }
            finally { GUI.color = old; }
            GUI.Label(new Rect(box.x, box.y + 7, box.width, size.y), content, noTextureBadgeStyle);
            GUI.Label(new Rect(box.x, box.y + 7 + size.y, box.width, hintSize.y), hint, noTextureHintStyle);
        }
    }
}
