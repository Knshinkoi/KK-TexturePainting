using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class UiTheme
    {
        internal GUIStyle WardrobeTile, WardrobeTileSelected, WorkMeshRowIdle, WorkMeshSelected, WorkMaterialRowIdle, WorkMaterialSelected;
        internal GUIStyle WorkCountBadge, WorkHiddenMesh, WorkHiddenMeshSelected;
        internal readonly GUIStyle[] WorkPartRows=new GUIStyle[3], WorkPartSelectedRows=new GUIStyle[3];
        private Dictionary<string,Texture2D> wardrobeIcons;

        internal void PrepareWardrobeStyles()
        {
            if (wardrobeIcons != null) return;
            PrepareProjectStyles();
            WardrobeTile = WardrobeTileStyle(ProjectRow);
            WardrobeTileSelected = WardrobeTileStyle(ProjectSelectedRow);
            WardrobeTileSelected.fontStyle = FontStyle.Bold;
            WorkMeshRowIdle=new GUIStyle(JewelButtons[0]) { alignment=TextAnchor.MiddleLeft };
            WorkMaterialRowIdle=new GUIStyle(JewelButtons[8]) { alignment=TextAnchor.MiddleLeft };
            WorkMeshSelected = new GUIStyle(JewelButtonsSelected[0]) { alignment = TextAnchor.MiddleLeft };
            WorkMaterialSelected = new GUIStyle(JewelButtonsSelected[8]) { alignment = TextAnchor.MiddleLeft };
            WorkHiddenMesh=new GUIStyle(JewelStyle(Rgb(128,132,138),false)){alignment=TextAnchor.MiddleLeft};
            WorkHiddenMeshSelected=new GUIStyle(JewelStyle(Rgb(148,152,158),true)){alignment=TextAnchor.MiddleLeft};
            WorkCountBadge = new GUIStyle(JewelButtonsSelected[0]) { alignment=TextAnchor.MiddleCenter, fontSize=11,
                padding=new RectOffset(1,1,0,0),fixedWidth=0,fixedHeight=0 };
            int[] partTints={4,1,3}; // Body, hair, accessories
            for(int i=0;i<partTints.Length;i++)
            {
                WorkPartRows[i]=PartRowStyle(JewelButtons[partTints[i]]);
                WorkPartSelectedRows[i]=PartRowStyle(JewelButtonsSelected[partTints[i]]);
            }

            // Hand-drawn category outlines on the Project icons' 24 px grid.
            // (-1,-1) separates strokes. Textures live with the rest of the theme.
            wardrobeIcons = new Dictionary<string,Texture2D>(StringComparer.Ordinal)
            {
                { "Top", ProjectGarmentIcon },
                { "Bottom", ProjectIcon(new[]{5,3, 19,3, 20,20, 14,20, 12,12, 10,20, 4,20, 5,3,
                    -1,-1, 5,7, 19,7}) },
                { "Bra", ProjectIcon(new[]{2,9, 6,5, 10,8, 12,13, 14,8, 18,5, 22,9, 20,16, 17,18,
                    14,17, 12,14, 10,17, 7,18, 4,16, 2,9, -1,-1, 3,9, 4,2, -1,-1, 21,9, 20,2}) },
                { "Underwear", ProjectIcon(new[]{2,6, 22,6, 21,11, 17,13, 14,18, 10,18, 7,13, 3,11, 2,6,
                    -1,-1, 3,9, 21,9}) },
                { "Gloves", ProjectIcon(new[]{6,17, 2,12, 3,10, 7,13, 5,5, 7,4, 9,10, 9,3, 11,2, 12,10,
                    13,3, 15,3, 15,10, 17,5, 19,6, 18,13, 15,18, 15,21, 7,21, 6,17, -1,-1, 7,18, 15,18}) },
                { "Pantyhose", ProjectIcon(new[]{6,2, 18,2, 19,9, 17,19, 19,20, 18,22, 14,21, 13,18, 12,10,
                    11,18, 10,21, 6,22, 5,20, 7,19, 5,9, 6,2, -1,-1, 6,6, 18,6}) },
                { "Legwear", ProjectIcon(new[]{10,2, 18,2, 18,14, 15,17, 8,21, 4,20, 3,17, 5,15, 10,13, 10,2,
                    -1,-1, 10,6, 18,6}) },
                { "Indoor Shoes", ProjectIcon(new[]{2,14, 6,14, 12,8, 16,8, 20,11, 22,15, 20,18, 3,18, 2,14,
                    -1,-1, 11,10, 14,11, 17,15, -1,-1, 3,15, 8,16}) },
                { "Outdoor Shoes", ProjectIcon(new[]{3,8, 6,9, 8,6, 10,7, 13,11, 20,13, 22,16, 21,19, 3,19,
                    2,15, 3,8, -1,-1, 3,16, 21,16, -1,-1, 9,11, 11,9, -1,-1, 12,13, 14,11}) },
                { "Accessory", ProjectAccessoryIcon },
                { "Body", ProjectIcon(new[]{9,3, 15,3, 16,6, 20,8, 18,12, 16,14, 17,19, 16,21, 8,21,
                    7,19, 8,14, 6,12, 4,8, 8,6, 9,3}) },
                { "Face", ProjectIcon(new[]{7,3, 16,3, 19,6, 19,13, 16,18, 12,21, 8,19, 5,15, 4,8, 7,3,
                    -1,-1, 7,10, 9,10, -1,-1, 14,10, 16,10, -1,-1, 10,16, 13,16}) },
                { "Hair", ProjectIcon(new[]{3,20, 4,11, 5,7, 8,3, 13,2, 18,4, 20,8, 20,15, 22,19, 18,18,
                    16,14, 16,9, 13,12, 13,8, 9,12, 7,12, 7,17, 3,20}) },
                { "Other", ProjectIcon(new[]{3,7, 12,2, 21,7, 21,17, 12,22, 3,17, 3,7, 12,12, 21,7,
                    -1,-1, 12,12, 12,22}) }
            };
        }

        private static GUIStyle WardrobeTileStyle(GUIStyle baseStyle)
        {
            var style = new GUIStyle(baseStyle);
            style.padding = new RectOffset(5,5,32,4);
            style.margin = new RectOffset(2,3,2,2);
            style.alignment = TextAnchor.MiddleCenter;
            style.clipping = TextClipping.Clip;
            return style;
        }

        private static GUIStyle PartRowStyle(GUIStyle source)
        {
            var style=new GUIStyle(source){alignment=TextAnchor.MiddleLeft,wordWrap=false,clipping=TextClipping.Clip};
            style.margin=new RectOffset();
            style.padding=new RectOffset(7,68,2,2);
            return style;
        }

        internal Texture2D WardrobeIcon(string category)
        {
            PrepareWardrobeStyles();
            Texture2D icon;
            return category != null && wardrobeIcons.TryGetValue(category,out icon) ? icon : wardrobeIcons["Other"];
        }
    }
}
