using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class UiTheme
    {
        internal GUIStyle ProjectCard, ProjectRow, ProjectSelectedRow, ProjectAction, ProjectTitle;
        internal GUIStyle ProjectEquipped, ProjectAttention;
        internal Texture2D ProjectFolderIcon, ProjectGarmentIcon, ProjectAccessoryIcon, ProjectCharacterIcon, ProjectItemIcon;
        internal GUIStyle CloneSourceBox, CloneSourceTitle, CloneSourceButton;
        internal GUIStyle ProjectLibraryHint; // By Claude (0.50.151)

        internal void PrepareProjectStyles()
        {
            if (ProjectCard != null) return;
            Color surface = Rgb(17, 26, 39), line = Rgb(49, 67, 86), text = Rgb(235, 240, 248);
            ProjectCard = ProjectStyle(Skin.box, surface, line, line, text);
            ProjectCard.padding = new RectOffset(13, 13, 11, 11);
            ProjectCard.margin = new RectOffset(3, 3, 4, 6);
            ProjectRow = ProjectStyle(Skin.button, Rgb(23, 35, 50), line, Accent, text);
            ProjectSelectedRow = ProjectStyle(Skin.button, Rgb(53, 38, 56), Accent, Accent, text);
            ProjectRow.padding.left = ProjectSelectedRow.padding.left = 36;
            ProjectFolderIcon = ProjectIcon(new[]{2,5, 8,5, 10,8, 21,8, 21,19, 2,19, 2,5});
            ProjectGarmentIcon = ProjectIcon(new[]{8,3, 11,6, 13,6, 16,3, 22,7, 19,12, 17,11, 17,21, 7,21, 7,11, 5,12, 2,7, 8,3});
            ProjectAccessoryIcon = ProjectIcon(new[]{2,9, 7,4, 17,4, 22,9, 12,21, 2,9, 22,9});
            ProjectItemIcon = ProjectIcon(new[]{3,7,12,2,21,7,21,17,12,22,3,17,3,7,12,12,21,7,-1,-1,12,12,12,22});
            CloneSourceBox = ProjectStyle(Skin.box, Rgb(18,36,55), Rgb(49,88,124), Rgb(49,88,124), text);
            CloneSourceBox.padding = new RectOffset(9,9,5,5);
            CloneSourceTitle = ProjectBadge(Rgb(145,206,255));
            CloneSourceButton = ProjectStyle(Skin.button, Rgb(35,74,108), Rgb(79,139,185), Rgb(143,206,250), text);
            CloneSourceButton.alignment = TextAnchor.MiddleCenter;
            CloneSourceButton.wordWrap = false;
            CloneSourceButton.fixedWidth = Mathf.Ceil(CloneSourceButton.CalcSize(new GUIContent("Pick a new source…")).x);
            ProjectCharacterIcon = ProjectIcon(new[]{8,4,12,2,16,4,17,9,15,12,12,13,9,12,7,9,8,4, -1,-1, 2,21,3,17,7,15,12,17,17,15,21,17,22,21});
            ProjectAction = ProjectStyle(Skin.button, Rgb(84, 54, 21), Rgb(210, 143, 55), Rgb(255, 192, 88), Rgb(255, 225, 175));
            ProjectAction.alignment = TextAnchor.MiddleCenter;
            // By Claude (0.50.64): Create project (under the gold New project) is green.
            ProjectCreate = ProjectStyle(Skin.button, Rgb(22, 68, 44), Rgb(62, 170, 110), Rgb(110, 225, 160), Rgb(190, 245, 212));
            ProjectCreate.alignment = TextAnchor.MiddleCenter;
            ProjectTitle = new GUIStyle(Skin.label);
            ProjectTitle.fontStyle = FontStyle.Bold;
            ProjectTitle.fontSize = Mathf.Max(16, Skin.label.fontSize + 2);
            ProjectEquipped = ProjectBadge(Rgb(110, 215, 157));
            ProjectAttention = ProjectBadge(Rgb(236, 181, 98));
            // By Claude (0.50.45): the card layout of the Projects screen.
            ProjectPillGood = ProjectPill(Rgb(18, 53, 42), Rgb(95, 214, 164));
            ProjectPillWarn = ProjectPill(Rgb(61, 46, 16), Rgb(242, 180, 76));
            ProjectPillBad = ProjectPill(Rgb(59, 24, 32), Rgb(240, 138, 156));
            ProjectPillMuted = ProjectPill(Rgb(27, 38, 56), Rgb(141, 155, 180));
            ProjectGarmentCard = ProjectStyle(Skin.box, Rgb(14, 22, 36), Rgb(36, 53, 82), Rgb(36, 53, 82), text);
            ProjectGarmentCard.padding = new RectOffset(9, 9, 7, 8);
            ProjectGarmentCard.margin = new RectOffset(0, 0, 3, 4);
            ProjectGarmentCardWarn = ProjectStyle(Skin.box, Rgb(14, 22, 36), Rgb(122, 90, 30), Rgb(122, 90, 30), text);
            ProjectGarmentCardWarn.padding = ProjectGarmentCard.padding; ProjectGarmentCardWarn.margin = ProjectGarmentCard.margin;
            ProjectChip = ProjectStyle(Skin.button, Rgb(23, 35, 58), Rgb(42, 60, 92), Accent, text);
            ProjectChipSelected = ProjectStyle(Skin.button, Rgb(53, 38, 56), Accent, Accent, text);
            ProjectChip.padding = new RectOffset(50, 8, 4, 4); ProjectChipSelected.padding = ProjectChip.padding;
            ProjectChip.wordWrap = ProjectChipSelected.wordWrap = false;
            ProjectChip.clipping = ProjectChipSelected.clipping = TextClipping.Clip;
            ProjectChip.fontSize = ProjectChipSelected.fontSize = Mathf.Max(11, Skin.label.fontSize - 1);
            ProjectReadyGood = ProjectStyle(Skin.box, Rgb(16, 42, 34), Rgb(31, 92, 69), Rgb(31, 92, 69), Rgb(127, 224, 182));
            ProjectReadyWarn = ProjectStyle(Skin.box, Rgb(45, 34, 14), Rgb(122, 90, 30), Rgb(122, 90, 30), Rgb(245, 200, 120));
            ProjectReadyGood.padding = ProjectReadyWarn.padding = new RectOffset(10, 10, 6, 6);
            ProjectSmall = new GUIStyle(Skin.label);
            ProjectSmall.fontSize = Mathf.Max(11, Skin.label.fontSize - 1);
            ProjectSmall.normal.textColor = Rgb(141, 155, 180);
            ProjectSmall.wordWrap = true;
            // By Claude (0.50.151): the folder hint in an outlined box.
            // By Claude (0.50.153): plain card background and outline, no green (user request).
            ProjectLibraryHint = ProjectStyle(Skin.box, surface, line, line, Rgb(190, 201, 218));
            ProjectLibraryHint.fontSize = ProjectSmall.fontSize;
            ProjectLibraryHint.wordWrap = true;
            ProjectLibraryHint.alignment = TextAnchor.MiddleLeft;
            ProjectLibraryHint.padding = new RectOffset(8, 8, 5, 5);
            ProjectLibraryHint.margin = new RectOffset(4, 4, 2, 4);
            ProjectStrong = new GUIStyle(Skin.label);
            ProjectStrong.fontStyle = FontStyle.Bold;
            ProjectStrong.wordWrap = false; ProjectStrong.clipping = TextClipping.Clip;
        }

        // By Claude (0.50.45)
        internal GUIStyle ProjectCreate; // By Claude (0.50.64)
        internal GUIStyle ProjectPillGood, ProjectPillWarn, ProjectPillBad, ProjectPillMuted, ProjectGarmentCard, ProjectGarmentCardWarn;
        internal GUIStyle ProjectChip, ProjectChipSelected, ProjectReadyGood, ProjectReadyWarn, ProjectSmall, ProjectStrong;

        private GUIStyle ProjectPill(Color fill, Color text)
        {
            var style = ProjectStyle(Skin.label, fill, fill, fill, text);
            style.alignment = TextAnchor.MiddleCenter;
            style.wordWrap = false;
            style.fontStyle = FontStyle.Bold;
            style.fontSize = Mathf.Max(11, Skin.label.fontSize - 1);
            style.padding = new RectOffset(7, 7, 2, 2);
            style.margin = new RectOffset(4, 2, 3, 3);
            return style;
        }

        private Texture2D ProjectIcon(int[] path)
        {
            var tex=Texture(24,24);
            for(int y=0;y<24;y++)for(int x=0;x<24;x++)
            {
                var point=new Vector2(x,23-y);
                float distance=3;
                for(int i=2;i<path.Length;i+=2)
                {
                    if(path[i]<0 || path[i-2]<0)continue;
                    var a=new Vector2(path[i-2],path[i-1]);
                    var edge=new Vector2(path[i],path[i+1])-a;
                    float t=Mathf.Clamp01(Vector2.Dot(point-a,edge)/edge.sqrMagnitude);
                    distance=Mathf.Min(distance,(point-a-edge*t).magnitude);
                }
                tex.SetPixel(x,y,new Color(.82f,.87f,.94f,Mathf.Clamp01(1.55f-distance)));
            }
            tex.filterMode=FilterMode.Bilinear;
            tex.wrapMode=TextureWrapMode.Clamp;
            tex.Apply(false,true);
            return tex;
        }

        private GUIStyle ProjectBadge(Color color)
        {
            var style = new GUIStyle(Skin.label);
            style.fontStyle = FontStyle.Bold;
            style.normal.textColor = color;
            return style;
        }

        private GUIStyle ProjectStyle(GUIStyle source, Color fill, Color outline, Color highlight, Color text)
        {
            var normal = RoundedProjectSurface(fill, outline);
            var hover = outline.Equals(highlight) ? normal : RoundedProjectSurface(fill, highlight);
            var style = new GUIStyle(source);
            States(style, normal, hover, hover, text);
            style.border = new RectOffset(6, 6, 6, 6);
            style.padding = new RectOffset(11, 11, 7, 7);
            style.alignment = TextAnchor.MiddleLeft;
            style.wordWrap = true;
            return style;
        }

        // Slice a small cached tile so resizing the window never allocates a new background.
        private Texture2D RoundedProjectSurface(Color fill, Color border, Color rail = default(Color), int railWidth = 0)
        {
            const int size = 15;
            var tex = Texture(size, size);
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    float dx = Mathf.Max(0, 5 - Mathf.Min(x, size - 1 - x));
                    float dy = Mathf.Max(0, 5 - Mathf.Min(y, size - 1 - y));
                    float edge = Mathf.Sqrt(dx * dx + dy * dy);
                    Color pixel = x < railWidth ? rail : Color.Lerp(fill, border, Mathf.Clamp01(edge - 4));
                    pixel.a = Mathf.Clamp01(5.65f - edge);
                    tex.SetPixel(x, y, pixel);
                }
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.Apply(false, true);
            return tex;
        }
    }
}
