using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    // Project records supply the editing preview. Sending promotes the current
    // changes of one kind to character data without changing the project file.
    internal sealed partial class TexturePaintingPanel
    {
        private TextureProjectUvEdits projectUv;
        private bool projectUvUnreadable, projectUvDirty;
        private ClothingUvController projectPreviewOwner;
        private int projectPreviewToken, projectCoordinateRevision;
        private ProjectUvLayouts activeUvLayouts;
        private readonly List<UvProjectRecord> pendingProjectUvs = new List<UvProjectRecord>();
        private readonly Dictionary<string, UvProjectRecord> projectUvTouched = new Dictionary<string, UvProjectRecord>(StringComparer.Ordinal);
        private string inspectedUvNote = "";
        private GUIStyle meshSendStyle;
        private static readonly GUILayoutOption[] MeshSendSize = { GUILayout.Height(32) };
        private static readonly GUIContent SendUvLabel = new GUIContent("Send UV changes to character",
            "Keep this project's current UV edits on the character after closing the project. Save the character card or Studio scene to keep them for next time. Send again after further edits.");
        private static readonly GUIContent SendNormalsLabel = new GUIContent("Send normal changes to character",
            "Keep this project's current painted vertex normals on the character after closing the project. Save the character card or Studio scene to keep them for next time. Send again after further edits.");

        private ClothingUvController UvController { get { return character ? character.GetComponent<ClothingUvController>() : null; } }

        private sealed class ProjectUvLayouts
        {
            internal bool Reloading;
            private TextureProject toRead;
            private TextureProjectUvEdits edits;
            private string error;
            private readonly Dictionary<string, UvProjectRecord> records = new Dictionary<string, UvProjectRecord>(StringComparer.Ordinal);

            internal ProjectUvLayouts(TextureProject project) { toRead = project; }

            // Projects can have large sidecar files. The list only reads one if
            // an equipped texture cannot already be matched using the live UVs.
            private void Read()
            {
                if (edits != null) return;
                try { edits = TextureProjectUvStore.Read(toRead); }
                catch (Exception ex) { edits = new TextureProjectUvEdits(); error = ex.Message; }
                toRead = null;
                foreach (var record in edits.Records) Remember(record);
            }

            internal TextureProjectUvEdits Edits { get { Read(); return edits; } }
            internal string Error { get { Read(); return error; } }

            internal void Remember(UvProjectRecord record)
            {
                if (IsProjectUvRecord(record)) records[record.Key] = record;
            }

            internal ProjectUvLayout For(ClothingUvController controller, Renderer piece, Mesh visible)
            {
                if (!controller) return null;
                Read();
                return records.Count == 0 ? null : controller.PreviewProjectUv(piece, visible, records);
            }
        }

        private static ProjectUvLayouts ReadProjectUvLayouts(TextureProject project)
        { return new ProjectUvLayouts(project); }

        private static bool IsProjectUvRecord(UvProjectRecord record)
        { return record.Key.EndsWith("|0", StringComparison.Ordinal) || record.Key.EndsWith("|1", StringComparison.Ordinal); }

        private bool StartProjectPreview()
        {
            if (!ReferenceEquals(projectPreviewOwner, null) || !character || studioItem != null || characterReloadPending)
                return false;
            var controller = UvController;
            if (!controller) return false;
            projectPreviewToken = controller.BeginProjectPreview();
            projectCoordinateRevision = controller.ProjectCoordinateRevision;
            projectPreviewOwner = controller;
            return true;
        }

        private string BeginProjectUv(ProjectUvLayouts layouts)
        {
            activeUvLayouts = ReadProjectUvLayouts(null);
            projectUv = layouts == null ? new TextureProjectUvEdits() : layouts.Edits;
            string error = layouts == null ? null : layouts.Error;
            projectUvUnreadable = error != null; projectUvDirty = false; projectUvTouched.Clear(); pendingProjectUvs.Clear();
            StartProjectPreview();
            var controller = projectPreviewOwner;
            if (error != null) return " UV and normal edits could not be read (" + error + ").";
            if (projectUv.Records.Count == 0) return "";
            int applied = 0, other = 0, missing = 0;
            bool appliedNormals = false;
            foreach (var record in projectUv.Records)
            {
                var state = controller ? controller.Check(record) : UvRecordState.Missing;
                if (state == UvRecordState.Ready)
                {
                    try
                    {
                        controller.ApplyRecord(record);
                        activeUvLayouts.Remember(record);
                        applied++;
                        appliedNormals |= record.Key.EndsWith("|N", StringComparison.Ordinal);
                    }
                    catch (Exception) { other++; }
                }
                else
                {
                    if (state == UvRecordState.Missing) missing++; else other++;
                    if (state == UvRecordState.Missing || state == UvRecordState.OtherMesh)
                        pendingProjectUvs.Add(record);
                }
            }
            if (applied != 0)
            {
                controller.RefreshMeshBindings();
                RefreshProjectMeshEdits();
            }
            if (appliedNormals) normalsVersion++;
            // By Claude (0.49.0): the records also hold painted normals.
            string note = applied == 0 ? "" : " Loaded " + applied + (applied == 1 ? " UV / normals edit." : " UV / normals edits.");
            if (other != 0) note += " " + other + (other == 1 ? " UV / normals edit was" : " UV / normals edits were") + " made for a different mesh (for example another uncensor) and not loaded.";
            if (missing != 0) note += " " + missing + (missing == 1 ? " UV / normals edit has" : " UV / normals edits have") + " no matching mesh equipped.";
            return note;
        }

        private void RefreshProjectMeshEdits()
        {
            ClearInspectionUvCaches(); ClearTextureGeometryCaches(); InvalidateGpuSeams(); ReleaseGpuTargets();
        }

        // Loading an outfit file into the current Uniform Type can reuse the same
        // project and renderer roots. Match its saved and unsaved records afresh.
        private bool ProjectCoordinateChanged
        {
            get { return projectPreviewOwner && projectPreviewOwner.ProjectCoordinateRevision != projectCoordinateRevision; }
        }

        private void QueueCurrentOutfitEdits()
        {
            pendingProjectUvs.RemoveAll(r => ClothingUvController.IsOutfitRecord(r.Key));
            foreach (var record in projectUv.Records)
                if (ClothingUvController.IsOutfitRecord(record.Key) && !projectUvTouched.ContainsKey(record.Key))
                    pendingProjectUvs.Add(record);
            foreach (var record in projectUvTouched.Values)
                if (ClothingUvController.IsOutfitRecord(record.Key))
                    pendingProjectUvs.Add(record);
            projectCoordinateRevision = projectPreviewOwner.ProjectCoordinateRevision;
        }

        // Restore the matching mesh preview before binding a saved texture that
        // depends on its layout, including garments put back on during editing.
        private void ApplyReturningProjectUvs()
        {
            var controller = projectPreviewOwner;
            if (!controller || !controller.HasProjectPreview(projectPreviewToken)) return;
            if (ProjectCoordinateChanged)
            {
                EndUvEditing();
                ClearProjectNormalState();
                QueueCurrentOutfitEdits();
            }
            if (pendingProjectUvs.Count == 0 || activeUvLayouts == null) return;
            bool applied = false, appliedNormals = false;
            for (int i = pendingProjectUvs.Count - 1; i >= 0; i--)
            {
                var record = pendingProjectUvs[i];
                if (controller.Check(record) != UvRecordState.Ready) continue;
                controller.ApplyRecord(record);
                activeUvLayouts.Remember(record);
                pendingProjectUvs.RemoveAt(i);
                applied = true;
                appliedNormals |= !IsProjectUvRecord(record);
            }
            if (applied)
            {
                controller.RefreshMeshBindings();
                RefreshProjectMeshEdits();
            }
            if (appliedNormals) normalsVersion++;
        }

        // Called from ClearProjectWork, before the project is forgotten.
        private void EndProjectUv()
        {
            if (projectUv == null) return;
            ClearProjectNormalState();
            if (projectPreviewOwner && projectPreviewOwner.EndProjectPreview(projectPreviewToken))
                RefreshProjectMeshEdits();
            projectPreviewOwner = null; projectPreviewToken = 0;
            projectUv = null; activeUvLayouts = null; projectUvUnreadable = false; projectUvDirty = false;
            projectUvTouched.Clear(); pendingProjectUvs.Clear();
        }

        // After a UV commit on one mesh channel.
        private void NoteProjectUvEdit(Renderer renderer, int channel)
        {
            if (!ProjectOpen || !renderer) return;
            NoteMeshEditAfterSend(false); // By Claude (0.50.141)
            NoteProjectMeshEdit(ClothingUvController.EditKey(character, renderer, channel), renderer.name);
        }

        // By Claude (0.49.0): after a vertex normals commit.
        private void NoteProjectNormalsEdit(Renderer renderer)
        {
            if (!ProjectOpen || !renderer) return;
            NoteMeshEditAfterSend(true); // By Claude (0.50.141)
            NoteProjectMeshEdit(ClothingUvController.EditKey(character, renderer, "N"), renderer.name + " (normals)");
        }

        private void NoteProjectMeshEdit(string key, string label)
        {
            var controller = projectPreviewOwner;
            if (key == null || !controller || !controller.HasProjectPreview(projectPreviewToken)) return;
            // The current coordinate can change before the project is saved.
            var record = new UvProjectRecord { Key = key, Label = label, Patch = controller.CurrentPatch(key) };
            projectUvTouched[key] = record;
            if (activeUvLayouts != null) activeUvLayouts.Remember(record);
            pendingProjectUvs.RemoveAll(pending => pending.Key == key);
            projectUvDirty = true;
        }

        // After the texture inventory saved successfully.
        private void SaveProjectUv()
        {
            if (!projectUvDirty || projectUv == null) return;
            if (projectUvUnreadable)
                throw new InvalidOperationException("Textures saved. The existing UV and normal edits file could not be read when the project opened.");
            var next = new TextureProjectUvEdits();
            var written = new HashSet<string>(StringComparer.Ordinal);
            foreach (var record in projectUv.Records)
            {
                UvProjectRecord touched;
                next.Records.Add(projectUvTouched.TryGetValue(record.Key, out touched) ? touched : record);
                written.Add(record.Key);
            }
            foreach (var pair in projectUvTouched)
                if (written.Add(pair.Key)) next.Records.Add(pair.Value);
            try
            {
                TextureProjectUvStore.Write(activeProject, next);
                projectUv = next; projectUvTouched.Clear(); projectUvDirty = false;
            }
            catch (Exception ex) { throw new InvalidOperationException("Textures saved. UV and normal edits could not be saved. " + ex.Message, ex); }
        }

        // Shown in Projects when a saved project is inspected.
        private void InspectProjectUv(ProjectUvLayouts layouts)
        {
            inspectedUvNote = ""; inspectedUvOther = 0;
            if (layouts.Error != null) { inspectedUvNote = "UV and normal edits could not be read. " + layouts.Error; return; }
            var saved = layouts.Edits;
            if (saved.Records.Count == 0) return;
            var controller = UvController;
            int ready = 0, other = 0, missing = 0;
            foreach (var record in saved.Records)
            {
                var state = controller ? controller.Check(record) : UvRecordState.Missing;
                if (state == UvRecordState.Ready) ready++; else if (state == UvRecordState.Missing) missing++; else other++;
            }
            inspectedUvNote = "UV and normal edits · " + ready + " of " + saved.Records.Count + " can be loaded";
            if (other != 0) inspectedUvNote += " · " + other + " made for a different mesh (for example another uncensor) will not be loaded";
            if (missing != 0) inspectedUvNote += " · " + missing + " without a matching equipped mesh";
            inspectedUvOther = other;
        }
        private int inspectedUvOther;

        private void DrawSendUvToCharacter() { DrawSendMeshChanges(false); }
        private void DrawSendNormalsToCharacter() { DrawSendMeshChanges(true); }

        private bool CanSendProjectMeshChanges(bool normals)
        {
            return ProjectOpen && !characterReloadPending && !uniformHeld && projectPreviewOwner &&
                !Busy && !gesture && !normalsStroke && !normalsGizmoDrag && !normalsHolding &&
                uvDragPositions == null && uvSpreadPositions == null && !uvRoomApplyRequested &&
                projectPreviewOwner.PendingProjectChanges(projectPreviewToken, normals) > 0;
        }

        private void SendProjectMeshChanges(bool normals)
        {
            if (!CanSendProjectMeshChanges(normals)) return;
            try
            {
                int count = projectPreviewOwner.SendProjectChanges(projectPreviewToken, normals);
                if (count > 0) NoteMeshSent(normals); // By Claude (0.50.141): SENT tag
                if (count > 0) Message((normals ? "Normal" : "UV") + " changes sent to the character. " +
                    (KKAPI.Studio.StudioAPI.InsideStudio ? "Save the Studio scene" : "Save the character card") + " to keep them.");
            }
            catch (Exception ex) { Message("Could not send the changes to the character. " + ex.Message); }
        }

        private void DrawSendMeshChanges(bool normals)
        {
            if (!ProjectOpen || studioItem != null || !character) return;
            if (meshSendStyle == null)
            {
                meshSendStyle = new GUIStyle(GUI.skin.button) { fontStyle = FontStyle.Bold, fontSize = 13, alignment = TextAnchor.MiddleCenter, wordWrap = true };
                meshSendStyle.normal.background = Solid(new Color(.10f, .62f, .52f));
                meshSendStyle.hover.background = Solid(new Color(.14f, .72f, .60f));
                meshSendStyle.active.background = Solid(new Color(.08f, .50f, .42f));
                meshSendStyle.normal.textColor = meshSendStyle.hover.textColor = meshSendStyle.active.textColor = Color.white;
            }
            bool before = GUI.enabled;
            GUILayout.BeginHorizontal(); // By Claude (0.50.141): room for the SENT tag
            GUI.enabled = before && CanSendProjectMeshChanges(normals);
            bool send = GUILayout.Button(normals ? SendNormalsLabel : SendUvLabel, meshSendStyle, MeshSendSize);
            GUI.enabled = before;
            DrawMeshSentTag(normals);
            GUILayout.EndHorizontal();
            if (send) SendProjectMeshChanges(normals);
        }

        private static Texture2D Solid(Color color)
        {
            var texture = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            texture.SetPixel(0, 0, color); texture.Apply(false, true);
            return texture;
        }
    }
}
