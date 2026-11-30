using System;
using System.Collections.Generic;
using System.IO;
using BepInEx.Configuration;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal static class ProjectBrowserOrder
    {
        private static ConfigEntry<int> entry;
        internal static void Initialize(ConfigFile config)
        {
            entry=config.Bind("Project browser","Sort order",0,"0/1: newest/oldest save; 2/3: project name ascending/descending; 4/5: character name ascending/descending.");
        }
        internal static int Value
        {
            get { return entry==null || entry.Value<0 || entry.Value>5 ? 0 : entry.Value; }
            set { if (entry!=null) entry.Value=value; }
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private enum LibraryMenu { Closed, Create, Sort }
        private static readonly string[] LibrarySortNames={"Last saved","Project name","Character name"};
        private TextureProjectLibrary library;
        private Guid libraryFolder, appliedLibraryFolder;
        private int appliedLibraryOrder;
        private LibraryMenu libraryMenu, requestedLibraryMenu;
        private Action pendingLibraryAction;
        private string newLibraryFolderName="";
        private List<TextureProjectLibrary.Folder> libraryChildren;

        private void ReloadLibrary()
        {
            try
            {
                library=TextureProjectLibrary.Load(OutputFolder);
                if (!library.Contains(libraryFolder)) libraryFolder=Guid.Empty;
                libraryChildren=library.Children(libraryFolder);
                selectedLibraryFolders.RemoveWhere(id=>!libraryChildren.Exists(f=>f.Id==id));
            }
            catch (Exception ex)
            {
                library=null; libraryFolder=Guid.Empty;
                ResetLibraryMenus();
                browserNote="Couldn't read the project folders. Showing all projects. "+ex.Message;
            }
        }

        private Guid LibraryPlacement(TextureProject p)
        {
            if (library==null) return Guid.Empty;
            try { return library.FolderOf(p); }
            catch (Exception ex) { browserNote="Couldn't read the folder assignment for "+p.Name+". "+ex.Message; return Guid.Empty; }
        }

        private void SetSummaryFolder(TextureProject project,ProjectSummary summary)
        {
            summary.Folder=LibraryPlacement(project);
            summary.LibraryPath=library==null ? "" : library.FolderPath(summary.Folder);
        }

        private static string LibraryCharacter(TextureProject p)
        {
            if (!String.IsNullOrEmpty(p.CreatedFor)) return p.CreatedFor;
            // Older formats record a character on each edited texture. Choose the most frequent,
            // with a deterministic tie-break for projects saved on multiple characters.
            var counts=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
            string best=""; int highest=0;
            foreach (var e in p.Entries)
            {
                if (EntryKind(e)!=ProjectKind.Character || String.IsNullOrEmpty(e.CharacterName)) continue;
                int count; counts.TryGetValue(e.CharacterName,out count); counts[e.CharacterName]=++count;
                if (count>highest || (count==highest && TextureProjectLibrary.NaturalCompare(e.CharacterName,best)<0))
                { best=e.CharacterName; highest=count; }
            }
            return best;
        }

        private static int LibraryCharacterGroup(ProjectSummary s)
        {
            if (s.Kind==ProjectKind.Item) return 2;
            return String.IsNullOrEmpty(s.Character)?1:0;
        }

        private static string LibraryCharacterLabel(ProjectSummary s)
        {
            if (s.Kind==ProjectKind.Item) return "Studio items";
            return !String.IsNullOrEmpty(s.Character)?s.Character:"Unknown character";
        }

        private int CompareLibraryProjects(TextureProject a, TextureProject b)
        {
            ProjectSummary sa=projectSummaries[a.Folder], sb=projectSummaries[b.Folder];
            int field=appliedLibraryOrder/2, cmp;
            if (field==2)
            {
                int group=LibraryCharacterGroup(sa).CompareTo(LibraryCharacterGroup(sb));
                if (group!=0) return group;
                cmp=TextureProjectLibrary.NaturalCompare(sa.Character,sb.Character);
            }
            else if (field==0) cmp=sb.Saved.CompareTo(sa.Saved);
            else cmp=TextureProjectLibrary.NaturalCompare(a.Name,b.Name);
            if (cmp!=0) return (appliedLibraryOrder&1)==0?cmp:-cmp;
            cmp=TextureProjectLibrary.NaturalCompare(a.Name,b.Name);
            return cmp!=0?cmp:StringComparer.OrdinalIgnoreCase.Compare(a.Folder,b.Folder);
        }

        private void ResetLibraryMenus()
        {
            CancelProjectDrag();
            libraryMenu=requestedLibraryMenu=LibraryMenu.Closed;
            pendingLibraryAction=null;
            newLibraryFolderName="";
        }

        private void ToggleLibraryMenu(LibraryMenu menu)
        {
            requestedLibraryMenu=libraryMenu==menu?LibraryMenu.Closed:menu;
        }

        private void ApplyLibraryNavigation()
        {
            if (Event.current.type!=EventType.Layout) return;
            libraryMenu=requestedLibraryMenu;
            if (pendingLibraryAction!=null)
            {
                Action next=pendingLibraryAction;
                pendingLibraryAction=null;
                RunProjectCommand(next);
            }
        }

        private void GoToLibraryFolder(Guid id)
        {
            libraryFolder=id;
            libraryChildren=library.Children(id);
            projectSearch="";
            selectedLibraryFolders.Clear();
            selectedProjectFolders.Clear();
            pendingInspectSet=false; pendingInspect=null;
            renameProject=null;
            InspectProject(null);
            ResetLibraryMenus();
            GUI.FocusControl(null);
        }

        private void UseLibraryChange(TextureProjectLibrary changed)
        {
            library=changed;
            if (!library.Contains(libraryFolder)) GoToLibraryFolder(Guid.Empty);
            libraryChildren=library.Children(libraryFolder);
            if(savedProjects!=null)
                foreach (var p in savedProjects)
                {
                    ProjectSummary summary;
                    if (projectSummaries.TryGetValue(p.Folder,out summary)) SetSummaryFolder(p,summary);
                }
            filteredProjectList=null;
            ResetLibraryMenus();
            GUI.FocusControl(null);
        }

        // By Claude (0.50.151): double-click a folder to open it (same time limit as Windows' default).
        internal const float LibraryDoubleClickTime=.5f;
        private Guid lastFolderClick;
        private float lastFolderClickTime=-10f;

        internal static bool IsLibraryDoubleClick(Guid lastFolder,float lastTime,Guid folder,float now)
        {
            return folder!=Guid.Empty && folder==lastFolder && now>=lastTime && now-lastTime<=LibraryDoubleClickTime;
        }

        internal static string LibraryHint(bool insideFolder)
        {
            return "Drag projects onto a folder to move them into it. Double-click a folder to open it."+
                (insideFolder?" Drag projects onto Up to move them out.":"");
        }

        private void DrawLibraryControls(UiTheme theme)
        {
            int order=appliedLibraryOrder;
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent("Sort by: "+LibrarySortNames[order/2]+"  ▼","Choose how to sort the visible projects."))) ToggleLibraryMenu(LibraryMenu.Sort);
            string direction=order==0?"Newest first":order==1?"Oldest first":(order&1)==0?"A–Z":"Z–A";
            if (GUILayout.Button(new GUIContent(direction,"Reverse the sort order."),GUILayout.ExpandWidth(false)))
                ProjectBrowserOrder.Value=order^1;
            GUILayout.EndHorizontal();
            if (libraryMenu==LibraryMenu.Sort)
                for(int i=0;i<LibrarySortNames.Length;i++)
                    if(GUILayout.Button(LibrarySortNames[i],i==order/2?theme.SubTabSelected:theme.SubTab))
                    {
                        ProjectBrowserOrder.Value=i==order/2?order:i*2;
                        requestedLibraryMenu=LibraryMenu.Closed;
                    }

            if (library==null) return;
            GUILayout.Label(new GUIContent(library.FolderPath(libraryFolder),"Projects you create here appear in this library folder."),theme.MeshDetail);
            // By Claude (0.50.151): always shown, so it is clear how to sort projects into folders.
            GUILayout.Label(new GUIContent(LibraryHint(libraryFolder!=Guid.Empty),
                "Projects can be moved between folders at any time. Moving a project does not change its files."),theme.ProjectLibraryHint);
            GUILayout.BeginHorizontal();
            if (libraryFolder!=Guid.Empty)
            {
                Guid parent=library.Parent(libraryFolder);
                if (GUILayout.Button(new GUIContent("Up","Open the parent folder, or drop projects here to move them up."),GUILayout.ExpandWidth(false)))
                    pendingLibraryAction=delegate {GoToLibraryFolder(parent);};
                RegisterLibraryDrop(parent);
            }
            if (GUILayout.Button(new GUIContent("New folder…","Create a folder in this project list."))) ToggleLibraryMenu(LibraryMenu.Create);
            GUILayout.EndHorizontal();
            if (libraryMenu==LibraryMenu.Create)
            {
                GUILayout.Label("Folder name",theme.ProjectSmall);
                newLibraryFolderName=GUILayout.TextField(newLibraryFolderName,70);
                GUILayout.BeginHorizontal();
                bool before=GUI.enabled;
                GUI.enabled=before && newLibraryFolderName.Trim().Length>0;
                if (GUILayout.Button("Create folder",theme.ProjectCreate))
                    pendingLibraryAction=delegate {
                        Guid id=Guid.NewGuid();
                        string created=newLibraryFolderName.Trim();
                        UseLibraryChange(library.Create(libraryFolder,newLibraryFolderName,id));
                        // By Claude (0.50.97): stay in the current list. The new folder flashes so you can see where it went.
                        NoteDropFlash(id);
                        browserNote="Created folder "+created+".";
                    };
                GUI.enabled=before;
                if (GUILayout.Button("Cancel")) requestedLibraryMenu=LibraryMenu.Closed;
                GUILayout.EndHorizontal();
            }
            // Name searches filter project rows. Keep child folders available as drop destinations.
            if (libraryChildren==null) return;
            foreach (var child in libraryChildren)
            {
                Guid id=child.Id;
                bool marked=selectedLibraryFolders.Contains(id);
                GUILayout.BeginHorizontal();
                if (GUILayout.Toggle(marked,new GUIContent("","Select "+child.Name),GUILayout.Width(22))!=marked)
                    SelectLibraryFolder(id,true);
                if (GUILayout.Button(new GUIContent(child.Name,theme.ProjectFolderIcon,"Select this folder. Ctrl-click to add or remove it. Double-click to open it."),marked?theme.SubTabSelected:theme.WrappedButton))
                {
                    // By Claude (0.50.151): a second click on the same folder opens it, like Windows Explorer.
                    float now=Time.realtimeSinceStartup;
                    bool control=Event.current.control;
                    if (!control && IsLibraryDoubleClick(lastFolderClick,lastFolderClickTime,id,now))
                    {
                        lastFolderClick=Guid.Empty;
                        pendingLibraryAction=delegate {GoToLibraryFolder(id);};
                    }
                    else
                    {
                        SelectLibraryFolder(id,control);
                        lastFolderClick=control?Guid.Empty:id;
                        lastFolderClickTime=now;
                    }
                }
                if (GUILayout.Button(new GUIContent("▸","Open "+child.Name),GUILayout.Width(32)))
                    pendingLibraryAction=delegate {GoToLibraryFolder(id);};
                GUILayout.EndHorizontal();
                RegisterLibraryDrop(id);
            }
        }
    }
}
