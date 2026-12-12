using System;
using System.IO;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private BorderEditor borderEditor;
        private PatternTile sessionBorder;
        private string sessionBorderName, sessionBorderKey;
        private int PatternCount { get { return PatternBorder.StarterNames.Length + patternFiles.Length + (sessionBorder == null ? 0 : 1); } }
        private bool IsSessionPattern(int i) { return sessionBorder != null && i == PatternCount - 1; }
        private string BorderPictureName(int i)
        {
            if (IsSessionPattern(i)) return sessionBorderName;
            int starters = PatternBorder.StarterNames.Length;
            return i < starters ? PatternBorder.StarterNames[i] : Path.GetFileNameWithoutExtension(patternFiles[i-starters]);
        }

        internal bool BorderEditorOpen { get { return borderEditor != null; } }
        private void OpenBorderEditor(bool edit)
        {
            if (HasPendingConfirmation || Busy || gesture || bakeJob != null) return;
            PatternTile tile = edit ? PatternTileFor(patternChoice) : null;
            borderEditor = new BorderEditor(tile, edit ? BorderPictureName(patternChoice) : "New pattern",
                edit ? patternPlacement : 1, brushShape);
            borderEditor.BrushSource = this;
        }

        internal void DrawBorderEditor(UiTheme theme, bool explanations)
        {
            int result = borderEditor.Draw(theme, explanations);
            if (result == 0) return;
            try
            {
                if (result != 3) FinishBorderEditor(result == 1);
                borderEditor.Dispose();
                borderEditor = null;
            }
            catch (Exception e) { borderEditor.Error = e.Message; }
        }

        private void FinishBorderEditor(bool save)
        {
            BorderCanvas canvas = borderEditor.Canvas;
            string name = (borderEditor.Name ?? "").Trim();
            if (name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length-4);
            name = MotifName(name.Length == 0 ? "New pattern" : name);
            PatternTile tile = new PatternTile(canvas.Width, canvas.Height, canvas.Pixels);
            if (save)
            {
                string folder = EnsurePatternFolder();
                string path = BorderCanvas.WritePng(folder, name, tile);
                RefreshPatternFiles();
                int index = Array.FindIndex(patternFiles, delegate(string file) { return string.Equals(file, path, StringComparison.OrdinalIgnoreCase); });
                if (index < 0) throw new IOException("The PNG was saved but could not be found in the border patterns folder.");
                patternChoice = PatternBorder.StarterNames.Length + index;
                patternTiles[PatternKey(patternChoice)] = tile;
                name = Path.GetFileName(path);
            }
            else
            {
                if (sessionBorderKey != null) ReleasePattern(sessionBorderKey);
                sessionBorder = tile;
                sessionBorderName = name;
                sessionBorderKey = "session:" + Guid.NewGuid().ToString("N");
                patternChoice = PatternCount - 1;
            }
            patternNone = patternCutout = patternFlip = patternFlipAlong = patternMirror = patternBlendEnds = false;
            patternPainted = true;
            patternPiping = 0;
            patternPlacement = borderEditor.Placement;
            patternStrength = patternRepeat = 100;
            patternKeyFrame = -1; patternPreviewKey = null; patternPreviewAt = 0;
            Message(save ? "Saved and selected " + name + "." : "Selected " + name + " for this session. Edit pattern to save a PNG.");
        }

        private void DisposeBorderEditor()
        {
            if (borderEditor != null) borderEditor.Dispose();
            borderEditor = null;
            foreach (Texture2D t in patternThumbs.Values) if (t) UnityEngine.Object.Destroy(t);
            patternThumbs.Clear();
            if (patternPreview) UnityEngine.Object.Destroy(patternPreview);
            if (patternNoneThumb) UnityEngine.Object.Destroy(patternNoneThumb);
            patternTiles.Clear(); sessionBorder = null;
        }
    }
}
