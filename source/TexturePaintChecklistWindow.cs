using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        internal bool WantsChecklist { get { return InProjectWork && MultiMeshPainting && character; } }
        internal Rect checklistBounds;
        private const float ChecklistHandleWidth = 22f, ChecklistHandleHeight = 116f;
        private const int ChecklistWindowId = 0x4346504, ChecklistTipWindowId = 0x434650B;
        private float checklistHeight = 250f;
        private bool checklistOpen = true, checklistDockRight, checklistToggleRequested;
        private Vector2 checklistScroll;
        private string checklistTip, checklistPendingTip;
        private Vector2 checklistTipPoint, checklistPendingTipPoint;
        private int checklistTipFrame = -1;
        private Renderer checklistHoverRenderer;
        private Rect checklistHoverRect;
        private int checklistHoverSlot, checklistHoverFrame=-10;

        internal Rect ChecklistDockBounds(Rect main,int screenWidth,int screenHeight)
        {
            // Keep the layout and input bounds in sync across a click and its repaint.
            if (checklistToggleRequested && Event.current != null && Event.current.type == EventType.Layout)
            {
                checklistToggleRequested = false;
                checklistOpen = !checklistOpen;
                checklistHoverRenderer = null;
                checklistTip = checklistPendingTip = null;
            }
            return DockChecklist(main, screenWidth, screenHeight, checklistHeight, checklistOpen, out checklistDockRight);
        }

        // The handle stays at the Work edge as the list unfolds on either side.
        // With no room for the list, Work draws its own handle in the scroll view.
        internal static Rect DockChecklist(Rect main,int screenWidth,int screenHeight,float desiredHeight,bool open,out bool useRight)
        {
            const float minimumWidth = 280f + ChecklistHandleWidth;
            float right = Mathf.Max(0,screenWidth - Mathf.Max(0,main.xMax) - 4);
            float left = Mathf.Max(0,Mathf.Min(screenWidth,main.xMin) - 4);
            useRight = right >= minimumWidth || right >= left;
            float width = Mathf.Min(410f + ChecklistHandleWidth,useRight ? right : left);
            if (width < minimumWidth || screenHeight < 170) return new Rect();
            float height = Mathf.Min(Mathf.Clamp(desiredHeight,160,390),screenHeight - 8);
            float x = Mathf.Clamp(useRight ? main.xMax + 3 : main.xMin - 3 - width,0,screenWidth - width);
            float y = Mathf.Clamp(main.y + 76,4,screenHeight - height - 4);
            if (open) return new Rect(x,y,width,height);
            return new Rect(useRight ? x : x + width - ChecklistHandleWidth,y,ChecklistHandleWidth,ChecklistHandleHeight);
        }

        private GUIContent ChecklistToggleContent(bool opensRight)
        {
            return new GUIContent(opensRight != checklistOpen ? "▶" : "◀", checklistOpen ?
                "Hide Painting targets. Checked meshes still receive paint. Click the arrow again to reopen the list." :
                "Show Painting targets to review which material slots receive paint or choose one to view in 2D.");
        }

        internal void DrawChecklistWindow(UiTheme theme,bool interactionAllowed)
        {
            if (!WantsChecklist || checklistBounds.width <= 0) return;
            if (checklistTipFrame != Time.frameCount)
            {
                checklistTipFrame = Time.frameCount;
                checklistTip = checklistPendingTip;
                checklistTipPoint = checklistPendingTipPoint;
                checklistPendingTip = null;
            }
            GUI.Window(ChecklistWindowId,checklistBounds,delegate(int id)
            {
                Rect window = new Rect(0,0,checklistBounds.width,checklistBounds.height);
                Rect handle = new Rect(checklistDockRight ? 0 : window.width - ChecklistHandleWidth,
                    0,ChecklistHandleWidth,ChecklistHandleHeight);
                bool before = GUI.enabled;
                GUI.enabled = before && interactionAllowed;
                if (GUI.Button(handle,UiExplanations.Content(ChecklistToggleContent(checklistDockRight)),theme.WrappedButton))
                    checklistToggleRequested = true;
                if (checklistOpen)
                {
                    Rect list = new Rect(checklistDockRight ? ChecklistHandleWidth : 0,0,
                        window.width - ChecklistHandleWidth,window.height);
                    GUI.Box(list,"Painting targets",theme.SolidWindow);
                    GUILayout.BeginArea(new Rect(list.x + 8,23,list.width - 16,list.height - 31));
                    DrawChecklist(theme,false);
                    GUILayout.EndArea();
                }
                GUI.enabled = before;
                if (checklistOpen && window.Contains(Event.current.mousePosition))
                    UiExplanations.DrawPopup(window,theme);
                else if (!checklistOpen)
                {
                    string tip = UiExplanations.ReadyToolbarTip(handle);
                    if (tip != null)
                    {
                        checklistPendingTip = tip;
                        checklistPendingTipPoint = GUIUtility.GUIToScreenPoint(Event.current.mousePosition);
                    }
                }
            },GUIContent.none,GUIStyle.none);
            if (!checklistOpen && UiExplanations.Enabled)
                UiExplanations.DrawFloatingTip(ChecklistTipWindowId,theme,checklistTip,checklistTipPoint);
        }

        private void DrawChecklist(UiTheme theme,bool inline)
        {
            theme.PrepareWardrobeStyles();
            var rows=EquippedChecklistRows();
            bool before=GUI.enabled;
            bool editable=before && !Busy && !gesture && !HasPendingConfirmation;
            int listed=0,included=0,unavailable=0;
            int headings=0,expandedRows=0;
            bool canSelect=false;
            foreach(var row in rows)
            {
                if(!row.Renderer)continue;
                listed++;
                if(row.Checked){included++;if(row.Problem!=null || !WorkMeshVisible(row.Renderer))unavailable++;}
                else if(row.Problem==null && RendererVisibleWithoutEditingFocus(row.Renderer))canSelect=true;
            }
            GUILayout.Label(included+" of "+listed+" checked"+(unavailable>0?" · "+unavailable+" unavailable":""),theme.Heading);
            if(Event.current.type==EventType.Repaint){checklistHoverRenderer=null; checklistHoverFrame=Time.frameCount;}
            ChecklistRow changed=null,view=null;
            bool add=false;
            Renderer previousMesh=null;
            TextureProjectEntry previous=null;
            string toggleGroup=null;
            bool folded=false;
            checklistScroll=inline?GUILayout.BeginScrollView(checklistScroll,GUILayout.Height(200)):
                GUILayout.BeginScrollView(checklistScroll,GUILayout.ExpandHeight(true));
            if(listed==0)
                GUILayout.Label("Check a material slot in Work to add it here. Only equipped items appear in this list.",theme.MeshDetail);
            for(int i=0;i<rows.Count;i++)
            {
                var row=rows[i];
                if(!row.Renderer)continue;
                var info=row.Info;
                if(!SameChecklistGroup(info,previous))
                {
                    headings++;
                    string key=info.GarmentGroupKey;
                    folded=foldedChecklistGroups.Contains(key);
                    if(DrawChecklistHeading(rows,i,folded,theme))toggleGroup=key;
                    previousMesh=null;
                }
                previous=info;
                if(folded)continue;
                expandedRows++;
                if(row.Renderer!=previousMesh)
                {
                    headings++;
                    GUILayout.Label(new GUIContent(info.Mesh,"Hover to locate the whole mesh on the character."),theme.TargetLabel);
                    RecordChecklistHover(GUILayoutUtility.GetLastRect(),row.Renderer,-1);
                    previousMesh=row.Renderer;
                }
                GUILayout.BeginHorizontal();
                bool visible=WorkMeshVisible(row.Renderer);
                bool available=RendererVisibleWithoutEditingFocus(row.Renderer);
                GUI.enabled=editable && (row.Checked || (available && row.Problem==null));
                string help=!available ? "This mesh is hidden by the character or scene. Its checkmark is remembered." :
                    row.Problem ?? (!visible ? "This mesh is temporarily hidden. Its checkmark is kept, and it can receive paint when shown." :
                    "Check to include this slot in painting. Uncheck to pause it and keep it in the checklist.");
                bool check=GUILayout.Toggle(row.Checked,new GUIContent("",help),theme.MultiMeshToggle,GUILayout.Width(23));
                if(check!=row.Checked){changed=row;add=check;}
                GUI.enabled=before && visible;
                GUILayout.Label(new GUIContent("Slot "+(info.Slot+1)+" · "+info.Material,help),theme.TargetLabel);
                GUI.enabled=editable && row.Checked && row.Problem==null;
                if(!visible)GUILayout.Label("Hidden",theme.TargetLabel,GUILayout.ExpandWidth(false));
                else if(row.Checked && IsViewedMain(row.Renderer,info.Slot))
                    GUILayout.Label("Shown in 2D",theme.ProjectEquipped,GUILayout.Width(85));
                else if(GUILayout.Button(new GUIContent("View in 2D",row.Checked?"Show this checked slot’s Main texture in the 2D view.":"Check this material first to view its texture in 2D."),GUILayout.Width(81)))view=row;
                GUI.enabled=before;
                GUILayout.EndHorizontal();
                RecordChecklistHover(GUILayoutUtility.GetLastRect(),row.Renderer,info.Slot);
            }
            GUILayout.EndScrollView();
            if(Event.current.type==EventType.Repaint)checklistHeight=107+expandedRows*32+headings*32;
            if(Event.current.type==EventType.Repaint && checklistHoverRenderer)
            {
                var clip=InspectionScreenRect(GUILayoutUtility.GetLastRect());
                checklistHoverRect=Rect.MinMaxRect(Mathf.Max(clip.xMin,checklistHoverRect.xMin),Mathf.Max(clip.yMin,checklistHoverRect.yMin),
                    Mathf.Min(clip.xMax,checklistHoverRect.xMax),Mathf.Min(clip.yMax,checklistHoverRect.yMax));
            }
            GUILayout.BeginHorizontal();
            GUI.enabled=editable && canSelect;
            bool all=GUILayout.Button(new GUIContent("Select all","Recheck available entries in all groups, including folded groups."),theme.WrappedButton);
            GUI.enabled=editable && included<listed;
            bool clear=GUILayout.Button(new GUIContent("Clear unselected","Remove unchecked entries for equipped items, including those in folded groups. Their paint and any unequipped items are kept."),theme.WrappedButton);
            GUI.enabled=before;
            GUILayout.EndHorizontal();
            if(toggleGroup!=null && !foldedChecklistGroups.Remove(toggleGroup))foldedChecklistGroups.Add(toggleGroup);
            if(changed!=null)Attempt(delegate{SetChecklistRow(changed,add);});
            else if(view!=null)Attempt(delegate{ViewChecklistMain(view.Renderer,view.Info.Slot);});
            else if(all)Attempt(SelectAllChecklistRows);
            else if(clear)Attempt(ClearUncheckedChecklistRows);
        }

        private static bool SameChecklistGroup(TextureProjectEntry a,TextureProjectEntry b)
        {
            return b!=null && a.ItemKey==b.ItemKey && a.ItemSlot==b.ItemSlot && a.CharacterKey==b.CharacterKey;
        }

        private static bool DrawChecklistHeading(List<ChecklistRow> rows,int first,bool folded,UiTheme theme)
        {
            var info=rows[first].Info;
            int total=0,included=0;
            for(int i=first;i<rows.Count && SameChecklistGroup(info,rows[i].Info);i++)
            {
                if(!rows[i].Renderer)continue;
                total++;
                if(rows[i].Checked)included++;
            }
            string name=(info.IsAccessory?(info.ItemSlot+1)+" · ":"")+info.Garment;
            string label=(folded?"▶  ":"▼  ")+name+"  ·  "+included+" of "+total+" checked";
            return GUILayout.Button(new GUIContent(label,theme.WardrobeIcon(OtherWorkCategory(info)),
                "Click to show or hide this item’s material slots. Checked slots still receive paint when folded."),theme.SectionHeader);
        }

        private void RecordChecklistHover(Rect rect,Renderer r,int materialSlot)
        {
            if(Event.current.type!=EventType.Repaint || !WorkMeshVisible(r) || !rect.Contains(Event.current.mousePosition))return;
            checklistHoverRenderer=r;checklistHoverSlot=materialSlot;checklistHoverRect=InspectionScreenRect(rect);
        }

        internal bool TryGetChecklistHover(Vector2 pointer,out Renderer r,out int materialSlot)
        {
            r=checklistHoverRenderer;materialSlot=-1;
            bool inside=checklistBounds.width>0?checklistBounds.Contains(pointer):
                haveInspectionScrollBounds && inspectionScrollBounds.Contains(pointer);
            bool hit=inside && checklistOpen && WantsChecklist && !projectHighlightUnavailable && !HasPendingConfirmation &&
                Time.frameCount-checklistHoverFrame<=1 && WorkMeshVisible(r) && checklistHoverRect.Contains(pointer) &&
                r.transform.IsChildOf(character.transform);
            if(hit)materialSlot=checklistHoverSlot;
            return hit;
        }
    }
}
