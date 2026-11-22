using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    // By Claude (0.43.57, modes 0.43.58): tint the visible parts of a layer one color.
    // Replace color: every visible pixel becomes exactly the tint color (red, green and
    //   blue), keeping its transparency. For color textures (Main texture, overlays).
    // Mask channels only: each red, green or blue channel that is not black in the tint
    //   is set to that value; a black channel is left out of the layer, so the texture
    //   below keeps its own value there. For masks, where each channel is separate data
    //   (pure red on a Detail mask writes only the red/specular channel).
    // Alpha is never changed.
    internal static class LayerTint
    {
        internal static bool HasColor(Color32 tint) { return tint.r != 0 || tint.g != 0 || tint.b != 0; }

        // Tints one 32 x 32 layer tile in place (8 bytes per pixel: RGBA values, then RGBA
        // coverage). Returns the number of pixels that still carry paint.
        internal static int TintTile(byte[] tile, Color32 tint, bool masksOnly)
        {
            int painted = 0;
            for (int at = 0; at < tile.Length; at += 8)
            {
                if (masksOnly)
                {
                    for (int c = 0; c < 3; c++)
                    {
                        if (tile[at + 4 + c] == 0) continue;
                        byte value = c == 0 ? tint.r : c == 1 ? tint.g : tint.b;
                        if (value == 0) { tile[at + 4 + c] = 0; tile[at + c] = 0; }
                        else tile[at + c] = value;
                    }
                }
                else
                {
                    // The pixel's visibility is its strongest color coverage; all three
                    // channels take the tint at that coverage, so the color is exact.
                    byte coverage = Math.Max(tile[at + 4], Math.Max(tile[at + 5], tile[at + 6]));
                    if (coverage != 0)
                    {
                        tile[at] = tint.r; tile[at + 1] = tint.g; tile[at + 2] = tint.b;
                        tile[at + 4] = tile[at + 5] = tile[at + 6] = coverage;
                    }
                }
                if (tile[at + 4] != 0 || tile[at + 5] != 0 || tile[at + 6] != 0 || tile[at + 7] != 0) painted++;
            }
            return painted;
        }

        // Replaces the layer's tiles with tinted copies (tiles can be shared with other
        // layers or with Undo, so they are never changed in place).
        internal static void Tint(TexturePaintLayer layer, Color32 tint, bool masksOnly)
        {
            if (masksOnly && !HasColor(tint)) throw new InvalidOperationException("Choose a tint color that is not black, or use Replace color.");
            var keys = new List<int>(layer.Tiles.Keys);
            int painted = 0;
            foreach (int key in keys)
            {
                byte[] tile = layer.Tiles[key];
                if (tile == null) continue;
                var copy = (byte[])tile.Clone();
                int count = TintTile(copy, tint, masksOnly);
                if (count == 0) layer.Tiles.Remove(key);
                else { layer.Tiles[key] = copy; painted += count; }
            }
            layer.ContentPixels = painted;
        }

        // Mask textures keep separate data in each channel; color textures show the color.
        internal static bool MaskTexture(int mode) { return mode >= 1 && mode <= 4; }

        // Plain words for what the tint changes.
        internal static string Rule(Color32 tint, bool masksOnly)
        {
            if (!masksOnly) return "Every visible part of the layer becomes exactly this color. Transparency and soft edges stay the same.";
            if (!HasColor(tint)) return "Choose a color that is not black; black channels are left unchanged, so a black tint would remove the layer's paint.";
            var written = new List<string>(); var kept = new List<string>();
            (tint.r != 0 ? written : kept).Add("red"); (tint.g != 0 ? written : kept).Add("green"); (tint.b != 0 ? written : kept).Add("blue");
            if (kept.Count == 0) return "Writes red, green and blue with this color.";
            return "Writes only " + String.Join(" and ", written.ToArray()) + "; " + String.Join(" and ", kept.ToArray()) +
                " under this paint stay as they are in the texture.";
        }
    }

    internal sealed partial class TexturePaintDocument
    {
        // By Claude (0.43.57): tint the active layer, with Undo.
        internal void TintActiveLayer(Color32 tint, bool masksOnly)
        {
            if (Active.Locked) throw new InvalidOperationException("Unlock the layer before tinting it.");
            if (masksOnly && !LayerTint.HasColor(tint)) throw new InvalidOperationException("Choose a tint color that is not black, or use Replace color.");
            EndStroke();
            if (Active.IsOriginal) CheckOperationMemory((long)Active.Tiles.Count * TileBytes);
            // Prepare the tint before replacing the live layer. Original
            // texture copies may have a full image of tiles to allocate.
            var tinted = Active.Copy();
            LayerTint.Tint(tinted, tint, masksOnly);
            // Save and base refresh use this cache to tell edits from the
            // untouched source. Tint replaces tiles outside the stroke path.
            if (tinted.IsOriginal) tinted.Differs = null;
            Structural(delegate { Layers[ActiveLayer] = tinted; });
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private bool layerTintOpen, transferTint;
        private Color layerTintColor = new Color(1f, 0f, 0f, 1f);
        private const string LayerTintColorId = "texture-paint-layer-tint";
        // -1: automatic (Mask channels only for masks, Replace color otherwise); 0/1: chosen.
        private int layerTintChoice = -1, transferTintChoice = -1;
        private int layerTintChoiceMode = -1, transferTintChoiceMode = -1;

        private static readonly GUIContent[] TintModeContent = {
            new GUIContent("Replace color", "Every visible part of the layer becomes exactly the tint color, like recoloring a sticker. Use it for the Main texture and other color textures."),
            new GUIContent("Mask channels only", "Write only the red, green or blue channels that are not black in the tint color; the other channels under the paint keep the texture's values. Use it for masks, where each channel is separate data (pure red on a Detail mask writes only the red channel).")
        };

        // Which mode applies for a texture of this kind: the user's pick for that kind,
        // otherwise automatic. A different kind of texture starts automatic again.
        private static bool TintMasksOnly(ref int choice, ref int choiceMode, int textureMode)
        {
            bool mask = LayerTint.MaskTexture(textureMode);
            if (choiceMode != (mask ? 1 : 0)) { choice = -1; choiceMode = mask ? 1 : 0; }
            return choice < 0 ? mask : choice == 1;
        }

        private bool DrawTintMode(ref int choice, ref int choiceMode, int textureMode)
        {
            bool masksOnly = TintMasksOnly(ref choice, ref choiceMode, textureMode);
            int picked = GUILayout.Toolbar(masksOnly ? 1 : 0, TintModeContent);
            if (picked != (masksOnly ? 1 : 0)) { choice = picked; masksOnly = picked == 1; }
            return masksOnly;
        }

        // By Claude (0.43.80): panel false draws the button (in the "Change this layer" card),
        // true draws the open panel (full width under the cards).
        private void DrawLayerTint(UiTheme theme, bool panel)
        {
            if (document == null) return;
            bool before = GUI.enabled;
            if (!panel)
            {
                bool open = GUILayout.Toggle(layerTintOpen, new GUIContent(" Tint…", theme.IconTint,
                    "Recolor everything visible on the active layer with one color. Undo restores the original colors."), theme.LayerGroupButton);
                if (open != layerTintOpen) OpenLayerPanel(open ? 1 : 0);
                return;
            }
            if (!layerTintOpen) return;
            GUILayout.Label(new GUIContent("Tint " + document.Active.Name), theme.LayerGroupTitles[1]);
            GUILayout.BeginVertical(theme.MeshPanel);
            layerTintColor = picker.Draw(LayerTintColorId, "Tint color", layerTintColor, theme, "Display color");
            bool masksOnly = DrawTintMode(ref layerTintChoice, ref layerTintChoiceMode, mode);
            GUILayout.Label(LayerTint.Rule(layerTintColor, masksOnly), theme.MeshDetail);
            var active = document.Active;
            string why = active.Locked ? "This layer is locked. Click its padlock to unlock it before tinting." : null;
            if (why != null) GUILayout.Label(why, theme.MeshDetail);
            GUI.enabled = before && why == null && !Busy && !gesture && (!masksOnly || LayerTint.HasColor(layerTintColor));
            if (GUILayout.Button(new GUIContent("Apply tint to " + active.Name,
                "Recolor the visible parts of this layer with the tint color. Its shape, opacity and soft edges stay the same. Undo restores the original colors."),
                GUI.enabled ? theme.PendingWrappedButton : theme.WrappedButton))
            {
                Color tint = layerTintColor;
                Attempt(delegate { document.TintActiveLayer(tint, masksOnly); });
            }
            GUI.enabled = before;
            GUILayout.EndVertical();
        }

        // In the Send layers panel: tint the copies on the way (the layers here keep their colors).
        // The mode follows the chosen destination (masks: Mask channels only).
        private void DrawTransferTint(UiTheme theme, int destinationMode)
        {
            transferTint = GUILayout.Toggle(transferTint, new GUIContent("Tint the sent layers",
                "Recolor the copies that arrive in the other texture with one color, for example red for the specular part of a Detail mask. The layers here keep their colors."));
            if (!transferTint) return;
            layerTintColor = picker.Draw(LayerTintColorId, "Tint color", layerTintColor, theme, "Display color");
            if (destinationMode < 0) { GUILayout.Label("Choose where to send the layers first.", theme.MeshDetail); return; }
            bool masksOnly = DrawTintMode(ref transferTintChoice, ref transferTintChoiceMode, destinationMode);
            GUILayout.Label(LayerTint.Rule(layerTintColor, masksOnly), theme.MeshDetail);
        }

        private bool TransferTintMasksOnly(int destinationMode) { return TintMasksOnly(ref transferTintChoice, ref transferTintChoiceMode, destinationMode); }
    }
}
