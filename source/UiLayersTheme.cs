using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.80): styles and small drawn icons for the redesigned Layers section
    // (layer rows with eye / lock / opacity, icon toolbar, grouped action cards,
    // active layer card). Built once per theme, on first use.
    internal sealed partial class UiTheme
    {
        internal GUIStyle LayerRow, LayerRowAlternate, LayerRowActive, LayerRowBase, LayerIconButton, LayerRenameField;
        internal GUIStyle LayerName, LayerNameActive, LayerNameMuted, LayerTagBaked, LayerTagLinked, LayerTagImported, LayerTagBase, LayerMuted;
        internal GUIStyle LayerTagOverlay, LayerTagUnderlay;
        internal GUIStyle LayerPercent, LayerPercentActive, LayerCaption, LayerTool, LayerToolDanger;
        internal GUIStyle LayerGroupButton, LayerGroupButtonEffects, LayerActiveCard, LayerActiveTitle, LayerSliderLabel;
        internal readonly GUIStyle[] LayerGroupCards = new GUIStyle[4], LayerGroupTitles = new GUIStyle[4];
        internal readonly Texture2D[] LayerGroupIcons = new Texture2D[4];
        internal Texture2D LayerChecker;
        internal Texture2D IconEye, IconEyeOff, IconLock, IconLockOpen, IconAdd, IconCopy, IconUp, IconDown, IconRename, IconDelete, IconShapeLock, IconShapeOpen;
        internal Texture2D IconOriginal, IconImport, IconTransform, IconPathRepeat, IconTint, IconBake, IconCombine, IconSend, IconReset, IconBase;
        internal static readonly Color[] LayerGroupAccents = { Rgb(79, 134, 217), Rgb(63, 179, 154), Rgb(242, 154, 196), Rgb(217, 160, 63) };

        internal void PrepareLayerStyles()
        {
            if (LayerRow != null) return;
            Color text = Rgb(214, 220, 230), muted = Rgb(138, 150, 168), line = Rgb(36, 50, 74), orange = Rgb(232, 147, 44);
            Color light = Rgb(207, 214, 226), pink = Rgb(246, 143, 189);
            int small = Mathf.Max(10, (Skin.label.fontSize > 0 ? Skin.label.fontSize : 13) - 2);

            LayerRow = Panel(Bordered(Rgb(37, 39, 57), Rgb(66, 65, 87), 1), new RectOffset(6, 6, 2, 2), new RectOffset(0, 0, 1, 2));
            LayerRowAlternate = new GUIStyle(LayerRow);
            var alternate = Bordered(Rgb(44, 45, 65), Rgb(69, 68, 91), 1);
            var hoverRow = Bordered(Rgb(54, 54, 76), Rgb(103, 98, 132), 1);
            States(LayerRowAlternate, alternate, hoverRow, hoverRow, text);
            LayerRow.hover.background = hoverRow;
            LayerRenameField = new GUIStyle(Skin.textField);
            var renameFill = Bordered(Rgb(57, 40, 67), Rgb(195, 162, 222), 1);
            foreach (var state in States(LayerRenameField))
            { state.background = renameFill; state.textColor = Color.white; }
            LayerRenameField.border = new RectOffset(1, 1, 1, 1);
            LayerRowActive = Panel(Bordered(Rgb(74, 44, 16), orange, 1), new RectOffset(6, 6, 2, 2), new RectOffset(0, 0, 1, 2));
            LayerRowBase = Panel(Flat(Rgb(13, 21, 32)), new RectOffset(6, 6, 2, 2), new RectOffset(0, 0, 1, 2));

            LayerIconButton = new GUIStyle(Skin.button);
            States(LayerIconButton, null, Bordered(Rgb(29, 43, 62), Rgb(60, 80, 110), 1), Bordered(Rgb(36, 52, 74), Rgb(90, 112, 146), 1), text);
            LayerIconButton.imagePosition = ImagePosition.ImageOnly;
            LayerIconButton.padding = new RectOffset(3, 3, 3, 3); LayerIconButton.margin = new RectOffset(1, 1, 2, 2);
            LayerIconButton.fixedWidth = 24; LayerIconButton.fixedHeight = 24;

            LayerName = new GUIStyle(Skin.button);
            States(LayerName, null, Flat(Rgb(56, 53, 77)), Flat(Rgb(66, 62, 84)), Rgb(232, 228, 243));
            LayerName.alignment = TextAnchor.MiddleLeft; LayerName.padding = new RectOffset(6, 6, 5, 5); LayerName.margin = new RectOffset(2, 2, 2, 2);
            LayerName.wordWrap = false; LayerName.clipping = TextClipping.Clip;
            LayerNameActive = new GUIStyle(LayerName); LayerNameActive.fontStyle = FontStyle.Bold;
            foreach (var s in States(LayerNameActive)) s.textColor = Rgb(255, 226, 190);
            States(LayerNameActive, null, Flat(Rgb(92, 56, 22)), Flat(Rgb(104, 64, 26)), Rgb(255, 226, 190));
            LayerNameMuted = new GUIStyle(LayerName); foreach (var s in States(LayerNameMuted)) s.textColor = Rgb(125, 136, 154);

            LayerTagBaked = Tag(Rgb(42, 31, 51), Rgb(110, 70, 112), Rgb(231, 166, 208), small);
            LayerTagLinked = Tag(Rgb(36, 44, 29), Rgb(107, 133, 68), Rgb(207, 231, 157), small);
            LayerTagImported = Tag(Rgb(20, 35, 60), Rgb(52, 84, 130), Rgb(150, 188, 240), small);
            LayerTagOverlay = Tag(Rgb(42, 33, 54), Rgb(99, 76, 122), Rgb(214, 188, 232), small);
            LayerTagUnderlay = Tag(Rgb(25, 42, 44), Rgb(66, 104, 106), Rgb(167, 211, 210), small);
            LayerTagBase = Tag(Rgb(24, 32, 44), Rgb(58, 70, 88), Rgb(160, 170, 186), small);
            LayerMuted = new GUIStyle(Skin.label); LayerMuted.fontSize = small; LayerMuted.normal.textColor = Rgb(100, 112, 130);
            LayerMuted.alignment = TextAnchor.MiddleLeft; LayerMuted.wordWrap = false; LayerMuted.margin = new RectOffset(4, 4, 5, 5);
            LayerPercent = new GUIStyle(LayerMuted); LayerPercent.alignment = TextAnchor.MiddleRight; LayerPercent.normal.textColor = muted;
            LayerPercentActive = new GUIStyle(LayerPercent); LayerPercentActive.normal.textColor = Rgb(240, 196, 138);
            LayerCaption = new GUIStyle(Skin.label); LayerCaption.fontSize = small; LayerCaption.normal.textColor = muted;
            LayerCaption.padding = new RectOffset(2, 2, 1, 2);

            LayerTool = new GUIStyle(Skin.button); LayerTool.imagePosition = ImagePosition.ImageLeft;
            LayerTool.padding = new RectOffset(6, 6, 5, 5); LayerTool.margin = new RectOffset(2, 2, 4, 6); LayerTool.wordWrap = false;
            LayerToolDanger = new GUIStyle(LayerTool);
            States(LayerToolDanger, Bordered(Rgb(58, 22, 27), Rgb(138, 44, 54), 1), Bordered(Rgb(96, 30, 40), Rgb(216, 79, 95), 1), Bordered(Rgb(130, 38, 52), Rgb(255, 113, 128), 1), Rgb(240, 180, 186));

            for (int g = 0; g < 4; g++)
            {
                Color accent = LayerGroupAccents[g];
                var tex = Texture(7, 7);
                for (int y = 0; y < 7; y++) for (int x = 0; x < 7; x++)
                    tex.SetPixel(x, y, y >= 5 ? accent : x == 0 || x == 6 || y == 0 ? line : Rgb(15, 24, 36));
                tex.Apply();
                var card = Panel(tex, new RectOffset(8, 8, 8, 8), new RectOffset(0, 0, 3, 3));
                card.border = new RectOffset(1, 1, 2, 1);
                LayerGroupCards[g] = card;
                var title = new GUIStyle(Skin.label); title.fontSize = small; title.normal.textColor = Color.Lerp(accent, Color.white, .35f);
                title.imagePosition = ImagePosition.ImageLeft; title.wordWrap = false; title.padding = new RectOffset(1, 2, 1, 4);
                LayerGroupTitles[g] = title;
            }
            LayerGroupButton = new GUIStyle(Skin.button); LayerGroupButton.alignment = TextAnchor.MiddleLeft; LayerGroupButton.imagePosition = ImagePosition.ImageLeft;
            LayerGroupButton.padding = new RectOffset(8, 8, 5, 5); LayerGroupButton.margin = new RectOffset(0, 0, 3, 0); LayerGroupButton.wordWrap = false;
            LayerGroupButton.clipping = TextClipping.Clip;
            States(LayerGroupButton, Bordered(Rgb(20, 31, 48), Rgb(42, 58, 85), 1), Bordered(Rgb(29, 43, 62), Rgb(90, 112, 146), 1), Bordered(Rgb(40, 58, 84), Rgb(130, 160, 205), 1), text);
            LayerGroupButtonEffects = new GUIStyle(LayerGroupButton);
            States(LayerGroupButtonEffects, Bordered(Rgb(58, 34, 54), pink, 1), Bordered(Rgb(76, 44, 70), Rgb(255, 186, 218), 1), Bordered(Rgb(96, 54, 88), Rgb(255, 206, 230), 1), Rgb(255, 228, 240));

            LayerActiveCard = Panel(Bordered(Rgb(15, 24, 36), orange, 1), new RectOffset(10, 10, 8, 10), new RectOffset(0, 0, 4, 8));
            LayerActiveTitle = new GUIStyle(Skin.label); LayerActiveTitle.fontStyle = FontStyle.Bold; LayerActiveTitle.normal.textColor = Rgb(240, 196, 138);
            LayerActiveTitle.wordWrap = false; LayerActiveTitle.clipping = TextClipping.Clip; LayerActiveTitle.margin = new RectOffset(4, 4, 4, 4);
            LayerSliderLabel = new GUIStyle(Skin.label); LayerSliderLabel.normal.textColor = Rgb(170, 180, 195); LayerSliderLabel.wordWrap = false;
            LayerSliderLabel.padding = new RectOffset(2, 2, 3, 0);

            LayerChecker = Texture(2, 2);
            LayerChecker.SetPixel(0, 0, Rgb(42, 52, 70)); LayerChecker.SetPixel(1, 1, Rgb(42, 52, 70));
            LayerChecker.SetPixel(1, 0, Rgb(26, 34, 48)); LayerChecker.SetPixel(0, 1, Rgb(26, 34, 48));
            LayerChecker.wrapMode = TextureWrapMode.Repeat; LayerChecker.Apply();

            int[] eye = { 2,12, 6,7, 12,5, 18,7, 22,12, 18,17, 12,19, 6,17, 2,12, -1,-1, 12,9, 15,12, 12,15, 9,12, 12,9 };
            IconEye = Icon(eye, pink);
            IconEyeOff = Icon(Join(eye, new[] { 4,20, 20,4 }), Rgb(94, 104, 120));
            int[] body = { 5,11, 19,11, 19,21, 5,21, 5,11 };
            IconLock = Icon(Join(body, new[] { 8,11, 8,7, 10,4, 14,4, 16,7, 16,11 }), orange);
            IconLockOpen = Icon(Join(body, new[] { 8,11, 8,7, 10,4, 14,4, 16,6 }), Rgb(110, 120, 138));
            IconAdd = Icon(new[] { 12,5, 12,19, -1,-1, 5,12, 19,12 }, light);
            // By Claude (0.50.67): Copy layer, two overlapping sheets.
            // By Claude (0.50.77): Lock transparency, a small transparency checker (orange when on, like Lock).
            int[] checker = { 4,4, 20,4, 20,20, 4,20, 4,4, -1,-1, 12,4, 12,20, -1,-1, 4,12, 20,12, -1,-1, 4,8, 8,4, -1,-1, 12,16, 16,12, -1,-1, 8,12, 12,8, -1,-1, 16,20, 20,16 };
            IconShapeLock = Icon(checker, orange);
            IconShapeOpen = Icon(new[] { 4,4, 20,4, 20,20, 4,20, 4,4, -1,-1, 12,4, 12,20, -1,-1, 4,12, 20,12 }, Rgb(110, 120, 138));
            IconCopy = Icon(new[] { 8,8, 20,8, 20,20, 8,20, 8,8, -1,-1, 16,8, 16,4, 4,4, 4,16, 8,16 }, light);
            IconUp = Icon(new[] { 12,20, 12,5, -1,-1, 6,11, 12,5, 18,11 }, light);
            IconDown = Icon(new[] { 12,4, 12,19, -1,-1, 6,13, 12,19, 18,13 }, light);
            IconRename = Icon(new[] { 5,19, 6,15, 16,5, 19,8, 9,18, 5,19, -1,-1, 14,7, 17,10 }, light);
            IconDelete = Icon(new[] { 4,7, 20,7, -1,-1, 9,7, 9,4, 15,4, 15,7, -1,-1, 6,7, 7,20, 17,20, 18,7, -1,-1, 10,11, 10,17, -1,-1, 14,11, 14,17 }, Rgb(240, 180, 186));
            IconOriginal = Icon(new[] { 3,5, 21,5, 21,19, 3,19, 3,5, -1,-1, 3,16, 9,10, 14,15, 16,13, 21,18, -1,-1, 15,8, 17,8 }, light);
            IconImport = Icon(new[] { 12,3, 12,15, -1,-1, 7,10, 12,15, 17,10, -1,-1, 4,15, 4,20, 20,20, 20,15 }, light);
            IconTransform = Icon(new[] { 12,3, 12,21, -1,-1, 3,12, 21,12, -1,-1, 9,6, 12,3, 15,6, -1,-1, 9,18, 12,21, 15,18, -1,-1, 6,9, 3,12, 6,15, -1,-1, 18,9, 21,12, 18,15 }, light);
            IconPathRepeat = Icon(new[] { 2,16, 6,16, 6,20, 2,20, 2,16, -1,-1, 6,17, 10,14, 13,8, 17,6, -1,-1, 17,3, 21,3, 21,7, 17,7, 17,3 }, light);
            IconTint = Icon(new[] { 12,3, 18,11, 18,15, 15,19, 12,20, 9,19, 6,15, 6,11, 12,3 }, light);
            IconBake = Icon(new[] { 4,20, 15,9, -1,-1, 13,7, 17,11, -1,-1, 18,2, 18,7, -1,-1, 15.5f,4.5f, 20.5f,4.5f, -1,-1, 8,3, 8,7, -1,-1, 6,5, 10,5, -1,-1, 20,13, 20,17, -1,-1, 18,15, 22,15 }, Rgb(255, 214, 234));
            IconCombine = Icon(new[] { 12,3, 21,8, 12,13, 3,8, 12,3, -1,-1, 3,12, 12,17, 21,12, -1,-1, 3,16, 12,21, 21,16 }, light);
            IconSend = Icon(new[] { 3,11, 21,4, 14,21, 11,13, 3,11, -1,-1, 11,13, 21,4 }, light);
            IconReset = Icon(new[] { 18,8, 15,5, 12,4, 8,5, 5,8, 4,12, 5,16, 8,19, 12,20, 16,19, 19,16, 20,12, -1,-1, 18,3, 18,8, 13,8 }, Rgb(160, 170, 186));
            IconBase = Icon(new[] { 12,3, 20,6, 20,12, 17,18, 12,21, 7,18, 4,12, 4,6, 12,3, -1,-1, 9,12, 11,14, 15,9 }, Rgb(125, 136, 154));
            PrepareMaskStyles(); // By Claude (0.50.109)
            for (int g = 0; g < 4; g++)
                LayerGroupIcons[g] = Icon(g == 0 ? new[] { 4,4, 20,4, 20,20, 4,20, 4,4, -1,-1, 12,8, 12,16, -1,-1, 8,12, 16,12 }
                    : g == 1 ? new[] { 4,7, 20,7, -1,-1, 4,12, 20,12, -1,-1, 4,17, 20,17, -1,-1, 9,5, 9,9, -1,-1, 15,10, 15,14, -1,-1, 7,15, 7,19 }
                    : g == 2 ? new[] { 12,2, 14,10, 22,12, 14,14, 12,22, 10,14, 2,12, 10,10, 12,2 }
                    : new[] { 12,3, 21,8, 12,13, 3,8, 12,3, -1,-1, 3,12, 12,17, 21,12, -1,-1, 3,16, 12,21, 21,16 }, Color.Lerp(LayerGroupAccents[g], Color.white, .35f));
        }

        private GUIStyle Panel(Texture2D background, RectOffset padding, RectOffset margin)
        {
            var style = new GUIStyle(Skin.box);
            States(style, background, background, background, Rgb(214, 220, 230));
            style.border = new RectOffset(1, 1, 1, 1); style.padding = padding; style.margin = margin; style.overflow = new RectOffset();
            return style;
        }

        private GUIStyle Tag(Color fill, Color line, Color text, int size)
        {
            var style = new GUIStyle(Skin.label);
            States(style, Bordered(fill, line, 1), Bordered(fill, line, 1), Bordered(fill, line, 1), text);
            style.border = new RectOffset(1, 1, 1, 1); style.fontSize = size; style.alignment = TextAnchor.MiddleCenter; style.wordWrap = false;
            style.padding = new RectOffset(7, 7, 2, 2); style.margin = new RectOffset(4, 4, 6, 6);
            return style;
        }

        private static GUIStyleState[] States(GUIStyle s)
        {
            return new[] { s.normal, s.hover, s.active, s.focused, s.onNormal, s.onHover, s.onActive, s.onFocused };
        }

        private static float[] Join(int[] a, int[] b)
        {
            var result = new float[a.Length + 2 + b.Length];
            for (int i = 0; i < a.Length; i++) result[i] = a[i];
            result[a.Length] = -1; result[a.Length + 1] = -1;
            for (int i = 0; i < b.Length; i++) result[a.Length + 2 + i] = b[i];
            return result;
        }

        private Texture2D Icon(int[] path, Color color)
        {
            var f = new float[path.Length]; for (int i = 0; i < path.Length; i++) f[i] = path[i];
            return Icon(f, color);
        }

        // A 16 px line icon from a path on a 24 x 24 grid (y down); -1,-1 starts a new line.
        private Texture2D Icon(float[] path, Color color)
        {
            const int size = 16; const float scale = 24f / size;
            var tex = Texture(size, size);
            for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
            {
                var point = new Vector2((x + .5f) * scale, (size - 1 - y + .5f) * scale);
                float distance = 9;
                for (int i = 2; i + 1 < path.Length; i += 2)
                {
                    if (path[i] < 0 || path[i - 2] < 0) continue;
                    var a = new Vector2(path[i - 2], path[i - 1]);
                    var edge = new Vector2(path[i], path[i + 1]) - a;
                    float t = edge.sqrMagnitude > 0 ? Mathf.Clamp01(Vector2.Dot(point - a, edge) / edge.sqrMagnitude) : 0;
                    distance = Mathf.Min(distance, (point - a - edge * t).magnitude);
                }
                tex.SetPixel(x, y, new Color(color.r, color.g, color.b, Mathf.Clamp01(1.9f - distance / scale * 1.25f)));
            }
            tex.filterMode = FilterMode.Bilinear; tex.wrapMode = TextureWrapMode.Clamp;
            tex.Apply(false, false);
            return tex;
        }
    }
}
