using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.118): the narrower Painting targets list: a "some checked" box, slot number
    // chips, clickable material names and the green 2D badge.
    internal sealed partial class UiTheme
    {
        private GUIStyle multiMeshToggleMixed, checklistSlotChip, checklistName, checklistNameShown, checklistBadge2D, checklistMesh;

        private Texture2D MixedCheckbox(Color tint)
        {
            var texture=Texture(19,19);
            for(int y=0;y<19;y++)for(int x=0;x<19;x++)
            {
                if(x==18||y==0){texture.SetPixel(x,y,new Color(0,0,0,0));continue;}
                int iy=y-1;
                bool border=x<2||iy<2||x>=16||iy>=16;
                bool dash=x>=5&&x<=12&&iy>=8&&iy<=9;
                texture.SetPixel(x,y,dash?Color.white:border?Color.Lerp(tint,Color.white,.25f):Color.Lerp(tint,Color.black,.55f));
            }
            texture.Apply();return texture;
        }

        private void PrepareChecklistStyles()
        {
            if(multiMeshToggleMixed!=null)return;
            var blue=Rgb(69,151,247);
            multiMeshToggleMixed=new GUIStyle(MultiMeshToggle);
            var mixed=MixedCheckbox(blue);
            States(multiMeshToggleMixed,mixed,mixed,Checkbox(true,false,blue),MultiMeshToggle.normal.textColor);
            int small=Mathf.Max(10,(Skin.label.fontSize>0?Skin.label.fontSize:13)-2);
            checklistSlotChip=Panel(Bordered(Rgb(29,39,56),Rgb(47,61,82),1),new RectOffset(4,4,1,1),new RectOffset(2,4,5,4));
            checklistSlotChip.normal.textColor=Rgb(159,176,200);checklistSlotChip.fontSize=small;checklistSlotChip.alignment=TextAnchor.MiddleCenter;
            checklistName=new GUIStyle(TargetLabel);
            checklistName.normal.background=null;
            // By Claude (0.50.150): material names are lavender like the Work material list (meshes are blue).
            checklistName.normal.textColor=Rgb(196,182,238);
            checklistName.hover.background=Flat(Rgb(52,44,84));checklistName.hover.textColor=Color.white;
            checklistName.active.background=Flat(Rgb(66,55,106));checklistName.active.textColor=Color.white;
            checklistName.wordWrap=false;checklistName.clipping=TextClipping.Clip;checklistName.alignment=TextAnchor.MiddleLeft;
            checklistNameShown=new GUIStyle(checklistName);checklistNameShown.normal.textColor=Color.white;checklistNameShown.fontStyle=FontStyle.Bold;
            checklistBadge2D=Panel(Bordered(Rgb(23,58,44),Rgb(63,207,138),1),new RectOffset(4,4,1,1),new RectOffset(2,2,5,4));
            checklistBadge2D.normal.textColor=Rgb(191,243,216);checklistBadge2D.fontSize=small;checklistBadge2D.alignment=TextAnchor.MiddleCenter;
            checklistMesh=new GUIStyle(TargetLabel); // By Claude (0.50.150): mesh rows are light blue like the Work mesh list
            checklistMesh.normal.textColor=Rgb(138,186,250);
        }

        internal GUIStyle MultiMeshToggleMixed { get { PrepareChecklistStyles(); return multiMeshToggleMixed; } }
        internal GUIStyle ChecklistSlotChip { get { PrepareChecklistStyles(); return checklistSlotChip; } }
        internal GUIStyle ChecklistName { get { PrepareChecklistStyles(); return checklistName; } }
        internal GUIStyle ChecklistNameShown { get { PrepareChecklistStyles(); return checklistNameShown; } }
        internal GUIStyle ChecklistBadge2D { get { PrepareChecklistStyles(); return checklistBadge2D; } }
        internal GUIStyle ChecklistMesh { get { PrepareChecklistStyles(); return checklistMesh; } }
    }
}
