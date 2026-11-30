using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private string browsedOtherItem,otherAccessorySearch="";
        private Vector2 otherAccessoryScroll;
        private Vector2 otherStripScroll, savedOtherScroll;

        private void ResetOtherProjectBrowser()
        {
            browsedOtherItem = null;otherAccessorySearch="";otherAccessoryScroll=Vector2.zero;
            otherStripScroll = savedOtherScroll = Vector2.zero;
            otherProjectItems.Clear();
            otherInventoryVersion = -1;
        }

        private void PickOtherItem(OtherProjectItem item)
        {
            browsedOtherItem=item.Key;
            savedOtherScroll=otherTexturesScroll=Vector2.zero;
        }

        private void DrawUnequippedAccessories(int first,UiTheme theme)
        {
            GUILayout.Label("Unequipped accessories",theme.Heading);
            GUILayout.BeginHorizontal();
            GUILayout.Label(new GUIContent("Find accessory","Search by the saved slot number or accessory name."),theme.TargetLabel,GUILayout.ExpandWidth(false));
            string find=GUILayout.TextField(otherAccessorySearch);
            if(GUILayout.Button(new GUIContent("Clear","Clear this accessory search."),GUILayout.Width(60)))find="";
            GUILayout.EndHorizontal();
            if(find!=otherAccessorySearch){otherAccessorySearch=find;otherAccessoryScroll=Vector2.zero;}
            bool scroll=otherProjectItems.Count-first>5;
            if(scroll)otherAccessoryScroll=GUILayout.BeginScrollView(otherAccessoryScroll,GUILayout.Height(150));
            bool matched=false;
            for(int i=first;i<otherProjectItems.Count;i++)
            {
                var item=otherProjectItems[i];
                string label="Slot "+(item.AccessorySlot+1)+" · "+item.Name;
                if(label.IndexOf(find,System.StringComparison.OrdinalIgnoreCase)<0)continue;
                matched=true;
                if(GUILayout.Button(new GUIContent(label,"Show the meshes and textures saved for this accessory."),item.Key==browsedOtherItem?theme.WorkPartSelectedRows[2]:theme.WorkPartRows[2]))
                    PickOtherItem(item);
            }
            if(!matched)GUILayout.Label("No matching accessories.",theme.TargetLabel);
            if(scroll)GUILayout.EndScrollView();
        }

        private void DrawOtherProjectEdits(UiTheme theme)
        {
            RefreshOtherProjectItems();
            if (otherProjectItems.Count == 0) return;
            string title = (otherWorkExpanded ? "▼  " : "▶  ") + "Unequipped items in this project (" + otherProjectItems.Count + ")";
            if (GUILayout.Button(new GUIContent(title,"Browse clothing and accessories with project edits that are currently unequipped. Select an item to see its saved mesh, material and layer information."),theme.WrappedButton))
                otherWorkExpanded = !otherWorkExpanded;
            if (!otherWorkExpanded) return;

            OtherProjectItem selected = null;
            int garments=otherProjectItems.FindIndex(i=>i.AccessorySlot>=0);
            if(garments<0)garments=otherProjectItems.Count;
            if(garments>0)
            {
                BeginItemStrip(ref otherStripScroll,garments*(GarmentTileWidth+TileGap)-TileGap);
                for(int i=0;i<garments;i++)
                {
                    var item=otherProjectItems[i];
                    var tile=new Rect(i*(GarmentTileWidth+TileGap)-otherStripScroll.x,2,GarmentTileWidth,72);
                    if(DrawWorkTile(tile,item.Name,item.Category,item.Key==browsedOtherItem,
                        "See edits for this unequipped garment. Middle-drag along the row to browse.",theme,WorkOtherItemHasPaint(item)))PickOtherItem(item);
                }
                GUI.EndGroup();
            }
            if(garments<otherProjectItems.Count)DrawUnequippedAccessories(garments,theme);
            selected=otherProjectItems.Find(item=>item.Key==browsedOtherItem);
            if (selected == null)
            {
                GUILayout.Label("Choose an item to see its texture edits.",theme.TargetLabel);
                return;
            }

            string label=(selected.AccessorySlot>=0?"Slot "+(selected.AccessorySlot+1)+" · ":"")+selected.Name;
            GUILayout.BeginHorizontal();
            GUILayout.Label(selected.Category+"   ·   "+label,theme.ProjectTitle);
            GUILayout.FlexibleSpace();
            if(GUILayout.Button(new GUIContent("Remove item from project…","Remove this unequipped item's texture edits, layers and remembered painting targets. Save the project to keep the removal. Exported images are kept."),theme.DangerWrappedButton,GUILayout.ExpandWidth(false)))
                ConfirmRemoveUnequippedItem(selected,label);
            GUILayout.EndHorizontal();
            if (selected.Open.Count > 0)
            {
                GUILayout.Label("Unequipped. Equip this item to continue painting.",theme.TargetLabel);
                DrawWorkTextures(selected.Open,theme,ref otherTexturesScroll);
            }
            if (selected.SavedOnly.Count == 0) return;
            GUILayout.Label("Saved in this project · not loaded",theme.TargetLabel);
            bool scroll = selected.SavedOnly.Count > 4;
            if (scroll) savedOtherScroll = GUILayout.BeginScrollView(savedOtherScroll,GUILayout.Height(240));
            foreach (var entry in selected.SavedOnly)
            {
                GUILayout.BeginVertical(theme.TextureEditCard(WorkTextureTint(entry.Property),false));
                GUILayout.BeginHorizontal();
                DrawWorkTextureLabel(entry.Property,entry.Property == "_MainTex" ? "Main texture" : entry.TextureLabel,theme,WorkSavedHasPaint(entry));
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
                GUILayout.Label(entry.Mesh + "   ·   Slot " + (entry.Slot+1) + "   ·   " + entry.Material +
                    "   ·   " + entry.LayerCount + (entry.LayerCount == 1 ? " layer" : " layers"),theme.TargetLabel);
                if(!entry.HasPaint.HasValue)
                    GUILayout.Label("Paint status unknown for this older save.",theme.TargetLabel);
                GUILayout.EndVertical();
            }
            if (scroll) GUILayout.EndScrollView();
        }
    }
}
