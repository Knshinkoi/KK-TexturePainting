using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private enum BrowserCategory { Clothing, Body, Hair, Accessories }
        private sealed class PartPicker
        {
            internal bool Open;
            internal string Selection, Search="";
            internal Vector2 Scroll;
        }

        private BrowserCategory browserCategory;
        private readonly PartPicker[] categoryPickers={new PartPicker(),new PartPicker(),new PartPicker()};
        private readonly List<WorkGarment> partMatches=new List<WorkGarment>();
        private static BrowserCategory CategoryFor(WorkGarment item)
        {
            if(item.AccessorySlot>=0)return BrowserCategory.Accessories;
            if(item.Category=="Hair")return BrowserCategory.Hair;
            return BrowserCategory.Body;
        }
        private static string PartLabel(WorkGarment item)
        {
            if(item.AccessorySlot>=0)return "Slot "+(item.AccessorySlot+1)+" · "+item.Name;
            return item.Category==item.Name?item.Name:item.Category+" · "+item.Name;
        }
        private long captionRevision=-1;
        private Renderer captionTarget;
        private int captionSlot=-1;
        private string captionAddress, captionOwner, captionCategory;

        private void ResetCharacterPartBrowser()
        {
            browserCategory=BrowserCategory.Clothing;
            emptyViewReason=null;lastViewedByItem.Clear();lastSlotByMesh.Clear();
            editingWanted=true;resumeVisibleTarget=false;
            for(int i=0;i<categoryPickers.Length;i++)categoryPickers[i]=new PartPicker();
            partMatches.Clear();characterPartItems.Clear();
            characterPartRevision=captionRevision=-1;
            captionTarget=null;captionAddress=null;
        }

        private void RefreshWorkMeshes()
        {
            RefreshTargets();
            ClearPaintCutouts();
            textureGeometryReady=false;
        }

        private string WorkPaintingCaption()
        {
            if(!target)return "Choose a mesh to paint on";
            RefreshViewedOwner();
            return (PaintAcrossCheckedMeshes?"Shown in 2D · ":"Painting on · ")+captionAddress+"  →  "+Modes[mode];
        }

        private void RefreshViewedOwner()
        {
            if(captionRevision!=workGarmentRevision || captionTarget!=target || captionSlot!=slot)
            {
                var item=WorkItemFor(target);
                if(item!=null)
                {
                    captionCategory=item.Category;
                    captionOwner=item.AccessorySlot>=0?PartLabel(item):item.Name;
                }
                else
                {
                    var owner=ProjectOwner(target);
                    captionOwner=owner==null?target.name:ProjectLabels.Display(owner.Name);
                    captionCategory="Other";
                }
                captionAddress=captionOwner+"  →  "+target.name+"  →  Slot "+(slot+1)+" · "+CleanMultiMaterialName(PaintingMaterialName());
                captionTarget=target;captionSlot=slot;captionRevision=workGarmentRevision;
            }
        }

        private void SyncWorkBrowserTo2D(Renderer piece,int selectedSlot)
        {
            if(!piece)return;
            foreach(var garment in WorkGarments())if(WorkGarmentContains(garment,piece))
            {
                browserCategory=BrowserCategory.Clothing;browsedClothingSlot=garment.Key;
                RememberWorkView(garment,piece,selectedSlot);
                SyncWorkMeshChoice(piece,selectedSlot);
                return;
            }
            RefreshCharacterPartItems();
            foreach(var item in characterPartItems)if(item.Targets.Exists(part=>part.Renderer==piece))
            {
                browserCategory=CategoryFor(item);
                var picker=categoryPickers[(int)browserCategory-1];
                picker.Selection=item.Key;picker.Open=false;
                RememberWorkView(item,piece,selectedSlot);
                SyncWorkMeshChoice(piece,selectedSlot);
                return;
            }
        }

        private void SyncWorkMeshChoice(Renderer piece,int selectedSlot)
        {
            wardrobeExpanded=true;
            if(!ReferenceEquals(browsedWorkMesh,piece))chooserMaterialScroll=Vector2.zero;
            if(chooserGarment==null || !chooserGarment.Targets.Exists(t=>t.Renderer==piece)){workMeshSearch="";chooserMeshScroll=Vector2.zero;}
            browsedWorkMesh=lastChooserTarget=piece;
            browsedWorkSlot=lastChooserSlot=selectedSlot;
            lastWorkPaintTarget=piece;
            if(!RendererVisibleWithoutEditingFocus(piece))showHiddenWorkMeshes=true;
            garmentTexturesScroll=Vector2.zero;
        }

        private void CategoryTile(BrowserCategory category,string icon,Rect rect,UiTheme theme)
        {
            bool painted=false;
            int included=0;
            foreach(var item in characterPartItems)
            {
                if(CategoryFor(item)!=category)continue;
                if(!painted && WorkGarmentHasPaint(item))painted=true;
                if(MultiMeshPainting)included+=CountWorkGroupMeshes(item);
            }
            bool clicked=DrawWorkTile(rect,category.ToString(),icon,browserCategory==category,
                "Browse "+category.ToString().ToLowerInvariant()+" on this character. The 2D view follows your choice. Middle-drag along the row to browse. Browsing keeps existing checkmarks.",theme,painted,included);
            if(category==BrowserCategory.Body && Event.current.type==EventType.Repaint)
            {
                if(rect.Contains(Event.current.mousePosition))
                    foreach(var item in characterPartItems)if(item.Category=="Body"){WorkHoverItem(rect,item);break;}
            }
            if(!clicked)return;
            if(browserCategory!=category)ResetWorkChooser();
            browserCategory=category;
            var picker=categoryPickers[(int)browserCategory-1];
            var selected=characterPartItems.Find(item=>item.Key==picker.Selection && CategoryFor(item)==category);
            Attempt(delegate{FollowWorkGarment(selected);});
        }

        private void DrawCharacterPartBrowser(UiTheme theme)
        {
            var picker=categoryPickers[(int)browserCategory-1];
            bool accessories=browserCategory==BrowserCategory.Accessories;
            string kind=accessories?"accessory":browserCategory==BrowserCategory.Hair?"hairstyle part":"body part";
            WorkGarment selected=null;
            int count=0;
            partMatches.Clear();
            foreach(var item in characterPartItems)
            {
                if(CategoryFor(item)!=browserCategory)continue;
                count++;
                if(item.Key==picker.Selection)selected=item;
                if(PartMatchesSearch(PartLabel(item),item,picker.Search))partMatches.Add(item);
            }
            if(count==0)
            {
                GUILayout.Label("No "+kind+" with a paintable material is equipped.",theme.TargetLabel);
                if(accessories && HasAccessoryVisibilityOverrides)DrawRestoreAccessoryVisibility(theme);
                return;
            }
            if(selected==null)picker.Open=true;
            if(accessories)theme.PrepareLayerStyles();
            string value=selected==null?"Choose "+(accessories?"an ":"a ")+kind:PartLabel(selected);
            GUILayout.BeginHorizontal();
            if(GUILayout.Button(new GUIContent(value+(picker.Open?"   ▲":"   ▼"),
                "Choose a "+kind+". Hover a row to highlight its visible surfaces. Choosing a row closes this list and shows its meshes."),theme.TargetSelector))
                picker.Open=!picker.Open;
            if(Event.current.type==EventType.Repaint && selected!=null)WorkHoverItem(GUILayoutUtility.GetLastRect(),selected);
            if(accessories && selected!=null)DrawAccessoryEye(selected,theme);
            GUILayout.EndHorizontal();
            if(accessories)DrawAccessoryVisibilityActions(selected,theme);
            if(picker.Open)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(browserCategory==BrowserCategory.Accessories?"Find accessory":"Search",theme.TargetLabel,GUILayout.ExpandWidth(false));
                string search=GUILayout.TextField(picker.Search);
                if(GUILayout.Button(new GUIContent("Clear","Clear the slot, item, mesh or material name search."),GUILayout.Width(60)))search="";
                GUILayout.EndHorizontal();
                if(search!=picker.Search){picker.Search=search;picker.Scroll=Vector2.zero;}
                const int visibleRows=6;
                const int rowHeight=28;
                bool scroll=partMatches.Count>visibleRows;
                int start=0,end=partMatches.Count;
                if(scroll)
                {
                    WorkHoverBeginList();
                    picker.Scroll=GUILayout.BeginScrollView(picker.Scroll,GUILayout.Height(visibleRows*rowHeight+4));
                    int drawn=Math.Min(visibleRows+3,partMatches.Count);
                    start=Mathf.Clamp((int)(picker.Scroll.y/rowHeight)-1,0,partMatches.Count-drawn);
                    end=start+drawn;
                    GUILayout.Space(rowHeight*start);
                }
                for(int i=start;i<end;i++)
                {
                    var item=partMatches[i];
                    GUILayout.BeginHorizontal();
                    bool pressed=GUILayout.Button(new GUIContent(PartLabel(item),
                        "Hover to highlight this "+kind+" on the character. Click to browse its meshes and material slots."),(item==selected?theme.WorkPartSelectedRows:theme.WorkPartRows)[(int)browserCategory-1],GUILayout.Height(rowHeight));
                    if(Event.current.type==EventType.Repaint)
                    {
                        var rect=GUILayoutUtility.GetLastRect();WorkHoverItem(rect,item);
                        if(WorkGarmentHasPaint(item))DrawWorkPaintBadge(rect);
                        int n=MultiMeshPainting?CountWorkGroupMeshes(item):0;
                        if(n>0)ScaledWindowControls.Label(new Rect(rect.xMax-66,rect.y+4,36,17),"✓ "+n,theme.WorkCountBadge);
                    }
                    if(accessories)DrawAccessoryEye(item,theme);
                    GUILayout.EndHorizontal();
                    if(pressed)
                    {
                        selected=item;picker.Selection=item.Key;picker.Open=false;
                        ResetWorkChooser();
                        Attempt(delegate{FollowWorkGarment(item);});
                    }
                }
                if(scroll)
                {
                    GUILayout.Space(rowHeight*(partMatches.Count-end));
                    GUILayout.EndScrollView();WorkHoverListClip(GUILayoutUtility.GetLastRect(),true);
                }
                if(partMatches.Count==0)GUILayout.Label("No matches.",theme.TargetLabel);
            }
            if(selected!=null)DrawWorkGarment(selected,theme);
        }
    }
}
