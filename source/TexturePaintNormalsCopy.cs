using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.229): Copy normals on one character, Paste normals on another with the
    // same body or head (recolors of one character, for example). Only painted normals move:
    // skin color, textures and UV edits stay as they are. A paste replaces the matching meshes'
    // normals, goes into the open project like a stroke, and is one Undo. A mesh is only pasted
    // when its key (body or head asset, mesh path and topology) matches and the copied edit's
    // original directions match its own, so a different body, uncensor or head is skipped.
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class CopiedNormalMesh
        {
            internal string Key, Name;
            internal CharacterUvPart Part;
            internal byte[] Patch; // null: the game's own normals
        }

        private sealed class CopiedNormals
        {
            internal string From;
            internal bool Body, Face;
            internal int EditedBody, EditedFace;
            internal readonly List<CopiedNormalMesh> Meshes = new List<CopiedNormalMesh>();
        }

        private sealed class NormalPaste
        {
            internal Renderer Renderer;
            internal Vector3[] Before, After;
        }

        // Kept for the whole game session, so another character can be loaded or selected first.
        private static CopiedNormals copiedNormals;
        private bool copyNormalsBody = true, copyNormalsFace = true;

        private void DrawNormalsCopyPaste(UiTheme theme, Color accent)
        {
            GUILayout.Label(new GUIContent("Copy to another character",
                "Copy this character's painted normals and paste them on another character with the same body or head, for example a recolor of the same character. Only the normals are copied: skin color, textures and UV edits stay as they are."), theme.MeshDetail);
            bool before = GUI.enabled;
            GUILayout.BeginHorizontal();
            copyNormalsBody = GUILayout.Toggle(copyNormalsBody, new GUIContent(" Body", copyNormalsBody ? theme.IconChipOn : theme.IconChipOff,
                "Include the body. Copy takes the body's normals, and Paste puts them on this character's body."), theme.ToolChip(accent), GUILayout.ExpandWidth(false));
            copyNormalsFace = GUILayout.Toggle(copyNormalsFace, new GUIContent(" Face", copyNormalsFace ? theme.IconChipOn : theme.IconChipOff,
                "Include the face. Copy takes the face's normals, and Paste puts them on this character's face."), theme.ToolChip(accent), GUILayout.ExpandWidth(false));
            GUI.enabled = before && character && !normalsStroke && (copyNormalsBody || copyNormalsFace);
            if (GUILayout.Button(new GUIContent("Copy normals",
                "Remember the normals this character shows now on the ticked parts (your project's edits included). They stay copied until the game closes, so you can switch to another character and paste them there.")))
                Attempt(CopyCharacterNormals);
            GUI.enabled = before && character && !normalsStroke && copiedNormals != null && (copyNormalsBody || copyNormalsFace);
            if (GUILayout.Button(new GUIContent("Paste normals",
                "Put the copied normals on this character's ticked parts. They replace this character's normals on those meshes (you are asked first if it has edits of its own). Meshes that differ, such as another uncensor or head type, are skipped and named. One Undo; send the project to the character to keep them.")))
                Attempt(PasteCharacterNormals);
            GUI.enabled = before;
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            GUILayout.Label(CopiedNormalsSummary(), theme.MeshDetail);
        }

        private static string CopiedNormalsSummary()
        {
            var copy = copiedNormals;
            if (copy == null) return "Nothing copied yet.";
            var parts = new List<string>();
            if (copy.Body) parts.Add(copy.EditedBody > 0 ? "body" : "body (no edits)");
            if (copy.Face) parts.Add(copy.EditedFace > 0 ? "face" : "face (no edits)");
            return "Copied from " + copy.From + ": " + string.Join(", ", parts.ToArray()) + ".";
        }

        private static IEnumerable<CharacterUvPart> NormalCopyParts(bool body, bool face)
        {
            if (body) yield return CharacterUvPart.Body;
            if (face) yield return CharacterUvPart.Face;
        }

        private void CopyCharacterNormals()
        {
            if (!character) throw new InvalidOperationException("Choose a character first.");
            if (!copyNormalsBody && !copyNormalsFace) throw new InvalidOperationException("Tick Body, Face or both first.");
            var copy = new CopiedNormals { From = StudioCharacterName(character), Body = copyNormalsBody, Face = copyNormalsFace };
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var part in NormalCopyParts(copy.Body, copy.Face))
            {
                foreach (var renderer in ClothingUvController.CharacterNormalRenderers(character, part))
                {
                    string key = ClothingUvController.EditKey(character, renderer, "N");
                    if (key == null || !seen.Add(key)) continue;
                    byte[] patch = ClothingUvController.ShownNormalPatch(character, key);
                    copy.Meshes.Add(new CopiedNormalMesh { Key = key, Name = renderer.name, Part = part, Patch = patch });
                    if (patch == null) continue;
                    if (part == CharacterUvPart.Body) copy.EditedBody++; else copy.EditedFace++;
                }
            }
            if (copy.Meshes.Count == 0) throw new InvalidOperationException("This character's body and face are not loaded yet. Try again in a moment.");
            copiedNormals = copy;
            Message(copy.EditedBody + copy.EditedFace == 0
                ? "Copied from " + copy.From + ". It has no painted normals on these parts, so pasting puts the game's own normals back."
                : CopiedNormalsSummary() + " Select the other character and use Paste normals.");
        }

        private void PasteCharacterNormals()
        {
            var copy = copiedNormals;
            if (copy == null) throw new InvalidOperationException("Copy normals from a character first.");
            if (!character) throw new InvalidOperationException("Choose a character first.");
            if (!ProjectOpen) throw new InvalidOperationException("Open a project on this character first. Pasted normals go into the project like a stroke.");
            bool body = copy.Body && copyNormalsBody, face = copy.Face && copyNormalsFace;
            if (!body && !face) throw new InvalidOperationException(copy.Body ? "Only the body was copied. Tick Body to paste it." : "Only the face was copied. Tick Face to paste it.");

            var byKey = new Dictionary<string, CopiedNormalMesh>(StringComparer.Ordinal);
            foreach (var m in copy.Meshes) byKey[m.Key] = m;
            var plan = new List<NormalPaste>();
            var skipped = new List<string>();
            int same = 0;
            bool replacesEdits = false;
            var matchedParts = new HashSet<CharacterUvPart>();
            foreach (var part in NormalCopyParts(body, face))
            {
                foreach (var renderer in ClothingUvController.CharacterNormalRenderers(character, part))
                {
                    string key = ClothingUvController.EditKey(character, renderer, "N");
                    CopiedNormalMesh copied;
                    if (key == null || !byKey.TryGetValue(key, out copied)) continue;
                    matchedParts.Add(part);
                    string reason;
                    if (!ClothingUvController.CanEditNormals(character, renderer, out reason)) { skipped.Add(renderer.name + " (" + reason + ")"); continue; }
                    Vector3[] original = ClothingUvController.OriginalNormals(character, renderer);
                    Vector3[] after;
                    if (original == null || !ClothingNormalPatch.TryApply(copied.Patch, original, out after))
                    { skipped.Add(renderer.name + " (its mesh is shaped differently)"); continue; }
                    if (copied.Patch == null) after = (Vector3[])original.Clone();
                    byte[] own = ClothingUvController.ShownNormalPatch(character, key);
                    Vector3[] current;
                    if (!ClothingNormalPatch.TryApply(own, original, out current)) current = ClothingUvController.MeshForRenderer(renderer).normals;
                    else if (own == null) current = (Vector3[])original.Clone();
                    if (SameNormals(current, after)) { same++; continue; }
                    if (own != null) replacesEdits = true;
                    plan.Add(new NormalPaste { Renderer = renderer, Before = current, After = after });
                }
            }
            if (body && !matchedParts.Contains(CharacterUvPart.Body))
                skipped.Insert(0, "body (this character uses a different body or uncensor)");
            if (face && !matchedParts.Contains(CharacterUvPart.Face))
                skipped.Insert(0, "face (this character uses a different head type)");

            string skippedText = skipped.Count == 0 ? "" : " Skipped: " + string.Join(", ", skipped.ToArray()) + ".";
            if (plan.Count == 0)
            {
                Message((same > 0 ? "This character already has these normals." : "Nothing was pasted.") + skippedText);
                return;
            }
            Action run = delegate { Attempt(delegate { ApplyNormalPaste(plan, copy.From, skippedText); }); };
            if (!replacesEdits) { run(); return; }
            AskProject("Replace this character's normals?",
                "This character already has painted normals on " + plan.Count + (plan.Count == 1 ? " mesh" : " meshes") +
                " that the paste would change. Paste replaces them with the normals copied from " + copy.From + ". Undo brings them back.",
                "Replace", run, null, null, true);
        }

        private void ApplyNormalPaste(List<NormalPaste> plan, string from, string skippedText)
        {
            var step = new NormalStep();
            var names = new List<string>();
            try
            {
                foreach (var p in plan)
                {
                    if (!p.Renderer) continue;
                    CommitPaintedNormals(p.Renderer, p.After);
                    step.Renderers.Add(p.Renderer); step.Before.Add(p.Before); step.After.Add((Vector3[])p.After.Clone());
                    names.Add(p.Renderer.name);
                }
            }
            finally
            {
                normalsVersion++;
                PushNormalStep(step);
            }
            Message("Pasted the normals from " + from + " on " + string.Join(", ", names.ToArray()) + "." + skippedText +
                " Undo removes the paste. Send the project to the character to keep them.");
        }

        private static bool SameNormals(Vector3[] a, Vector3[] b)
        {
            if (a == null || b == null || a.Length != b.Length) return false;
            for (int i = 0; i < a.Length; i++) if ((a[i] - b[i]).sqrMagnitude > 1e-10f) return false;
            return true;
        }
    }
}
