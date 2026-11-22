using System;
using System.IO;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private bool editorDrawVisited, editorErase;
        private ColorWheelPicker editorPicker = new ColorWheelPicker();
        private Color editorInk = Color.black;
        private static bool BrushImageHasColors(byte[] pixels)
        {
            for (int i = 0; i < pixels.Length; i += 4)
            if (pixels[i + 3] > 0 && Math.Max(pixels[i], Math.Max(pixels[i + 1], pixels[i + 2])) - Math.Min(pixels[i], Math.Min(pixels[i + 1], pixels[i + 2])) > 8)
                return true;
            return false;
        }
        private void DrawBrushDrawingOptions(UiTheme theme)
        {
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent("Copy current brush", "Replace this canvas with the currently equipped brush. Undo can restore your drawing.")))
                Attempt(delegate
                {
                    brushEditor.Checkpoint();
                    brushEditor.ReplaceArtwork(brushShape);
                });
            if (GUILayout.Button(new GUIContent("Load image…", "Load a PNG up to 2048 pixels per side. Colored images keep their colors and transparency; grayscale images use black as coverage and white as transparency. Choose Color image before loading to keep white in a grayscale picture.")))
                Attempt(delegate
                {
                    string path = TexturePaintFileDialog.Choose(false, PluginOutputPaths.PaintingBrushes, "", "PNG images\0*.png\0\0", "png");
                    if (string.IsNullOrEmpty(path))
                        return;
                    TextureBrushShape shape = ReadBrushShape(path, false, brushEditor.Colors ? (bool?)true : null);
                    brushEditor.Checkpoint();
                    brushEditor.ReplaceArtwork(shape);
                });
            GUILayout.EndHorizontal();
            int choice = GUILayout.Toolbar(brushEditor.Colors ? 1 : 0, new[] { new GUIContent("Grayscale shape", "A stencil: black paints, white is empty, and gray gives partial coverage. Equipped brushes use your chosen painting color. Switching from color converts brightness to coverage; Undo restores it."), new GUIContent("Color image", "Keep the artwork's own colors, including white. Transparent pixels leave the model unchanged. Equipped stamps hide color and saturation controls.") });
            if ((choice == 1) != brushEditor.Colors)
            {
                brushEditor.Checkpoint();
                brushEditor.DrawingColors(choice == 1);
            }
            editorErase = GUILayout.Toolbar(editorErase ? 1 : 0, new[] { new GUIContent("Draw", "Hold and drag to draw on this brush. A click makes one mark. A paintbrush beside the pointer identifies Draw; the circle shows the affected area."), new GUIContent("Eraser", "Remove artwork to transparency. The eraser beside the pointer identifies this tool; the circle shows the affected area. Undo restores erased artwork.") }) == 1;
            if (brushEditor.Colors && !editorErase)
                editorInk = editorPicker.Draw("brush-editor-ink", "Drawing color", editorInk, theme, "Brush artwork");
            editorSize = PaintSlider("Draw size", editorSize, 1, brushEditor.MaximumDiameter, " px", "Diameter of the drawing circle in artwork pixels. The maximum follows the canvas size.", theme, false);
            editorStrength = PaintSlider("Draw strength", editorStrength * 100, 1, 100, "%", "How much each movement adds or erases. Lower strength builds up gradually.", theme, false) / 100;
            editorSoftness = PaintSlider("Draw softness", editorSoftness * 100, 0, 100, "%", "Soften the edges of your marks. A hard brush gives a crisp edge.", theme, false) / 100;
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent("Undo", "Undo the last drawing, warp, clear or image replacement.")))
                brushEditor.Undo(false);
            if (GUILayout.Button(new GUIContent("Redo", "Restore the last undone edit.")))
                brushEditor.Undo(true);
            if (GUILayout.Button(new GUIContent("Clear", "Empty the artwork. Undo can restore it."), theme.DangerWrappedButton))
            {
                brushEditor.Checkpoint();
                brushEditor.ClearArtwork();
            }
            GUILayout.EndHorizontal();
        }
    }
}
