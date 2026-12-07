using System;
using Studio;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    // By Claude (0.50.226): in Studio, an open character project stays on the exact character it was
    // opened on (the object itself, never its name, so a duplicate or another character with the same
    // name is never mixed up with it). Selecting someone else no longer closes the project and throws
    // away the open edits: the Work tab says who is selected, offers to select the project's character
    // again, or to close the project (Save / Discard) and switch. Only one project is ever open. If the
    // project's character is removed from the scene, the project is held until the user saves or
    // discards it, like a Uniform Type change (user request).
    internal sealed partial class TexturePaintingPanel
    {
        private ChaControl studioOtherCharacter;   // selected in Studio while the project stays on `character`
        private OCIItem studioOtherItem;
        private bool characterLostHeld;
        private string projectCharacterNameSeen;   // the project's character's name, kept in case it is deleted

        private bool PinsStudioCharacter
        {
            get { return ProjectOpen && studioItem == null && KKAPI.Studio.StudioAPI.InsideStudio && !ReferenceEquals(character, null); }
        }

        // The project's character object was destroyed (deleted from the scene or a new scene loaded).
        private bool StudioProjectCharacterLost { get { return PinsStudioCharacter && !character; } }

        private void NoteStudioSelection(ChaControl selected, OCIItem item)
        {
            studioOtherCharacter = selected && selected != character ? selected : null;
            studioOtherItem = studioOtherCharacter == null ? item : null;
        }

        private bool StudioSelectsSomeoneElse
        {
            get { return PinsStudioCharacter && character && (studioOtherCharacter || studioOtherItem != null); }
        }

        private static string StudioCharacterName(ChaControl actor)
        {
            string name = CardName(actor);
            return name.Length != 0 ? name : "this character";
        }

        private static string CardName(ChaControl actor)
        {
            try
            {
                var card = actor ? actor.chaFile : null;
                if (card != null && card.parameter != null && !String.IsNullOrEmpty(card.parameter.fullname)) return card.parameter.fullname;
            }
            catch (NullReferenceException) { }
            return "";
        }

        private static string StudioItemName(OCIItem item)
        {
            try { if (item != null && item.treeNodeObject != null && !String.IsNullOrEmpty(item.treeNodeObject.textName)) return item.treeNodeObject.textName; }
            catch (NullReferenceException) { }
            return "an item";
        }

        // Called every tick while a character project is open, so the name survives the character.
        private void RememberProjectCharacterName()
        {
            if (ProjectOpen && character) { string name = CardName(character); projectCharacterNameSeen = name.Length != 0 ? name : null; }
            else if (!ProjectOpen) projectCharacterNameSeen = null;
        }

        // ---- Work tab and Projects tab ----

        private void DrawStudioPinBar(UiTheme theme)
        {
            if (!StudioSelectsSomeoneElse) return;
            theme.PrepareProjectStyles();
            string mine = StudioCharacterName(character);
            bool actor = studioOtherCharacter;
            string other = actor ? StudioCharacterName(studioOtherCharacter) : StudioItemName(studioOtherItem);
            bool sameName = actor && String.Equals(mine, other, StringComparison.Ordinal);
            string text = "“" + ActiveProjectName + "” is open on " + mine + ". " +
                (sameName ? "Studio has another character also named " + mine + " selected (for example a duplicate). The brush keeps painting the " + mine + " this project was opened on"
                          : "Selected in Studio: " + (actor ? other : "the item " + other) + ". The brush keeps painting " + mine) +
                " until you close the project.";
            GUILayout.BeginVertical(theme.ProjectCard);
            GUILayout.Label(new GUIContent(text, "Only one project is open at a time, and it stays on the character it was opened on, so selecting someone else in Studio does not lose your edits or Undo. " +
                "Studio's own tools (move, rotate, the Studio panels) act on the selected character; painting acts on the project's character."), theme.ProjectAttention);
            GUILayout.BeginHorizontal();
            string back = sameName ? "Select the " + mine + " this project is on" : "Select " + mine + " in Studio";
            if (GUILayout.Button(new GUIContent(back, "Select the exact character this project was opened on in Studio's Workspace" + (sameName ? ", not the other character with the same name." : ".")), theme.ProjectAction))
                SelectProjectCharacterInStudio();
            if (GUILayout.Button(new GUIContent("Close project and switch…", "Close “" + ActiveProjectName + "” to work on " + (actor ? (sameName ? "the other " + other : other) : "the selected item") +
                ". If it has unsaved changes you choose Save or Discard first, or Cancel to keep working."), theme.ProjectAction))
                RunProjectCommand(RequestProjectClose);
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();
        }

        private void SelectProjectCharacterInStudio()
        {
            var studio = Studio.Studio.Instance;
            if (studio != null && character)
                foreach (var ctrl in studio.dicObjectCtrl.Values)
                {
                    var actor = ctrl as OCIChar;
                    if (actor != null && actor.charInfo == character && actor.treeNodeObject != null)
                    {
                        studio.treeNodeCtrl.SelectSingle(actor.treeNodeObject);
                        return;
                    }
                }
            Message("Couldn't find this project's character in Studio's Workspace.");
        }

        // ---- The project's character was removed ----

        private void HoldProjectForLostCharacter()
        {
            string who = projectCharacterNameSeen ?? "The character";
            if (!characterLostHeld)
            {
                characterLostHeld = true; browserNote = ""; studioOtherCharacter = null; studioOtherItem = null;
                ClearConfirmation(); DisposeEyedropper(); StopEditing(); CancelJobs();
                if (!ProjectDirty)
                {
                    CloseAfterLostCharacter(who + " was removed from the scene, so " + ActiveProjectName + " was closed. It had no unsaved changes; open it again from Projects.");
                    return;
                }
                Message(who + " was removed from the scene while " + ActiveProjectName + " has unsaved changes. Choose Save or Discard.");
            }
            if (projectPromptAction != null) return; // already asking
            if (bakePreview != null)
            {
                AskProject("Finish bake preview", who + " was removed from the scene. Choose what to do with the " + bakePreview.Name + " preview before saving or closing this project.",
                    "Keep as layer", KeepBakePreview, "Discard preview", DiscardBakePreview);
                projectPromptRequired = true;
                return;
            }
            string name = ActiveProjectName, failed = browserNote;
            AskProject("Character removed",
                who + " was removed from the scene (or another scene was loaded). “" + name + "” has unsaved changes; the painted layers are still in memory.\n\n" +
                "Save keeps them in the project; open it again from Projects on that character to continue. Discard throws away everything since the last save." +
                (String.IsNullOrEmpty(failed) ? "" : "\n\nThe last try didn't work: " + failed),
                "Save and close", delegate { SaveCurrentProject(); CloseAfterLostCharacter("Saved and closed " + name + " because " + who + " was removed from the scene."); },
                "Discard changes and close", delegate { CloseAfterLostCharacter("Closed " + name + " without saving because " + who + " was removed from the scene."); });
            projectPromptRequired = true;
        }

        private void CloseAfterLostCharacter(string note)
        {
            characterLostHeld = false;
            // The normal project close; the character's meshes are already gone.
            try { ClearProjectWork(); }
            catch (Exception) { ForgetNamedProject(); }
            ResetProjectBrowserContext();
            ResetPaintSourceWatch(); targets.Clear(); target = null; previewEnabled = true;
            projectCharacterNameSeen = null;
            browserNote = note; Message(note);
        }
    }
}
