using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class WorkMeshRow
        {
            internal Renderer Renderer;
            internal string Name;
            internal readonly List<WorkGarmentTarget> Materials=new List<WorkGarmentTarget>();
        }

        private WorkGarment chooserGarment;
        private readonly List<WorkMeshRow> chooserMeshes=new List<WorkMeshRow>();
        private readonly List<WorkMeshRow> listedWorkMeshes=new List<WorkMeshRow>();
        private Renderer browsedWorkMesh, lastChooserTarget;
        private int browsedWorkSlot=-1, lastChooserSlot=-1;
        private float workChooserWidth;
        private string workMeshSearch="";
        private Vector2 chooserMeshScroll, chooserMaterialScroll;

        private int WorkChosenSlot { get { return browsedWorkSlot; } }

        private bool WorkRowInChosenMaterial(WorkTexture row)
        {
            return row.Equipped && row.Renderer && row.Renderer==browsedWorkMesh && row.Slot==browsedWorkSlot;
        }

        private void ResetWorkChooser()
        {
            chooserGarment=null;workMeshSearch="";
            chooserMeshes.Clear();
            listedWorkMeshes.Clear();
            browsedWorkMesh=lastChooserTarget=null;
            browsedWorkSlot=lastChooserSlot=-1;
            chooserMeshScroll=chooserMaterialScroll=new Vector2();
        }

        private void GroupWorkMeshes(WorkGarment garment)
        {
            if(chooserGarment==garment)return;
            chooserGarment=garment;
            chooserMeshes.Clear();
            var grouped=new Dictionary<Renderer,WorkMeshRow>();
            foreach(var part in garment.Targets)
            {
                if(!part.Renderer)continue;
                WorkMeshRow mesh;
                if(!grouped.TryGetValue(part.Renderer,out mesh))
                {
                    mesh=new WorkMeshRow{Renderer=part.Renderer,Name=part.Mesh};
                    grouped.Add(part.Renderer,mesh);
                    chooserMeshes.Add(mesh);
                }
                mesh.Materials.Add(part);
            }
        }

        // A changed painting target follows into the browser. Simply browsing
        // another row must survive subsequent repaints without changing the brush.
        private WorkMeshRow ResolveWorkChoice(WorkGarment garment,bool showHidden)
        {
            GroupWorkMeshes(garment);
            listedWorkMeshes.Clear();
            WorkMeshRow browsed=null,active=null;
            foreach(var mesh in chooserMeshes)
            {
                if(!mesh.Renderer || (!showHidden && !RendererVisibleWithoutEditingFocus(mesh.Renderer)))continue;
                listedWorkMeshes.Add(mesh);
                if(mesh.Renderer==browsedWorkMesh)browsed=mesh;
                if(mesh.Renderer==target)active=mesh;
            }
            bool switched=!ReferenceEquals(target,lastChooserTarget) || slot!=lastChooserSlot;
            lastChooserTarget=target;
            lastChooserSlot=slot;
            if(listedWorkMeshes.Count==0)
            {
                browsedWorkMesh=null;
                browsedWorkSlot=-1;
                return null;
            }
            if(!MultiMeshPainting && active!=null && switched)browsed=active;
            if(browsed==null)
            {
                LastWorkView previous;
                if(lastViewedByItem.TryGetValue(garment.Key,out previous) && previous.Renderer)
                    browsed=listedWorkMeshes.Find(row=>ReferenceEquals(row.Renderer,previous.Renderer));
                if(browsed==null)browsed=active??listedWorkMeshes[0];
            }
            int preferred=browsedWorkMesh==browsed.Renderer?browsedWorkSlot:-1;
            if(browsed==active && switched && Empty2DViewMessage==null)preferred=slot;
            BrowseWorkMesh(browsed,preferred);
            return browsed;
        }

        private void ClearBrowsedWorkSlot()
        {
            browsedWorkSlot=-1;
            if(chooserGarment!=null && browsedWorkMesh)
                RememberWorkView(chooserGarment,browsedWorkMesh,-1);
        }

        private void BrowseWorkMesh(WorkMeshRow mesh,int preferred)
        {
            if(browsedWorkMesh!=mesh.Renderer)chooserMaterialScroll=new Vector2();
            browsedWorkMesh=mesh.Renderer;
            browsedWorkSlot=-1;
            foreach(var material in mesh.Materials)
                if(material.Slot==preferred){browsedWorkSlot=preferred;break;}
        }


        private string WorkSlotIssue(WorkGarmentTarget part)
        {
            if(Time.realtimeSinceStartup>=part.NextAvailabilityCheck)
            {
                part.MultiTargetIssue=MultiTargetProblem(part.Renderer,part.Slot);
                part.NextAvailabilityCheck=Time.realtimeSinceStartup+.5f;
            }
            return part.MultiTargetIssue;
        }

        private bool MatchesWorkSearch(WorkMeshRow row)
        {
            if(workMeshSearch.Length==0 || row.Name.IndexOf(workMeshSearch,System.StringComparison.OrdinalIgnoreCase)>=0)return true;
            foreach(var part in row.Materials)
                if(part.Material.IndexOf(workMeshSearch,System.StringComparison.OrdinalIgnoreCase)>=0)return true;
            return false;
        }

        private void ChangeWorkItemTargets(WorkGarment garment,bool add)
        {
            if(!add)
            {
                // Remove the displayed texture last: it can stay in view when the
                // whole group is cleared, or hand off once to a remaining member.
                Renderer shown=target;int shownSlot=slot;bool removeShown=false;
                foreach(var part in garment.Targets)
                {
                    if(!WorkChecklistChecked(part.Renderer,part.Slot))continue;
                    if(part.Renderer==shown && part.Slot==shownSlot)removeShown=true;
                    else SetMultiTarget(part.Renderer,part.Slot,false);
                }
                if(removeShown)SetMultiTarget(shown,shownSlot,false);
                return;
            }
            // By Claude (0.50.276): ask once for the images that are too large. No adds the others.
            if(!largeTextureDeclined)
            {
                var large=new List<Texture>();
                foreach(var part in garment.Targets)
                    if(RendererVisibleWithoutEditingFocus(part.Renderer) && !WorkChecklistChecked(part.Renderer,part.Slot) && MultiTargetProblem(part.Renderer,part.Slot)==null)
                        large.Add(LargeTextureWaiting(part.Renderer,part.Slot,multiMode));
                System.Action again=delegate{ChangeWorkItemTargets(garment,true);};
                if(AskToReduce(large,again,WithoutLargeTextures(again)))return;
            }
            int added=0,skipped=0;
            string firstProblem=null;
            WorkGarmentTarget latest=null;
            foreach(var part in garment.Targets)
            {
                if(!RendererVisibleWithoutEditingFocus(part.Renderer)||WorkChecklistChecked(part.Renderer,part.Slot))continue;
                string issue=MultiTargetProblem(part.Renderer,part.Slot);
                if(issue==null && LargeTextureWaiting(part.Renderer,part.Slot,multiMode))issue=LargeTextureTitle+"."; // By Claude (0.50.276)
                if(issue==null)
                {
                    try { SetTargetMembership(part.Renderer,part.Slot,true);latest=part;added++; }
                    catch(System.InvalidOperationException ex) { issue=ex.Message; }
                }
                if(issue!=null){skipped++;if(firstProblem==null)firstProblem=issue;}
            }
            if(latest!=null)FollowChangedCheck(latest.Renderer,latest.Slot,true);
            if(skipped>0)Message("Added "+added+" material slot(s). Skipped "+skipped+". "+firstProblem);
        }

        private void DrawWorkBulkSelection(WorkGarment garment,UiTheme theme)
        {
            if(!MultiMeshPainting)return;
            GUILayout.BeginHorizontal();
            bool before=GUI.enabled;
            if(GUILayout.Button(new GUIContent("Select all meshes","Include all eligible material slots on this item, including matches outside your search. Other items stay as they are."),theme.WrappedButton))
                Attempt(delegate{ChangeWorkItemTargets(garment,true);});
            GUI.enabled=before && CountWorkGroupMeshes(garment)>0;
            if(GUILayout.Button(new GUIContent("Deselect all meshes","Uncheck every slot belonging to this item, including hidden ones. Other items and your paint are kept."),theme.WrappedButton))
                Attempt(delegate{ChangeWorkItemTargets(garment,false);});
            GUI.enabled=before;
            GUILayout.EndHorizontal();
        }

        private void DrawWorkListBadge(Renderer renderer,int materialSlot)
        {
            if(Event.current.type!=EventType.Repaint)return;
            var rect=GUILayoutUtility.GetLastRect();
            WorkHoverRow(rect,renderer,materialSlot);
            if(materialSlot<0?WorkMeshHasPaint(renderer):WorkSlotHasPaint(renderer,materialSlot))
                DrawWorkPaintBadge(rect);
        }

        private void DrawMeshMembership(WorkMeshRow mesh,UiTheme theme)
        {
            if(!MultiMeshPainting)return;
            int selected=0,eligible=0;
            foreach(var part in mesh.Materials)
            {
                if(WorkChecklistChecked(part.Renderer,part.Slot)){selected++;eligible++;}
                else if(WorkSlotIssue(part)==null)eligible++;
            }
            if(selected==0)return;
            GUILayout.Label(new GUIContent(selected==eligible?"✓":selected+"/"+eligible,
                selected+" of "+eligible+" eligible material slots included in multi-mesh strokes."),theme.WorkCountBadge,GUILayout.Width(42));
        }

        private void DrawSkinIsolationControls(Renderer browsed,UiTheme theme)
        {
            // This scope already hides everything outside the selected or checked meshes.
            hideEverythingDrawnInRow=true;
            bool before=GUI.enabled;
            bool available=RendererVisibleWithoutEditingFocus(browsed);
            if(MultiMeshPainting)
                available=multiTargets.Exists(item=>RendererVisibleWithoutEditingFocus(item.Renderer)) ||
                    EquippedChecklistRows().Exists(row=>row.Checked && RendererVisibleWithoutEditingFocus(row.Renderer));
            GUILayout.BeginHorizontal();
            GUI.enabled=before && !Busy && !gesture && (skinIsolation || available);
            bool next=GUILayout.Toggle(skinIsolation,new GUIContent("Isolate",MultiMeshPainting ?
                "Show only the checked meshes on this character while painting." :
                "Show only the selected body or face mesh on this character while painting."),GUILayout.ExpandWidth(false));
            if(next!=skinIsolation) Attempt(delegate{SetSkinIsolation(next,browsed);});
            GUI.enabled=before && skinIsolation && !Busy && !gesture;
            if(GUILayout.Button(new GUIContent("Restore visibility","End body and face isolation and return to the previous view."),theme.WrappedButton))
                Attempt(delegate{SetSkinIsolation(false,null);});
            GUI.enabled=before;
            GUILayout.EndHorizontal();
        }

        private void DrawWorkMeshChooser(WorkGarment garment,bool showHidden,UiTheme theme)
        {
            var selected=ResolveWorkChoice(garment,showHidden);
            if(character && garment.Slot>=0)DrawGarmentIsolationControls(garment.Slot,selected==null?null:selected.Renderer,theme);
            else if(character && IsSkinBrowserItem(garment))DrawSkinIsolationControls(selected==null?null:selected.Renderer,theme);
            DrawWorkBulkSelection(garment,theme);
            if(selected==null)
            {
                GUILayout.Label(chooserMeshes.Count==0?"No paintable material slots on this item.":
                    "All meshes are hidden. Turn on Show hidden to browse them.",theme.MeshDetail);
                return;
            }
            if(chooserMeshes.Count>5 || workMeshSearch.Length>0)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(new GUIContent("Find mesh","Filter this item's mesh list by mesh or material name."),theme.TargetLabel,GUILayout.Width(73));
                workMeshSearch=GUILayout.TextField(workMeshSearch);
                if(GUILayout.Button(new GUIContent("Clear","Clear your mesh and material search."),GUILayout.Width(55)))workMeshSearch="";
                GUILayout.EndHorizontal();
            }
            bool columns=workChooserWidth>=630f;
            if(columns)GUILayout.BeginHorizontal();
            if(columns)GUILayout.BeginVertical(theme.OptionPanel,GUILayout.Width((workChooserWidth-94f)*.45f));
            else GUILayout.BeginVertical(theme.OptionPanel);
            GUILayout.Label("Mesh",theme.Heading);
            bool scroll=listedWorkMeshes.Count>5;
            if(scroll){WorkHoverBeginList();chooserMeshScroll=GUILayout.BeginScrollView(chooserMeshScroll,GUILayout.Height(155));}
            bool any=false;
            WorkGarmentTarget picked=null;
            bool clearView=false;
            foreach(var mesh in listedWorkMeshes)
            {
                if(!MatchesWorkSearch(mesh))continue;
                any=true;
                GUILayout.BeginHorizontal();
                DrawMeshMembership(mesh,theme);
                string text=mesh.Name+(!WorkMeshVisible(mesh.Renderer)?" [hidden]":"")+"   ·   "+
                    mesh.Materials.Count+(mesh.Materials.Count==1?" material":" materials");
                if(GUILayout.Button(new GUIContent(text,"Hover to highlight this mesh. Click to browse its slots. Returning restores the last material you chose here."),
                    !WorkMeshVisible(mesh.Renderer) ? (mesh==selected?theme.WorkHiddenMeshSelected:theme.WorkHiddenMesh) :
                    mesh==selected?theme.WorkMeshSelected:theme.WorkMeshRowIdle))
                {
                    selected=mesh;
                    BrowseWorkMesh(mesh,RememberedWorkSlot(mesh.Renderer));
                    if(garment.Slot>=0 && !MultiMeshPainting)
                        Attempt(delegate{FollowGarmentVisibilityBrowser(garment.Slot,mesh.Renderer);});
                    else if(skinIsolation && IsSkinBrowserItem(garment) && !MultiMeshPainting)
                        Attempt(delegate{SetSkinIsolation(true,mesh.Renderer);});
                    picked=mesh.Materials.Find(p=>p.Slot==browsedWorkSlot);
                    clearView=picked==null;
                }
                GUILayout.EndHorizontal();
                DrawWorkListBadge(mesh.Renderer,-1);
            }
            if(!any)GUILayout.Label("No matching meshes.",theme.MeshDetail);
            if(scroll){GUILayout.EndScrollView();WorkHoverListClip(GUILayoutUtility.GetLastRect(),true);}
            GUILayout.EndVertical();
            GUILayout.BeginVertical(theme.OptionPanel);
            GUILayout.Label("Material on "+selected.Name,theme.Heading);
            bool materialScroll=selected.Materials.Count>5;
            if(materialScroll){WorkHoverBeginList();chooserMaterialScroll=GUILayout.BeginScrollView(chooserMaterialScroll,GUILayout.Height(155));}
            WorkGarmentTarget toggled=null;bool check=false;
            bool anyOverlay=false;
            foreach(var material in selected.Materials)
            {
                bool isSelected=material.Slot==browsedWorkSlot;
                GUILayout.BeginHorizontal();
                if(MultiMeshPainting)
                {
                    bool member=WorkChecklistChecked(material.Renderer,material.Slot);
                    string issue=member?null:WorkSlotIssue(material);
                    bool before=GUI.enabled;GUI.enabled=before && issue==null;
                    string help=issue??(member?"Uncheck this slot to remove it from the painting group. Its layers are kept.":
                        "Check this material slot to include it in strokes.");
                    bool value=GUILayout.Toggle(member,new GUIContent("",help),theme.MultiMeshToggle,GUILayout.Width(23));
                    GUI.enabled=before;
                    if(value!=member){toggled=material;check=value;}
                    if(issue!=null && issue.IndexOf("overtex1",System.StringComparison.OrdinalIgnoreCase)>=0)anyOverlay=true;
                }
                string text="Slot "+(material.Slot+1)+"   ·   "+material.Material;
                if(GUILayout.Button(new GUIContent(text,"Click to paint this material. Click again to leave the 2D view empty. In multi-mesh mode, the checkbox controls which slots receive 3D strokes."),
                    isSelected?theme.WorkMaterialSelected:theme.WorkMaterialRowIdle))
                    {
                        browsedWorkSlot=isSelected?-1:material.Slot;
                        picked=isSelected?null:material;
                        clearView=isSelected;
                    }
                GUILayout.EndHorizontal();
                DrawWorkListBadge(material.Renderer,material.Slot);
            }
            if(materialScroll){GUILayout.EndScrollView();WorkHoverListClip(GUILayoutUtility.GetLastRect(),false);}
            if(anyOverlay && GUILayout.Button(new GUIContent("Use Main texture only","Turn off linked overtex1 painting so this slot can join the group. Existing layers are kept."),theme.WrappedButton))
                {paintOvertex1=false;foreach(var part in selected.Materials)part.NextAvailabilityCheck=0;}
            GUILayout.EndVertical();
            if(columns)GUILayout.EndHorizontal();
            if(toggled!=null)Attempt(delegate{SetMultiTarget(toggled.Renderer,toggled.Slot,check);});
            else if(picked!=null)
            {
                RememberWorkView(garment,picked.Renderer,picked.Slot);
                Attempt(delegate{StartWorkGarmentTexture(picked);});
            }
            else if(clearView)
            {
                RememberWorkView(garment,browsedWorkMesh,-1);
                Attempt(ClearViewedMaterial);
            }
        }

    }
}
