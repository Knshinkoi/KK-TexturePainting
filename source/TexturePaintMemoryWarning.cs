using System;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    // By Claude (0.43.19): protect long sessions. Every 10 seconds, read how much
    // memory is left. When the game is close to running out, ask the user to
    // save, at most once every 10 minutes. A reading is written to the log
    // every 5 minutes so a crash can be matched with the memory it had.
    internal sealed partial class TexturePaintingPanel
    {
        private static readonly BepInEx.Logging.ManualLogSource MemoryLog = BepInEx.Logging.Logger.CreateLogSource("Clothing Fit memory");
        private MemoryGuard.Reading memoryReading;
        private bool memoryRead, memoryLow;
        private float nextMemoryRead, nextMemoryLog, memoryWarnAgainAt;
        private const float MemoryReadSeconds = 10f, MemoryLogSeconds = 300f, MemoryRemindSeconds = 600f;
        private const string MemoryPromptTitle = "Memory is running low";

        private void TickMemoryGuard(bool isActive)
        {
            float now = Time.realtimeSinceStartup;
            if (now >= nextMemoryRead)
            {
                nextMemoryRead = now + MemoryReadSeconds;
                try
                {
                    memoryReading = MemoryGuard.Read(); memoryRead = true;
                    bool low = MemoryGuard.Low(memoryReading);
                    if (low && !memoryLow) MemoryLog.LogWarning("Memory is running low: " + MemoryGuard.Describe(memoryReading));
                    memoryLow = low;
                    if (now >= nextMemoryLog) { nextMemoryLog = now + MemoryLogSeconds; MemoryLog.LogInfo("Memory: " + MemoryGuard.Describe(memoryReading)); }
                }
                catch (Exception ex) { memoryRead = false; MemoryLog.LogWarning("Memory reading failed: " + ex.Message); nextMemoryRead = now + 300f; }
            }
            if (!ProjectOpen)
            {
                if (projectPromptAction != null && projectPromptTitle == MemoryPromptTitle) DismissProjectPrompt();
                return;
            }
            if (!memoryRead || !memoryLow || !isActive || now < memoryWarnAgainAt || HasPendingConfirmation || Busy || gesture || finishStroke) return;
            memoryWarnAgainAt = now + MemoryRemindSeconds;
            bool unsaved = ProjectDirty;
            string body = "The game is close to running out of memory and could close without warning.\n\n" +
                MemoryGuard.Describe(memoryReading) + "\n\n" +
                (unsaved ? "Your texture project \"" + ActiveProjectName + "\" has unsaved changes. Save it now. " :
                    "Your texture project is saved. ") +
                "Also save your character card or scene. Closing unused texture edits or other programs frees memory; restarting the game frees the most.\n\n" +
                "Cancel reminds you again in 10 minutes.";
            if (unsaved) AskProject(MemoryPromptTitle, body, "Save project now", SaveCurrentProject, null, null);
            else AskProject(MemoryPromptTitle, body, "OK", delegate { }, null, null);
        }

        private void DrawGameMemory(UiTheme theme)
        {
            if (!memoryRead) return;
            var content = new GUIContent((memoryLow ? "Memory is running low · " : "Game memory · ") + MemoryGuard.Describe(memoryReading),
                "Checked every 10 seconds. When the game gets close to the Windows memory limit, or the computer's memory is almost full, you are asked to save. The game can close without warning if it runs out.");
            if (!memoryLow) { GUILayout.Label(content, theme.MeshDetail); return; }
            Color before = GUI.color;
            GUI.color = new Color(1, .3f, .35f); // Same red as the tiled-texture message.
            try { GUILayout.Label(content, theme.MeshDetail); }
            finally { GUI.color = before; }
        }
    }
}
