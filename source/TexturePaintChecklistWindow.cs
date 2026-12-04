using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        internal bool WantsChecklist { get { return InProjectWork && MultiMeshPainting && PaintRoot; } }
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
            const float minimumWidth = 240f + ChecklistHandleWidth; // By Claude (0.50.118): narrower list
            float right = Mathf.Max(0,screenWidth - Mathf.Max(0,main.xMax) - 4);
            float left = Mathf.Max(0,Mathf.Min(screenWidth,main.xMin) - 4);
            useRight = right >= minimumWidth || right >= left;
            float width = Mathf.Min(300f + ChecklistHandleWidth,useRight ? right : left);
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
                    GUI.Box(list,new GUIContent("Painting targets (Click to view)","Click a checked material's name to show it in the 2D view. The green 2D badge marks the one shown now."),theme.SolidWindow); // By Claude (0.50.118)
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

        // By Claude (0.50.118): narrower Painting targets. Garments and meshes get a three-state box
        // (all / some / none checked). A checked material's name shows it in 2D when clicked; the one
        // shown has a green 2D badge. Unchecked, hidden or unusable slots' names can't be clicked.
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
            List<ChecklistRow> bulk=null;
            bool add=false;
            Renderer previousMesh=null;
            TextureProjectEntry previous=null;
            string toggleGroup=null;
            bool folded=false;
            float nameRoom=ChecklistNameRoom(inline);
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
                    var garment=ChecklistRunRows(rows,i,false);
                    GUILayout.BeginHorizontal();
                    if(ChecklistTriState(garment,editable,before,theme,"garment"))bulk=garment;
                    if(DrawChecklistHeading(rows,i,folded,theme))toggleGroup=key;
                    GUILayout.EndHorizontal();
                    previousMesh=null;
                }
                previous=info;
                if(folded)continue;
                expandedRows++;
                if(row.Renderer!=previousMesh)
                {
                    headings++;
                    var mesh=ChecklistRunRows(rows,i,true);
                    int meshOn=0;foreach(var r in mesh)if(r.Checked)meshOn++;
                    bool meshVisible=WorkMeshVisible(row.Renderer);
                    GUILayout.BeginHorizontal();
                    if(ChecklistTriState(mesh,editable,before,theme,"mesh"))bulk=mesh;
                    GUILayout.Label(new GUIContent(info.Mesh+"   "+meshOn+"/"+mesh.Count+(meshVisible?"":"  · Hidden"),
                        "Hover to locate the whole mesh on the character."+(meshVisible?"":" This mesh is hidden now; show it to view its slots in 2D. Its checkmarks are kept.")),theme.ChecklistMesh); // By Claude (0.50.150): blue
                    GUILayout.EndHorizontal();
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
                GUI.enabled=before;
                GUILayout.Label(new GUIContent((info.Slot+1).ToString(),"Material slot "+(info.Slot+1)+" of this mesh."),theme.ChecklistSlotChip,GUILayout.ExpandWidth(false));
                bool shown=row.Checked && IsViewedIn2D(row.Renderer,info.Slot);
                bool canView=editable && row.Checked && row.Problem==null && visible && !shown;
                string nameTip=shown ? "Shown in the 2D view now." : !row.Checked ? "Check this material first to view it in 2D." :
                    !visible ? "This mesh is hidden. Show it to view this slot in 2D." : row.Problem ?? "Click to show this slot's " + Modes[MultiMeshPainting ? multiMode : 0] + " in the 2D view.";
                var nameContent=new GUIContent(info.Material,nameTip);
                GUIStyle nameStyle=shown?theme.ChecklistNameShown:theme.ChecklistName;
                float nameWidth=Mathf.Min(nameStyle.CalcSize(nameContent).x,Mathf.Max(40f,nameRoom-(shown?30f:0f)));
                GUI.enabled=before && (canView || shown);
                if(GUILayout.Button(nameContent,nameStyle,GUILayout.Width(nameWidth)) && canView)view=row;
                GUI.enabled=before;
                if(shown)GUILayout.Label(new GUIContent("2D","Shown in the 2D view now."),theme.ChecklistBadge2D,GUILayout.ExpandWidth(false));
                GUILayout.FlexibleSpace();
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
            else if(bulk!=null)Attempt(delegate{SetChecklistRows(bulk);});
            else if(view!=null)Attempt(delegate{ViewChecklistMain(view.Renderer,view.Info.Slot);});
            else if(all)Attempt(SelectAllChecklistRows);
            else if(clear)Attempt(ClearUncheckedChecklistRows);
        }

        // By Claude (0.50.118): how wide a material name may be before it is cut short.
        private float ChecklistNameRoom(bool inline)
        {
            float width=inline ? workChooserWidth-60f : checklistBounds.width-ChecklistHandleWidth-16f;
            return Mathf.Max(60f,width-23f-30f-28f);
        }

        // By Claude (0.50.118): the rows of one garment (meshOnly false) or one mesh, starting at first.
        private static List<ChecklistRow> ChecklistRunRows(List<ChecklistRow> rows,int first,bool meshOnly)
        {
            var run=new List<ChecklistRow>();
            var info=rows[first].Info;
            for(int i=first;i<rows.Count && SameChecklistGroup(info,rows[i].Info);i++)
            {
                if(!rows[i].Renderer)continue;
                if(meshOnly && rows[i].Renderer!=rows[first].Renderer)break;
                run.Add(rows[i]);
            }
            return run;
        }

        // By Claude (0.50.118): ✓ when all slots are checked, – when some are, empty when none.
        private bool ChecklistTriState(List<ChecklistRow> run,bool editable,bool before,UiTheme theme,string what)
        {
            int on=0,checkable=0;
            foreach(var r in run)
            {
                if(r.Checked)on++;
                else if(r.Problem==null && RendererVisibleWithoutEditingFocus(r.Renderer))checkable++;
            }
            bool all=run.Count>0 && on==run.Count, mixed=on>0 && !all;
            GUI.enabled=editable && (on>0 || checkable>0);
            string tip=checkable>0
                ? "Check every material slot in this "+what+" that can be painted"+(on>0?" ("+on+" of "+run.Count+" are checked now)":"")+". Hidden slots and slots with a problem are left as they are."
                : "Uncheck every material slot in this "+what+". They stay in the list, keep their paint, and can be checked again.";
            bool value=GUILayout.Toggle(all,new GUIContent("",tip),mixed?theme.MultiMeshToggleMixed:theme.MultiMeshToggle,GUILayout.Width(23));
            GUI.enabled=before;
            return value!=all;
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
            string label=(folded?"▶  ":"▼  ")+name+"   "+included+"/"+total; // By Claude (0.50.118): shorter
            return GUILayout.Button(new GUIContent(label,theme.WardrobeIcon(OtherWorkCategory(info)),
                name+": "+included+" of "+total+" material slots checked. Click to show or hide this item’s material slots. Checked slots still receive paint when folded."),theme.SectionHeader);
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
                OwnsPaintTransform(r.transform);
            if(hit)materialSlot=checklistHoverSlot;
            return hit;
        }
    }
}
