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
        private bool focusLayerRename;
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
            if (MultiMeshPainting)
            {
                GUILayout.Label("Layers shown for " + MultiPreviewName() + ". On the model, each texture uses its own active layer.", theme.MeshDetail);
                bool supported = LinkControlsAvailable;
                bool enabledBefore = GUI.enabled;
                GUI.enabled = enabledBefore && supported;
                bool value = GUILayout.Toggle(supported && linkMultiLayers, new GUIContent("Link layer creation, deletion and settings", supported
                    ? "Add creates linked layers on checked textures. Their blend mode, sliders and Reset work together. Delete removes linked layers on checked meshes. Turn this off to adjust one texture at a time. Meshes sharing a texture always share its layer."
                    : "This texture type is edited on the current texture only."));
                if (supported) linkMultiLayers = value;
                GUI.enabled = enabledBefore;
            }
            DrawLayerStackHeader(theme); // By Claude (0.50.114): arrows step through the checked meshes' layer stacks
            bool panelEnabled = GUI.enabled;
            bool decisionPending = BakeDecisionPending;
            if (decisionPending) GUILayout.Label("Bake preview · " + FinishBakeFirst, theme.MeshDetail);
            GUI.enabled = panelEnabled && !decisionPending;
            bool scroll = document.Layers.Count > 6;
            if (scroll) layerScroll = GUILayout.BeginScrollView(layerScroll, GUILayout.Height(236));
            for (int i = document.Layers.Count - 1; i >= 0; i--) if (!document.Layers[i].IsMask) DrawLayerRow(i, theme); // By Claude (0.50.109): masks show in their layer's row
            if (!document.UsesOriginalLayer) DrawProtectedBaseRow(theme);
            if (scroll) GUILayout.EndScrollView();
            DrawLayerToolbar(theme);
            bool canCombine = GUI.enabled;
            // By Claude (0.43.82): the active layer card sits right under the stack, so its
            // sliders and the 2D view above are on screen together.
            DrawActiveLayerCard(theme, canCombine);
            GUI.enabled = canCombine;
            DrawLayerGroups(theme, panelEnabled);
            GUI.enabled = canCombine;
            DrawNormalBrushImport(theme, true);
            GUI.enabled = canCombine;
            DrawLayerTint(theme, true);
            GUI.enabled = panelEnabled;
            DrawLayerBakeEffects(theme, true);
            GUI.enabled = canCombine;
            DrawLayerTransfer(theme, true);
            GUI.enabled = panelEnabled;
            if (!decisionPending && Event.current.rawType == EventType.MouseUp) CommitLayerSettings();
        }

        private static readonly GUIContent ImportedLayerBadge = new GUIContent("imported", "Artwork from an imported image or saved layer file.");
        private static readonly GUIContent BakedLayerBadge = new GUIContent("baked", "Artwork created with Bake effects.");
        private static readonly GUIContent OverlayLayerBadge = new GUIContent("Overlay", "Copied from the character’s body overlay.");
        private static readonly GUIContent UnderlayLayerBadge = new GUIContent("Underlay", "Copied from the character’s body underlay.");

        private static GUIContent SourceImageBadge(TexturePaintLayer layer)
        {
            switch (layer.SkinSource)
            {
                case SkinLayerSource.Overlay: return OverlayLayerBadge;
                case SkinLayerSource.Underlay: return UnderlayLayerBadge;
                default: return layer.Imported ? ImportedLayerBadge : null;
            }
        }

        private void DrawLayerRow(int i, UiTheme theme)
        {
            TexturePaintLayer layer = document.Layers[i];
            bool active = i == document.OwnerIndex(document.ActiveLayer), hasPaint = document.LayerHasContent(i); // By Claude (0.50.109): also while painting its mask
            GUIStyle row = (i & 1) == 0 ? theme.LayerRow : theme.LayerRowAlternate;
            row = active ? theme.LayerRowActive : layer.IsOriginal ? theme.LayerRowBase : row;
            GUIContent sourceBadge = SourceImageBadge(layer);
            bool separateTags = layersWidth < 430f && (LinkLive(layer) || (sourceBadge != null && layer.Baked));
            if (separateTags) { GUILayout.BeginVertical(row); GUILayout.BeginHorizontal(); }
            else GUILayout.BeginHorizontal(row);
            bool clippedRow = layer.ClipToBelow && document.CanClipAt(i); // By Claude (0.50.109): clipped layers are indented with a blue mark
            if (clippedRow) GUILayout.Label(new GUIContent("↳", "Clipped to the layer below: it only shows where that layer has paint."), theme.LayerClipMark, GUILayout.Width(16));
            if (GUILayout.Button(new GUIContent(layer.Visible ? theme.IconEye : theme.IconEyeOff, layer.Visible ? "Hide this layer without deleting its paint." : "Show this layer again."), theme.LayerIconButton))
            { int index = i; bool show = !layer.Visible; Attempt(delegate { document.SetLayerVisible(index, show); }); }
            if (active && OptionHighlight.On) OptionHighlight.Seen("Layer eye", GUILayoutUtility.GetLastRect()); // By Claude (0.50.283)
            DrawLayerSwatch(layer, hasPaint, theme);
            if (active && document.MaskOf(i) != null && Event.current.type == EventType.Repaint && !document.ActiveIsMask)
            { Rect thumb = GUILayoutUtility.GetLastRect(); Color c = GUI.color; GUI.color = Color.white; GUI.DrawTexture(new Rect(thumb.x - 1, thumb.y + 1, thumb.width + 2, 1), Texture2D.whiteTexture); GUI.DrawTexture(new Rect(thumb.x - 1, thumb.yMax + 2, thumb.width + 2, 1), Texture2D.whiteTexture); GUI.color = c; }
            DrawMaskThumb(i, theme);
            string origin = layer.IsOriginal ? "An editable copy of the texture at the bottom of the stack. Unlock it to paint, tint, smear or erase. Erasing restores the untouched texture. Lowering opacity fades your edits back to it. Unlock and delete this layer to return to the untouched texture. " :
                (sourceBadge != null ? sourceBadge.tooltip + " " : "") + (layer.Baked ? BakedLayerBadge.tooltip + " " : "");
            string state = hasPaint ? "This layer contains paint or changed channel values. Hiding it or setting opacity to zero does not empty it. Click to work on it."
                : "No painted pixels on this texture or its paired overtex1 layer.";
            GUIStyle nameStyle = active ? theme.LayerNameActive : layer.Visible ? theme.LayerName : theme.LayerNameMuted;
            if (IsClippingBase(i)) origin += "Clipping base: the layers clipped above it only show where it has paint. ";
            if (GUILayout.Button(new GUIContent(layer.Name, origin + state), nameStyle, GUILayout.ExpandWidth(true), GUILayout.MinWidth(60)))
            {
                document.EndStroke(); document.ActiveLayer = i; if (document.Companion != null) document.Companion.ActiveLayer = i;
                rename = layer.Name; layerRenaming = false;
            }
            if (!separateTags) DrawLayerTags(layer, hasPaint, theme);
            if (IsClippingBase(i)) GUILayout.Label(new GUIContent("clipping base", "The layers clipped above this one only show where it has paint."), theme.LayerTagBase, GUILayout.ExpandWidth(false)); // By Claude (0.50.109)
            GUILayout.Label(new GUIContent(Mathf.RoundToInt(layer.Opacity * 100) + "%", "This layer's opacity. Change it with Opacity in the active layer card below."),
                active ? theme.LayerPercentActive : theme.LayerPercent, GUILayout.Width(40));
            // By Claude (0.50.77): Lock transparency, beside Lock.
            if (GUILayout.Button(new GUIContent(layer.LockTransparency ? theme.IconShapeLock : theme.IconShapeOpen, layer.LockTransparency
                ? "Transparency locked: painting only recolors pixels that already have paint on this layer; empty areas stay empty and the eraser does nothing. Click to unlock it."
                : "Lock this layer's transparency: painting, smearing, blurring and filling then only recolor what is already painted here, never outside it."), theme.LayerIconButton))
            { int index = i; bool lockShape = !layer.LockTransparency; Attempt(delegate { document.SetLayerLockTransparencyAt(index, lockShape); }); }
            if (GUILayout.Button(new GUIContent(layer.Locked ? theme.IconLock : theme.IconLockOpen,
                layer.Locked ? "Locked: it cannot be painted, erased or deleted. Click to unlock it." : "Lock this layer so painting, erasing and Delete cannot change it."), theme.LayerIconButton))
            { int index = i; bool lockIt = !layer.Locked; Attempt(delegate { document.SetLayerLockedAt(index, lockIt); }); }
            if (active && OptionHighlight.On) OptionHighlight.Seen("Layer lock", GUILayoutUtility.GetLastRect());
            GUILayout.EndHorizontal();
            if (separateTags)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Space(24);
                DrawLayerTags(layer, hasPaint, theme);
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
                GUILayout.EndVertical();
            }
        }

        private void DrawLayerTags(TexturePaintLayer layer, bool hasPaint, UiTheme theme)
        {
            DrawLinkedLayerBadge(layer, theme);
            if (layer.IsOriginal) GUILayout.Label(new GUIContent(hasPaint ? "base · edited" : "base", "The texture itself at the bottom of the stack."), theme.LayerTagBase);
            else DrawLayerOriginBadges(layer, theme);
            if (!hasPaint && !layer.IsOriginal) GUILayout.Label(new GUIContent("empty", "No paint on this layer yet."), theme.LayerMuted);
            if (layer.Blend != 0) GUILayout.Label(new GUIContent(TexturePaintDocument.BlendNames[Mathf.Clamp(layer.Blend, 0, 7)].ToLowerInvariant(), "This layer's blend mode (see Blend in the active layer card)."), theme.LayerMuted);
        }

        private static void DrawLayerOriginBadges(TexturePaintLayer layer, UiTheme theme)
        {
            var sourceBadge = SourceImageBadge(layer);
            if (sourceBadge != null)
            {
                var style = theme.LayerTagImported;
                if (layer.SkinSource == SkinLayerSource.Overlay) style = theme.LayerTagOverlay;
                if (layer.SkinSource == SkinLayerSource.Underlay) style = theme.LayerTagUnderlay;
                GUILayout.Label(sourceBadge, style, GUILayout.ExpandWidth(false));
            }
            if (layer.Baked) GUILayout.Label(BakedLayerBadge, theme.LayerTagBaked, GUILayout.ExpandWidth(false));
        }

        private void DrawLinkedLayerBadge(TexturePaintLayer layer, UiTheme theme)
        {
            if (!LinkLive(layer)) return; // By Claude (0.50.109): no label once every other layer of the group is gone
            string label = "Linked #" + layer.LinkGroupNumber;
            GUILayout.Label(label, theme.LayerTagLinked, GUILayout.ExpandWidth(false));
            if (Event.current.type != EventType.Repaint || !UiExplanations.Enabled) return;
            Rect rect = GUILayout.GetLastRect();
            if (!rect.Contains(Event.current.mousePosition)) return;
            var members = LinkedLayerMembers(layer.LinkGroupId);
            string tip = label + " · " + PropertyLabel(document.Property);
            tip += LinkLayerSettings(layer)
                ? "\nBlend mode, sliders and Reset also affect this link on other checked textures."
                : "\nBlend mode, sliders and Reset currently affect this texture only.";
            if (members.Count > 0) tip += "\n" + LinkedMemberNames(members);
            // Native tooltips respect the current window and scroll clip, including the compact toolbar popup.
            GUI.Label(rect, new GUIContent(string.Empty, tip), GUIStyle.none);
        }

        private static string LinkedMemberNames(List<TextureProjectEntry> entries, List<TextureProjectEntry> allMembers = null)
        {
            var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in allMembers ?? entries)
            {
                string name = entry.Garment ?? string.Empty;
                int count;
                counts.TryGetValue(name, out count);
                counts[name] = count + 1;
            }
            var names = new List<string>();
            foreach (var entry in entries)
            {
                string name = entry.Garment ?? string.Empty;
                int count;
                if (name.Length == 0 || (counts.TryGetValue(name, out count) && count > 1))
                {
                    string slot = entry.Mesh + " · Slot " + (entry.Slot + 1);
                    if (!string.IsNullOrEmpty(entry.Material)) slot += " · " + entry.Material;
                    if (entry.IsAccessory) slot += " · Accessory " + (entry.ItemSlot + 1);
                    name = name.Length > 0 ? name + " (" + slot + ")" : slot;
                }
                if (!names.Contains(name)) names.Add(name);
            }
            names.Sort(StringComparer.OrdinalIgnoreCase);
            return string.Join(", ", names.ToArray());
        }

        private void DrawProtectedBaseRow(UiTheme theme)
        {
            Rect row = GUILayoutUtility.GetRect(1, 30, GUILayout.ExpandWidth(true));
            if (Event.current.type != EventType.Repaint) return;
            theme.LayerRowBase.Draw(row, false, false, false, false);
            DrawDashedFrame(row, new Color(.27f, .33f, .42f, 1));
            GUI.DrawTexture(new Rect(row.x + 10, row.y + 7, 16, 16), theme.IconBase);
            ScaledWindowControls.Label(new Rect(row.x + 34, row.y + 5, row.width - 40, 20), new GUIContent("Base texture   ·   protected"), theme.LayerNameMuted);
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
            if (GUILayout.Button(new GUIContent(" Add", theme.IconAdd, AddLayerControlHint), theme.LayerTool))
                Attempt(AddLayerFromControls);
            // By Claude (0.50.67): Copy puts an exact copy of the selected layer directly above it.
            // By Claude (0.50.68): with a selection it is "Copy selection" and copies only what is inside it.
            bool fullStack = document.Layers.Count >= TexturePaintDocument.MaxLayers;
            bool copySelection = HasCopySelection;
            GUI.enabled = before && !fullStack && !document.InStroke;
            if (GUILayout.Button(new GUIContent(copySelection ? " Copy selection" : " Copy", theme.IconCopy, fullStack ? "This texture already has 16 layers. Delete or combine layers to make a copy." :
                copySelection ? "Copy only what is inside the current selection (selected faces, Brush selection or Select by color) from the selected layer to a new layer directly above it, with the same opacity, blend mode and adjustments. The layer itself is unchanged. Clear the selection to copy the whole layer. Undo removes the copy." :
                originalActive ? "Make an ordinary, unlocked copy of the Base texture layer directly above it. The Base texture layer stays as it is. Make a selection first to copy only part of it. Undo removes the copy." :
                "Make an exact copy of the selected layer directly above it, with the same opacity, blend mode and adjustments. Painting on one never changes the other. Make a selection first to copy only part of it. Undo removes the copy."), theme.LayerTool))
                Attempt(delegate { CopyLayerOrSelection(); rename = document.Active.Name; layerRenaming = false; });
            // The Original texture layer always stays at the bottom.
            GUI.enabled = before && !originalActive && activeIndex < document.Layers.Count - 1;
            if (GUILayout.Button(new GUIContent(" Up", theme.IconUp, originalActive ? "The Base texture layer always stays at the bottom." : "Move the selected layer up one place."), theme.LayerTool))
                Attempt(delegate { document.MoveLayer(1); });
            GUI.enabled = before && !originalActive && activeIndex > 0 && !document.Layers[activeIndex - 1].IsOriginal;
            if (GUILayout.Button(new GUIContent(" Down", theme.IconDown, originalActive ? "The Base texture layer always stays at the bottom." :
                activeIndex > 0 && document.Layers[activeIndex - 1].IsOriginal ? "Layers cannot go below the Base texture layer." : "Move the selected layer down one place."), theme.LayerTool))
                Attempt(delegate { document.MoveLayer(-1); });
            GUI.enabled = before && !originalActive;
            GUI.enabled = GUI.enabled && !document.ActiveIsMask; // By Claude (0.50.109): set Paint on back to Layer to rename
            if (GUILayout.Button(new GUIContent(" Rename", theme.IconRename, originalActive ? "The Base texture layer keeps its name." : document.ActiveIsMask ? "Set Paint on back to Layer to rename the layer." : "Give the selected layer a new name (in the active layer card below)."), theme.LayerTool))
            { rename = document.Active.Name; layerRenaming = true; focusLayerRename = true; }
            GUI.enabled = before && !document.Active.Locked;
            string deleteHint = document.Active.Locked ? "This layer is locked. Unlock it to delete it." :
                LinkControlsAvailable && linkMultiLayers && LinkLive(document.Active)
                ? "Delete the checked members of Linked #" + document.Active.LinkGroupNumber + ". Undo restores them together."
                : "Remove the selected layer. Undo can restore it.";
            if (GUILayout.Button(new GUIContent(" Delete", theme.IconDelete, deleteHint),
                document.Active.Locked ? theme.LayerTool : theme.LayerToolDanger))
                Attempt(DeleteLayerFromControls);
            GUI.enabled = before;
            GUILayout.EndHorizontal();
        }

        private bool LinkControlsAvailable { get { return MultiMeshPainting && ProjectOpen && mode == multiMode && MultiModeSupported(mode); } }

        private string AddLayerControlHint
        {
            get { return LinkControlsAvailable && linkMultiLayers ? "Add an empty layer to each checked texture of this type. With two or more targets checked, the new layers share a link number." : "Add a new empty layer on top of the stack."; }
        }

        // Only one of the Tint / Bake effects / Send panels is open at a time.
        private void OpenLayerPanel(int which)
        {
            bool wasBaking = bakeOpen;
            layerTintOpen = which == 1;
            bakeOpen = which == 2;
            if (bakeEffect == BakeReliefTile && wasBaking != bakeOpen)
            {
                if (bakeOpen) BeginReliefEffect(); else EndReliefEffect();
            }
            if (!bakeOpen) { glossPickTarget = null; gridPickTarget = null; CancelOmbrePick(); } // By Claude (0.50.213): + grid start
            bool transfer = which == 3;
            if (transfer != layerTransferOpen)
            {
                layerTransferOpen = transfer; layerTransferPicked.Clear(); layerTransferChoice = -1; customTransferMode = -1;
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
                    GUI.enabled = canCombine && (g == 2 || !BakeDecisionPending);
                    DrawLayerGroup(g, theme, GUI.enabled);
                    GUI.enabled = canCombine;
                    GUILayout.EndVertical();
                    if (layersTwoColumns && c == 0) GUILayout.Space(8);
                }
                if (layersTwoColumns) GUILayout.EndHorizontal();
            }
        }

        private bool scrollToPathSettings;
        private static readonly string[] LayerGroupNames = { "New layer from", "Change this layer", "Effects from the mesh", "Whole stack" };
        private static readonly string[] LayerGroupHints = {
            "Start a layer from the base texture, an image file, a selection, or the character’s body or face artwork.",
            "Transform or recolor the selected layer, or repeat its artwork along a path.",
            "Bake shading, relief, grain and other effects into a new layer.",
            "Actions on all the layers together." };

        private void DrawLayerGroup(int g, UiTheme theme, bool canCombine)
        {
            GUILayout.Label(new GUIContent(" " + LayerGroupNames[g], theme.LayerGroupIcons[g], LayerGroupHints[g]), theme.LayerGroupTitles[g]);
            if (g == 0)
            {
                GUI.enabled = canCombine && document.CanAddOriginalLayer;
                if (GUILayout.Button(new GUIContent(" Base texture", theme.IconOriginal, document.UsesOriginalLayer
                        ? "This texture already has a Base texture layer at the bottom of the list."
                        : "Add an editable copy of the image as a locked bottom layer named Base texture. Unlock it to paint, tint, smear or erase. The underlying source image stays intact."), theme.LayerGroupButton))
                    Attempt(delegate { document.AddOriginalLayer(); rename = document.Active.Name; layerRenaming = false; });
                GUI.enabled = canCombine && CanImportImage && document.Layers.Count < TexturePaintDocument.MaxLayers;
                if (GUILayout.Button(new GUIContent(placement != null ? " Placing an image…" : " Image file…", theme.IconImport,
                        placement != null ? "Finish placing the current image first: Place or Cancel above the 2D view." : ImportImageHint), theme.LayerGroupButton))
                    RequestImageFile(); // By Claude (0.50.167): asks flat or projected when the model can take it
                DrawImageFileChoice(theme);
                bool selectedArea=HasViewedEffectSelection();
                GUI.enabled = canCombine && selectedArea && !document.InStroke && placement == null && document.Layers.Count < TexturePaintDocument.MaxLayers;
                if (GUILayout.Button(new GUIContent(" Selection on layer", theme.IconCopy,
                        selectedArea ? "Copy the selected artwork from the active layer to a new layer above it." : "Select an area of this texture first."), theme.LayerGroupButton))
                    Attempt(delegate { CopySelectedLayerArea(true); rename = document.Active.Name; layerRenaming = false; });
                GUI.enabled = canCombine && character && !ChangingCheckedTargetsBlocked && !finishStroke;
                DrawSkinLayerImport(theme);
            }
            else if (g == 1)
            {
                if (document.ActiveIsMask) canCombine = false; // By Claude (0.50.109): these change the layer, not its mask
                GUI.enabled = canCombine && CanTransformLayer;
                if (GUILayout.Button(new GUIContent(TransformingLayer ? " Transforming…" : " Transform…", theme.IconTransform,
                        TransformingLayer ? "Finish the current transform first: Apply or Cancel above the 2D view." : TransformLayerHint), theme.LayerGroupButton))
                    placementRequest = RequestTransform;
                GUI.enabled = canCombine && CanUseLayerPathStamp;
                if (GUILayout.Button(new GUIContent(" Repeat along path…", theme.IconPathRepeat,
                        "Repeat this layer's artwork along a path on the model. Adjust the spacing and choose whether the copies turn with the path."), theme.LayerGroupButton))
                    Attempt(delegate { UseLayerPathStamp(); scrollToPathSettings = true; });
                GUI.enabled = canCombine;
                DrawLayerTint(theme, false);
            }
            else if (g == 2)
            {
                DrawLayerBakeEffects(theme, false);
                GUILayout.Label("Shading, light, relief, noise and more", theme.LayerCaption);
            }
            else
            {
                GUI.enabled = canCombine && document.VisibleLayerCount > 1;
                if (GUILayout.Button(new GUIContent(" Combine visible", theme.IconCombine, "Combine every visible layer into one, preserving the current appearance. Hidden layers stay separate and the base texture stays protected. This includes visible locked layers. Undo restores the separate layers."), theme.LayerGroupButton))
                    Attempt(delegate { document.CombineVisibleLayers(); rename = document.Active.Name; layerRenaming = false; });
                GUI.enabled = canCombine;
                DrawLayerTransfer(theme, false);
            }
        }

        private void DrawActiveLayerCard(UiTheme theme, bool canCombine)
        {
            TexturePaintLayer layer = document.Layers[document.OwnerIndex(document.ActiveLayer)]; // By Claude (0.50.109): on a mask, its layer
            GUILayout.BeginVertical(theme.LayerActiveCard);
            GUILayout.BeginHorizontal();
            DrawLayerSwatch(layer, document.LayerHasContent(document.OwnerIndex(document.ActiveLayer)), theme); // By Claude (0.50.110): the layer's colour, also while painting its mask
            if (layerRenaming && !layer.IsOriginal)
            {
                const string field = "KKTP.LayerRename";
                GUI.SetNextControlName(field);
                rename = GUILayout.TextField(rename ?? "", theme.LayerRenameField, GUILayout.ExpandWidth(true));
                if (focusLayerRename && Event.current.type == EventType.Repaint)
                {
                    GUI.FocusControl(field);
                    if (GUI.GetNameOfFocusedControl() == field)
                    {
                        ((TextEditor)GUIUtility.GetStateObject(typeof(TextEditor), GUIUtility.keyboardControl)).SelectAll();
                        focusLayerRename = false;
                    }
                }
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
                // By Claude (0.50.109): Lock transparency moved to the switch row below, beside Mask and Clip to layer below.
                GUI.enabled = canCombine && !document.ActiveIsMask && CanResetLayerSettings(layer, saturationAllowed, adjustAllowed);
                if (GUILayout.Button(new GUIContent(" Reset", theme.IconReset, "Reset hue, saturation, brightness and contrast where available. Opacity and blend mode stay as they are. Linked layers on checked textures follow when linking is on."), theme.LayerTool))
                    Attempt(delegate { ResetLayerSettings(saturationAllowed, adjustAllowed); });
                GUI.enabled = canCombine;
            }
            GUILayout.EndHorizontal();
            DrawLayerSwitches(theme, layer, canCombine); // By Claude (0.50.109)
            GUI.enabled = canCombine;
            // While painting a mask the sliders belong to its layer: they wait until Paint on is set back to Layer.
            if (document.ActiveIsMask) { canCombine = false; GUI.enabled = false; }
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
                        LayerCardSlider(theme, "Opacity", LayerSetting.Opacity, layer.Opacity, 0, 1, null);
                    }
                    else if (s == 1)
                    {
                        GUI.enabled = canCombine && saturationOk;
                        LayerCardSlider(theme, "Saturation", LayerSetting.Saturation, layer.Saturation, 0, 2, saturationOk
                            ? "Adjust this layer's colors: 0% is grayscale, 100% unchanged, 200% stronger colors. Saved with your layers; Undo restores the previous setting. Transparency is unchanged."
                            : "Saturation adjusts colors and is unavailable for masks, transparency and normal maps.");
                    }
                    else if (s == 2)
                    {
                        GUI.enabled = canCombine && adjustOk;
                        LayerCardSlider(theme, "Brightness", LayerSetting.Brightness, layer.Brightness, -1, 1, adjustOk
                            ? "Make this layer's paint lighter or darker: 0% unchanged, -100% black, +100% white. Only the paint on this layer changes, never the texture under it. Saved with your layers; Undo restores the previous value."
                            : "Brightness changes colors, so it is not available for normal maps or for the Main texture's transparency.");
                    }
                    else
                    {
                        GUI.enabled = canCombine && adjustOk;
                        LayerCardSlider(theme, "Contrast", LayerSetting.Contrast, layer.Contrast, 0, 2, adjustOk
                            ? "Spread this layer's light and dark parts apart or pull them together: 100% unchanged, 0% flat gray, 200% strong. Only the paint on this layer changes. Saved with your layers; Undo restores the previous value."
                            : "Contrast changes colors, so it is not available for normal maps or for the Main texture's transparency.");
                    }
                    GUI.enabled = canCombine;
                    GUILayout.EndVertical();
                    if (layersTwoColumns && c == 0) GUILayout.Space(16);
                }
                if (layersTwoColumns) GUILayout.EndHorizontal();
            }
            DrawLayerHue(theme, layer, canCombine && saturationOk, saturationOk); // By Claude (0.50.77)
            GUI.enabled = canCombine;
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
                if (picked >= 0 && picked != current) { int mode = row * 4 + picked; Attempt(delegate { ChangeLayerSetting(LayerSetting.Blend, mode); }); }
            }
            GUI.enabled = before;
        }

        // By Claude (0.50.77): Hue shifts every color of the layer around the color wheel (live, saved, one Undo per drag).
        private void DrawLayerHue(UiTheme theme, TexturePaintLayer layer, bool allowed, bool colorTarget)
        {
            GUI.enabled = allowed;
            int degrees = Mathf.RoundToInt(layer.Hue);
            string tip = colorTarget
                ? "Turn all of this layer's colors around the color wheel: red becomes orange, yellow, green and so on, while light and dark stay. 0° is unchanged; -180° and +180° are the opposite colors. Gray, black and white do not change. Saved with your layers; Undo restores the previous setting."
                : "Hue changes colors and is unavailable for masks, transparency and normal maps.";
            GUILayout.Label(new GUIContent("Hue: " + (degrees > 0 ? "+" : "") + degrees + "°", tip), theme.LayerSliderLabel);
            float value = GUILayout.HorizontalSlider(layer.Hue, -180f, 180f);
            if (allowed && Mathf.Abs(value - layer.Hue) > .001f) ChangeLayerSlider(LayerSetting.Hue, layer.Hue, Mathf.Round(value));
        }

        private void LayerCardSlider(UiTheme theme, string label, LayerSetting setting, float value, float minimum, float maximum, string explanation)
        {
            int percent = Mathf.RoundToInt(value * 100);
            string tooltip = explanation ?? UiExplanations.Content("Layer opacity: " + percent + "%").tooltip;
            GUILayout.Label(new GUIContent(label + ": " + percent + "%", tooltip), theme.LayerSliderLabel);
            ChangeLayerSlider(setting, value, GUILayout.HorizontalSlider(value, minimum, maximum));
        }

        private void ChangeLayerSlider(LayerSetting setting, float previous, float value)
        {
            // Layout and repaint must never copy values across a group. Only the
            // slider the user actually moved follows the link.
            if (!GUI.enabled || Mathf.Abs(value - previous) < .0001f) return;
            try { ChangeLayerSetting(setting, value); }
            catch (InvalidOperationException ex) { Message("Layer settings: " + ex.Message); }
        }
    }
}
