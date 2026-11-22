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
        private string renameName = "";

        private void DrawProjectFolders(UiTheme theme)
        {
            if (GUILayout.Button(new GUIContent((projectFoldersExpanded ? "▼  " : "▶  ") + "Folders",
                "Choose where to find saved projects and brushes, and where to put new PNG exports."), theme.WrappedButton))
                projectFoldersExpanded = !projectFoldersExpanded;
            if (!projectFoldersExpanded) return;
            GUILayout.BeginVertical(theme.ProjectCard);
            DrawProjectFolder(theme, "Projects", PluginOutputPaths.Folder.Projects,
                "Choose where to find and create projects. An open project keeps saving to its own folder.");
            DrawProjectFolder(theme, "Exports", PluginOutputPaths.Folder.Exports,
                "New PNG exports go in a subfolder for each painting project.");
            DrawProjectFolder(theme, "Brushes", PluginOutputPaths.Folder.Brushes,
                "Load PNG brushes from this folder and save captured brushes here.");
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
                inspected = pendingInspect = null;
                pendingInspectSet = false;
                selectedProjectFolders.Clear();
                renameProject = null;
                savedProjects = null;
            }
            if (kind == PluginOutputPaths.Folder.Brushes) RefreshBrushFiles();
            browserNote = "Folder updated.";
        }

        private void SelectProjectRow(TextureProject item, bool ctrl)
        {
            if (!ctrl) selectedProjectFolders.Clear();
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
            GUI.enabled = before && count == 1 && !includesOpen && inspected != null && selectedProjectFolders.Contains(inspected.Folder);
            if (GUILayout.Button(new GUIContent("Rename…", "Rename a closed project in this list. Its folder and saved layers keep their existing paths.")))
            {
                renameProject = inspected;
                renameName = inspected.Name;
            }
            GUI.enabled = before && count > 0 && !includesOpen;
            string text = count == 0 ? "Delete projects…" : "Delete " + count + (count == 1 ? " project…" : " projects…");
            if (GUILayout.Button(new GUIContent(text, includesOpen ? "Close Work or deselect the open project first."
                : "Delete the selected closed projects after confirmation. Exported PNGs are kept."), theme.DangerWrappedButton))
                ConfirmProjectDeletion();
            GUI.enabled = before;
            if (renameProject == null) return;
            GUILayout.Label("New project name", theme.ProjectSmall);
            renameName = GUILayout.TextField(renameName, 70);
            GUILayout.BeginHorizontal();
            GUI.enabled = before && renameName.Trim().Length > 0;
            if (GUILayout.Button(new GUIContent("Save name", "Update only the project's display name."), theme.ProjectAction))
                RunProjectCommand(delegate
                {
                    TextureProjectStore.Rename(renameProject, ActiveProject, renameName);
                    renameProject = null;
                    savedProjects = null;
                });
            GUI.enabled = before;
            if (GUILayout.Button(new GUIContent("Cancel", "Keep the project's current name."))) renameProject = null;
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
