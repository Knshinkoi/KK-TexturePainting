using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private bool workTab;
        private string proposedName = "", browserNote = "";
        private List<TextureProject> savedProjects;
        private TextureProject inspected;
        private readonly Dictionary<string,List<Renderer>> inspectedMatches = new Dictionary<string,List<Renderer>>();
        private readonly Dictionary<string,string> inspectedStatus = new Dictionary<string,string>();
        private readonly Dictionary<string,Renderer> chosenMatches = new Dictionary<string,Renderer>();
        private readonly Dictionary<Renderer,string> candidateLabels = new Dictionary<Renderer,string>();
        internal Renderer HoveredProjectAccessory { get; private set; }
        private readonly HashSet<string> foldedGarments = new HashSet<string>();
        private bool projectHighlightUnavailable;
        private readonly List<List<TextureProjectEntry>> garmentGroups = new List<List<TextureProjectEntry>>();
        private string projectPromptTitle, projectPromptBody, projectPromptAccept, projectPromptOther;
        private Action projectPromptAction, projectPromptAlternative;
        private bool projectPromptDestructive;
        private bool projectPromptAlternativeEnabled=true;
        private int projectPromptChoice;
        private Vector2 projectPromptScroll;
        private sealed class LinkedDeletePrompt
        {
            internal bool DontShowAgain;
        }
        private LinkedDeletePrompt linkedDeletePrompt;
        internal bool InProjectWork { get { return workTab && ProjectOpen; } }

        private void ResetProjectBrowserContext()
        {
            workTab = false;
            ResetLibraryMenus(); selectedLibraryFolders.Clear();
            selectedProjectFolders.Clear(); renameProject = null;
            HoveredProjectAccessory=null; projectHighlightUnavailable=false; candidateLabels.Clear();
            proposedName = browserNote = "";
            savedProjects = null;
            inspected = null;
            inventoryRemoval.Clear();
            inspectedMatches.Clear(); inspectedStatus.Clear(); chosenMatches.Clear(); foldedGarments.Clear(); garmentGroups.Clear();
            excludedGarments.Clear(); pendingGarmentToggle=null; pendingInspectSet=false; pendingInspect=null; ReleaseProjectPreviews(); // By Claude (0.50.45)
            DismissProjectPrompt();
        }

        internal bool DrawProjectNavigation(UiTheme theme)
        {
            bool before = GUI.enabled;
            GUI.enabled = before && !Busy && !gesture && !HasPendingConfirmation;
            GUILayout.BeginHorizontal();
            bool browse = GUILayout.Button(new GUIContent("Projects","Browse named projects and inspect their last saved contents."), !InProjectWork ? theme.SubTabSelected : theme.SubTab, GUILayout.MinHeight(28));
            GUI.enabled = GUI.enabled && ProjectOpen;
            bool work = GUILayout.Button(new GUIContent("Work", ProjectOpen ? "Return to the open project and its painting tools." : "Create or open a project first."), InProjectWork ? theme.SubTabSelected : theme.SubTab, GUILayout.MinHeight(28));
            GUILayout.EndHorizontal();
            GUI.enabled = before;
            if (browse && InProjectWork) { ResetLibraryMenus(); RestoreEditingVisibility(); StopEditing(); workTab=false; savedProjects=null; return true; }
            if (work && !InProjectWork && ProjectOpen) { workTab=true; return true; }
            return false;
        }

        private void RunProjectCommand(Action command)
        {
            try { browserNote = ""; command(); }
            catch (Exception ex) { browserNote = ex.Message; Message("Projects: " + ex.Message); }
        }

        private void RefreshProjectList()
        {
            ReloadLibrary();
            savedProjects = new List<TextureProject>();
            var files = TextureProjectStore.List(OutputFolder,delegate(string reason){browserNote="Couldn't read a project inventory. "+reason;});
            savedProjects.AddRange(files);
            selectedProjectFolders.RemoveWhere(folder => !savedProjects.Exists(item => String.Equals(item.Folder, folder, StringComparison.OrdinalIgnoreCase)));
            SummarizeProjects(); // By Claude (0.50.45): newest first, readiness badges
            ReleaseProjectPreviews();
            TextureProject selected = null;
            if (inspected != null)
                foreach (var item in savedProjects)
                    if (SameProject(item, inspected)) { selected=item; break; }
            InspectProject(selected);
        }

        private static bool SameProject(TextureProject a, TextureProject b)
        {
            return a != null && b != null && string.Equals(a.Folder,b.Folder,StringComparison.OrdinalIgnoreCase);
        }

        private void InspectProject(TextureProject selected)
        {
            InspectProjectTargets(selected,ReadProjectUvLayouts(selected));
        }

        private void InspectProjectTargets(TextureProject selected,ProjectUvLayouts layouts)
        {
            // By Claude (0.50.45): unticked garments are kept while the same project is rechecked (Refresh, Open).
            if(!SameProject(selected,inspected)){excludedGarments.Clear();ReleaseProjectPreviews();}
            inspected=selected;
            InspectProjectUv(layouts);
            inventoryRemoval.Clear();
            candidateLabels.Clear(); HoveredProjectAccessory=null;
            foldedGarments.Clear();
            garmentGroups.Clear();
            inspectedMatches.Clear(); inspectedStatus.Clear(); chosenMatches.Clear();
            inspectedOrigins.Clear(); inspectedVersions.Clear();
            if (selected == null) return;
            // By Claude (0.43.34): who/when for each saved texture, and how many
            // saved versions share one mesh and texture type.
            var versionCounts=new Dictionary<string,int>(StringComparer.Ordinal);var slotKeys=new Dictionary<string,string>(StringComparer.Ordinal);
            foreach (var entry in selected.Entries)
            {
                string slotKey=ProjectSlotKey(entry);slotKeys[entry.Key]=slotKey;
                int seen;versionCounts.TryGetValue(slotKey,out seen);versionCounts[slotKey]=seen+1;
                inspectedOrigins[entry.Key]=ProjectEntryOrigin(selected,entry);
            }
            foreach (var pair in slotKeys)inspectedVersions[pair.Key]=versionCounts[pair.Value];
            if(PaintRoot)RefreshTargets();
            var groups=new Dictionary<string,List<TextureProjectEntry>>();
            var occupied=new Dictionary<string,TextureProjectEntry>();
            foreach (var entry in selected.Entries)
            {
                string key=entry.ItemKey+"|"+entry.ItemSlot+"|"+entry.Garment;
                List<TextureProjectEntry> group;
                if(!groups.TryGetValue(key,out group)) {group=new List<TextureProjectEntry>();groups.Add(key,group);garmentGroups.Add(group);}
                group.Add(entry);
                string state = "Missing";
                var matches = PaintRoot ? FindProjectTargetsOnLayout(entry, out state, layouts) : new List<Renderer>();
                inspectedMatches[entry.Key]=matches;
                inspectedStatus[entry.Key]=state;
                if(state=="Choose accessory" || state=="Confirm character")
                    foreach(var piece in matches)
                        if(!candidateLabels.ContainsKey(piece))candidateLabels.Add(piece,ProjectCandidateLabel(piece));
                if (state=="Equipped" && matches.Count==1) chosenMatches[entry.Key]=matches[0];
                bool competingCharacterTexture = IsFaceOrBodyTexture(entry) && state=="Equipped";
                if((entry.IsAccessory || competingCharacterTexture) && matches.Count==1)
                {
                    var piece=matches[0];
                    string runtimeKey=InspectedTextureSlot(entry,piece);
                    TextureProjectEntry previous;
                    if(occupied.TryGetValue(runtimeKey,out previous))
                    {
                        inspectedStatus[previous.Key]=inspectedStatus[entry.Key]=competingCharacterTexture?"Choose texture":"Choose accessory";
                        chosenMatches.Remove(previous.Key);chosenMatches.Remove(entry.Key);
                        candidateLabels[piece]=ProjectCandidateLabel(piece);
                    }
                    else occupied.Add(runtimeKey,entry);
                }
            }
        }

        private static string InspectedTextureSlot(TextureProjectEntry entry, Renderer piece)
        {
            return piece.GetInstanceID()+"|"+entry.Slot+"|"+entry.Property;
        }

        private void ChooseInspectedMatch(TextureProjectEntry entry, Renderer piece)
        {
            if (IsFaceOrBodyTexture(entry))
            {
                // A legacy entry and a newer one can describe the same texture on the model.
                foreach (var other in inspected.Entries)
                {
                    Renderer chosen;
                    if (other.Key != entry.Key && IsFaceOrBodyTexture(other) && other.Slot == entry.Slot &&
                        other.Property == entry.Property && chosenMatches.TryGetValue(other.Key, out chosen) && chosen == piece)
                        chosenMatches.Remove(other.Key);
                }
            }
            chosenMatches[entry.Key] = piece;
        }

        private void SaveCurrentProject()
        {
            SaveNamedProject();
            lastProjectSaveTime=Time.realtimeSinceStartup; // By Claude (0.44.0): "saved ... ago"
            savedProjects=null;
            browserNote="Project saved.";
            Message(browserNote);
        }

        private void RequestProjectClose() { AskAboutOpenOverlays(RequestProjectCloseAfterOverlays); }

        private bool CanReloadProject
        {
            get { return ProjectOpen && activeProject.IsSaved && !ChangingCheckedTargetsBlocked && !BakeDecisionPending && !characterReloadPending; }
        }

        private void RequestProjectReload()
        {
            if(!CanReloadProject) return;
            var current=activeProject;
            Action reload=delegate
            {
                if(current!=activeProject || !CanReloadProject) return;
                var saved=TextureProjectStore.ReadIndex(current.Folder);
                var layouts=ReadProjectUvLayouts(saved);
                layouts.Reloading=true;
                if(layouts.Error!=null) throw new System.IO.IOException("Could not reload the saved UV edits. "+layouts.Error);
                InspectProjectTargets(saved,layouts);
                // Keep previously resolved accessory and character matches when
                // the same saved slot still fits the equipped renderer.
                foreach(var entry in saved.Entries)
                {
                    NamedTexture working;
                    if(namedTextures.TryGetValue(entry.Key,out working) && working.Edit.Renderer &&
                        inspectedMatches[entry.Key].Contains(working.Edit.Renderer))
                        ChooseInspectedMatch(entry,working.Edit.Renderer);
                }
                OpenProjectFromDisk(saved,new Dictionary<string,Renderer>(chosenMatches),null,layouts);
                EnterProjectWork(message);
            };
            if(ProjectDirty || OpenOverlayDocuments().Count!=0)
                AskProject("Reload "+current.Name+"?", "Reload the last saved project and discard changes made since that save?",
                    "Discard changes and reload",reload,null,null,true);
            else reload();
        }
        private void RequestProjectCloseAfterOverlays()
        {
            Action close=delegate {CloseNamedProject();ResetProjectBrowserContext();};
            if(!ProjectDirty) {close();return;}
            AskProject("Close "+ActiveProjectName+"?", "This project has unsaved changes.", "Save and close",
                delegate {SaveCurrentProject();close();}, "Discard changes and close", close);
        }

        private void SwitchAfterSaveChoice(Action switchProject)
        {
            if (ProjectOpen && OpenOverlayDocuments().Count != 0) { AskAboutOpenOverlays(delegate { SwitchAfterSaveChoice(switchProject); }); return; }
            if (!ProjectOpen || !ProjectDirty) { switchProject(); return; }
            AskProject("Save changes to " + ActiveProjectName + "?", "Save your current layers before leaving this project.",
                "Save and switch", delegate { SaveCurrentProject(); switchProject(); },
                "Discard changes and switch", switchProject);
        }

        private void EnterProjectWork(string note = "")
        {
            workTab=true; proposedName=""; savedProjects=null; browserNote=note;
            renameProject = null;
            GUI.FocusControl(null);
        }

        private void BeginOpeningInspected()
        {
            var opening=inspected;
            // Recheck again on Open. A character can change clothes while the inspector is visible.
            var choices=new Dictionary<string,Renderer>(chosenMatches);
            InspectProject(opening);
            foreach (var entry in opening.Entries)
            {
                Renderer pick;
                if (choices.TryGetValue(entry.Key,out pick) && pick && inspectedMatches[entry.Key].Contains(pick))
                    ChooseInspectedMatch(entry,pick);
            }
            var matches=new Dictionary<string,Renderer>(chosenMatches);
            // By Claude (0.50.45): garments the user unticked stay closed, like garments that aren't worn.
            int left=0;
            var leftOutItems=new HashSet<string>(StringComparer.Ordinal); // By Claude (0.50.49, audit #7): also kept out of the restored checklist
            foreach (var entries in garmentGroups)
                if (excludedGarments.Contains(GarmentGroupId(entries)))
                    foreach (var entry in entries) { if (matches.Remove(entry.Key)) left++; leftOutItems.Add(ProjectItemIdentity(entry)); }
            if (opening.Checklist==null && opening.Entries.Count>0 && matches.Count==0)
            { browserNote=left>0?"Tick at least one garment that can open.":"No matching textures are ready. Equip a matching garment or choose an available target.";return; }
            Action open=delegate { SwitchAfterSaveChoice(delegate { OpenNamedProject(opening,matches,leftOutItems); EnterProjectWork(message); }); };
            // The cards already show which textures open. Ask only about UV and normal edits made for a different mesh.
            if (inspectedUvOther > 0)
            {
                string body = matches.Count + " of " + opening.Entries.Count + " saved textures will open.";
                if (inspectedUvOther > 0)
                    body += " " + inspectedUvOther + (inspectedUvOther == 1 ? " saved UV or normal edit was" : " saved UV or normal edits were") +
                        " made for a different mesh (for example another uncensor) and will not be loaded.";
                AskProject("Open part of this project?", body + " Other edits stay in the saved project.", "Open matching edits", open, null, null);
            }
            else open();
        }

        private TextureProject autosaveIntervalMenu;
        private bool showAutosaveInterval, showAutosaveChoices;
        private static readonly int[] AutosaveIntervals = { 2, 5, 10 };

        private void DrawProjectWorkBar(UiTheme theme, bool allowed, float width)
        {
            theme.PrepareProjectStyles();
            TextureProject project = ActiveProject;
            if (Event.current.type == EventType.Layout)
            {
                if (autosaveIntervalMenu != project || !project.AutosaveEnabled) autosaveIntervalMenu = null;
                showAutosaveInterval = project.AutosaveEnabled;
                showAutosaveChoices = autosaveIntervalMenu != null;
            }
            bool narrow = width < 610f;
            GUILayout.BeginVertical(theme.ProjectCard);
            GUILayout.BeginHorizontal();
            GUILayout.BeginVertical();
            GUILayout.Label(ActiveProjectName,theme.ProjectTitle);
            DrawSavedState(theme, true);
            GUILayout.EndVertical();
            if (narrow)
            {
                GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal();
            }
            else GUILayout.FlexibleSpace();
            bool before=GUI.enabled;
            GUI.enabled=before && allowed && !Busy && !gesture && !HasPendingConfirmation;
            bool enabled = GUILayout.Toggle(project.AutosaveEnabled, new GUIContent("Autosave",
                "Save changed project files at the chosen interval, after the current edit finishes. Autosave only writes to this project."), GUILayout.ExpandWidth(false));
            if (enabled != project.AutosaveEnabled)
                RunProjectCommand(delegate { SetProjectAutosave(enabled, project.AutosaveMinutes); });
            if (showAutosaveInterval && GUILayout.Button(new GUIContent("Every " + project.AutosaveMinutes + " min  ▼",
                "Choose how often to autosave this project."), GUILayout.ExpandWidth(false)))
                autosaveIntervalMenu = autosaveIntervalMenu == project ? null : project;
            if (narrow) GUILayout.FlexibleSpace();
            bool actionsEnabled=GUI.enabled;
            GUI.enabled=actionsEnabled && !BakeDecisionPending;
            if (GUILayout.Button(new GUIContent("Save project",BakeDecisionPending ? FinishBakeFirst : "Save every edited texture and its layers. Save before changing Uniform Type."),theme.ProjectAction,GUILayout.ExpandWidth(false)))
                RunProjectCommand(SaveFromButton); // By Claude (0.44.0): can also send changed textures
            GUI.enabled=actionsEnabled && CanReloadProject;
            if (GUILayout.Button(new GUIContent("Reload",project.IsSaved ? "Reopen the last saved version of this project." : "Save this project once to enable Reload."),theme.WrappedButton,GUILayout.ExpandWidth(false)))
                RunProjectCommand(RequestProjectReload);
            GUI.enabled=actionsEnabled;
            if (GUILayout.Button(new GUIContent("Close project","Close Work and free the loaded textures. You can save any pending changes first."),theme.WrappedButton,GUILayout.ExpandWidth(false)))
                RunProjectCommand(RequestProjectClose);
            GUILayout.EndHorizontal();
            if (showAutosaveChoices)
            {
                GUILayout.BeginHorizontal();
                GUILayout.FlexibleSpace();
                foreach (int minutes in AutosaveIntervals)
                {
                    if (GUILayout.Button(minutes + " min", minutes == project.AutosaveMinutes ? theme.SubTabSelected : theme.SubTab, GUILayout.ExpandWidth(false)))
                    {
                        int chosen = minutes;
                        RunProjectCommand(delegate { SetProjectAutosave(true, chosen); });
                        autosaveIntervalMenu = null;
                    }
                }
                GUILayout.EndHorizontal();
            }
            GUILayout.EndVertical(); GUI.enabled=before;
            if (!string.IsNullOrEmpty(browserNote)) GUILayout.Label(browserNote,theme.MeshDetail);
        }

        private void DrawSavedState(UiTheme theme, bool showAutosave = false)
        {
            bool dirty = ProjectDirty;
            bool saved = ActiveProject.IsSaved;
            string status = "";
            if (dirty) status = "Unsaved changes";
            else if (!saved) status = "Not saved yet";
            else if (showAutosave && !string.IsNullOrEmpty(ProjectAutosaveStatus)) status = ProjectAutosaveStatus;
            else if (lastProjectSaveTime >= 0f && Time.realtimeSinceStartup - lastProjectSaveTime < 5f) status = "Saved";
            else if (showAutosave) status = "All changes saved";
            // Keep the layout entry across IMGUI events while the text expires.
            GUILayout.Label(status, dirty || !saved ? theme.ProjectAttention : theme.ProjectEquipped, GUILayout.ExpandWidth(false));
        }

        private void DrawProjectBrowser(UiTheme theme,bool allowed,float width)
        {
            theme.PrepareProjectStyles();
            if (savedProjects==null) RunProjectCommand(RefreshProjectList);
            ApplyLibraryNavigation();
            ApplyPendingProjectChanges(); // By Claude (0.50.45)
            bool before=GUI.enabled;
            GUI.enabled=before && allowed && !Busy && !gesture && !HasPendingConfirmation;
            GUILayout.BeginHorizontal(theme.ProjectCard);
            GUILayout.Label(ProjectOpen ? "Currently open   ·   "+ActiveProjectName : "No project open",theme.ProjectTitle);
            if(ProjectOpen){GUILayout.FlexibleSpace();DrawSavedState(theme);}
            GUILayout.EndHorizontal();
            DrawStudioPinBar(theme); // By Claude (0.50.226): projects here open on the open project's character
            DrawProjectFolders(theme);
            bool wide=width>=820;
            if(Event.current.type==EventType.Repaint)HoveredProjectAccessory=null;
            // By Claude (0.50.45): cards layout (TexturePaintProjectsCards.cs).
            float listWidth=Mathf.Clamp(width*.32f,235,360);
            if(wide) GUILayout.BeginHorizontal();
            if(wide) GUILayout.BeginVertical(theme.ProjectCard,GUILayout.Width(listWidth));
            else GUILayout.BeginVertical(theme.ProjectCard);
            DrawProjectList(theme);
            GUILayout.EndVertical();
            GUILayout.BeginVertical(theme.ProjectCard);
            DrawInventoryCards(theme,wide?width-listWidth-40:width-30);
            GUILayout.EndVertical();
            if(wide) GUILayout.EndHorizontal();
            if(!string.IsNullOrEmpty(browserNote)) GUILayout.Label(browserNote,theme.ProjectAttention);
            GUI.enabled=before;
        }

        internal void StopProjectHighlight()
        {
            projectHighlightUnavailable=true;
            HoveredProjectAccessory=null;
        }

        private static void DrawProjectRowIcon(Texture2D icon)
        {
            if(Event.current.type!=EventType.Repaint)return;
            var row=GUILayoutUtility.GetLastRect();
            GUI.DrawTexture(new Rect(row.x+9,row.center.y-9,18,18),icon);
        }

        // By Claude (0.50.49, audit #1): Uniform Type changed while a project is open. Maker has already
        // swapped the outfit, so the old meshes are gone; the layers are still in memory. Unsaved work is
        // held (no painting, no wardrobe tracking) until the user saves or discards it. Keeping the project
        // open on another outfit isn't offered: its meshes no longer exist.
        private bool uniformHeld;
        private static readonly string[] UniformNames = { "School uniform", "Going home", "Gym clothes", "Swimsuit", "Club", "Casual", "Sleep" };
        private static string UniformName(int type) { return type >= 0 && type < UniformNames.Length ? UniformNames[type] : "outfit " + (type + 1); }

        private void HoldProjectForUniformChange()
        {
            if (!ProjectOpen) { uniformHeld = false; return; }
            if (!uniformHeld)
            {
                uniformHeld = true; browserNote = "";
                ClearConfirmation(); DisposeEyedropper(); StopEditing(); CancelJobs();
                if (!ProjectDirty)
                {
                    CloseAfterUniformChange("Uniform Type changed, so " + ActiveProjectName + " was closed. It had no unsaved changes; open it again from Projects.");
                    return;
                }
                Message("Uniform Type changed while " + ActiveProjectName + " has unsaved changes. Choose Save or Discard.");
            }
            if (projectPromptAction != null) return; // already asking
            if (bakePreview != null)
            {
                AskProject("Finish bake preview", "Uniform Type changed. Choose what to do with the " + bakePreview.Name + " preview before saving or closing this project.",
                    "Keep as layer", KeepBakePreview, "Discard preview", DiscardBakePreview);
                projectPromptRequired = true;
                return;
            }
            string name = ActiveProjectName, was = UniformName(projectUniform), now = UniformName(character.fileStatus.coordinateType);
            string failed = browserNote;
            AskProject("Uniform Type changed",
                "The character now wears " + now + ". “" + name + "” has unsaved changes made on " + was + ".\n\n" +
                "Save keeps them in the project; open it again from Projects (on " + was + ") to continue. Discard throws away everything since the last save." +
                (String.IsNullOrEmpty(failed) ? "" : "\n\nThe last try didn't work: " + failed),
                "Save and close", delegate { SaveCurrentProject(); CloseAfterUniformChange("Saved and closed " + name + " because Uniform Type changed."); },
                "Discard changes and close", delegate { CloseAfterUniformChange("Closed " + name + " without saving because Uniform Type changed."); });
            projectPromptRequired = true;
        }

        private void CloseAfterUniformChange(string note)
        {
            uniformHeld = false;
            // The normal project close (UV, normals and card cleanup included), then forget the old outfit's meshes.
            ClearProjectWork(); ResetProjectBrowserContext();
            ResetPaintSourceWatch(); targets.Clear(); target = null; previewEnabled = true;
            if (PaintRoot) RefreshTargets();
            browserNote = note; Message(note);
        }

        // By Claude (0.50.276): the last button's text (No for a Yes/No question) and what it does besides closing.
        private string projectPromptCancel = "Cancel";
        private Action projectPromptDeclined;
        private bool projectPromptRequired; // By Claude (0.50.49): no Cancel; one of the two choices must be made

        private void AskProject(string title,string body,string accept,Action proceed,string other,Action alternative,bool destructive=false)
        {
            projectPromptTitle=title; projectPromptBody=body; projectPromptAccept=accept; projectPromptAction=proceed;
            projectPromptOther=other; projectPromptAlternative=alternative; projectPromptChoice=0; projectPromptScroll=Vector2.zero;
            projectPromptDestructive=destructive; projectPromptRequired=false; projectPromptAlternativeEnabled=true;
            projectPromptCancel="Cancel"; projectPromptDeclined=null;
            linkedDeletePrompt = null;
            TakeVisiblePromptInput();
        }
        private void AskLinkedDeleteConfirmation(string title, string body, Action<bool> confirm)
        {
            var prompt = new LinkedDeletePrompt();
            AskProject(title, body, "Delete", delegate { confirm(prompt.DontShowAgain); }, null, null, true);
            linkedDeletePrompt = prompt;
        }
        private void DismissProjectPrompt()
        {
            if(projectPromptAction!=null)CameraInputGuard.Release(this);
            projectPromptAction=projectPromptAlternative=projectPromptDeclined=null; projectPromptChoice=0;
            linkedDeletePrompt = null;
        }
        private void DrawProjectPrompt(UiTheme theme)
        {
            const int id=0x4346503;
            bool enabledBefore=GUI.enabled;int depth=GUI.depth;
            try
            {
                GUI.enabled=true;GUI.depth=depth-1;
                GUI.ModalWindow(id,new Rect(0,0,Screen.width,Screen.height),delegate(int windowId)
                {
                    var tint=GUI.color;GUI.color=new Color(0,0,0,.55f);
                    GUI.DrawTexture(new Rect(0,0,Screen.width,Screen.height),Texture2D.whiteTexture);GUI.color=tint;
                    float width=Mathf.Min(520,Screen.width-24);
                    const float checkboxHeight = 22;
                    float checkboxSpace = linkedDeletePrompt == null ? 0 : checkboxHeight + 6;
                    float height=theme.Skin.label.CalcHeight(new GUIContent(projectPromptBody),width-32)+
                        (projectPromptAlternative==null?145:185)-(projectPromptRequired?40:0)+checkboxSpace;
                    height=Mathf.Min(height,Screen.height-16);
                    Rect card=new Rect((Screen.width-width)/2,(Screen.height-height)/2,width,height);
                    GUI.Box(card,GUIContent.none,theme.ProjectCard);
                    var title=new Rect(card.x+14,card.y+10,width-28,30);
                    GUI.Label(title,projectPromptTitle,theme.ProjectTitle);
                    int buttons=(projectPromptAlternative==null?2:3)-(projectPromptRequired?1:0);
                    float bodyHeight = height - 45 - 40 * buttons;
                    if (linkedDeletePrompt != null) bodyHeight -= checkboxSpace + 6;
                    var body=new Rect(title.x,title.yMax+3,title.width,Mathf.Max(0,bodyHeight));
                    float contentHeight=theme.Skin.label.CalcHeight(new GUIContent(projectPromptBody),body.width);
                    if (contentHeight<=body.height) GUI.Label(body,projectPromptBody,theme.Skin.label);
                    else
                    {
                        float w=body.width-22;
                        var content=new Rect(0,0,w,theme.Skin.label.CalcHeight(new GUIContent(projectPromptBody),w));
                        projectPromptScroll=GUI.BeginScrollView(body,projectPromptScroll,content);
                        GUI.Label(content,projectPromptBody,theme.Skin.label);
                        GUI.EndScrollView();
                    }
                    var row=new Rect(title.x,card.yMax-4-40*buttons,title.width,34);
                    if (linkedDeletePrompt != null)
                    {
                        var checkbox = new Rect(row.x, row.y - checkboxSpace, row.width, checkboxHeight);
                        linkedDeletePrompt.DontShowAgain = GUI.Toggle(checkbox, linkedDeletePrompt.DontShowAgain, "Don't show again", theme.Skin.toggle);
                    }
                    if(GUI.Button(row,projectPromptAccept,projectPromptDestructive?theme.DangerWrappedButton:theme.ProjectAction))projectPromptChoice=1;
                    row.y+=40;
                    if(projectPromptAlternative!=null)
                    {
                        GUI.enabled=projectPromptAlternativeEnabled;
                        if(GUI.Button(row,projectPromptOther,theme.DangerWrappedButton))projectPromptChoice=2;
                        GUI.enabled=true; row.y+=40;
                    }
                    if(!projectPromptRequired && GUI.Button(row,projectPromptCancel,theme.WrappedButton))projectPromptChoice=3;
                    var e=Event.current;
                    if(!projectPromptRequired && CancelKey.Pressed(e))projectPromptChoice=3; // By Claude (0.43.68): Backspace, not Escape
                    if(e.isMouse || e.isKey || e.type==EventType.ScrollWheel)e.Use();
                },"",GUIStyle.none);
                GUI.BringWindowToFront(id);
            }
            finally {GUI.enabled=enabledBefore;GUI.depth=depth;}
            if(projectPromptChoice==0)return;
            Action action=projectPromptChoice==1?projectPromptAction:projectPromptChoice==2?projectPromptAlternative:projectPromptDeclined;
            DismissProjectPrompt();
            if(action!=null)RunProjectCommand(action);
        }
    }
}
