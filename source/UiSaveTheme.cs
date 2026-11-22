using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.44.0): line icons for the redesigned "4. Save and export" tiles.
    internal sealed partial class UiTheme
    {
        internal Texture2D IconSave, IconExport, IconMaterialSend;
        private Texture2D iconNormals;
        // By Claude (0.46.0): the Normals tool tile: a curved surface with arrows pointing out.
        internal Texture2D NormalsIcon()
        {
            if (iconNormals == null)
                iconNormals = Icon(new[] { 2, 20, 7, 16, 12, 15, 17, 16, 22, 20, -1, -1, 7, 16, 5, 6, -1, -1, 3, 9, 5, 6, 8, 8, -1, -1,
                    12, 15, 12, 3, -1, -1, 9, 6, 12, 3, 15, 6, -1, -1, 17, 16, 19, 6, -1, -1, 16, 8, 19, 6, 21, 9 }, Rgb(122, 162, 255));
            return iconNormals;
        }

        internal void PrepareSaveStyles()
        {
            PrepareToolStyles();
            if (IconSave != null) return;
            IconSave = Icon(new[] { 4, 4, 17, 4, 20, 7, 20, 20, 4, 20, 4, 4, -1, -1, 8, 4, 8, 9, 15, 9, 15, 4, -1, -1, 8, 20, 8, 14, 16, 14, 16, 20 }, Rgb(239, 176, 79));
            IconExport = Icon(new[] { 3, 6, 21, 6, 21, 19, 3, 19, 3, 6, -1, -1, 5, 17, 10, 11, 14, 15, 16, 13, 19, 17, -1, -1, 15, 9, 17, 9 }, Rgb(242, 154, 196));
            IconMaterialSend = Icon(new[] { 3, 11, 21, 3, 14, 21, 11, 13, 3, 11, -1, -1, 11, 13, 21, 3 }, Rgb(180, 160, 255));
        }
    }
}
