using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    // By Claude (0.50.45): the Projects screen as cards (design agreed with the user on 2026-11-21).
    // Left: saved projects, newest first, with a Find box and a readiness badge. Right: the inspected
    // project's header, a readiness bar, one card per garment (checkbox to leave it out, status badge,
    // texture chips with a small preview), choices shown inside the card that needs them, and an
    // action bar. Matching and opening keep using the existing project code.
    internal sealed partial class TexturePaintingPanel
    {
        [Flags]
        private enum ProjectKind { Unspecified = 0, Character = 1, Item = 2 }
        private static readonly string[] ProjectFilterNames = { "All", "Characters", "Items" };
        private bool showProjectSearch, drawProjectSearch, focusProjectSearch;
        private readonly List<TextureProject> visibleProjects = new List<TextureProject>();
        private List<TextureProject> filteredProjectList;
        private int projectTypeChoice;
        private ProjectKind projectFilter;
        private sealed class ProjectSummary { internal ProjectKind Kind; internal bool HasSelections; internal int Ready, Choice, Total; internal DateTime Saved; internal string Character, LibraryPath; internal Guid Folder; }
        private readonly Dictionary<string,ProjectSummary> projectSummaries = new Dictionary<string,ProjectSummary>(StringComparer.OrdinalIgnoreCase);
        private string projectSearch = "", projectSearchApplied = "";
        private readonly HashSet<string> excludedGarments = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<Guid,Texture2D> projectPreviews = new Dictionary<Guid,Texture2D>();
        private readonly HashSet<Guid> missingPreviews = new HashSet<Guid>();
        private float projectInspectorWidth = 520f;

        // ---------------------------------------------------------------- data

        private static DateTime ProjectEntrySaved(TextureProject project, TextureProjectEntry e)
        {
            if (e.SavedAt > 0) return new DateTime(e.SavedAt, DateTimeKind.Local);
            return TextureProjectStore.PayloadTime(project, e);
        }

        private static DateTime ProjectSavedTime(TextureProject project)
        {
            if (project.IsSaved)
                try
                {
                    DateTime time=TextureProjectStore.SavedIndexTime(project);
                    if (time.Year > 1601) return time;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            DateTime newest = DateTime.MinValue;
            foreach (var e in project.Entries) { DateTime t = ProjectEntrySaved(project, e); if (t > newest) newest = t; }
            if (newest == DateTime.MinValue)
                try { newest = Directory.GetLastWriteTime(project.Folder); } catch (IOException) { } catch (UnauthorizedAccessException) { } catch (ArgumentException) { }
            return newest;
        }

        private static string FriendlyDate(DateTime when, bool withTime)
        {
            if (when == DateTime.MinValue) return "date unknown";
            var c = CultureInfo.InvariantCulture;
            DateTime today = DateTime.Now.Date;
            if (when.Date == today) return "today " + when.ToString("HH:mm", c);
            if (when.Date == today.AddDays(-1)) return "yesterday " + when.ToString("HH:mm", c);
            return when.ToString(when.Year == today.Year ? "MMM d" : "yyyy-MM-dd", c) + (withTime ? " " + when.ToString("HH:mm", c) : "");
        }

        private static string GarmentGroupId(List<TextureProjectEntry> entries) { return entries[0].Key; }

        private static ProjectKind EntryKind(TextureProjectEntry entry)
        {
            if (entry == null) return ProjectKind.Unspecified;
            return (entry.ItemKey ?? "").StartsWith("studio-item:", StringComparison.Ordinal)
                ? ProjectKind.Item : ProjectKind.Character;
        }

        private static ProjectKind SavedProjectKind(TextureProject project)
        {
            ProjectKind kind = project.CreatedFor == null ? ProjectKind.Unspecified :
                (project.CreatedForItem ? ProjectKind.Item : ProjectKind.Character);
            foreach (var entry in project.Entries) kind |= EntryKind(entry);
            if (project.Checklist != null)
                foreach (var row in project.Checklist.Rows) kind |= EntryKind(row.Info);
            return kind;
        }

        private static bool ProjectMatches(string name, ProjectKind kind, ProjectKind filter, string query)
        {
            return (filter == ProjectKind.Unspecified || (kind & filter) != 0)
                && (query.Length == 0 || name.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0);
        }

        // By Claude (0.50.48): parts of a garment that share one painted texture are saved as separate
        // records pointing at the same layer file. They are one texture to the user.
        private static string TextureKey(TextureProjectEntry e) { return e.Payload != Guid.Empty ? "p:" + e.Payload.ToString("N") : "k:" + e.Key; }

        private static int CountTextures(IEnumerable<TextureProjectEntry> entries)
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in entries) keys.Add(TextureKey(e));
            return keys.Count;
        }

        private static List<List<TextureProjectEntry>> SharedTextures(List<TextureProjectEntry> entries)
        {
            var result = new List<List<TextureProjectEntry>>(); var byKey = new Dictionary<string,List<TextureProjectEntry>>(StringComparer.Ordinal);
            foreach (var e in entries)
            {
                List<TextureProjectEntry> parts; string key = TextureKey(e);
                if (!byKey.TryGetValue(key, out parts)) { parts = new List<TextureProjectEntry>(); byKey.Add(key, parts); result.Add(parts); }
                parts.Add(e);
            }
            return result;
        }

        // Newest first, and a readiness count per project for the current character.
        private void SummarizeProjects()
        {
            projectSummaries.Clear();
            if (savedProjects == null) return;
            if (PaintRoot) RefreshTargets();
            foreach (var project in savedProjects)
            {
                var s = new ProjectSummary { HasSelections = project.SelectionPayload != Guid.Empty, Kind = SavedProjectKind(project), Total = CountTextures(project.Entries), Saved = ProjectSavedTime(project) };
                s.Character = LibraryCharacter(project);
                SetSummaryFolder(project,s);
                if (PaintRoot)
                {
                    // By Claude (0.50.48): one count per saved texture, however many parts share it.
                    var layouts = ReadProjectUvLayouts(project);
                    var ready = new HashSet<string>(StringComparer.Ordinal); var choice = new HashSet<string>(StringComparer.Ordinal);
                    var characterSlots = new Dictionary<string,TextureProjectEntry>(StringComparer.Ordinal);
                    var competing = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var e in project.Entries)
                    {
                        string state;
                        List<Renderer> matches;
                        try { matches = FindProjectTargetsOnLayout(e, out state, layouts); }
                        catch (Exception) { continue; }
                        if (state == "Equipped" && IsFaceOrBodyTexture(e))
                        {
                            string slotKey = InspectedTextureSlot(e, matches[0]);
                            TextureProjectEntry first;
                            if (characterSlots.TryGetValue(slotKey, out first))
                            {
                                competing.Add(TextureKey(first));
                                competing.Add(TextureKey(e));
                            }
                            else characterSlots.Add(slotKey, e);
                        }
                        if (state == "Equipped") ready.Add(TextureKey(e));
                        else if (ProjectMatchNeedsChoice(state)) choice.Add(TextureKey(e));
                    }
                    ready.ExceptWith(competing);
                    choice.UnionWith(competing);
                    choice.ExceptWith(ready);
                    s.Ready = ready.Count; s.Choice = choice.Count;
                }
                projectSummaries[project.Folder] = s;
            }
            filteredProjectList=null;
        }

        // A small picture of a document for the Projects inspector, written when the project is saved.
        private static TexturePreviewImage ProjectTexturePreview(TexturePaintDocument doc)
        {
            if (doc == null || doc.Width < 1 || doc.Height < 1) return null;
            doc.RecomposeRegion(0, 0, doc.Width, doc.Height);
            byte[] source = doc.Composite;
            if (source == null || source.Length < doc.Width * doc.Height * 4) return null;
            const int Side = InventoryPreviewSide; // By Claude (0.50.152): 240 px for the hover preview (was 64)
            float scale = Mathf.Min(1f, (float)Side / Mathf.Max(doc.Width, doc.Height));
            int w = Mathf.Max(1, Mathf.RoundToInt(doc.Width * scale)), h = Mathf.Max(1, Mathf.RoundToInt(doc.Height * scale));
            var rgba = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
            {
                int y0 = y * doc.Height / h, y1 = Mathf.Max(y0 + 1, (y + 1) * doc.Height / h);
                for (int x = 0; x < w; x++)
                {
                    int x0 = x * doc.Width / w, x1 = Mathf.Max(x0 + 1, (x + 1) * doc.Width / w);
                    // At most 4 x 4 samples per preview pixel keeps large textures quick.
                    int sx = Mathf.Max(1, (x1 - x0) / 4), sy = Mathf.Max(1, (y1 - y0) / 4);
                    long r = 0, g = 0, b = 0, a = 0, n = 0;
                    for (int yy = y0; yy < y1; yy += sy)
                        for (int xx = x0; xx < x1; xx += sx)
                        {
                            int i = (yy * doc.Width + xx) * 4;
                            r += source[i]; g += source[i + 1]; b += source[i + 2]; a += source[i + 3]; n++;
                        }
                    int o = (y * w + x) * 4;
                    rgba[o] = (byte)(r / n); rgba[o + 1] = (byte)(g / n); rgba[o + 2] = (byte)(b / n); rgba[o + 3] = (byte)(a / n);
                }
            }
            return new TexturePreviewImage { Width = w, Height = h, Rgba = rgba };
        }

        private Texture2D ProjectPreview(TextureProject project, TextureProjectEntry entry)
        {
            Texture2D tex;
            if (projectPreviews.TryGetValue(entry.Payload, out tex) && tex) return tex;
            if (entry.Payload == Guid.Empty || missingPreviews.Contains(entry.Payload)) return null;
            var image = TextureProjectStore.ReadPreview(project, entry.Payload);
            if (image == null) { missingPreviews.Add(entry.Payload); return null; }
            // Raw (linear) in Koikatu like the plugin's other GUI pictures, so the colors match the texture.
            tex = new Texture2D(image.Width, image.Height, TextureFormat.RGBA32, false, PaintGameTarget.LinearUiTextures);
            tex.hideFlags = HideFlags.HideAndDontSave; tex.filterMode = FilterMode.Bilinear; tex.wrapMode = TextureWrapMode.Clamp;
            tex.LoadRawTextureData(image.Rgba); tex.Apply(false, true);
            projectPreviews[entry.Payload] = tex;
            return tex;
        }

        private void ReleaseProjectPreviews()
        {
            foreach (var tex in projectPreviews.Values) if (tex) UnityEngine.Object.Destroy(tex);
            projectPreviews.Clear(); missingPreviews.Clear();
        }

        // ---------------------------------------------------------------- project list

        private void UpdateProjectFilter()
        {
            drawProjectSearch = showProjectSearch;
            string query = drawProjectSearch ? projectSearch.Trim() : "";
            var filter = (ProjectKind)projectTypeChoice;
            int order=ProjectBrowserOrder.Value;
            if (filteredProjectList == savedProjects && query == projectSearchApplied && projectFilter == filter &&
                order == appliedLibraryOrder && appliedLibraryFolder == libraryFolder) return;
            if (projectSearchApplied!=query || projectFilter!=filter) { selectedLibraryFolders.Clear(); CancelProjectDrag(); }
            appliedLibraryOrder=order;
            appliedLibraryFolder=libraryFolder;
            filteredProjectList = savedProjects;
            projectSearchApplied = query;
            projectFilter = filter;
            visibleProjects.Clear();
            if (savedProjects == null) return;
            foreach (var item in savedProjects)
            {
                ProjectSummary summary;
                if (!projectSummaries.TryGetValue(item.Folder, out summary)) continue;
                bool inFolder = summary.Folder == libraryFolder || (libraryFolder == Guid.Empty && query.Length > 0);
                if (inFolder && ProjectMatches(item.Name, summary.Kind, filter, query)) visibleProjects.Add(item);
                else
                {
                    selectedProjectFolders.Remove(item.Folder);
                    if (SameProject(item, renameProject)) renameProject = null;
                }
            }
            visibleProjects.Sort(CompareLibraryProjects);
            if (inspected != null && !visibleProjects.Exists(item => SameProject(item, inspected)))
                InspectProject(visibleProjects.Find(item => selectedProjectFolders.Contains(item.Folder)) ??
                    (visibleProjects.Count == 0 ? null : visibleProjects[0]));
        }

        private void DrawProjectList(UiTheme theme)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label("Projects", theme.ProjectTitle);
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(new GUIContent("Refresh", "Read the saved projects again and check which textures match the current target."), GUILayout.ExpandWidth(false)))
                RunProjectCommand(RefreshProjectList);
            GUILayout.EndHorizontal();
            GUILayout.Label(new GUIContent("Project name", "Name a new painting project. Its first save writes it to disk."), theme.ProjectSmall);
            proposedName = GUILayout.TextField(proposedName, 70);
            bool currentEnabled = GUI.enabled;
            GUI.enabled = currentEnabled && PaintRoot && proposedName.Trim().Length > 0;
            if (GUILayout.Button(new GUIContent("Create project", "Open this named project in Work."), theme.ProjectCreate))
            {
                string name = proposedName.Trim();
                RunProjectCommand(delegate { SwitchAfterSaveChoice(delegate { CreateNamedProject(name); EnterProjectWork(); }); });
            }
            GUI.enabled = currentEnabled;
            if (!PaintRoot) GUILayout.Label("Load a character in Maker or select a character or item in Studio.", theme.MeshDetail);
            if (Event.current.type == EventType.Layout) UpdateProjectFilter();
            if (GUILayout.Button(new GUIContent(drawProjectSearch ? "Hide search" : "Search…", "Find saved projects by name.")))
            {
                showProjectSearch = !drawProjectSearch;
                focusProjectSearch = showProjectSearch;
                if (!showProjectSearch) { projectSearch = ""; GUI.FocusControl(null); }
            }
            if (drawProjectSearch)
            {
                GUILayout.Label("Find project", theme.ProjectSmall);
                GUI.SetNextControlName("KKTP.ProjectSearch");
                projectSearch = GUILayout.TextField(projectSearch, 70);
                if (focusProjectSearch && Event.current.type == EventType.Repaint)
                { GUI.FocusControl("KKTP.ProjectSearch"); focusProjectSearch = false; }
            }
            projectTypeChoice = GUILayout.Toolbar(projectTypeChoice, ProjectFilterNames);
            if (savedProjects == null) return;
            hoveredDropFolder=null;
            DrawLibraryControls(theme);
            HandleProjectDrag();
            if (draggingProjects) GUILayout.Label("Drop on a folder  ·  Backspace or right-click cancels", DragHintStyle(theme)); // By Claude (0.50.96)
            else GUILayout.Label(visibleProjects.Count + (visibleProjects.Count == 1 ? " project" : " projects") + "  ·  Ctrl-click to select multiple", theme.ProjectSmall); // By Claude (0.50.151): the drag hint is now above the folders
            foreach (var item in visibleProjects)
            {
                ProjectSummary s;
                if (!projectSummaries.TryGetValue(item.Folder, out s)) continue;
                bool open = SameProject(item, ActiveProject);
                string type = s.Kind == ProjectKind.Item ? "Item" : s.Kind == ProjectKind.Character ? "Character"
                    : s.Kind == ProjectKind.Unspecified ? "Unspecified" : "Character + item";
                string detail = type + "  ·  " + FriendlyDate(s.Saved, false) + (open ? "  ·  open in Work" : "");
                if ((appliedLibraryOrder / 2)==2) detail=LibraryCharacterLabel(s)+"  ·  "+FriendlyDate(s.Saved,false)+(open?"  ·  open in Work":"");
                if (library!=null && libraryFolder==Guid.Empty && projectSearchApplied.Length!=0 && s.Folder!=Guid.Empty)
                    detail=s.LibraryPath+"\n"+detail;
                bool ctrl = Event.current.control;
                bool marked = selectedProjectFolders.Contains(item.Folder);
                string label = item.Name + "\n" + detail + (marked ? "  ·  selected" : "");
                bool pressing=Event.current.type==EventType.MouseDown && Event.current.button==0;
                int previousHot=GUIUtility.hotControl;
                if (GUILayout.Button(new GUIContent(label, ProjectListHint(s) + " Ctrl-click to add or remove a project from the selection."),
                    marked || SameProject(item, inspected) ? theme.ProjectSelectedRow : theme.ProjectRow))
                    SelectProjectRow(item, ctrl);
                if (pressing && GUI.enabled && GUIUtility.hotControl!=previousHot && GUIUtility.hotControl!=0)
                    BeginProjectDrag(item);
                if (Event.current.type == EventType.Repaint)
                {
                    Rect row = GUILayoutUtility.GetLastRect();
                    Color before = GUI.color;
                    GUI.color = before * (s.Kind == ProjectKind.Item ? new Color(.40f,.88f,.81f) :
                        s.Kind == ProjectKind.Character ? new Color(.78f,.70f,1f) : Color.white);
                    GUI.DrawTexture(new Rect(row.x + 1, row.y + 2, 3, row.height - 4), Texture2D.whiteTexture);
                    DrawProjectRowIcon(s.Kind == ProjectKind.Item ? theme.ProjectItemIcon :
                        s.Kind == ProjectKind.Character ? theme.ProjectCharacterIcon : theme.ProjectFolderIcon);
                    GUI.color = before;
                    if (IsDraggedProject(item)) FadeDraggedRow(row, theme); // By Claude (0.50.96)
                }
                DrawListBadge(theme, s);
            }
            DrawProjectListActions(theme);
            if (savedProjects.Count == 0) GUILayout.Label("Your saved projects will appear here.", theme.MeshDetail);
            else if (visibleProjects.Count == 0) GUILayout.Label("No matching projects.", theme.MeshDetail);
        }

        private string ProjectListHint(ProjectSummary s)
        {
            if (s.Total == 0) return s.HasSelections ? "Open this project and choose a matching mesh to use its saved selections." : "This project has no saved textures yet. Select it to see more.";
            if (!PaintRoot) return "Select this project to inspect its last save. Select a painting target to see which textures fit.";
            return "Select this project to inspect its last save. The badge counts the saved textures that match the current target: " +
                s.Ready + " of " + s.Total + " ready" + (s.Choice > 0 ? ", " + s.Choice + " need a choice" : "") + ".";
        }

        private void DrawListBadge(UiTheme theme, ProjectSummary s)
        {
            if (Event.current.type != EventType.Repaint) return;
            Rect row = GUILayoutUtility.GetLastRect();
            GUIStyle style; string text;
            if (s.Total == 0) { style = theme.ProjectPillMuted; text = s.HasSelections ? "selections" : "empty"; }
            else if (!PaintRoot) { style = theme.ProjectPillMuted; text = s.Total.ToString(CultureInfo.InvariantCulture); }
            else
            {
                text = s.Ready + "/" + s.Total;
                style = s.Ready == s.Total ? theme.ProjectPillGood : s.Ready + s.Choice > 0 ? theme.ProjectPillWarn : theme.ProjectPillBad;
            }
            Vector2 size = style.CalcSize(new GUIContent(text));
            ScaledWindowControls.Label(new Rect(row.xMax - size.x - 8, row.y + 6, size.x, size.y), text, style);
        }

        // ---------------------------------------------------------------- inspector

        private static bool ProjectMatchNeedsChoice(string state)
        {
            return state == "Choose accessory" || state == "Confirm character" || state == "Choose texture";
        }

        private string StateLabel(string state)
        {
            if (studioItem != null && state == "Equipped") return "Matched";
            if (studioItem != null && state == "Missing") return "Missing";
            switch (state)
            {
                case "Equipped": return "Equipped";
                case "Missing": return "Not worn";
                case "Mesh changed": return "Mesh changed";
                case "Choose accessory": return "Choose one";
                case "Choose texture": return "Choose version";
                case "Confirm character": return "Other character";
                default: return state ?? "Unavailable";
            }
        }

        private string StateHint(string state)
        {
            if (studioItem != null && state == "Equipped") return "This saved texture matches the selected Studio item.";
            if (studioItem != null && state == "Missing") return "This saved texture belongs to a different target. It stays in the project.";
            if (studioItem != null && state == "Mesh changed") return "The Studio item matches, but its mesh, material or UV layout has changed.";
            switch (state)
            {
                case "Equipped": return "The character wears this item and its saved textures fit it. They open with any matching UV edits saved in the project.";
                case "Missing": return "The character doesn't wear this item now. Its saved textures stay in the project and are skipped when opening.";
                case "Mesh changed": return "The character wears this item, but its mesh, material or UV layout is different from when it was saved (for example after changing the uncensor). The saved texture can't be placed on it and is skipped.";
                case "Choose accessory": return "More than one worn item matches this saved texture. Choose which one it opens on below.";
                case "Choose texture": return "More than one saved version fits this texture. Choose which version to open below.";
                case "Confirm character": return "The project could not confirm that this is the original character. Tick the texture below to load it on this character anyway.";
                case "Left out": return "You unticked this garment, so its textures won't open this time. They stay in the project.";
                default: return "This saved texture can't be checked right now.";
            }
        }

        private static GUIStyle StateStyle(UiTheme theme, string state)
        {
            if (state == "Equipped") return theme.ProjectPillGood;
            if (state == "Missing" || state == "Left out") return theme.ProjectPillMuted;
            return theme.ProjectPillWarn;
        }

        private string MainOrigin(TextureProject project)
        {
            var counts = new Dictionary<string,int>(StringComparer.Ordinal); string best = ""; int most = 0;
            foreach (var e in project.Entries)
            {
                string who = OriginName(e); if (who.Length == 0) continue;
                int n; counts.TryGetValue(who, out n); counts[who] = ++n;
                if (n > most) { most = n; best = who; }
            }
            return best;
        }

        private static string OriginName(TextureProjectEntry e)
        {
            string who = e.CharacterName ?? "";
            if (!String.IsNullOrEmpty(e.BodyName)) who += (who.Length > 0 ? " · " : "") + e.BodyName;
            return who;
        }

        private string pendingGarmentToggle;
        private TextureProject pendingInspect; private bool pendingInspectSet;

        // Changes that add or remove controls wait for the next Layout event, so every IMGUI event
        // of one frame sees the same layout.
        private void ApplyPendingProjectChanges()
        {
            if (Event.current.type != EventType.Layout) return;
            if (pendingInspectSet)
            {
                var item = pendingInspect; pendingInspectSet = false; pendingInspect = null;
                RunProjectCommand(delegate { InspectProject(item); });
            }
            if (pendingGarmentToggle != null)
            {
                if (!excludedGarments.Remove(pendingGarmentToggle)) excludedGarments.Add(pendingGarmentToggle);
                pendingGarmentToggle = null;
            }
            ApplyPendingSectionToggle(); // By Claude (0.50.152)
        }

        private void DrawInventoryCards(UiTheme theme, float width)
        {
            projectInspectorWidth = width;
            if (inspected == null)
            {
                GUILayout.Label("Project inspector", theme.ProjectTitle);
                GUILayout.Label("Select a saved project to see its garments, textures and layers.", theme.MeshDetail);
                if (ProjectOpen && !ActiveProject.IsSaved) GUILayout.Label("The current project hasn't been saved yet.", theme.ProjectAttention);
                return;
            }
            bool current = SameProject(inspected, ActiveProject);
            // Header
            GUILayout.BeginHorizontal();
            GUILayout.Label(inspected.Name, theme.ProjectTitle);
            GUILayout.FlexibleSpace();
            if (current) GUILayout.Label(new GUIContent("Open in Work", "This project is open in Work. This view shows its last save and is read-only."), theme.ProjectPillGood, GUILayout.ExpandWidth(false));
            ProjectSummary displayed;
            DateTime savedAt = projectSummaries.TryGetValue(inspected.Folder,out displayed) ? displayed.Saved : DateTime.MinValue;
            GUILayout.Label("saved " + FriendlyDate(savedAt, true), theme.ProjectSmall, GUILayout.ExpandWidth(false));
            GUILayout.EndHorizontal();
            // By Claude (0.50.48): a texture shared by several parts counts once, with its layers once.
            int layers = 0, textures = 0; var counted = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in inspected.Entries) if (counted.Add(TextureKey(e))) { textures++; layers += e.LayerCount; }
            string origin = MainOrigin(inspected);
            GUILayout.Label(new GUIContent((origin.Length > 0 ? "Made for " + origin + "   ·   " : "") + textures + (textures == 1 ? " texture" : " textures") +
                "   ·   " + layers + (layers == 1 ? " layer" : " layers"),
                "The character (and uncensor, when known) these textures were saved on. A texture saved on someone else says so on its own line. A texture used by several parts of a garment counts once."), theme.ProjectSmall);
            if (current && ProjectDirty) GUILayout.Label("Work has newer unsaved changes; this shows the last save.", theme.ProjectAttention);
            DrawReadinessBar(theme, current);
            if (inspected.SelectionPayload != Guid.Empty)
                GUILayout.Label("Saved selections are available in Paint tools → Select when you open a matching texture or mesh.", theme.MeshDetail);
            else if (inspected.Entries.Count == 0) GUILayout.Label("No saved texture edits yet.", theme.MeshDetail);
            DrawInventorySections(theme, current, origin); // By Claude (0.50.152): grouped by Character / Clothes / Accessories / Item
            DrawInventoryActions(theme, current);
        }

        private int OpeningCount()
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entries in garmentGroups)
            {
                if (excludedGarments.Contains(GarmentGroupId(entries))) continue;
                foreach (var e in entries) if (chosenMatches.ContainsKey(e.Key)) keys.Add(TextureKey(e));
            }
            return keys.Count;
        }

        // By Claude (0.50.48): the state of one saved texture over all the parts that share it:
        // it opens when any of its parts opens.
        private string SharedState(List<TextureProjectEntry> parts, out bool opens)
        {
            opens = false; string state = null;
            foreach (var e in parts)
            {
                if (chosenMatches.ContainsKey(e.Key)) opens = true;
                string s; inspectedStatus.TryGetValue(e.Key, out s);
                if (state == null || ProjectMatchNeedsChoice(s) || (s == "Equipped" && !ProjectMatchNeedsChoice(state))) state = s;
            }
            return state;
        }

        private void DrawReadinessBar(UiTheme theme, bool current)
        {
            if (current) return;
            int total = 0, ready = 0, choice = 0, notWorn = 0, changed = 0, left = 0;
            foreach (var entries in garmentGroups)
            {
                bool excluded = excludedGarments.Contains(GarmentGroupId(entries));
                foreach (var parts in SharedTextures(entries))
                {
                    total++;
                    bool opens; string state = SharedState(parts, out opens);
                    if (excluded) left++;
                    else if (opens) ready++;
                    else if (ProjectMatchNeedsChoice(state)) choice++;
                    else if (state == "Mesh changed") changed++;
                    else notWorn++;
                }
            }
            if (total == 0) return;
            string text; GUIStyle style;
            if (!PaintRoot) { text = "Load a character in Maker or select a character or item in Studio to check which textures fit."; style = theme.ProjectReadyWarn; }
            else if (ready == total) { text = "✓  All " + total + " textures are ready to open"; style = theme.ProjectReadyGood; }
            else
            {
                var parts = new List<string>();
                if (choice > 0) parts.Add(choice + " need" + (choice == 1 ? "s" : "") + " a choice below");
                if (notWorn > 0) parts.Add(notWorn + " not worn");
                if (changed > 0) parts.Add(changed + " mesh changed");
                if (left > 0) parts.Add(left + " left out");
                text = ready + " of " + total + " textures will open" + (parts.Count > 0 ? "   ·   " + String.Join("   ·   ", parts.ToArray()) : "");
                style = ready > 0 ? theme.ProjectReadyGood : theme.ProjectReadyWarn;
                if (choice > 0) style = theme.ProjectReadyWarn;
            }
            if (inspectedUvNote.Length != 0) text += "\n" + inspectedUvNote + (inspectedUvOther > 0 ? " (" + inspectedUvOther + " made for a different mesh are skipped)" : "");
            GUILayout.Label(new GUIContent(text, "What will happen when you open this project with the current target. Textures that don't open stay in the project."), style);
        }

        // By Claude (0.50.152): garment cards and texture chips replaced by TexturePaintInventorySections.cs.

        private void DrawEntryNotes(UiTheme theme, TextureProjectEntry entry, bool current, bool excluded, string origin, bool firstPart)
        {
            string who = OriginName(entry);
            if (firstPart && who.Length > 0 && origin.Length > 0 && who != origin)
            {
                string full; inspectedOrigins.TryGetValue(entry.Key, out full);
                GUILayout.Label(new GUIContent("      " + entry.TextureLabel + " was saved on " + (full ?? who), "This texture was saved on a different character from the rest of the project."), theme.ProjectSmall);
            }
            int versions;
            if (inspectedVersions.TryGetValue(entry.Key, out versions) && versions > 1)
                GUILayout.Label(new GUIContent("      " + versions + " saved versions of " + entry.TextureLabel + " on " + entry.Mesh + ". Open only one; you can remove the others.",
                    "This project has more than one saved texture of this type for the same part, usually made in different sessions or for different characters. Use the dates in the hover to tell them apart. New saves keep only one version."), theme.ProjectAttention);
            string state; if (!inspectedStatus.TryGetValue(entry.Key, out state)) return;
            if (current || excluded || !ProjectMatchNeedsChoice(state)) return;
            GUILayout.Label(state == "Choose accessory" ? "      " + entry.TextureLabel + " (" + entry.Mesh + "): more than one worn item matches. Open it on:"
                : state == "Choose texture" ? "      " + entry.TextureLabel + " (" + entry.Mesh + "): choose which saved version to open."
                : "      " + entry.TextureLabel + " (" + entry.Mesh + "): confirm before loading it on this character.", theme.ProjectAttention);
            Renderer choice; chosenMatches.TryGetValue(entry.Key, out choice);
            foreach (var piece in inspectedMatches[entry.Key])
            {
                if (!piece) continue;
                GUILayout.BeginHorizontal(); GUILayout.Space(30);
                string label; if (!candidateLabels.TryGetValue(piece, out label)) label = piece.name;
                bool picked = GUILayout.Toggle(choice == piece, new GUIContent(label, "Open this saved texture on this item. Hover to highlight a visible accessory on the character."));
                if (entry.IsAccessory && !projectHighlightUnavailable && Event.current.type == EventType.Repaint && GUILayoutUtility.GetLastRect().Contains(Event.current.mousePosition))
                    HoveredProjectAccessory = piece;
                if (picked && choice != piece) ChooseInspectedMatch(entry, piece);
                if (!picked && choice == piece) chosenMatches.Remove(entry.Key);
                GUILayout.EndHorizontal();
            }
        }

        private void DrawInventoryActions(UiTheme theme, bool current)
        {
            GUILayout.Space(6);
            GUILayout.BeginHorizontal();
            if (current)
            {
                if (GUILayout.Button(new GUIContent("Go to Work", "Return to the open project and its painting tools."), theme.ProjectAction, GUILayout.ExpandWidth(false)))
                    workTab = true;
                GUILayout.Label("Close the project in Work to remove or delete saved edits.", theme.ProjectSmall);
                GUILayout.EndHorizontal();
                return;
            }
            int opening = OpeningCount();
            bool before = GUI.enabled; GUI.enabled = before && PaintRoot;
            string openText = inspected.Entries.Count == 0 ? "Open " + inspected.Name : "Open " + opening + (opening == 1 ? " texture" : " textures");
            if (GUILayout.Button(new GUIContent(openText, "Open this project in Work with the ticked garments' matching textures. Everything else stays in the saved project. You can save unsaved changes before switching."),
                theme.ProjectAction, GUILayout.ExpandWidth(false)))
                RunProjectCommand(BeginOpeningInspected);
            GUI.enabled = before;
            bool any = inventoryRemoval.Count > 0;
            GUI.enabled = before && any;
            string removeText = any ? "Remove selected (" + inventoryRemoval.Count + ")…" : "Remove selected…";
            if (GUILayout.Button(new GUIContent(removeText, "Remove selected garment or texture cards from the saved project. Ctrl-click to select several. The confirmation shows the affected textures."), theme.WrappedButton, GUILayout.ExpandWidth(false)))
                ConfirmInventoryRemoval();
            GUI.enabled = before;
            GUILayout.EndHorizontal();
        }
    }
}
