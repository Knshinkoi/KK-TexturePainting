using System;
using System.Collections.Generic;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.44.0): the redesigned "4. Save and export" section (from the approved
    // mockup): three tiles (Save, Export, Material Editor) and cards with a colored left edge
    // in the same style as Layers and Paint tools. The existing actions are regrouped:
    // Export is one button with two choices (which textures, what to export); Material
    // Editor can send the selected meshes, only what changed since the last send, or every
    // edited texture, lists what will be sent with a status for each, and can send the
    // changed textures when you save. The save status shows unsaved changes or the last save.
    internal sealed partial class TexturePaintingPanel
    {
        private static readonly Color SaveAccent = new Color(239 / 255f, 176 / 255f, 79 / 255f);
        private static readonly Color ExportAccent = new Color(242 / 255f, 154 / 255f, 196 / 255f);
        private static readonly Color SendAccent = new Color(180 / 255f, 160 / 255f, 255 / 255f);
        private static readonly Color EdgesAccent = new Color(93 / 255f, 202 / 255f, 165 / 255f);
        private static readonly Color MemoryAccent = new Color(82 / 255f, 214 / 255f, 231 / 255f);
        private const int SendSelected = 0, SendChanged = 1, SendAll = 2, SendGarment = 3; // By Claude (0.44.1): This garment
        // The choices in the order shown: This mesh, This garment, Changed, All edited.
        private static readonly int[] SendScopeOrder = { SendSelected, SendGarment, SendChanged, SendAll };

        private float saveWidth;
        private bool saveTilesShown; // By Claude (0.50.143)
        private bool saveTwoColumns = true, sendOnSave;
        private int exportWhich, exportWhat, sendScope, pendingExportWhich = -1, pendingExportWhat = -1;
        private float lastProjectSaveTime = -1f, lastMaterialEditorSendTime = -1f;
        // Per send receipt: the project, the texture and its Undo position when it was sent.
        private readonly Dictionary<string, object[]> sentUndoStates = new Dictionary<string, object[]>();
        private sealed class SendRow { internal string Label; internal int Status; }
        private readonly List<SendRow> sendRows = new List<SendRow>();
        private readonly int[] sendCounts = new int[4];
        private int sendRowsMore;
        private string sendPreviewNote;
        private float sendPreviewDue, memoryBarDue;
        private int sendPreviewScope = -1;
        private float memoryUsedMiB, memoryAllowedMiB;
        private GUIStyle saveStatusGood, saveStatusWarn, saveStatusNew, saveStatusOld;

        private void DrawSaveExportSection(UiTheme theme, bool viewed)
        {
            theme.PrepareSaveStyles();
            if (Event.current.type == EventType.Layout)
            {
                saveWidth = Mathf.Max(0, workChooserWidth - 96 - 24);
                saveTwoColumns = saveWidth >= 560;
            }
            if (!viewed && LoadedExportCount == 0)
            {
                DrawCharacterMeshSendCard(theme);
                return;
            }
            // By Claude (0.50.143): the tiles are the action buttons; the cards below only hold their
            // settings. Without tiles (no texture shown) the Export and Material Editor cards keep their buttons.
            saveTilesShown = viewed;
            if (viewed) { DrawSaveTiles(theme); DrawSaveCard(theme); }
            DrawExportCard(theme);
            if (viewed && saveTwoColumns)
            {
                float half = Mathf.Floor((saveWidth - 10) / 2);
                GUILayout.BeginHorizontal();
                GUILayout.BeginVertical(GUILayout.MinWidth(half), GUILayout.ExpandWidth(true));
                DrawSendCard(theme);
                GUILayout.EndVertical();
                GUILayout.Space(10);
                GUILayout.BeginVertical(GUILayout.MinWidth(half), GUILayout.ExpandWidth(true));
                DrawEdgesCard(theme);
                GUILayout.EndVertical();
                GUILayout.EndHorizontal();
            }
            else
            {
                DrawSendCard(theme);
                if (viewed) DrawEdgesCard(theme);
            }
            if (ProjectOpen && character && studioItem == null) DrawCharacterMeshSendCard(theme);
            DrawMemoryCard(theme);
        }

        private void DrawCharacterMeshSendCard(UiTheme theme)
        {
            GUILayout.BeginVertical(theme.ToolCard(1, EdgesAccent));
            GUILayout.Label("Character mesh edits", theme.ToolTitle(EdgesAccent));
            if (saveTwoColumns) GUILayout.BeginHorizontal();
            DrawSendUvToCharacter();
            DrawSendNormalsToCharacter();
            if (saveTwoColumns) GUILayout.EndHorizontal();
            // By Claude (0.50.143): the only place with these buttons; say they are not an "apply".
            GUILayout.Label(KKAPI.Studio.StudioAPI.InsideStudio
                ? "UV and normal edits are saved with the project as you work. Send them only when you want them on the character after closing the project, then save the Studio scene."
                : "UV and normal edits are saved with the project as you work. Send them only when you want them on the character after closing the project, then save the character card.", theme.MeshDetail);
            GUILayout.EndVertical();
        }

        // Tiles: Save project, Export PNG (with the chosen options) and Send to Material Editor.
        private void DrawSaveTiles(UiTheme theme)
        {
            bool before = GUI.enabled;
            GUILayout.BeginHorizontal();
            if (SaveTile(theme, theme.IconSave, SaveAccent, "Save project", SaveStatusText(), !BakeDecisionPending,
                BakeDecisionPending ? FinishBakeFirst : "Save this project's textures, layers, UV edits and painted normals, including edits made before swapping garments. Lit while there are unsaved changes.",
                ProjectOpen && ProjectDirty))
                RunProjectCommand(SaveFromButton);
            string reason; bool exportReady = ExportReady(out reason);
            if (SaveTile(theme, theme.IconExport, ExportAccent, "Export PNG", ExportTileText(), before && exportReady,
                "Create the PNG chosen in the Export card below (which textures and what to export). " + reason, false))
                RunExport();
            bool sendReady = SendReady();
            if (SaveTile(theme, theme.IconMaterialSend, SendAccent, "Material Editor", SendTileText(), before && sendReady,
                "Send the textures chosen in the Material Editor card below to their real material slots. You review the list before anything is sent. " +
                "Save your card, outfit or Studio scene afterwards to keep them. Meshes that share a slot send one image together. Your project keeps its layers.", false))
                RunProjectCommand(delegate { ReviewMaterialEditorSend(sendScope); });
            GUILayout.EndHorizontal();
            GUI.enabled = before;
        }

        private bool SaveTile(UiTheme theme, Texture2D icon, Color accent, string name, string detail, bool enabled, string tip, bool lit)
        {
            bool before = GUI.enabled;
            GUI.enabled = before && enabled;
            Rect tile = GUILayoutUtility.GetRect(60, 58, GUILayout.ExpandWidth(true));
            tile.x += 2; tile.width -= 4;
            bool clicked = GUI.Button(tile, new GUIContent("", tip), GUIStyle.none);
            if (OptionHighlight.On) OptionHighlight.Seen(name, tile); // By Claude (0.50.283)
            if (Event.current.type == EventType.Repaint)
            {
                theme.ToolTile(accent, lit).Draw(tile, tile.Contains(Event.current.mousePosition) && GUI.enabled, false, false, false);
                Color color = GUI.color;
                GUI.color = GUI.enabled ? Color.white : new Color(1, 1, 1, .45f);
                if (icon) GUI.DrawTexture(new Rect(tile.center.x - 11, tile.y + 5, 22, 22), icon, ScaleMode.ScaleToFit);
                GUI.color = color;
                ScaledWindowControls.Label(new Rect(tile.x, tile.y + 28, tile.width, 14), name, ToolTileLabel(false, accent));
                ScaledWindowControls.Label(new Rect(tile.x, tile.y + 42, tile.width, 12), detail, ToolTileKey);
            }
            GUI.enabled = before;
            return clicked && enabled;
        }

        private void DrawSaveCard(UiTheme theme)
        {
            GUILayout.BeginVertical(theme.ToolCard(1, SaveAccent));
            // By Claude (0.50.143): the Save project tile above saves and shows the status.
            GUILayout.Label("Save", theme.ToolTitle(SaveAccent));
            GUILayout.Label(SaveSummary(), theme.MeshDetail);
            GUILayout.BeginHorizontal();
            bool before = GUI.enabled;
            GUI.enabled = before && Empty2DViewMessage == null && !BakeDecisionPending;
            if (GUILayout.Button(new GUIContent(" Add saved layers", "Add saved layers to the texture currently shown in 2D. Choose a material first when the view is empty."), theme.ToolChip(SaveAccent), GUILayout.ExpandWidth(false)))
                Attempt(OpenProject);
            GUI.enabled = before;
            showFiles = GUILayout.Toggle(showFiles, new GUIContent(" Show saved paths", showFiles ? theme.IconChipOn : theme.IconChipOff, "Show where the most recent texture-edit file and exported image were saved."), theme.ToolChip(SaveAccent), GUILayout.ExpandWidth(false));
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            if (showFiles)
            {
                GUILayout.Label(string.IsNullOrEmpty(projectPath) ? "Project: not saved yet" : "Project: " + projectPath, theme.MeshDetail);
                GUILayout.Label(string.IsNullOrEmpty(lastExport) ? "Export: nothing exported yet" : "Export: " + lastExport, theme.MeshDetail);
            }
            GUILayout.EndVertical();
        }

        private void SaveFromButton()
        {
            if (sendOnSave) ClearSuccessToast();
            SaveCurrentProject();
            if (!sendOnSave) return;
            if (!HasMaterialEditorApi) { Message("Project saved. Material Editor can't receive textures, so nothing was sent."); return; }
            var plan = PlanMaterialEditorSend(SendChanged);
            if (plan.Slots.Count == 0) { Message("Project saved. No texture changed since it was last sent to Material Editor."); return; }
            ReviewMaterialEditorSend(SendChanged);
        }

        private string SaveStatusText()
        {
            if (!ProjectOpen) return "no project open";
            if (ProjectDirty) return "unsaved changes";
            if (lastProjectSaveTime < 0) return "nothing to save";
            return "saved " + Ago(Time.realtimeSinceStartup - lastProjectSaveTime);
        }

        private static string Ago(float seconds)
        {
            if (seconds < 60) return "just now";
            if (seconds < 3600) { int m = Mathf.FloorToInt(seconds / 60); return m + " min ago"; }
            int h = Mathf.FloorToInt(seconds / 3600); return h + (h == 1 ? " hour ago" : " hours ago");
        }

        private string SaveSummary()
        {
            if (document == null) return "";
            string what = mode == OverlayMode ? OverlayLabel(overlayType) : Modes[mode];
            string where = MultiMeshPainting ? multiTargets.Count + (multiTargets.Count == 1 ? " checked mesh" : " checked meshes") : target ? target.name : "";
            int layers = document.Layers.Count;
            return where + "  ·  " + what + (document.Companion != null ? " + overtex1" : "") + "  ·  " + layers + (layers == 1 ? " layer" : " layers");
        }

        // 0 new, 1 warning, 2 good, 3 neutral.
        private GUIStyle SaveStatusStyle(int kind)
        {
            if (saveStatusGood == null)
            {
                saveStatusGood = new GUIStyle(GUI.skin.label) { wordWrap = false, alignment = TextAnchor.MiddleRight };
                saveStatusGood.fontSize = Mathf.Max(10, (GUI.skin.label.fontSize > 0 ? GUI.skin.label.fontSize : 13) - 2);
                saveStatusWarn = new GUIStyle(saveStatusGood); saveStatusNew = new GUIStyle(saveStatusGood); saveStatusOld = new GUIStyle(saveStatusGood);
                saveStatusGood.normal.textColor = new Color(127 / 255f, 224 / 255f, 166 / 255f);
                saveStatusWarn.normal.textColor = new Color(239 / 255f, 176 / 255f, 79 / 255f);
                saveStatusNew.normal.textColor = new Color(159 / 255f, 176 / 255f, 216 / 255f);
                saveStatusOld.normal.textColor = new Color(.6f, .65f, .72f);
            }
            return kind == 1 ? saveStatusWarn : kind == 2 ? saveStatusGood : kind == 0 ? saveStatusNew : saveStatusOld;
        }

        // ---- Export ----
        private static readonly GUIContent[] ExportWhatContent = {
            new GUIContent("Finished texture", "The finished image: the base texture with every visible layer, ready to apply yourself."),
            new GUIContent("Layers only", "Only the painted layers of the texture shown in 2D, on a transparent background (an overlay PNG). Soft strokes keep their soft edges. Always the current texture.")
        };

        private void DrawExportCard(UiTheme theme)
        {
            bool before = GUI.enabled;
            int count = LoadedExportCount;
            // Choices change the card's rows, so they apply at the next layout pass.
            if (Event.current.type == EventType.Layout)
            {
                if (pendingExportWhat >= 0) { exportWhat = pendingExportWhat; if (exportWhat == 1) { exportWhich = 0; CloseExportChecklist(); } pendingExportWhat = -1; }
                if (pendingExportWhich >= 0 && exportWhat == 0)
                {
                    exportWhich = pendingExportWhich;
                    if (exportWhich == 1) RunProjectCommand(OpenExportChecklist); else CloseExportChecklist();
                }
                pendingExportWhich = -1;
            }
            GUILayout.BeginVertical(theme.ToolCard(1, ExportAccent));
            GUILayout.Label("Export", theme.ToolTitle(ExportAccent));
            if (saveTwoColumns) { GUILayout.BeginHorizontal(); GUILayout.BeginVertical(GUILayout.MinWidth(Mathf.Floor((saveWidth - 40) / 2)), GUILayout.ExpandWidth(true)); }
            GUILayout.Label("Which textures", theme.MeshDetail);
            GUI.enabled = before && exportWhat == 0;
            int which = GUILayout.Toolbar(exportWhat == 0 ? exportWhich : 0, new[] {
                new GUIContent("Current", "The texture shown in 2D, with its linked overtex1 image when there is one."),
                new GUIContent("Choose…", "Pick individual PNGs from the textures loaded for equipped items (hidden but equipped items count)."),
                new GUIContent("All (" + count + ")", "Every loaded project texture on equipped items. Each shared image is exported once. Your editable layers still need a project save.") });
            GUI.enabled = before;
            if (exportWhat == 0 && which != exportWhich) pendingExportWhich = which;
            if (saveTwoColumns) { GUILayout.EndVertical(); GUILayout.Space(10); GUILayout.BeginVertical(GUILayout.MinWidth(Mathf.Floor((saveWidth - 40) / 2)), GUILayout.ExpandWidth(true)); }
            GUILayout.Label("What to export", theme.MeshDetail);
            int what = GUILayout.Toolbar(exportWhat, ExportWhatContent);
            if (what != exportWhat) pendingExportWhat = what;
            if (saveTwoColumns) { GUILayout.EndVertical(); GUILayout.EndHorizontal(); }
            if (exportWhat == 0 && exportWhich == 1 && exportChecklist != null) DrawExportChoices(theme, count);
            string reason; bool ready = ExportReady(out reason);
            if (!saveTilesShown) // By Claude (0.50.143): otherwise the Export PNG tile runs it
            {
                GUI.enabled = before && ready;
                if (GUILayout.Button(new GUIContent(ExportButtonText(), reason), theme.PendingWrappedButton)) RunExport();
                GUI.enabled = before;
            }
            GUILayout.Label(reason, theme.MeshDetail);
            if (!string.IsNullOrEmpty(lastExport))
            {
                GUILayout.BeginHorizontal();
                if (GUILayout.Button(new GUIContent(" Open export folder", "Open the folder of the most recent exported PNG."), theme.ToolChip(ExportAccent), GUILayout.ExpandWidth(false))) Attempt(OpenExportFolder);
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
            }
            GUILayout.EndVertical();
        }

        private string ExportButtonText()
        {
            if (exportWhat == 1) return "Export layers as PNG";
            if (exportWhich == 1) return "Export selected (" + checkedExportKeys.Count + ")";
            if (exportWhich == 2) return "Export all (" + LoadedExportCount + ")";
            return "Export PNG";
        }

        // By Claude (0.50.143): the tile shows both Export choices.
        private string ExportTileText()
        {
            return ExportTileSummary(exportWhat, exportWhich, checkedExportKeys.Count, LoadedExportCount);
        }

        internal static string ExportTileSummary(int what, int which, int chosen, int loaded)
        {
            if (what == 1) return "layers only · current";
            return (which == 1 ? chosen + " chosen" : which == 2 ? "all " + loaded + " loaded" : "current") + " · finished";
        }

        // Whether the chosen export can run now, and a plain sentence about it.
        private bool ExportReady(out string reason)
        {
            if (exportWhat == 1) return LayerOverlayReady(out reason);
            if (exportWhich == 1)
            {
                reason = "Write only the checked images. If filenames already exist, you can keep both, replace, or cancel.";
                return exportChecklist != null && checkedExportKeys.Count > 0;
            }
            if (exportWhich == 2)
            {
                reason = "Every loaded texture on equipped items; each shared image once. Your editable layers still need Save project.";
                return LoadedExportCount > 0;
            }
            reason = mode == ClothingMaskMode ? ColorMaskExportHint : "Creates the finished PNG of the texture shown in 2D to apply yourself (with its linked overtex1 image).";
            return HasCurrentExport;
        }

        private bool LayerOverlayReady(out string reason)
        {
            if (Busy || gesture || (document != null && document.InStroke)) { reason = "Finish the current stroke before exporting an overlay."; return false; }
            if (document == null || !HasCurrentExport) { reason = "Show a texture from an equipped item in 2D to export its painted layers."; return false; }
            if (document.IsNormalMap) { reason = "Normal maps store direction in alpha, not transparency. Choose Finished texture to keep their normal data."; return false; }
            var state = document.CheckLayerOverlay();
            if (state == TexturePaintDocument.OverlayContent.Ready) { reason = "Overlay PNG · visible layers only, on a transparent background."; return true; }
            reason = state == TexturePaintDocument.OverlayContent.Checking ? "Checking visible layers for paint…" : "Paint some color on a visible layer first. Transparency edits alone leave the overlay empty.";
            return false;
        }

        private void RunExport()
        {
            ClearSuccessToast();
            if (exportWhat == 1) { RunProjectCommand(RequestLayerOverlayExport); return; }
            if (exportWhich == 1)
            {
                if (exportChecklist == null) return;
                var chosen = exportChecklist.FindAll(i => checkedExportKeys.Contains(i.Key));
                RunProjectCommand(delegate { RequestProjectExport(chosen); });
                return;
            }
            if (exportWhich == 2) { RunProjectCommand(delegate { RequestProjectExport(ListLoadedExports()); }); return; }
            RunProjectCommand(delegate { RequestProjectExport(ListCurrentExports()); });
        }

        // The checklist of loaded PNGs for "Choose…" (refreshed when the equipped items change).
        private void DrawExportChoices(UiTheme theme, int count)
        {
            if (Event.current.type == EventType.Layout && (checklistWardrobe != wardrobeFingerprint || count != exportChecklist.Count))
            {
                exportChecklist = ListLoadedExports();
                checklistWardrobe = wardrobeFingerprint;
                var loadedKeys = new HashSet<string>();
                foreach (var item in exportChecklist) loadedKeys.Add(item.Key);
                checkedExportKeys.IntersectWith(loadedKeys);
            }
            GUILayout.BeginVertical(theme.ToolCard(2, ExportAccent));
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent("Select all", "Check every image in this list."))) foreach (var item in exportChecklist) checkedExportKeys.Add(item.Key);
            if (GUILayout.Button(new GUIContent("Select none", "Clear the export selection."))) checkedExportKeys.Clear();
            GUILayout.EndHorizontal();
            string garment = null, material = null;
            foreach (var item in exportChecklist)
            {
                if (garment != item.Garment) { garment = item.Garment; material = null; GUILayout.Label(garment, theme.Heading); }
                if (material != item.Material) { material = item.Material; GUILayout.Label(material, theme.TargetLabel); }
                bool check = checkedExportKeys.Contains(item.Key);
                bool next = GUILayout.Toggle(check, new GUIContent(item.Label, "Include this image in the export."));
                if (check != next) { if (next) checkedExportKeys.Add(item.Key); else checkedExportKeys.Remove(item.Key); }
            }
            GUILayout.EndVertical();
        }

        // ---- Material Editor ----
        private void DrawSendCard(UiTheme theme)
        {
            bool before = GUI.enabled;
            GUILayout.BeginVertical(theme.ToolCard(1, SendAccent));
            GUILayout.BeginHorizontal();
            GUILayout.Label("Material Editor", theme.ToolTitle(SendAccent));
            GUILayout.FlexibleSpace();
            if (lastMaterialEditorSendTime >= 0)
                GUILayout.Label(new GUIContent("sent " + Ago(Time.realtimeSinceStartup - lastMaterialEditorSendTime), "When you last sent textures to Material Editor in this game session."), SaveStatusStyle(3));
            GUILayout.EndHorizontal();
            if (!HasMaterialEditorApi)
            {
                GUILayout.Label("This version of Material Editor can't receive textures.", theme.MeshDetail);
                GUILayout.EndVertical();
                return;
            }
            if (Event.current.type == EventType.Layout) RefreshSendPreview();
            int shownScope = Array.IndexOf(SendScopeOrder, sendScope); if (shownScope < 0) shownScope = 0;
            var sendChoices = new[] {
                new GUIContent((MultiMeshPainting ? "Selected meshes" : "This mesh") + " (" + sendCounts[SendSelected] + ")", MultiMeshPainting
                    ? "Send only the textures of the meshes checked for multi-mesh painting." : "Send only the textures of the mesh you are painting (with its linked overtex1)."),
                new GUIContent("This garment (" + sendCounts[SendGarment] + ")", MultiMeshPainting
                    ? "Send every painted texture of the garments the checked meshes belong to, including their other meshes (a garment can be made of several meshes)."
                    : "Send every painted texture of the garment this mesh belongs to, including its other meshes (a garment can be made of several meshes)."),
                new GUIContent("Changed (" + sendCounts[SendChanged] + ")", "Send only the textures painted since they were last sent, and ones never sent. The quickest way to refresh Material Editor after touching up a few pieces."),
                new GUIContent("All edited (" + sendCounts[SendAll] + ")", "Send every painted texture on equipped items, including hidden items (as before).") };
            // Two rows of two so the labels fit the half-width card.
            int picked = -1;
            for (int row = 0; row < 2; row++)
            {
                int current = shownScope / 2 == row ? shownScope % 2 : -1;
                int choice = GUILayout.Toolbar(current, new[] { sendChoices[row * 2], sendChoices[row * 2 + 1] });
                if (choice >= 0 && choice != current) picked = row * 2 + choice;
            }
            if (picked >= 0 && SendScopeOrder[picked] != sendScope) { sendScope = SendScopeOrder[picked]; sendPreviewDue = 0; }
            if (sendRows.Count > 0)
            {
                GUILayout.BeginVertical(theme.ToolCard(2, SendAccent));
                foreach (var row in sendRows)
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(row.Label, theme.MeshDetail, GUILayout.ExpandWidth(true));
                    GUILayout.Label(new GUIContent(SendStatusName(row.Status), SendStatusHelp(row.Status)), SaveStatusStyle(row.Status == 1 ? 1 : row.Status == 2 ? 2 : row.Status == 0 ? 0 : 3), GUILayout.ExpandWidth(false));
                    GUILayout.EndHorizontal();
                }
                if (sendRowsMore > 0) GUILayout.Label("and " + sendRowsMore + " more", theme.MeshDetail);
                GUILayout.EndVertical();
            }
            if (!string.IsNullOrEmpty(sendPreviewNote)) GUILayout.Label(sendPreviewNote, theme.MeshDetail);
            int count = sendCounts[sendScope];
            if (!saveTilesShown) // By Claude (0.50.143): otherwise the Material Editor tile sends
            {
                GUI.enabled = before && SendReady();
                if (GUILayout.Button(new GUIContent("Send " + count + (count == 1 ? " texture" : " textures"),
                    "Review the list, then send the finished images to their real material slots. Save your card, outfit or Studio scene afterwards to keep them. Meshes that share a slot send one image together. Your project keeps its layers."), theme.PendingWrappedButton))
                    RunProjectCommand(delegate { ReviewMaterialEditorSend(sendScope); });
                GUI.enabled = before;
            }
            GUILayout.BeginHorizontal();
            sendOnSave = GUILayout.Toggle(sendOnSave, new GUIContent(" Send when saving", sendOnSave ? theme.IconChipOn : theme.IconChipOff,
                "After Save project, also send the textures changed since their last send. You still review the list before anything is sent. Starts off each game session."), theme.ToolChip(SendAccent), GUILayout.ExpandWidth(false));
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();
        }

        private bool SendReady()
        {
            return HasMaterialEditorApi && ProjectOpen && LoadedExportCount > 0 && !Busy && !gesture && sendCounts[sendScope] > 0;
        }

        // By Claude (0.50.143): the tile shows the count and the chosen Material Editor scope.
        private string SendTileText()
        {
            return SendTileSummary(sendCounts[sendScope], sendScope, MultiMeshPainting);
        }

        internal static string SendTileSummary(int count, int scope, bool multi)
        {
            if (count == 0) return "nothing to send";
            string scopeName = scope == SendSelected ? (multi ? "selected meshes" : "this mesh") : scope == SendGarment ? "this garment" : scope == SendChanged ? "changed" : "all edited";
            return count + (count == 1 ? " texture" : " textures") + " · " + scopeName;
        }

        internal static string SendRowLabel(string first, int meshes)
        { return meshes > 1 ? first + "  ·  " + meshes + " meshes" : first; }

        // The most urgent status of the meshes sharing one texture: changed, never sent, sent before, up to date.
        internal static int SendRowStatus(IList<int> statuses)
        {
            foreach (int wanted in new[] { 1, 0, 3 }) if (statuses.Contains(wanted)) return wanted;
            return statuses.Count > 0 ? statuses[0] : 2;
        }

        private static string SendStatusName(int status)
        { return status == 0 ? "never sent" : status == 1 ? "changed since sent" : status == 2 ? "up to date" : "sent before"; }

        private static string SendStatusHelp(int status)
        {
            return status == 0 ? "This texture hasn't been sent to Material Editor yet."
                : status == 1 ? "Painted since it was last sent. Send it again to update Material Editor."
                : status == 2 ? "Material Editor already has this version."
                : "Sent in an earlier game session. It counts as changed, so Changed sends it again to be sure.";
        }

        // Rebuilt about once a second while the card is shown (Layout events only, so the
        // rows stay the same for the whole frame).
        private void RefreshSendPreview()
        {
            float now = Time.realtimeSinceStartup;
            if (Busy || gesture || (now < sendPreviewDue && sendPreviewScope == sendScope)) return;
            sendPreviewDue = now + 1f; sendPreviewScope = sendScope;
            sendRows.Clear(); sendRowsMore = 0; sendPreviewNote = null;
            for (int i = 0; i < sendCounts.Length; i++) sendCounts[i] = 0;
            if (!ProjectOpen || LoadedExportCount == 0) { sendPreviewNote = "Paint a texture on an equipped item to make it available to send."; return; }
            SendPlan all;
            try { all = PlanAllMaterialEditorSends(); }
            catch (Exception ex) { sendPreviewNote = ex.Message; return; }
            for (int scope = 0; scope < sendCounts.Length; scope++) sendCounts[scope] = FilterSendPlan(all, scope).Slots.Count;
            var shown = FilterSendPlan(all, sendScope);
            // By Claude (0.50.143): one row per texture sent (a material slot). Meshes sharing it
            // were listed once each and looked like duplicates; the row now counts them.
            foreach (var slotEntry in shown.Slots.Values)
            {
                var seen = new HashSet<string>(); var statuses = new List<int>(); string label = null;
                foreach (var member in slotEntry.Members)
                {
                    if (!seen.Add(member.ReceiptKey)) continue;
                    if (label == null) label = member.Texture.Info.Mesh + "  ·  " + (member.Image.Linked ? "overtex1" : member.Image.Label);
                    statuses.Add(MaterialEditorSendStatus(member));
                }
                if (label == null) continue;
                if (sendRows.Count >= 8) { sendRowsMore++; continue; }
                sendRows.Add(new SendRow { Label = SendRowLabel(label, seen.Count), Status = SendRowStatus(statuses) });
            }
            string skipped = sendScope == SendAll ? SendSkipped(all) : "";
            if (shown.Slots.Count == 0)
                sendPreviewNote = sendScope == SendChanged ? "Nothing changed since the last send." :
                    sendScope == SendSelected ? (MultiMeshPainting ? "The checked meshes have no painted textures to send." : "This mesh has no painted texture to send.") + skipped :
                    sendScope == SendGarment ? (MultiMeshPainting ? "The garments of the checked meshes have no painted textures to send." : "This garment has no painted texture to send.") + skipped :
                    "No painted textures on equipped items can be sent." + skipped;
            else if (skipped.Length > 0) sendPreviewNote = skipped.Trim();
        }

        // A plan for one choice: whole material slots (meshes that share a slot always go
        // together, so a shared image keeps every mesh's paint).
        private SendPlan PlanMaterialEditorSend(int scope)
        { return FilterSendPlan(PlanAllMaterialEditorSends(), scope); }

        private SendPlan FilterSendPlan(SendPlan all, int scope)
        {
            var plan = new SendPlan { Project = all.Project, Coordinate = all.Coordinate, Scope = scope, BodyMasksSkipped = all.BodyMasksSkipped };
            if (scope == SendAll) { plan.Maker = all.Maker; plan.Missing = all.Missing; }
            HashSet<Transform> garments = scope == SendGarment ? SelectedGarmentRoots() : null;
            foreach (var pair in all.Slots)
            {
                if (scope != SendAll && !SendSlotInScope(pair.Value, scope, garments)) continue;
                plan.Slots.Add(pair.Key, pair.Value);
                if (pair.Value.Existing) plan.Replaced++;
            }
            return plan;
        }

        private bool SendSlotInScope(SendSlot slotGroup, int scope, HashSet<Transform> garments)
        {
            foreach (var member in slotGroup.Members)
            {
                if (scope == SendGarment) { if (MemberInGarments(member, garments)) return true; continue; }
                if (scope == SendChanged && MaterialEditorSendStatus(member) != 2) return true;
                if (scope == SendSelected && IsSelectedPaintPiece(member.Texture.Edit.Renderer, member.Texture.Edit.Slot)) return true;
            }
            return false;
        }

        // Kept apart (not inlined) so the rest of the send logic also runs in offline tests.
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private bool MemberInGarments(SendMember member, HashSet<Transform> garments)
        {
            var owner = ProjectOwner(member.Texture.Edit.Renderer);
            return owner != null && owner.Root && garments.Contains(owner.Root);
        }

        // By Claude (0.44.1): the garments (equipped items) of the painted mesh, or of every
        // checked mesh in multi-mesh painting. A garment can be made of several meshes.
        private HashSet<Transform> SelectedGarmentRoots()
        {
            var roots = new HashSet<Transform>();
            if (!MultiMeshPainting)
            {
                var owner = ProjectOwner(target);
                if (owner != null && owner.Root) roots.Add(owner.Root);
            }
            else foreach (var item in multiTargets)
            {
                var owner = ProjectOwner(item.Renderer);
                if (owner != null && owner.Root) roots.Add(owner.Root);
            }
            return roots;
        }

        private bool IsSelectedPaintPiece(Renderer piece, int pieceSlot)
        {
            if (!piece) return false;
            if (!MultiMeshPainting) return piece == target && pieceSlot == slot;
            foreach (var item in multiTargets) if (item.Renderer == piece && item.Slot == pieceSlot) return true;
            return false;
        }

        // 0 never sent, 1 changed since sent, 2 up to date, 3 sent in an earlier session.
        // The Undo position of the painted texture identifies its content: any paint or layer
        // change adds a step; Undo back to the sent state counts as up to date again. A linked
        // overtex1 image shares the history of its main texture.
        private int MaterialEditorSendStatus(SendMember member)
        {
            var owner = member.Texture.Edit.Document;
            object[] sent;
            if (sentUndoStates.TryGetValue(member.ReceiptKey, out sent) && sent[0] == (object)activeProject)
                return sent[1] == (object)owner && ReferenceEquals(sent[2], owner.UndoToken) ? 2 : 1;
            return TextureProjectStore.SentImage(activeProject, member.ReceiptKey) == null ? 0 : 3;
        }

        private void NoteMaterialEditorSent(SendMember member)
        {
            RememberSentUndoState(member);
            lastMaterialEditorSendTime = Time.realtimeSinceStartup;
            sendPreviewDue = 0;
        }

        private void RememberSentUndoState(SendMember member)
        {
            var owner = member.Texture.Edit.Document;
            sentUndoStates[member.ReceiptKey] = new object[] { activeProject, owner, owner.UndoToken };
        }

        // ---- Edges and seams ----
        private void DrawEdgesCard(UiTheme theme)
        {
            GUILayout.BeginVertical(theme.ToolCard(1, EdgesAccent));
            GUILayout.Label("Edges and seams", theme.ToolTitle(EdgesAccent));
            if (mode == ClothingMaskMode)
                GUILayout.Label("Edge padding is off for this mask. Other pieces can use the same texture space.", theme.MeshDetail);
            else
            {
                GUILayout.BeginHorizontal();
                bool paddingNext = GUILayout.Toggle(exportPadding, new GUIContent(" Pad texture edges", exportPadding ? theme.IconChipOn : theme.IconChipOff,
                    "Fill tiny gaps beside UV edges in the GPU preview, PNG and Material Editor sends. The width below controls how far the color extends. UVs that extend beyond a clamped image can still receive padding along their in-image edges."), theme.ToolChip(EdgesAccent), GUILayout.ExpandWidth(false));
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
                if (paddingNext != exportPadding) { exportPadding = paddingNext; InvalidateGpuSeams(); ReleaseGpuTargets(); }
                // By Claude (0.44.2): width and which meshes pad, replacing UV seam protection.
                bool before = GUI.enabled;
                GUI.enabled = before && exportPadding;
                GUILayout.Label("Padding width", theme.MeshDetail);
                int shownWidth = Array.IndexOf(PaddingWidths, paddingWidth); if (shownWidth < 0) shownWidth = 2;
                int pickedWidth = GUILayout.Toolbar(shownWidth, PaddingWidthContent);
                bool padAll = PaddingChip(theme, padAllMeshes, "Pad every mesh using this texture",
                    "Other meshes on this character that share the texture can supply color to nearby padding, even when hidden. Turn this off to use just the painted or checked meshes as sources.");
                bool otherUvs = PaddingChip(theme, keepOtherUvSets, "Keep other UV sets clear",
                    "Protect areas used by other UV sets. The edge of the UV set you are painting has priority on its own slot and, when allowed, across meshes in the same garment.");
                bool protect = PaddingChip(theme, protectSameGarmentUvs, "Protect other meshes in this garment",
                    "When enabled, padding avoids pixels sampled by unchecked meshes on this garment or accessory. Checked pieces sharing one texture pad their edges together. When disabled, paint can extend into overlapping areas used by unchecked pieces.");
                GUI.enabled = before;
                if (PaddingWidths[pickedWidth] != paddingWidth || padAll != padAllMeshes || otherUvs != keepOtherUvSets || protect != protectSameGarmentUvs)
                {
                    paddingWidth = PaddingWidths[pickedWidth]; padAllMeshes = padAll; keepOtherUvSets = otherUvs;
                    protectSameGarmentUvs = protect;
                    InvalidateGpuSeams(); ReleaseGpuTargets();
                }
                if (!string.IsNullOrEmpty(gpuSeamNote)) GUILayout.Label(gpuSeamNote, SaveStatusStyle(2));
                string overlayNote = OverlayPaddingNote();
                if (overlayNote != null) GUILayout.Label(overlayNote, theme.MeshDetail);
                GUILayout.Label("Fills gaps around UV edges in the GPU preview, PNG and Material Editor sends. Your layers stay unchanged.", theme.MeshDetail);
            }
            GUILayout.EndVertical();
        }

        private static readonly int[] PaddingWidths = { 2, 4, 8, 16 };
        private static readonly GUIContent[] PaddingWidthContent = {
            new GUIContent("2 px", "Thin padding, as before 0.44.2. Seams can show again when the garment is seen from a distance."),
            new GUIContent("4 px", "A little wider than before."),
            new GUIContent("8 px", "Recommended: hides seams also when the game shows the garment from a distance (with smaller versions of the texture)."),
            new GUIContent("16 px", "The widest. Building it can use about 20 MB more memory on large textures while you edit.")
        };

        private bool PaddingChip(UiTheme theme, bool value, string text, string tip)
        {
            GUILayout.BeginHorizontal();
            bool next = GUILayout.Toggle(value, new GUIContent(" " + text, value ? theme.IconChipOn : theme.IconChipOff, tip), theme.ToolChip(EdgesAccent), GUILayout.ExpandWidth(false));
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            return next;
        }

        // ---- Memory ----
        // By Claude (0.44.4): two memory bars, each with what it measures: the graphics-card
        // memory GPU painting uses (with its allowance, adjustable here as in the Engine card)
        // and the computer's memory (RAM), which is what the low-memory warning is about.
        private void DrawMemoryCard(UiTheme theme)
        {
            GUILayout.BeginVertical(theme.ToolCard(1, MemoryAccent));
            if (Event.current.type == EventType.Layout && Time.realtimeSinceStartup >= memoryBarDue)
            {
                memoryBarDue = Time.realtimeSinceStartup + 1f;
                memoryUsedMiB = (float)(GpuWorkspaceBytes() / (1024.0 * 1024.0));
                memoryAllowedMiB = Mathf.Max(1, PaintMemoryPreferences.MiB);
            }
            if (GUILayout.Button(new GUIContent((garmentMemoryExpanded ? "▼  " : "▶  ") + "Memory use",
                "Click for the estimated RAM and graphics memory of your texture edits."), theme.ToolTitle(MemoryAccent)))
                garmentMemoryExpanded = !garmentMemoryExpanded;

            // Graphics card
            float gpuShare = Mathf.Clamp01(memoryUsedMiB / memoryAllowedMiB);
            GUILayout.Label(new GUIContent("Graphics card (painting): " + Mathf.CeilToInt(memoryUsedMiB) + " / " + Mathf.RoundToInt(memoryAllowedMiB) + " MiB",
                "Graphics memory GPU painting uses now, out of its allowance. Textures that would need more than the allowance paint on the CPU instead (same result, slower)."), theme.MeshDetail);
            MemoryBar(gpuShare, gpuShare > .85f ? SaveAccent : MemoryAccent);
            GUILayout.BeginHorizontal();
            GUILayout.Label(new GUIContent("Allowance", "How much graphics memory GPU painting may use, shared with the game and other mods. A larger allowance lets bigger or more textures paint on the GPU. Saved for the next game session. The same setting as in Painting engine (Paint tools)."), theme.MeshDetail, GUILayout.ExpandWidth(false));
            int memory = (int)PaintSliderTrack(PaintMemoryPreferences.MiB, 64, Math.Max(4096, SystemInfo.graphicsMemorySize), theme);
            if (memory != PaintMemoryPreferences.MiB) { PaintMemoryPreferences.Set(memory); memoryBarDue = 0; }
            if (GUILayout.Button(new GUIContent("Automatic", "Use 25% of reported graphics memory, capped at 4096 MiB; 512 MiB when unknown."), GUILayout.ExpandWidth(false)))
            { PaintMemoryPreferences.Set(0); memoryBarDue = 0; }
            GUILayout.EndHorizontal();

            // Computer memory
            GUILayout.Space(4);
            if (memoryRead && memoryReading.MemoryLoad >= 0)
            {
                int load = memoryReading.MemoryLoad;
                GUILayout.Label(new GUIContent("Computer memory (RAM): " + load + "% used, " + MemoryGuard.Gb(memoryReading.PhysicalLeft) + " free",
                    "Memory of the whole computer: the game and every other open program. When it is almost full (" + MemoryGuard.MemoryLoadWarnPercent + "% or more) you are asked to save; closing other programs (browsers especially) frees memory. Checked every 10 seconds."),
                    memoryLow ? SaveStatusStyle(1) : theme.MeshDetail);
                MemoryBar(load / 100f, load >= MemoryGuard.MemoryLoadWarnPercent ? new Color(1, .3f, .35f) : load >= 85 ? SaveAccent : MemoryAccent);
            }
            else GUILayout.Label("Computer memory (RAM): checking…", theme.MeshDetail);
            if (garmentMemoryExpanded || memoryLow) DrawGameMemory(theme); // By Claude (0.43.19): the warning, under the RAM bar
            if (garmentMemoryExpanded) DrawGarmentMemoryUsage(theme);
            GUILayout.EndVertical();
        }

        private void MemoryBar(float share, Color fill)
        {
            Rect bar = GUILayoutUtility.GetRect(10, 6, GUILayout.ExpandWidth(true));
            if (Event.current.type != EventType.Repaint) return;
            Color before = GUI.color;
            GUI.color = new Color(.11f, .15f, .22f, 1); GUI.DrawTexture(bar, Texture2D.whiteTexture);
            GUI.color = fill; GUI.DrawTexture(new Rect(bar.x, bar.y, bar.width * Mathf.Clamp01(share), bar.height), Texture2D.whiteTexture);
            GUI.color = before;
        }
    }
}
