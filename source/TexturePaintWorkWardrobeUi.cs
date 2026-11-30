using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private bool wardrobeExpanded=true, showHiddenWorkMeshes, otherWorkExpanded, garmentMemoryExpanded;
        private string browsedClothingSlot;
        private Renderer lastWorkPaintTarget;
        private Vector2 garmentStripScroll;
        private int garmentPanControl;
        private float garmentPanX;
        private Vector2 garmentTexturesScroll, otherTexturesScroll;
        private readonly List<WorkTexture> browsedMaterialEdits=new List<WorkTexture>();

        private void ResetWardrobeView()
        {
            lastWorkPaintTarget=null; browsedClothingSlot=null;
            garmentStripScroll=garmentTexturesScroll=otherTexturesScroll=Vector2.zero;
            wardrobeExpanded=true;
            showHiddenWorkMeshes=otherWorkExpanded=garmentMemoryExpanded=false;
            garmentIsolationOptionsOpen=false;
            browsedMaterialEdits.Clear();
            ResetWorkChooser();
            ResetOtherProjectBrowser();
            ResetCharacterPartBrowser();
        }

        private void DrawWorkWardrobe(UiTheme theme)
        {
            theme.PrepareWardrobeStyles();cleanupBrowserSlotVisible=false;
            GUILayout.BeginVertical(theme.PaintSectionPanel(PaintSection.Targets));
            GUILayout.BeginHorizontal();
            GUILayout.Label(new GUIContent("","The pink brush marks items with painted layers. Saving keeps the mark. Clearing all paint removes it."),GUILayout.Width(24),GUILayout.Height(22));
            if(Event.current.type==EventType.Repaint)DrawWorkPaintBadge(GUILayoutUtility.GetLastRect());
            GUILayout.Label("Has paint",theme.TargetLabel,GUILayout.ExpandWidth(false));
            if(MultiMeshPainting)GUILayout.Label(new GUIContent("✓  Included","Blue badges count checked meshes. A fraction on a mesh shows how many of its material slots are included."),theme.WorkCountBadge,GUILayout.Width(75));
            GUILayout.FlexibleSpace();
            if(GUILayout.Button(new GUIContent("Refresh meshes","Read the equipped meshes and materials again, including changes to clothing cutouts. Your paint and selected targets are kept."),GUILayout.Width(115)))
                Attempt(RefreshWorkMeshes);
            GUILayout.EndHorizontal();
            bool garmentControlsDrawn=false;
            bool targetsExpanded=SectionHeader("Painting targets",ref wardrobeExpanded,theme.PaintSectionHeader(PaintSection.Targets));
            hideEverythingDrawnInRow=false; // By Claude (0.50.64): the Isolate rows below draw it
            if(targetsExpanded)
            {
                var garments=WorkGarments();
                WorkGarment viewed;
                if (studioItem != null) { browserCategory = BrowserCategory.Clothing; viewed = garments.Count > 0 ? garments[0] : null; }
                else { RefreshCharacterPartItems(); viewed=DrawGarmentStrip(garments,theme); }
                // UI fix: reserve a steady height so sections below don't jump between garments.
                GUILayout.BeginVertical(GUILayout.MinHeight(GarmentDetailMinHeight));
                if(browserCategory!=BrowserCategory.Clothing)DrawCharacterPartBrowser(theme);
                else if(viewed!=null)
                {
                    DrawWorkGarment(viewed,theme);
                    garmentControlsDrawn=true;
                }
                else GUILayout.Label("No clothing is equipped in this Uniform Type.",theme.MeshDetail);
                GUILayout.EndVertical();
            }
            if(HasAccessoryVisibilityOverrides && (!wardrobeExpanded || browserCategory!=BrowserCategory.Accessories))
                DrawRestoreAccessoryVisibility(theme);
            if(GarmentIsolationActive && !garmentControlsDrawn)DrawRestoreGarmentVisibility(theme,true);
            // By Claude (0.50.64): no Isolate row this frame (folded, Body/Hair, no garment): keep the option reachable.
            if(!hideEverythingDrawnInRow && (CanHideEverythingElse || HideEverythingElse))DrawHideEverythingElseToggle();
            DrawOtherProjectEdits(theme);
            DrawEmptyTextureCleanup(theme);
            GUILayout.EndVertical();
        }

        private WorkGarment DrawGarmentStrip(List<WorkGarment> garments,UiTheme theme)
        {
            // Keep the selected category when its garment is replaced. A deliberate
            // target switch in Painting target should reveal the new garment here too.
            if(!ReferenceEquals(lastWorkPaintTarget,target))
            {
                lastWorkPaintTarget=target;
                if(target && (!MultiMeshPainting || browsedClothingSlot==null))foreach(var garment in garments)
                    if(WorkGarmentContains(garment,target))
                    { BrowseClothingSlot(garment);break; }
            }
            var selected=garments.Find(g=>g.Key==browsedClothingSlot)??(garments.Count>0?garments[0]:null);
            if(selected!=null && browsedClothingSlot==null)browsedClothingSlot=selected.Key;
            // Use a bounded viewport even if the outer Work scroll view's content
            // is wider than the window. A nested auto-sized scroll view can otherwise
            // hide its horizontal bar while the outer view clips the last tiles.
            float categoryWidth=workChooserWidth<580?69f:89f;
            float clothingStart=3*(categoryWidth+TileGap)+6;
            float stripWidth=clothingStart+garments.Count*(GarmentTileWidth+TileGap)-TileGap;
            var tiles=BeginItemStrip(ref garmentStripScroll,stripWidth);
            WorkHoverBeginList();
            float left=-garmentStripScroll.x;
            CategoryTile(BrowserCategory.Body,"Body",new Rect(left,2,categoryWidth,72),theme);
            left+=categoryWidth+TileGap;
            CategoryTile(BrowserCategory.Hair,"Hair",new Rect(left,2,categoryWidth,72),theme);
            left+=categoryWidth+TileGap;
            CategoryTile(BrowserCategory.Accessories,"Accessory",new Rect(left,2,categoryWidth,72),theme);
            left=clothingStart-garmentStripScroll.x;
            WorkGarment chosen=null;
            foreach(var garment in garments)
            {
                Rect tile=new Rect(left,2,GarmentTileWidth,72);
                left+=GarmentTileWidth+TileGap;
                if(DrawWorkTile(tile,garment.Name,garment.Category,garment==selected && browserCategory==BrowserCategory.Clothing,
                    "Browse this garment's meshes and textures. The 2D view follows the garment. Middle-drag along the row to browse more items. Browsing keeps your painting checkmarks.",theme,
                    WorkGarmentHasPaint(garment),MultiMeshPainting?CountWorkGroupMeshes(garment):0))
                {
                    if(browserCategory!=BrowserCategory.Clothing){browserCategory=BrowserCategory.Clothing;ResetWorkChooser();}
                    BrowseClothingSlot(garment); selected=garment;
                    chosen=garment;
                }
                if(Event.current.type==EventType.Repaint)WorkHoverItem(tile,garment);
            }
            GUI.EndGroup();
            WorkHoverListClip(tiles,true);
            if(chosen!=null)Attempt(delegate{FollowWorkGarment(chosen);});
            return selected;
        }

        private const float GarmentTileWidth=136, TileGap=4, GarmentDetailMinHeight=330;
        private Rect BeginItemStrip(ref Vector2 scroll,float contentWidth)
        {
            Rect area=GUILayoutUtility.GetRect(1,94,GUILayout.ExpandWidth(true));
            area.width=Mathf.Min(area.width,Mathf.Max(1,workChooserWidth-60));
            Rect tiles=new Rect(area.x,area.y,area.width,76);
            UpdateGarmentPan(tiles,contentWidth,ref scroll);
            if(contentWidth>area.width)
                scroll.x=GUI.HorizontalScrollbar(new Rect(area.x,tiles.yMax+1,area.width,16),
                    scroll.x,area.width,0,contentWidth);
            GUI.BeginGroup(tiles);
            return tiles;
        }

        internal void ReleaseInactiveGarmentPan(bool canBrowse)
        {
            if(garmentPanControl==0)return;
            if(canBrowse && Input.GetMouseButton(2))return;
            if(GUIUtility.hotControl==garmentPanControl)GUIUtility.hotControl=0;
            garmentPanControl=0;
        }

        private void UpdateGarmentPan(Rect tiles,float contentWidth,ref Vector2 scroll)
        {
            var e=Event.current;
            int control=GUIUtility.GetControlID(0x43464753,FocusType.Passive);
            float limit=Mathf.Max(0,contentWidth-tiles.width);
            if(e.type==EventType.MouseDown && e.button==2 && limit>0 && GUIUtility.hotControl==0 &&
                tiles.Contains(e.mousePosition) && (!haveInspectionScrollBounds ||
                inspectionScrollBounds.Contains(GUIUtility.GUIToScreenPoint(e.mousePosition))))
            {
                garmentPanControl=GUIUtility.hotControl=control;
                garmentPanX=e.mousePosition.x;
                e.Use();
            }
            else if(garmentPanControl==control && GUIUtility.hotControl==control)
            {
                if(e.type==EventType.MouseDrag && e.button==2)
                {
                    scroll.x -= e.mousePosition.x - garmentPanX;
                    garmentPanX = e.mousePosition.x;
                    e.Use();
                }
                else if(e.rawType==EventType.MouseUp && e.button==2)
                {garmentPanControl=GUIUtility.hotControl=0;e.Use();}
            }
            scroll.x=Mathf.Clamp(scroll.x,0,limit);
        }

        private static bool DrawWorkTile(Rect rect,string name,string category,bool selected,string help,UiTheme theme,bool painted=false,int selectedMeshes=0)
        {
            var style=selected?theme.WardrobeTileSelected:theme.WardrobeTile;
            string tip=category+" · "+name+"\n"+help;
            if(painted)tip+="\nThe pink brush means this item contains paint.";
            if(selectedMeshes>0)tip+="\nChecked meshes on this item: "+selectedMeshes+".";
            bool clicked=ScaledWindowControls.Button(rect,new GUIContent(name,tip),style);
            if(Event.current.type==EventType.Repaint)
            {
                GUI.DrawTexture(new Rect(rect.center.x-12,rect.y+5,24,24),theme.WardrobeIcon(category));
                if(painted)DrawWorkPaintBadge(rect);
                if(selectedMeshes>0)ScaledWindowControls.Label(new Rect(rect.x+4,rect.y+4,37,16),"✓ "+selectedMeshes,theme.WorkCountBadge);
            }
            return clicked;
        }

        private void DrawWorkGarment(WorkGarment garment,UiTheme theme)
        {
            GUILayout.BeginHorizontal();
            string title=garment.AccessorySlot>=0?PartLabel(garment):garment.Category==garment.Name?garment.Name:garment.Category+"   ·   "+garment.Name;
            GUILayout.Label(title,theme.ProjectTitle);
            showHiddenWorkMeshes=GUILayout.Toggle(showHiddenWorkMeshes,new GUIContent("Show hidden",
                "Include meshes hidden by the clothing state and browse their edits. Show the mesh on the character to paint it."),GUILayout.ExpandWidth(false));
            GUILayout.EndHorizontal();
            DrawWorkMeshChooser(garment,showHiddenWorkMeshes,theme);
            browsedMaterialEdits.Clear();
            if(WorkChosenSlot<0)return;
            cleanupBrowserSlotVisible=true;
            foreach(var row in garment.Textures)
                if(WorkRowInChosenMaterial(row) && (showHiddenWorkMeshes || RendererVisibleWithoutEditingFocus(row.Renderer)))
                    browsedMaterialEdits.Add(row);
            GUILayout.Label("Texture edits on Slot "+(WorkChosenSlot+1),theme.Heading);
            if(browsedMaterialEdits.Count==0)GUILayout.Label("No texture edits open for this material.",theme.TargetLabel);
            else DrawWorkTextures(browsedMaterialEdits,theme,ref garmentTexturesScroll);
            browsedMaterialEdits.Clear();
        }

        private void BrowseClothingSlot(WorkGarment garment)
        {
            if(browsedClothingSlot==garment.Key)return;
            browsedClothingSlot=garment.Key;
            ResetWorkChooser();
            garmentTexturesScroll=Vector2.zero;
        }

        private void DrawWorkTextures(List<WorkTexture> rows,UiTheme theme,ref Vector2 position)
        {
            bool scroll=rows.Count>3;
            if(scroll)position=GUILayout.BeginScrollView(position,GUILayout.Height(290));
            foreach(var row in rows)DrawWorkTexture(row,theme);
            if(scroll)GUILayout.EndScrollView();
        }

        private static int WorkTextureTint(string property)
        {
            int modeIndex=CleanupTextureMode(property);
            return modeIndex<0?-1:PaintTargetTint(modeIndex);
        }

        private static void DrawWorkTextureLabel(string property,string label,UiTheme theme,bool painted=false)
        {
            int tint=WorkTextureTint(property);
            GUIStyle style=tint<0 ? theme.Heading : theme.JewelButtons[tint];
            GUILayout.Label(label,style,GUILayout.ExpandWidth(false));
            if(painted)
            {
                GUILayout.Label(new GUIContent("","This texture contains paint, including paint on hidden layers."),GUILayout.Width(23),GUILayout.Height(22));
                if(Event.current.type==EventType.Repaint)DrawWorkPaintBadge(GUILayoutUtility.GetLastRect());
            }
        }

        private void DrawWorkTexture(WorkTexture row,UiTheme theme)
        {
            var doc=row.Document;
            GUILayout.BeginVertical(theme.TextureEditCard(WorkTextureTint(row.Property),row.Current));
            GUILayout.BeginHorizontal();
            DrawWorkTextureLabel(row.Property,row.Label,theme,WorkDocumentHasPaint(doc));
            if(ChangedLayers(doc))GUILayout.Label("Unsaved",theme.ProjectAttention,GUILayout.ExpandWidth(false));
            GUILayout.EndHorizontal();
            string details=row.Mesh+"   ·   Slot "+(row.Slot+1)+"   ·   "+row.Material+"   ·   "+
                doc.Layers.Count+(doc.Layers.Count==1?" layer":" layers");
            if(doc.Companion!=null)details+="   ·   overtex1";
            if(row.Shared)details+="   ·   Shared texture";
            bool visible=row.Equipped && WorkMeshVisible(row.Renderer);
            if(!row.Equipped)details+="   ·   Unequipped";
            else if(!visible)details+="   ·   Hidden";
            GUILayout.Label(details,theme.TargetLabel);
            GUILayout.BeginHorizontal();
            bool before=GUI.enabled;
            bool canSwitch=row.Equipped && (!MultiMeshPainting || WorkChecklistChecked(row.Renderer,row.Slot));
            GUI.enabled=before && !row.Current && canSwitch;
            if(row.Current)DrawCurrentTextureBadge(theme);
            else if(GUILayout.Button(new GUIContent(MultiMeshPainting?"View in 2D":"Continue",!row.Equipped?"Equip this item to continue painting it.":
                !canSwitch?"Check this material to view it in 2D.":PaintAcrossCheckedMeshes?"Show this flat texture and its layers. The 3D brush paints all checked targets.":"Edit this mesh and material in the 2D and 3D views.")))
                Attempt(delegate{ViewWorkTexture(row);});
            GUI.enabled=before;
            if(GUILayout.Button(new GUIContent("Save layer file","Save all layers of this texture as a separate file for Add saved layers.")))
                Attempt(delegate{SaveDocumentProject(doc);});
            GUI.enabled=before && !MultiMeshPainting;
            if(GUILayout.Button(new GUIContent("Close texture edits",MultiMeshPainting?"Turn off multi-mesh painting before closing individual texture edits.":row.Shared?"Close these shared layers for all slots using this edit. You will be asked before discarding unsaved changes.":
                "Close the layers for this texture. You will be asked before discarding unsaved changes."),theme.DangerWrappedButton))
                Attempt(delegate{CloseWorkTexture(row);});
            GUI.enabled=before;
            GUILayout.EndHorizontal();GUILayout.EndVertical();
        }
    }
}
