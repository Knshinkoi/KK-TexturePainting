using UnityEngine;

namespace ClothingFitPreview
{
    internal enum PaintSection { Targets, TextureView, Layers, Tools, SaveExport }

    internal sealed partial class UiTheme
    {
        private static readonly Color[] PaintSectionColors =
        {
            Rgb(96, 199, 172), Rgb(118, 199, 245), Rgb(179, 160, 239),
            Rgb(242, 154, 196), Rgb(223, 194, 134)
        };
        private const int PaintSectionRailWidth = 3;
        private readonly GUIStyle[] paintSectionPanels = new GUIStyle[PaintSectionColors.Length];
        private readonly GUIStyle[] paintSectionHeaders = new GUIStyle[PaintSectionColors.Length];
        private GUIStyle paintToolsWindow, paintLayersWindow; // By Claude (0.50.20): + the floating Layers window

        internal GUIStyle PaintSectionPanel(PaintSection section)
        {
            int index = (int)section;
            if (paintSectionPanels[index] != null) return paintSectionPanels[index];
            Color accent = PaintSectionColors[index];
            if (section == PaintSection.Targets)
            {
                PrepareProjectStyles();
                var style = new GUIStyle(ProjectCard);
                Texture2D background = RoundedProjectSurface(Color.Lerp(Rgb(17, 26, 39), accent, .05f),
                    Rgb(49, 67, 86), accent, PaintSectionRailWidth);
                States(style, background, background, background, ProjectCard.normal.textColor);
                return paintSectionPanels[index] = style;
            }
            return paintSectionPanels[index] = PaintBand(MeshPanel, Rgb(12, 22, 35),
                Color.Lerp(Rgb(41, 67, 101), Accent, .3f), accent, MeshPanel.normal.textColor);
        }

        internal GUIStyle PaintSectionHeader(PaintSection section)
        {
            int index = (int)section;
            if (paintSectionHeaders[index] != null) return paintSectionHeaders[index];
            Color accent = PaintSectionColors[index], fill = Rgb(15, 24, 37), outline = Rgb(57, 68, 86);
            var style = new GUIStyle(SectionHeader);
            States(style, Bordered(Color.Lerp(fill, accent, .16f), outline, 1),
                Bordered(Color.Lerp(fill, accent, .22f), Color.Lerp(outline, accent, .55f), 1),
                Bordered(Color.Lerp(fill, accent, .27f), accent, 1), accent);
            return paintSectionHeaders[index] = style;
        }

        internal GUIStyle PaintToolsWindow
        {
            get
            {
                if (paintToolsWindow == null)
                {
                    Color accent = PaintSectionColors[(int)PaintSection.Tools];
                    paintToolsWindow = PaintBand(SolidWindow, Rgb(8, 11, 16),
                        Color.Lerp(Rgb(41, 67, 101), Accent, .4f), accent, accent);
                }
                return paintToolsWindow;
            }
        }

        internal GUIStyle PaintLayersWindow
        {
            get
            {
                if (paintLayersWindow == null)
                {
                    Color accent = PaintSectionColors[(int)PaintSection.Layers];
                    paintLayersWindow = PaintBand(SolidWindow, Rgb(8, 11, 16),
                        Color.Lerp(Rgb(41, 67, 101), Accent, .4f), accent, accent);
                }
                return paintLayersWindow;
            }
        }

        // By Claude (0.50.291): "Create a new starting template", in the blue of the 2D view it belongs to.
        private GUIStyle startTemplateWindow;
        internal static Color TextureViewColor { get { return PaintSectionColors[(int)PaintSection.TextureView]; } }
        internal GUIStyle StartTemplateWindow
        {
            get
            {
                if (startTemplateWindow == null)
                    startTemplateWindow = PaintBand(SolidWindow, Rgb(8, 11, 16), Color.Lerp(Rgb(41, 67, 101), TextureViewColor, .4f), TextureViewColor, TextureViewColor);
                return startTemplateWindow;
            }
        }

        private GUIStyle PaintBand(GUIStyle original, Color surface, Color outline, Color accent, Color text)
        {
            Color fill = Color.Lerp(surface, accent, .05f);
            var background = Texture(PaintSectionRailWidth + 2, 3);
            for (int y = 0; y < background.height; y++)
                for (int x = 0; x < background.width; x++)
                    background.SetPixel(x, y, x < PaintSectionRailWidth ? accent :
                        x == background.width - 1 || y == 0 || y == 2 ? outline : fill);
            background.wrapMode = TextureWrapMode.Clamp;
            background.Apply(false, true);
            var style = new GUIStyle(original);
            States(style, background, background, background, text);
            // The slice keeps the rail's width fixed. All layout metrics come
            // from the original style, including the content padding.
            style.border = new RectOffset(PaintSectionRailWidth, 1, 1, 1);
            return style;
        }
    }
}
