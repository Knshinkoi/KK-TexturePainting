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
            return SlotHasNoImage(document, target, slot);
        }

        private bool SlotHasNoImage(TexturePaintDocument doc, Renderer piece, int index)
        {
            Material material = LookupOriginalMaskMaterial(piece, index);
            if (!material || !material.HasProperty(doc.Property)) return false;
            // By Claude (0.50.250): the game's undress alpha masks (the body's alpha mask above all) are
            // real pictures here: with no custom mask they are the base shown in 2D (user report). Only an
            // empty slot (or the game's plain black/white stand-in) or our own temporary image counts.
            Texture texture = AssignedPaintTexture(material, doc.Property);
            return !texture || OwnPreviewImage(texture);
        }

        // By Claude (0.50.290): with a starting template in use the label turns blue and says what it is, and the button
        // under it changes that template. Without room for the button, the label is drawn alone.
        private static readonly Color StartBlue = new Color(.52f, .72f, .92f, 1f);
        private static readonly GUIContent noTextureTitle = new GUIContent(), noTextureHint = new GUIContent(), noTextureButton = new GUIContent();
        private const float StartButtonHeight = 26f;

        private bool NoTexturePlace(Rect viewport, Rect image, out Rect box, out Rect button)
        {
            box = button = new Rect();
            Rect visible = Rect.MinMaxRect(Mathf.Max(viewport.xMin, image.xMin), Mathf.Max(viewport.yMin, image.yMin),
                Mathf.Min(viewport.xMax, image.xMax), Mathf.Min(viewport.yMax, image.yMax));
            if (visible.width <= 0 || visible.height <= 0) return false;
            if (noTextureBadgeStyle == null)
            {
                noTextureBadgeStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, fontSize = 16, wordWrap = false };
                // By Claude (0.50.245): a second, smaller line under the title (user request).
                noTextureHintStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 12, wordWrap = false };
            }
            bool offered = StartButtonShown, own = UsesStartingTemplate;
            noTextureTitle.text = own ? "Starting template" : "No texture";
            Color32 color;
            noTextureHint.text = own ? (document.StartColor(out color) ? StartingTemplate.ColorName(color) + " · " : "") + document.Width + " × " + document.Height : "Start painting to create one";
            noTextureButton.text = own ? ChangeStartText : CreateStartText;
            Vector2 size = noTextureBadgeStyle.CalcSize(noTextureTitle), hintSize = noTextureHintStyle.CalcSize(noTextureHint);
            float buttonWidth = offered ? GUI.skin.button.CalcSize(noTextureButton).x + 28 : 0;
            float width = Mathf.Max(size.x, hintSize.x) + 32, height = size.y + hintSize.y + 14;
            float wide = Mathf.Max(width, buttonWidth + 24), tall = height + StartButtonHeight + 8;
            // A very flat or narrow texture leaves no room on the image itself, so the view counts for the button.
            if (offered && viewport.width >= wide + 8 && viewport.height >= tall + 8) { width = wide; height = tall; }
            else { offered = false; if (visible.width < width + 8 || visible.height < height + 8) return false; }
            box = new Rect(Mathf.Round(visible.center.x - width * .5f), Mathf.Round(visible.center.y - height * .5f), width, height);
            box.x = Mathf.Clamp(box.x, viewport.x + 4, viewport.xMax - width - 4); box.y = Mathf.Clamp(box.y, viewport.y + 4, viewport.yMax - height - 4);
            if (offered) button = new Rect(Mathf.Round(box.center.x - buttonWidth * .5f), box.yMax - StartButtonHeight - 8, buttonWidth, StartButtonHeight);
            return true;
        }

        private void DrawNoTextureBadge(Rect viewport, Rect image, UiTheme theme)
        {
            Rect box, button;
            if (Event.current.type != EventType.Repaint || !ShownSlotHasNoImage() || !NoTexturePlace(viewport, image, out box, out button)) return;
            bool own = UsesStartingTemplate;
            Color line = own ? StartBlue : NoTextureRed;
            noTextureBadgeStyle.normal.textColor = own ? new Color(.90f, .95f, 1f, 1f) : NoTextureRed;
            noTextureHintStyle.normal.textColor = own ? new Color(.71f, .83f, .96f, 1f) : new Color(1f, .72f, .72f, 1f);
            Vector2 size = noTextureBadgeStyle.CalcSize(noTextureTitle), hintSize = noTextureHintStyle.CalcSize(noTextureHint);
            Color old = GUI.color;
            try
            {
                GUI.color = new Color(.04f, .05f, .07f, .86f);
                GUI.DrawTexture(box, Texture2D.whiteTexture);
                GUI.color = new Color(line.r, line.g, line.b, .85f);
                GUI.DrawTexture(new Rect(box.x, box.y, box.width, 1), Texture2D.whiteTexture);
                GUI.DrawTexture(new Rect(box.x, box.yMax - 1, box.width, 1), Texture2D.whiteTexture);
                GUI.DrawTexture(new Rect(box.x, box.y, 3, box.height), Texture2D.whiteTexture);
                GUI.DrawTexture(new Rect(box.xMax - 3, box.y, 3, box.height), Texture2D.whiteTexture);
            }
            finally { GUI.color = old; }
            GUI.Label(new Rect(box.x, box.y + 7, box.width, size.y), noTextureTitle, noTextureBadgeStyle);
            GUI.Label(new Rect(box.x, box.y + 7 + size.y, box.width, hintSize.y), noTextureHint, noTextureHintStyle);
            if (button.width > 0) DrawStartButton(button, theme, Event.current);
        }
    }
}
