using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.34): one saved texture per mesh and texture type. Choosing a
    // mesh whose texture is already saved in the project, for example a body Main
    // texture made in an earlier session, continues that saved texture instead of
    // starting a second one. If it was made for another character, the user is
    // asked first. Saved textures also remember the character name, the uncensor
    // and the save date, which the Projects inspector shows.
    internal sealed partial class TexturePaintingPanel
    {
        // New texture key -> the saved texture it replaces when the project is saved.
        private readonly Dictionary<string,string> replacedProjectKeys = new Dictionary<string,string>(StringComparer.Ordinal);
        // Projects inspector: "who/when" text and the number of saved versions per entry.
        private readonly Dictionary<string,string> inspectedOrigins = new Dictionary<string,string>(StringComparer.Ordinal);
        private readonly Dictionary<string,int> inspectedVersions = new Dictionary<string,int>(StringComparer.Ordinal);

        // The project key without the character fingerprint: the same mesh, material
        // slot and texture type on the same item.
        private static string ProjectSlotKey(TextureProjectEntry e, bool includeGeometry = true)
        {
            return ProjectKey(e.ItemKey, e.IsAccessory ? e.ItemSlot.ToString(CultureInfo.InvariantCulture) : "",
                e.MeshPath, e.Slot.ToString(CultureInfo.InvariantCulture), e.Material, e.Property, includeGeometry ? e.Geometry : "");
        }

        private string ProjectCharacterName()
        {
            try
            {
                var card = character ? character.chaFile : null;
                if (card != null && card.parameter != null && !String.IsNullOrEmpty(card.parameter.fullname)) return card.parameter.fullname;
            }
            catch (NullReferenceException) { /* No loaded card. */ }
            return character ? "" : projectCharacterNameSeen ?? ""; // By Claude (0.50.226): saved after the character was removed
        }

        // Optional: KK_UncensorSelector's chosen body name. Read only, no dependency.
        private static readonly Type UncensorController = Type.GetType("KK_Plugins.UncensorSelector+UncensorSelectorController, "+PaintGameTarget.ModPrefix+"UncensorSelector", false);
        private string ProjectBodyName()
        {
            if (UncensorController == null || !character) return "";
            try
            {
                var controller = character.GetComponent(UncensorController);
                if (!controller) return "";
                var bodyProperty = UncensorController.GetProperty("BodyData", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                object body = bodyProperty == null ? null : bodyProperty.GetValue(controller, null);
                if (body == null) return "";
                var t = body.GetType();
                var display = t.GetProperty("DisplayName", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                object value = display != null ? display.GetValue(body, null) : null;
                if (value == null) { var field = t.GetField("DisplayName", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic); if (field != null) value = field.GetValue(body); }
                return value as string ?? "";
            }
            catch (TargetInvocationException) { return ""; }
            catch (ArgumentException) { return ""; }
            catch (MemberAccessException) { return ""; }
        }

        private DateTime ProjectEntryTime(TextureProjectEntry e)
        {
            if (e.SavedAt > 0) return new DateTime(e.SavedAt, DateTimeKind.Local);
            return TextureProjectStore.PayloadTime(activeProject ?? inspected, e);
        }

        // "made for Name · Uncensor · 2026-11-14 21:30" for the inspector and the question.
        private string ProjectEntryOrigin(TextureProject project, TextureProjectEntry e)
        {
            var parts = new List<string>();
            parts.Add(String.IsNullOrEmpty(e.CharacterName) ? "unknown character" : e.CharacterName);
            if (!String.IsNullOrEmpty(e.BodyName)) parts.Add(e.BodyName);
            DateTime when = e.SavedAt > 0 ? new DateTime(e.SavedAt, DateTimeKind.Local) : TextureProjectStore.PayloadTime(project, e);
            if (when != DateTime.MinValue) parts.Add("saved " + when.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
            return String.Join(" · ", parts.ToArray());
        }

        // Returns true when a question is shown and choosing the target must wait.
        // A saved texture for the same character is loaded here, so the caller
        // then finds and continues it.
        private bool ResolveProjectRival(Renderer piece, int index, Material material, string property, Action retry)
        {
            if (!ProjectOpen || !PaintRoot || !piece) return false;
            TextureProjectEntry info;
            try { info = DescribeProjectTarget(piece, index, material, property, PropertyLabel(property)); }
            catch (InvalidOperationException) { return false; }
            if (namedTextures.ContainsKey(info.Key)) return false;
            string slotKey = ProjectSlotKey(info, false);
            TextureProjectEntry rival = null; DateTime rivalTime = DateTime.MinValue;
            foreach (var e in activeProject.Entries)
            {
                if (namedTextures.ContainsKey(e.Key) || removedEmptyKeys.Contains(e.Key) || replacedProjectKeys.ContainsValue(e.Key)) continue;
                if (ProjectSlotKey(e, false) != slotKey) continue; // target matching below verifies the compatible UVs
                string state; var matches = FindProjectTargets(e, out state);
                if (!matches.Contains(piece)) continue;
                DateTime time = ProjectEntryTime(e);
                if (rival == null || time > rivalTime) { rival = e; rivalTime = time; }
            }
            if (rival == null) return false;
            bool sameCharacter = !rival.IsCharacter ||
                ProjectCharacterMatches(rival, info.CharacterKey, info.CharacterName) ||
                (!IsFaceOrBodyTexture(rival) && (rival.Key == info.Key ||
                    (!String.IsNullOrEmpty(rival.CharacterName) && rival.CharacterName == info.CharacterName)));
            if (sameCharacter) { LoadProjectRival(rival, piece); return false; }
            var chosen = rival; string newKey = info.Key;
            string name = String.IsNullOrEmpty(rival.CharacterName) ? "a character whose name was not recorded" : rival.CharacterName;
            AskProject("This texture was made for another character",
                "This texture (" + rival.TextureLabel + ") on mesh (" + rival.Mesh + ") was made for character (" + name + ").\n" +
                ProjectEntryOrigin(activeProject, rival) + "\n\nContinue it anyway, or start a new texture? A new texture replaces the saved one in this project when you save.",
                "Continue saved texture", delegate { LoadProjectRival(chosen, piece); retry(); },
                "Start a new texture", delegate { replacedProjectKeys[newKey] = chosen.Key; skippedProjectKeys.Add(chosen.Key); retry(); });
            return true;
        }

        private void LoadProjectRival(TextureProjectEntry saved, Renderer piece)
        {
            skippedProjectKeys.Remove(saved.Key); closedProjectKeys.Remove(saved.Key);
            var working = ReadProjectTexture(activeProject, saved, piece, new List<NamedTexture>(namedTextures.Values), false);
            EnsureDistinctProjectSlot(working.RuntimeKey, working);
            AttachProjectTexture(working);
            Message("Continuing the saved " + saved.TextureLabel + " on " + saved.Mesh + ".");
        }

        // Saved textures replaced by a new texture that is in this save.
        private HashSet<string> ProjectRemovals(IList<TextureProjectWrite> writes)
        {
            var removals = new HashSet<string>(removedEmptyKeys, StringComparer.Ordinal);
            if (replacedProjectKeys.Count == 0) return removals;
            var saved = new HashSet<string>(StringComparer.Ordinal);
            foreach (var e in activeProject.Entries) saved.Add(e.Key);
            var stored = new HashSet<string>(saved, StringComparer.Ordinal);
            foreach (var write in writes) stored.Add(write.Entry.Key);
            // Only when the new texture is actually saved, so nothing is lost.
            foreach (var pair in replacedProjectKeys)
                if (stored.Contains(pair.Key) && saved.Contains(pair.Value) && !namedTextures.ContainsKey(pair.Value)) removals.Add(pair.Value);
            return removals;
        }
    }
}
