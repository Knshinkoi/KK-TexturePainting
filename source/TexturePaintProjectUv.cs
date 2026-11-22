using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    // By Claude (0.39.0). UV edits made while a project is open are saved with
    // the project and put back when it is opened again, on matching meshes only.
    // "Keep UV changes on character card" (per project, starts ON):
    //   ON  - UV edits stay on the character as before.
    //   OFF - closing the project returns the character's UVs to how they were
    //         when the project was opened.
    internal sealed partial class TexturePaintingPanel
    {
        private TextureProjectUvEdits projectUv;
        private bool projectUvUnreadable, projectUvDirty;
        private UvCardSnapshot projectUvSnapshot;
        private ProjectUvLayouts activeUvLayouts;
        private readonly List<UvProjectRecord> pendingProjectUvs = new List<UvProjectRecord>();
        private readonly Dictionary<string, UvProjectRecord> projectUvTouched = new Dictionary<string, UvProjectRecord>(StringComparer.Ordinal);
        private string inspectedUvNote = "";
        private GUIStyle keepUvOn, keepUvOff;

        private bool KeepUvOnCard { get { return projectUv == null || projectUv.KeepOnCard; } }
        private bool KeepNormalsOnCard { get { return projectUv == null || projectUv.KeepNormalsOnCard; } } // By Claude (0.49.3)

        private ClothingUvController UvController { get { return character ? character.GetComponent<ClothingUvController>() : null; } }

        private sealed class ProjectUvLayouts
        {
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

        // Take the card snapshot before the verified project's edits are installed.
        private string BeginProjectUv(ProjectUvLayouts layouts)
        {
            activeUvLayouts = ReadProjectUvLayouts(null);
            projectUv = layouts == null ? new TextureProjectUvEdits() : layouts.Edits;
            string error = layouts == null ? null : layouts.Error;
            projectUvUnreadable = error != null; projectUvDirty = false; projectUvTouched.Clear(); pendingProjectUvs.Clear();
            var controller = UvController;
            projectUvSnapshot = controller ? controller.TakeSnapshot() : null;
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
                    if (IsProjectUvRecord(record) && (state == UvRecordState.Missing || state == UvRecordState.OtherMesh))
                        pendingProjectUvs.Add(record);
                }
            }
            if (applied != 0) RefreshProjectMeshEdits();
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

        // A garment can be put back on after the project opened. Restore its UVs
        // before trying to bind a saved texture that depends on that layout.
        private void ApplyReturningProjectUvs()
        {
            if (pendingProjectUvs.Count == 0 || activeUvLayouts == null) return;
            var controller = UvController;
            if (!controller) return;
            bool applied = false;
            for (int i = pendingProjectUvs.Count - 1; i >= 0; i--)
            {
                var record = pendingProjectUvs[i];
                if (controller.Check(record) != UvRecordState.Ready) continue;
                controller.ApplyRecord(record);
                activeUvLayouts.Remember(record);
                pendingProjectUvs.RemoveAt(i);
                applied = true;
            }
            if (applied) RefreshProjectMeshEdits();
        }

        // Called from ClearProjectWork, before the project is forgotten.
        private void EndProjectUv()
        {
            // By Claude (0.49.3): UVs and normals each by their own choice.
            bool uv = !KeepUvOnCard, normals = !KeepNormalsOnCard;
            if (ProjectOpen && (uv || normals) && projectUvSnapshot != null)
            {
                var controller = UvController;
                if (controller && controller.RestoreSnapshot(projectUvSnapshot, uv, normals))
                {
                    if (uv) { ClearInspectionUvCaches(); ClearTextureGeometryCaches(); InvalidateGpuSeams(); ReleaseGpuTargets(); }
                    if (normals) normalsVersion++;
                    string what = uv && normals ? "UV and normal changes were" : uv ? "UV changes were" : "Normal changes were";
                    string back = uv && normals ? "the UVs and normals are" : uv ? "the UVs are" : "the normals are";
                    Message(what + " not kept on the character card: " + back + " back to how they were when " + activeProject.Name + " was opened.");
                }
            }
            ForgetProjectUv();
        }

        private void ForgetProjectUv()
        {
            projectUv = null; projectUvSnapshot = null; activeUvLayouts = null; projectUvUnreadable = false; projectUvDirty = false;
            projectUvTouched.Clear(); pendingProjectUvs.Clear();
        }

        // After a UV commit on one mesh channel.
        private void NoteProjectUvEdit(Renderer renderer, int channel)
        {
            if (!ProjectOpen || !renderer) return;
            NoteProjectMeshEdit(ClothingUvController.EditKey(character, renderer, channel), renderer.name);
        }

        // By Claude (0.49.0): after a vertex normals commit.
        private void NoteProjectNormalsEdit(Renderer renderer)
        {
            if (!ProjectOpen || !renderer) return;
            NoteProjectMeshEdit(ClothingUvController.EditKey(character, renderer, "N"), renderer.name + " (normals)");
        }

        private void NoteProjectMeshEdit(string key, string label)
        {
            var controller = UvController;
            if (key == null || !controller) return;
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
            var next = new TextureProjectUvEdits { KeepOnCard = projectUv.KeepOnCard, KeepNormalsOnCard = projectUv.KeepNormalsOnCard };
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
            if (saved.KeepOnCard == saved.KeepNormalsOnCard) inspectedUvNote += saved.KeepOnCard ? " · kept on the character card" : " · not kept on the character card";
            else inspectedUvNote += saved.KeepOnCard ? " · UVs kept on the character card, normals not" : " · normals kept on the character card, UVs not"; // By Claude (0.49.3)
            inspectedUvOther = other;
        }
        private int inspectedUvOther;

        private void DrawKeepUvToggle()
        {
            if (!ProjectOpen || projectUv == null) return;
            EnsureKeepStyles();
            bool keep = projectUv.KeepOnCard;
            string text = keep ? "● Keep UV changes on character card · ON" : "○ Keep UV changes on character card · OFF";
            string tip = keep
                ? "ON: your UV edits stay on the character after this project closes. Save the character card to keep them in the card. They are also saved with this project. Painted normals have their own switch in the Normals tool."
                : "OFF: when this project closes, the character's UVs return to how they were when you opened the project. Your UV edits and paint reopen together on the matching mesh. Painted normals have their own switch in the Normals tool.";
            if (GUILayout.Button(new GUIContent(text, tip), keep ? keepUvOn : keepUvOff, GUILayout.Height(32)))
            {
                projectUv.KeepOnCard = !keep; projectUvDirty = true;
            }
        }

        // By Claude (0.49.3): the same choice for painted normals, shown in the Normals tool.
        private void DrawKeepNormalsToggle()
        {
            if (!ProjectOpen || projectUv == null) return;
            EnsureKeepStyles();
            bool keep = projectUv.KeepNormalsOnCard;
            string text = keep ? "● Keep normal changes on character card · ON" : "○ Keep normal changes on character card · OFF";
            string tip = keep
                ? "ON: your painted normals stay on the character after this project closes. Save the character card to keep them in the card. They are also saved with this project."
                : "OFF: when this project closes, the character's normals return to how they were when you opened the project. Your painted normals are still saved with this project and come back when you open it again. UV edits have their own switch in the UV editor.";
            if (GUILayout.Button(new GUIContent(text, tip), keep ? keepUvOn : keepUvOff, GUILayout.Height(32)))
            {
                projectUv.KeepNormalsOnCard = !keep; projectUvDirty = true;
            }
        }

        private void EnsureKeepStyles()
        {
            if (keepUvOn == null)
            {
                keepUvOn = new GUIStyle(GUI.skin.box) { fontStyle = FontStyle.Bold, fontSize = 13, alignment = TextAnchor.MiddleCenter, wordWrap = true };
                keepUvOn.normal.background = Solid(new Color(.10f, .62f, .52f));
                keepUvOn.normal.textColor = Color.white;
                keepUvOn.hover.background = Solid(new Color(.14f, .72f, .60f));
                keepUvOn.hover.textColor = Color.white;
                keepUvOn.padding = new RectOffset(8, 8, 6, 6);
                keepUvOff = new GUIStyle(keepUvOn) { fontStyle = FontStyle.Normal };
                keepUvOff.normal.background = Solid(new Color(.19f, .23f, .27f));
                keepUvOff.normal.textColor = new Color(.62f, .68f, .72f);
                keepUvOff.hover.background = Solid(new Color(.23f, .28f, .33f));
                keepUvOff.hover.textColor = new Color(.80f, .85f, .88f);
            }
        }

        private static Texture2D Solid(Color color)
        {
            var texture = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            texture.SetPixel(0, 0, color); texture.Apply(false, true);
            return texture;
        }
    }
}
