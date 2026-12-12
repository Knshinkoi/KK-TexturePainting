using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private readonly HashSet<string> selectedProjectFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> inventoryRemoval = new HashSet<string>(StringComparer.Ordinal);
        private bool projectFoldersExpanded;
        private TextureProject renameProject;
        private Guid? renameFolder; // By Claude (0.50.97): folder being renamed
        private string renameName = "";

        private void DrawProjectFolders(UiTheme theme)
        {
            if (GUILayout.Button(new GUIContent((projectFoldersExpanded ? "▼  " : "▶  ") + "Storage locations",
                "Choose folders for projects, exports, brushes and border patterns."), theme.WrappedButton))
                projectFoldersExpanded = !projectFoldersExpanded;
            if (!projectFoldersExpanded) return;
            GUILayout.BeginVertical(theme.ProjectCard);
            DrawProjectFolder(theme, "Projects", PluginOutputPaths.Folder.Projects,
                "Choose where to find and create projects. An open project keeps saving to its own folder.");
            DrawProjectFolder(theme, "Exports", PluginOutputPaths.Folder.Exports,
                "New PNG exports go in a subfolder for each painting project.");
            DrawProjectFolder(theme, "Brushes", PluginOutputPaths.Folder.Brushes,
                "Load PNG brushes from this folder and save captured brushes here.");
            DrawProjectFolder(theme, "Border patterns", PluginOutputPaths.Folder.BorderPatterns,
                "Load PNG and JPG images for Pattern border and save captured patterns here.");
            GUILayout.EndVertical();
        }

        private void DrawProjectFolder(UiTheme theme, string label, PluginOutputPaths.Folder kind, string hint)
        {
            bool standard = PluginOutputPaths.UsesDefault(kind);
            bool perProject = standard && kind == PluginOutputPaths.Folder.Exports;
            var project = inspected ?? activeProject;
            bool hasExportFolder = perProject && project != null && project.OwnsFolder;
            string path = perProject
                ? (hasExportFolder ? TextureProjectStore.ProjectExportFolder(project.Folder) : PluginOutputPaths.TexturePainting)
                : PluginOutputPaths.Get(kind);
            string openHelp = perProject && !hasExportFolder
                ? "Open the projects folder. Select a saved project to open its painting exports directly."
                : "Open this folder in Windows Explorer.";
            GUILayout.BeginHorizontal();
            GUILayout.Label(new GUIContent(label, hint), theme.ProjectTitle, GUILayout.ExpandWidth(false));
            GUILayout.FlexibleSpace();
            bool before = GUI.enabled;
            if (GUILayout.Button(new GUIContent("Open folder", openHelp + "\n" + path), GUILayout.ExpandWidth(false)))
                RunProjectCommand(delegate
                {
                    if (hasExportFolder && !Directory.Exists(project.Folder))
                        throw new DirectoryNotFoundException("The selected project folder is no longer available.");
                    bool createDefault = standard && (!perProject || hasExportFolder || PluginOutputPaths.UsesDefault(PluginOutputPaths.Folder.Projects));
                    if (createDefault) Directory.CreateDirectory(path);
                    OpenFolderInExplorer(path);
                });
            if (GUILayout.Button(new GUIContent("Browse…", hint + " Existing files stay in their current folders."), GUILayout.ExpandWidth(false)))
                RunProjectCommand(delegate
                {
                    string chosen = TexturePaintFileDialog.ChooseFolder("Choose the " + label.ToLowerInvariant() + " folder for Texture Painting");
                    if (chosen != null) SetProjectFolder(kind, chosen);
                });
            GUI.enabled = before && !standard;
            if (GUILayout.Button(new GUIContent("Reset to default", "Use the original folder for " + label.ToLowerInvariant() + "."), GUILayout.ExpandWidth(false)))
                RunProjectCommand(delegate { SetProjectFolder(kind, null); });
            GUI.enabled = before;
            GUILayout.EndHorizontal();
            string shown = perProject ? (hasExportFolder ? "Painting · " : "Projects · ") + path : path;
            GUILayout.Label(new GUIContent(shown, openHelp + "\n" + path), theme.MeshDetail);
        }

        private void SetProjectFolder(PluginOutputPaths.Folder kind, string path)
        {
            PluginOutputPaths.Set(kind, path);
            if (kind == PluginOutputPaths.Folder.Projects)
            {
                ResetLibraryMenus(); selectedLibraryFolders.Clear(); libraryFolder=Guid.Empty; library=null;
                inspected = pendingInspect = null;
                pendingInspectSet = false;
                selectedProjectFolders.Clear();
                renameProject = null;
                savedProjects = null;
            }
            if (kind == PluginOutputPaths.Folder.Brushes) RefreshBrushFiles();
            if (kind == PluginOutputPaths.Folder.BorderPatterns) RefreshPatternFiles();
            browserNote = "Folder updated.";
        }

        private void SelectProjectRow(TextureProject item, bool ctrl)
        {
            if (!ctrl) { selectedProjectFolders.Clear(); selectedLibraryFolders.Clear(); }
            if (!selectedProjectFolders.Remove(item.Folder)) selectedProjectFolders.Add(item.Folder);
            renameProject = null;
            pendingInspect = selectedProjectFolders.Contains(item.Folder) ? item
                : savedProjects.Find(project => selectedProjectFolders.Contains(project.Folder));
            pendingInspectSet = true;
        }

        private void DrawProjectListActions(UiTheme theme)
        {
            bool before = GUI.enabled;
            int count = selectedProjectFolders.Count;
            bool includesOpen = ProjectOpen && selectedProjectFolders.Contains(ActiveProject.Folder);
            // By Claude (0.50.97): Rename also works on one selected folder.
            Guid oneFolder = Guid.Empty;
            if (library != null && count == 0 && selectedLibraryFolders.Count == 1)
                foreach (Guid id in selectedLibraryFolders) oneFolder = library.Contains(id) ? id : Guid.Empty;
            bool oneProject = selectedLibraryFolders.Count == 0 && count == 1 && !includesOpen && inspected != null && selectedProjectFolders.Contains(inspected.Folder);
            if (renameFolder.HasValue && renameFolder.Value != oneFolder) renameFolder = null;
            GUI.enabled = before && (oneProject || oneFolder != Guid.Empty);
            if (GUILayout.Button(new GUIContent("Rename…", oneFolder != Guid.Empty
                ? "Rename the selected folder. The projects inside it are not moved or changed."
                : "Rename the selected closed project and its folder on disk, or rename a collection.")))
            {
                if (oneFolder != Guid.Empty) { renameFolder = oneFolder; renameProject = null; renameName = DropFolderName(oneFolder); }
                else { renameProject = inspected; renameFolder = null; renameName = inspected.Name; }
            }
            GUI.enabled = before;
            int folders = selectedLibraryFolders.Count;
            GUILayout.Label(Quantity(count,"project")+" and "+Quantity(folders,"folder")+" selected",theme.ProjectSmall);
            GUI.enabled = before && (count>0 || folders>0) && !includesOpen;
            if (GUILayout.Button(new GUIContent("Delete",includesOpen ? "Close or deselect the open project first." :
                "Review the selected folders and projects before deleting."),theme.DangerWrappedButton))
            {
                if (folders>0) RunProjectCommand(ConfirmLibraryDeletion);
                else ConfirmProjectDeletion();
            }
            GUI.enabled = before;
            if (renameFolder.HasValue) { DrawFolderRename(theme, before); return; }
            if (renameProject == null) return;
            if (renameProject.Name != Path.GetFileName(renameProject.Folder))
            {
                GUILayout.Label("Folder on disk · " + Path.GetFileName(renameProject.Folder), theme.ProjectSmall);
                if (GUILayout.Button("Match folder to project name"))
                    RunProjectCommand(delegate { ApplyProjectRename(renameProject.Name); });
                if (renameProject == null) return;
            }
            GUILayout.Label("New project name", theme.ProjectSmall);
            renameName = GUILayout.TextField(renameName, 70);
            GUILayout.BeginHorizontal();
            GUI.enabled = before && renameName.Trim().Length > 0;
            if (GUILayout.Button(new GUIContent("Save name", "Rename the project and its folder in File Explorer."), theme.ProjectAction))
                RunProjectCommand(delegate { ApplyProjectRename(renameName); });
            GUI.enabled = before;
            if (GUILayout.Button(new GUIContent("Cancel", "Keep the project's current name."))) renameProject = null;
            GUILayout.EndHorizontal();
        }

        private void ApplyProjectRename(string name)
        {
            string previous = renameProject.Folder;
            TextureProjectStore.Rename(renameProject, ActiveProject, name);
            selectedProjectFolders.Remove(previous);
            selectedProjectFolders.Add(renameProject.Folder);
            browserNote = "Project folder · " + renameProject.Folder;
            renameProject = null;
            savedProjects = null;
        }

        // By Claude (0.50.97): the folder name editor, shown under Rename… like the project one.
        private void DrawFolderRename(UiTheme theme, bool before)
        {
            GUILayout.Label("New folder name", theme.ProjectSmall);
            renameName = GUILayout.TextField(renameName, 70);
            GUILayout.BeginHorizontal();
            GUI.enabled = before && renameName.Trim().Length > 0;
            if (GUILayout.Button(new GUIContent("Save name", "Change the folder's name. Its projects stay inside it."), theme.ProjectAction))
            {
                Guid id = renameFolder.Value;
                string name = renameName.Trim();
                var snapshot = library;
                pendingLibraryAction = delegate
                {
                    UseLibraryChange(snapshot.Rename(id, name));
                    renameFolder = null;
                    NoteDropFlash(id);
                    browserNote = "Renamed the folder to " + name + ".";
                };
            }
            GUI.enabled = before;
            if (GUILayout.Button(new GUIContent("Cancel", "Keep the folder's current name."))) renameFolder = null;
            GUILayout.EndHorizontal();
        }

        private void ConfirmProjectDeletion()
        {
            var chosen = savedProjects.FindAll(item => selectedProjectFolders.Contains(item.Folder));
            if (chosen.Count == 0 || chosen.Exists(item => SameProject(item, ActiveProject))) return;
            var names = chosen.GetRange(0, Math.Min(5, chosen.Count)).ConvertAll(item => item.Name);
            string remainder = chosen.Count > names.Count ? "\n…and " + (chosen.Count - names.Count) + " more" : "";
            string count = chosen.Count + (chosen.Count == 1 ? " project" : " projects");
            string root = OutputFolder;
            AskProject("Delete " + count + "?", String.Join("\n", names.ToArray()) + remainder +
                "\n\nThis removes their saved edits and layers. Exported PNGs are kept.",
                "Delete " + count, delegate
                {
                    var failures = new List<string>();
                    int deleted = 0;
                    foreach (var item in chosen)
                    {
                        try
                        {
                            TextureProjectStore.DeleteProject(root, item, ActiveProject);
                            selectedProjectFolders.Remove(item.Folder);
                            deleted++;
                        }
                        catch (System.IO.IOException ex) { failures.Add(item.Name + " — " + ex.Message); }
                        catch (UnauthorizedAccessException ex) { failures.Add(item.Name + " — " + ex.Message); }
                    }
                    RefreshProjectList();
                    browserNote = "Deleted " + deleted + (deleted == 1 ? " project." : " projects.");
                    if (failures.Count != 0) browserNote += "\n" + String.Join("\n", failures.ToArray());
                }, null, null, true);
        }

        private void ToggleInventoryRemoval(string card, bool ctrl)
        {
            if (!ctrl) inventoryRemoval.Clear();
            if (!ctrl || !inventoryRemoval.Remove(card)) inventoryRemoval.Add(card);
        }

        private void ConfirmInventoryRemoval()
        {
            var project = inspected;
            if (project == null || SameProject(project, ActiveProject)) return;
            var keys = new List<string>();
            var textures = new HashSet<string>(StringComparer.Ordinal);
            var examples = new List<string>();
            foreach (var group in garmentGroups)
            {
                bool wholeGarment = inventoryRemoval.Contains("garment:" + GarmentGroupId(group));
                foreach (var entry in group)
                {
                    string texture = TextureKey(entry);
                    if (!wholeGarment && !inventoryRemoval.Contains(texture)) continue;
                    keys.Add(entry.Key);
                    if (textures.Add(texture) && examples.Count < 3)
                        examples.Add(entry.Garment + " → " + entry.TextureLabel + " (" + entry.Mesh + ")");
                }
            }
            if (keys.Count == 0) return;
            string count = textures.Count + (textures.Count == 1 ? " saved texture" : " saved textures");
            string list = String.Join("\n", examples.ToArray());
            if (textures.Count > examples.Count) list += "\n…and " + (textures.Count - examples.Count) + " more";
            AskProject("Remove " + count + "?", project.Name + "\n" + list + "\n\nRemove " + keys.Count +
                (keys.Count == 1 ? " saved texture entry" : " saved texture entries") + " from this project? Exported PNGs are kept.",
                "Remove from project", delegate
                {
                    TextureProjectStore.Remove(project, keys, ActiveProject);
                    InspectProject(project);
                    browserNote = "Saved edits removed from " + project.Name + ".";
                }, null, null, true);
        }
    }
}
