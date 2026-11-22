using System;
using System.Collections.Generic;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.43.80): the redesigned "2. Layers" section. Layer rows carry their own
    // eye, color swatch, tag, opacity and lock; the short actions sit in one icon row;
    // the other actions are grouped in four labeled cards (their panels open full width
    // below them); the active layer's name and adjustments have their own card.
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class LayerSwatch { internal int Tiles; internal float At; internal bool Any; internal Color Color; }
        private readonly Dictionary<TexturePaintLayer, LayerSwatch> layerSwatches = new Dictionary<TexturePaintLayer, LayerSwatch>();
        private bool layerRenaming, layersTwoColumns = true;
        private float layersWidth;

        private void DrawPaintLayers(UiTheme theme)
        {
            theme.PrepareLayerStyles();
            if (document == null) return;
            // Width from the window (like the mesh / material columns), never from this section's
            // own layout: sizing columns from a measured width made the window grow every frame.
            // The columns get a conservative minimum and stretch into whatever is left.
            if (Event.current.type == EventType.Layout)
            {
                layersWidth = Mathf.Max(0, workChooserWidth - 96);
                layersTwoColumns = layersWidth >= 430;
            }
            if (PaintAcrossCheckedMeshes)
                GUILayout.Label("Layers shown for " + MultiPreviewName() + ". On the model, each texture uses its own active layer.", theme.MeshDetail);
            GUILayout.Label(new GUIContent("Layer stack, top first", "The top layer covers the ones below it. Click a layer's name to work on it; the eye shows or hides it and the lock protects it."), theme.LayerCaption);
            bool scroll = document.Layers.Count > 6;
            if (scroll) layerScroll = GUILayout.BeginScrollView(layerScroll, GUILayout.Height(236));
            for (int i = document.Layers.Count - 1; i >= 0; i--) DrawLayerRow(i, theme);
            if (!document.UsesOriginalLayer) DrawProtectedBaseRow(theme);
            if (scroll) GUILayout.EndScrollView();
            DrawLayerToolbar(theme);
            bool canCombine = GUI.enabled;
            // By Claude (0.43.82): the active layer card sits right under the stack, so its
            // sliders and the 2D view above are on screen together.
            DrawActiveLayerCard(theme, canCombine);
            GUI.enabled = canCombine;
            DrawLayerGroups(theme, canCombine);
            GUI.enabled = canCombine;
            DrawLayerTint(theme, true);
            GUI.enabled = canCombine;
            DrawLayerBakeEffects(theme, true);
            GUI.enabled = canCombine;
            DrawLayerTransfer(theme, true);
            GUI.enabled = canCombine;
            if (Event.current.rawType == EventType.MouseUp) document.CommitOpacity();
        }

        private static bool IsBakedLayer(TexturePaintLayer layer)
        {
            return layer.Baked || Array.IndexOf(BakeLayerNames, layer.Name) >= 0;
        }

        private void DrawLayerRow(int i, UiTheme theme)
        {
            TexturePaintLayer layer = document.Layers[i];
            bool active = i == document.ActiveLayer, hasPaint = document.LayerHasContent(i);
            GUILayout.BeginHorizontal(layer.IsOriginal && !active ? theme.LayerRowBase : active ? theme.LayerRowActive : theme.LayerRow);
            if (GUILayout.Button(new GUIContent(layer.Visible ? theme.IconEye : theme.IconEyeOff, layer.Visible ? "Hide this layer without deleting its paint." : "Show this layer again."), theme.LayerIconButton))
            { int index = i; bool show = !layer.Visible; Attempt(delegate { document.SetLayerVisible(index, show); }); }
            DrawLayerSwatch(layer, hasPaint, theme);
            string origin = layer.IsOriginal ? "An editable copy of the texture at the bottom of the stack. Unlock it to paint, tint, smear or erase. Erasing restores the untouched texture. Lowering opacity fades your edits back to it. Unlock and delete this layer to return to the untouched texture. " :
                IsBakedLayer(layer) ? "Made by Bake effects from the garment's shape. Paint, erase or lower its opacity like any layer. " :
                layer.Imported ? "Loaded from a saved texture-edits file; it may also include changes made since loading. " : "Created during this game session. ";
            string state = hasPaint ? "This layer contains paint or changed channel values. Hiding it or setting opacity to zero does not empty it. Click to work on it."
                : "This layer has no painted pixels, including its paired overtex1 layer if present. You can delete it without losing paint.";
            GUIStyle nameStyle = active ? theme.LayerNameActive : layer.Visible && (hasPaint || layer.IsOriginal) ? theme.LayerName : theme.LayerNameMuted;
            if (GUILayout.Button(new GUIContent(layer.Name, origin + state), nameStyle, GUILayout.ExpandWidth(true), GUILayout.MinWidth(60)))
            {
                document.EndStroke(); document.ActiveLayer = i; if (document.Companion != null) document.Companion.ActiveLayer = i;
                rename = layer.Name; layerRenaming = false;
            }
            if (layer.IsOriginal) GUILayout.Label(new GUIContent(hasPaint ? "base · edited" : "base", "The texture itself at the bottom of the stack."), theme.LayerTagBase);
            else if (IsBakedLayer(layer)) GUILayout.Label(new GUIContent("baked", "Made by Bake effects."), theme.LayerTagBaked);
            else if (layer.Imported) GUILayout.Label(new GUIContent("imported", "Loaded from a saved texture-edits file."), theme.LayerTagImported);
            if (!hasPaint && !layer.IsOriginal) GUILayout.Label(new GUIContent("empty", "No paint on this layer yet."), theme.LayerMuted);
            if (layer.Blend != 0) GUILayout.Label(new GUIContent(TexturePaintDocument.BlendNames[Mathf.Clamp(layer.Blend, 0, 7)].ToLowerInvariant(), "This layer's blend mode (see Blend in the active layer card)."), theme.LayerMuted); // By Claude (0.43.95)
            GUILayout.Label(new GUIContent(Mathf.RoundToInt(layer.Opacity * 100) + "%", "This layer's opacity. Change it with Opacity in the active layer card below."),
                active ? theme.LayerPercentActive : theme.LayerPercent, GUILayout.Width(40));
            if (GUILayout.Button(new GUIContent(layer.Locked ? theme.IconLock : theme.IconLockOpen,
                layer.Locked ? "Locked: it cannot be painted, erased or deleted. Click to unlock it." : "Lock this layer so painting, erasing and Delete cannot change it."), theme.LayerIconButton))
            { int index = i; bool lockIt = !layer.Locked; Attempt(delegate { document.SetLayerLockedAt(index, lockIt); }); }
            GUILayout.EndHorizontal();
        }

        private void DrawProtectedBaseRow(UiTheme theme)
        {
            Rect row = GUILayoutUtility.GetRect(1, 30, GUILayout.ExpandWidth(true));
            if (Event.current.type != EventType.Repaint) return;
            theme.LayerRowBase.Draw(row, false, false, false, false);
            DrawDashedFrame(row, new Color(.27f, .33f, .42f, 1));
            GUI.DrawTexture(new Rect(row.x + 10, row.y + 7, 16, 16), theme.IconBase);
            GUI.Label(new Rect(row.x + 34, row.y + 5, row.width - 40, 20), new GUIContent("Original texture   ·   protected base"), theme.LayerNameMuted);
        }

        private static void DrawDashedFrame(Rect r, Color color)
        {
            Color before = GUI.color; GUI.color = color;
            for (float x = r.x; x < r.xMax; x += 7)
            {
                float w = Mathf.Min(4, r.xMax - x);
                GUI.DrawTexture(new Rect(x, r.y, w, 1), Texture2D.whiteTexture); GUI.DrawTexture(new Rect(x, r.yMax - 1, w, 1), Texture2D.whiteTexture);
            }
            for (float y = r.y; y < r.yMax; y += 7)
            {
                float h = Mathf.Min(4, r.yMax - y);
                GUI.DrawTexture(new Rect(r.x, y, 1, h), Texture2D.whiteTexture); GUI.DrawTexture(new Rect(r.xMax - 1, y, 1, h), Texture2D.whiteTexture);
            }
            GUI.color = before;
        }

        // A small square: the layer's main color (average of its paint), or a checkerboard when empty.
        private void DrawLayerSwatch(TexturePaintLayer layer, bool hasPaint, UiTheme theme)
        {
            Rect r = GUILayoutUtility.GetRect(20, 20, GUILayout.Width(20), GUILayout.Height(20));
            if (Event.current.type != EventType.Repaint) return;
            r.y += 2;
            LayerSwatch swatch = SwatchFor(layer);
            Color before = GUI.color;
            GUI.color = new Color(.36f, .44f, .58f, 1); GUI.DrawTexture(r, Texture2D.whiteTexture);
            Rect inside = new Rect(r.x + 1, r.y + 1, r.width - 2, r.height - 2);
            if (hasPaint && swatch.Any) { GUI.color = swatch.Color; GUI.DrawTexture(inside, Texture2D.whiteTexture); }
            else { GUI.color = Color.white; GUI.DrawTextureWithTexCoords(inside, theme.LayerChecker, new Rect(0, 0, inside.width / 6f, inside.height / 6f)); }
            GUI.color = before;
        }

        private LayerSwatch SwatchFor(TexturePaintLayer layer)
        {
            LayerSwatch swatch;
            float now = Time.realtimeSinceStartup;
            if (layerSwatches.TryGetValue(layer, out swatch) && swatch.Tiles == layer.Tiles.Count && now - swatch.At < 1.5f) return swatch;
            if (swatch == null)
            {
                if (layerSwatches.Count > 64) layerSwatches.Clear();
                layerSwatches[layer] = swatch = new LayerSwatch();
            }
            swatch.Tiles = layer.Tiles.Count; swatch.At = now;
            double r = 0, g = 0, b = 0, weight = 0;
            int step = Math.Max(1, layer.Tiles.Count / 48), index = 0;
            foreach (var tile in layer.Tiles.Values)
            {
                if (index++ % step != 0 || tile == null) continue;
                for (int at = 0; at + 7 < tile.Length; at += 8 * 37)
                {
                    float w = Math.Max(tile[at + 4], Math.Max(tile[at + 5], tile[at + 6])) / 255f;
                    if (w <= 0) continue;
                    r += tile[at] * w; g += tile[at + 1] * w; b += tile[at + 2] * w; weight += w;
                }
            }
            swatch.Any = weight > 0;
            if (swatch.Any) swatch.Color = new Color((float)(r / weight / 255), (float)(g / weight / 255), (float)(b / weight / 255), 1);
            return swatch;
        }

        private void DrawLayerToolbar(UiTheme theme)
        {
            GUILayout.BeginHorizontal();
            bool before = GUI.enabled;
            int activeIndex = document.ActiveLayer;
            bool originalActive = document.Active.IsOriginal;
            if (GUILayout.Button(new GUIContent(" Add", theme.IconAdd, "Add a new empty layer on top of the stack."), theme.LayerTool))
                Attempt(delegate { document.AddLayer(); rename = document.Active.Name; layerRenaming = false; });
            // By Claude (0.50.67): Copy puts an exact copy of the selected layer directly above it.
            // By Claude (0.50.68): with a selection it is "Copy selection" and copies only what is inside it.
            bool fullStack = document.Layers.Count >= TexturePaintDocument.MaxLayers;
            bool copySelection = HasCopySelection;
            GUI.enabled = before && !fullStack && !document.InStroke;
            if (GUILayout.Button(new GUIContent(copySelection ? " Copy selection" : " Copy", theme.IconCopy, fullStack ? "This texture already has 16 layers. Delete or combine layers to make a copy." :
                copySelection ? "Copy only what is inside the current selection (selected faces, Brush selection or Select by color) from the selected layer to a new layer directly above it, with the same opacity, blend mode and adjustments. The layer itself is unchanged. Clear the selection to copy the whole layer. Undo removes the copy." :
                originalActive ? "Make an ordinary, unlocked copy of the Original texture layer directly above it. The Original layer stays as it is. Make a selection first to copy only part of it. Undo removes the copy." :
                "Make an exact copy of the selected layer directly above it, with the same opacity, blend mode and adjustments. Painting on one never changes the other. Make a selection first to copy only part of it. Undo removes the copy."), theme.LayerTool))
                Attempt(delegate { CopyLayerOrSelection(); rename = document.Active.Name; layerRenaming = false; });
            // The Original texture layer always stays at the bottom.
            GUI.enabled = before && !originalActive && activeIndex < document.Layers.Count - 1;
            if (GUILayout.Button(new GUIContent(" Up", theme.IconUp, originalActive ? "The Original texture layer always stays at the bottom." : "Move the selected layer up one place."), theme.LayerTool))
                Attempt(delegate { document.MoveLayer(1); });
            GUI.enabled = before && !originalActive && activeIndex > 0 && !document.Layers[activeIndex - 1].IsOriginal;
            if (GUILayout.Button(new GUIContent(" Down", theme.IconDown, originalActive ? "The Original texture layer always stays at the bottom." :
                activeIndex > 0 && document.Layers[activeIndex - 1].IsOriginal ? "Layers cannot go below the Original texture layer." : "Move the selected layer down one place."), theme.LayerTool))
                Attempt(delegate { document.MoveLayer(-1); });
            GUI.enabled = before && !originalActive;
            if (GUILayout.Button(new GUIContent(" Rename", theme.IconRename, originalActive ? "The Original texture layer keeps its name." : "Give the selected layer a new name (in the active layer card below)."), theme.LayerTool))
            { rename = document.Active.Name; layerRenaming = true; }
            GUI.enabled = before && !document.Active.Locked;
            if (GUILayout.Button(new GUIContent(" Delete", theme.IconDelete, document.Active.Locked ? "This layer is locked. Unlock it to delete it." : "Remove the selected layer. Undo can restore it."),
                document.Active.Locked ? theme.LayerTool : theme.LayerToolDanger))
                Attempt(delegate { document.DeleteLayer(); rename = document.Active.Name; layerRenaming = false; });
            GUI.enabled = before;
            GUILayout.EndHorizontal();
        }

        // Only one of the Tint / Bake effects / Send panels is open at a time.
        private void OpenLayerPanel(int which)
        {
            layerTintOpen = which == 1;
            bakeOpen = which == 2;
            if (!bakeOpen) glossPickTarget = null;
            bool transfer = which == 3;
            if (transfer != layerTransferOpen)
            {
                layerTransferOpen = transfer; layerTransferPicked.Clear(); layerTransferChoice = -1;
                if (transfer && document != null && !document.Active.IsOriginal) layerTransferPicked.Add(document.Active);
            }
        }

        private void DrawLayerGroups(UiTheme theme, bool canCombine)
        {
            float column = Mathf.Floor((layersWidth - 8) / 2);
            for (int row = 0; row < 2; row++)
            {
                if (layersTwoColumns) GUILayout.BeginHorizontal();
                for (int c = 0; c < 2; c++)
                {
                    int g = row * 2 + c;
                    if (layersTwoColumns) GUILayout.BeginVertical(theme.LayerGroupCards[g], GUILayout.MinWidth(column), GUILayout.ExpandWidth(true));
                    else GUILayout.BeginVertical(theme.LayerGroupCards[g]);
                    GUI.enabled = canCombine;
                    DrawLayerGroup(g, theme, canCombine);
                    GUI.enabled = canCombine;
                    GUILayout.EndVertical();
                    if (layersTwoColumns && c == 0) GUILayout.Space(8);
                }
                if (layersTwoColumns) GUILayout.EndHorizontal();
            }
        }

        private static readonly string[] LayerGroupNames = { "New layer from", "Change this layer", "Effects from the mesh", "Whole stack" };
        private static readonly string[] LayerGroupHints = {
            "Start a new layer from the texture itself or from an image file.",
            "Move, resize, rotate or recolor the selected layer.",
            "Work out shading, highlights or stitching from the garment's shape and add it as a new layer.",
            "Actions on all the layers together." };

        private void DrawLayerGroup(int g, UiTheme theme, bool canCombine)
        {
            GUILayout.Label(new GUIContent(" " + LayerGroupNames[g], theme.LayerGroupIcons[g], LayerGroupHints[g]), theme.LayerGroupTitles[g]);
            if (g == 0)
            {
                GUI.enabled = canCombine && document.CanAddOriginalLayer;
                if (GUILayout.Button(new GUIContent(" Original texture", theme.IconOriginal, document.UsesOriginalLayer
                        ? "This texture already has an Original texture layer at the bottom of the list."
                        : "Add an editable copy of the image as a locked bottom layer named Original texture. Unlock it to paint, tint, smear or erase. The underlying source image stays intact."), theme.LayerGroupButton))
                    Attempt(delegate { document.AddOriginalLayer(); rename = document.Active.Name; layerRenaming = false; });
                GUI.enabled = canCombine && CanImportImage && document.Layers.Count < TexturePaintDocument.MaxLayers;
                if (GUILayout.Button(new GUIContent(placement != null ? " Placing an image…" : " Image file…", theme.IconImport,
                        placement != null ? "Finish placing the current image first: Place or Cancel above the 2D view." : ImportImageHint), theme.LayerGroupButton))
                    placementRequest = RequestImport;
            }
            else if (g == 1)
            {
                GUI.enabled = canCombine && CanTransformLayer;
                if (GUILayout.Button(new GUIContent(TransformingLayer ? " Transforming…" : " Transform…", theme.IconTransform,
                        TransformingLayer ? "Finish the current transform first: Apply or Cancel above the 2D view." : TransformLayerHint), theme.LayerGroupButton))
                    placementRequest = RequestTransform;
                GUI.enabled = canCombine;
                DrawLayerTint(theme, false);
            }
            else if (g == 2)
            {
                DrawLayerBakeEffects(theme, false);
                GUILayout.Label("Shading, light, dirt, stitches, ombre and more", theme.LayerCaption); // By Claude (0.43.92)
            }
            else
            {
                GUI.enabled = canCombine && document.VisibleLayerCount > 1;
                if (GUILayout.Button(new GUIContent(" Combine visible", theme.IconCombine, "Combine every visible layer into one, preserving the current appearance. Hidden layers stay separate and the original texture stays protected. This includes visible locked layers. Undo restores the separate layers."), theme.LayerGroupButton))
                    Attempt(delegate { document.CombineVisibleLayers(); rename = document.Active.Name; layerRenaming = false; });
                GUI.enabled = canCombine;
                DrawLayerTransfer(theme, false);
            }
        }

        private void DrawActiveLayerCard(UiTheme theme, bool canCombine)
        {
            TexturePaintLayer layer = document.Active;
            GUILayout.BeginVertical(theme.LayerActiveCard);
            GUILayout.BeginHorizontal();
            DrawLayerSwatch(layer, document.LayerHasContent(document.ActiveLayer), theme);
            if (layerRenaming && !layer.IsOriginal)
            {
                rename = GUILayout.TextField(rename ?? "", GUILayout.ExpandWidth(true));
                if (GUILayout.Button(new GUIContent("Save name", "Use this name for the selected layer. Undo restores the old name."), GUILayout.ExpandWidth(false)))
                { string name = rename; Attempt(delegate { document.RenameLayer(name); }); layerRenaming = false; }
                if (GUILayout.Button(new GUIContent("Cancel", "Keep the current name."), GUILayout.ExpandWidth(false))) { rename = layer.Name; layerRenaming = false; }
            }
            else
            {
                if (layerRenaming) layerRenaming = false;
                GUILayout.Label(new GUIContent(layer.Name, "The layer the sliders below, painting and the layer actions work on."), theme.LayerActiveTitle, GUILayout.ExpandWidth(false));
                GUILayout.Label("active layer", theme.LayerMuted);
                GUILayout.FlexibleSpace();
                bool saturationAllowed = mode == 0 && !mainTransparency || mode == OverlayMode;
                bool adjustAllowed = !IsNormalTarget && !(mode == 0 && mainTransparency);
                GUI.enabled = canCombine && (adjustAllowed && layer.HasAdjustments || saturationAllowed && layer.Saturation != 1);
                if (GUILayout.Button(new GUIContent(" Reset", theme.IconReset, "Put this layer's saturation back to 100%, brightness to 0% and contrast to 100% (opacity stays). Undo restores them."), theme.LayerTool))
                {
                    if (saturationAllowed) document.SetLayerSaturation(1);
                    if (adjustAllowed) { document.SetLayerBrightness(0); document.SetLayerContrast(1); }
                    document.CommitOpacity();
                }
                GUI.enabled = canCombine;
            }
            GUILayout.EndHorizontal();
            GUILayout.Space(4);
            bool saturationOk = mode == 0 && !mainTransparency || mode == OverlayMode;
            bool adjustOk = !IsNormalTarget && !(mode == 0 && mainTransparency);
            float column = Mathf.Floor((layersWidth - 20 - 16) / 2);
            for (int row = 0; row < 2; row++)
            {
                if (layersTwoColumns) GUILayout.BeginHorizontal();
                for (int c = 0; c < 2; c++)
                {
                    int s = row * 2 + c;
                    if (layersTwoColumns) GUILayout.BeginVertical(GUILayout.MinWidth(column), GUILayout.ExpandWidth(true)); else GUILayout.BeginVertical();
                    if (s == 0)
                    {
                        GUI.enabled = canCombine;
                        document.SetLayerOpacity(LayerCardSlider(theme, "Opacity", "opacity", layer.Opacity, 0, 1, null));
                    }
                    else if (s == 1)
                    {
                        GUI.enabled = canCombine && saturationOk;
                        document.SetLayerSaturation(LayerCardSlider(theme, "Saturation", "saturation", layer.Saturation, 0, 2, saturationOk
                            ? "Adjust this layer's colors: 0% is grayscale, 100% unchanged, 200% stronger colors. Saved with your layers; Undo restores the previous setting. Transparency is unchanged."
                            : "Saturation adjusts colors and is unavailable for masks, transparency and normal maps."));
                    }
                    else if (s == 2)
                    {
                        GUI.enabled = canCombine && adjustOk;
                        document.SetLayerBrightness(LayerCardSlider(theme, "Brightness", "brightness", layer.Brightness, -1, 1, adjustOk
                            ? "Make this layer's paint lighter or darker: 0% unchanged, -100% black, +100% white. Only the paint on this layer changes, never the texture under it. Saved with your layers; Undo restores the previous value."
                            : "Brightness changes colors, so it is not available for normal maps or for the Main texture's transparency."));
                    }
                    else
                    {
                        GUI.enabled = canCombine && adjustOk;
                        document.SetLayerContrast(LayerCardSlider(theme, "Contrast", "contrast", layer.Contrast, 0, 2, adjustOk
                            ? "Spread this layer's light and dark parts apart or pull them together: 100% unchanged, 0% flat gray, 200% strong. Only the paint on this layer changes. Saved with your layers; Undo restores the previous value."
                            : "Contrast changes colors, so it is not available for normal maps or for the Main texture's transparency."));
                    }
                    GUI.enabled = canCombine;
                    GUILayout.EndVertical();
                    if (layersTwoColumns && c == 0) GUILayout.Space(16);
                }
                if (layersTwoColumns) GUILayout.EndHorizontal();
            }
            DrawLayerBlend(theme, canCombine); // By Claude (0.43.95)
            GUILayout.EndVertical();
        }

        // By Claude (0.43.95): how the active layer mixes with what is under it (live).
        private static readonly GUIContent[] LayerBlendContent = {
            new GUIContent("Normal", "The layer's colors cover what is under them (as before)."),
            new GUIContent("Multiply", "Darkens: the layer's color multiplies the colors under it, so the pattern underneath shows through. Ideal for shading and dirt."),
            new GUIContent("Screen", "Lightens: the opposite of Multiply. Ideal for highlights and glow."),
            new GUIContent("Overlay", "Adds contrast: dark parts get darker and light parts lighter, depending on the color under it."),
            new GUIContent("Soft light", "A gentler Overlay: soft light and shade over the colors under it."),
            new GUIContent("Darken", "Keeps whichever is darker: the layer or what is under it."),
            new GUIContent("Lighten", "Keeps whichever is lighter: the layer or what is under it."),
            new GUIContent("Add", "Adds the layer's color to the colors under it: a bright, glowing look.")
        };
        private void DrawLayerBlend(UiTheme theme, bool canCombine)
        {
            var layer = document.Active;
            if (layer.IsOriginal || IsNormalTarget) return;
            GUILayout.Space(4);
            GUILayout.Label(new GUIContent("Blend: " + TexturePaintDocument.BlendNames[Mathf.Clamp(layer.Blend, 0, 7)], "How this layer mixes with the layers and texture under it. It updates live when you repaint underneath. Undo restores the previous mode."), theme.LayerSliderLabel);
            bool before = GUI.enabled;
            GUI.enabled = canCombine && !Busy && !gesture;
            for (int row = 0; row < 2; row++)
            {
                var content = new GUIContent[4];
                for (int i = 0; i < 4; i++) content[i] = LayerBlendContent[row * 4 + i];
                int current = layer.Blend / 4 == row ? layer.Blend % 4 : -1;
                int picked = GUILayout.Toolbar(current, content);
                if (picked >= 0 && picked != current) { int mode = row * 4 + picked; Attempt(delegate { document.SetLayerBlend(mode); }); }
            }
            GUI.enabled = before;
        }

        private float LayerCardSlider(UiTheme theme, string label, string setting, float value, float minimum, float maximum, string explanation)
        {
            int percent = Mathf.RoundToInt(value * 100);
            string tooltip = explanation ?? UiExplanations.Content("Layer " + setting + ": " + percent + "%").tooltip;
            GUILayout.Label(new GUIContent(label + ": " + percent + "%", tooltip), theme.LayerSliderLabel);
            return GUILayout.HorizontalSlider(value, minimum, maximum);
        }
    }
}
