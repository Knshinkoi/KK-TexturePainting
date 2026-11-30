using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    // By Claude (0.50.109): the Layers panel side of layer masks and Clip to layer below.
    // The active layer card gets one row of switches (Mask, Clip to layer below, Lock transparency);
    // a layer with a mask shows a second thumbnail in its row and the mask tools in the card.
    internal sealed partial class TexturePaintingPanel
    {
        private GUIStyle maskActiveLine;

        // Clone and Heal are not used on masks, and a locked layer's mask is locked with it.
        private bool MaskToolBlocked()
        {
            if (document == null || !document.ActiveIsMask) return false;
            if (tool == CloneTool) { Message("Clone and Heal are not used on masks. Set Paint on back to Layer, or choose Paint or Eraser."); return true; }
            if (document.Layers[document.OwnerIndex(document.ActiveLayer)].Locked && tool != 2 && tool != 3) { Message("Unlock the layer to paint its mask."); return true; }
            return false;
        }

        private bool GpuEngineActive { get { return preferGpu && !gpuFailed && string.IsNullOrEmpty(gpuFallback); } }

        // Linked editing: the documents holding this layer's group on the checked meshes, or just this one.
        private List<TexturePaintDocument> MaskDocuments(TexturePaintLayer owner)
        {
            var result = new List<TexturePaintDocument>();
            if (PaintAcrossCheckedMeshes && LinkingCheckedLayers && LinkLive(owner))
            {
                int slots;
                foreach (var doc in CheckedLayerDocuments(out slots))
                    if (doc.LinkedLayerIndex(owner.LinkGroupId) >= 0) result.Add(doc);
            }
            if (!result.Contains(document)) result.Insert(0, document);
            return result;
        }

        private int OwnerIndexIn(TexturePaintDocument doc, TexturePaintLayer owner)
        {
            if (doc == document) return document.OwnerIndex(document.ActiveLayer);
            return doc.LinkedLayerIndex(owner.LinkGroupId);
        }

        // One Undo step for all affected textures.
        private void ApplyToMaskDocuments(TexturePaintLayer owner, Action<TexturePaintDocument, int> change)
        {
            var docs = MaskDocuments(owner);
            if (docs.Count == 1) { change(document, document.OwnerIndex(document.ActiveLayer)); return; }
            var installs = new List<Action>();
            foreach (var doc in docs)
            {
                var d = doc; int at = OwnerIndexIn(doc, owner);
                if (at < 0) continue;
                installs.Add(delegate { change(d, at); });
            }
            multiHistory.ApplyPreparedResizes(docs, installs, document);
            nextUpload = 0;
            InvalidateWorkGarments();
        }

        // Paint on Layer / Mask: switches every linked texture together.
        private void PaintOnMask(bool onMask)
        {
            var owner = document.Layers[document.OwnerIndex(document.ActiveLayer)];
            foreach (var doc in MaskDocuments(owner))
            {
                int at = OwnerIndexIn(doc, owner);
                if (at < 0 || (onMask && doc.MaskOf(at) == null)) continue;
                ActivateLayerAt(doc, onMask ? at + 1 : at);
            }
        }

        private bool IsClippingBase(int index)
        {
            var layers = document.Layers;
            if (index < 0 || index >= layers.Count || layers[index].IsMask || layers[index].ClipToBelow) return false;
            int above = index + 1;
            if (above < layers.Count && layers[above].IsMask) above++;
            return above < layers.Count && layers[above].ClipToBelow && !layers[above].IsMask;
        }

        // The second thumbnail in a layer row; click it to paint on the mask.
        private void DrawMaskThumb(int ownerIndex, UiTheme theme)
        {
            var mask = document.MaskOf(ownerIndex);
            if (mask == null) return;
            bool onMask = document.ActiveLayer == ownerIndex + 1;
            Rect r = GUILayoutUtility.GetRect(20, 20, GUILayout.Width(20), GUILayout.Height(20));
            string tip = (mask.Visible ? "" : "This mask is turned off. ") + (onMask ? "You are painting on this mask: Paint hides the layer, the Eraser brings it back. Black in the thumbnail is hidden." :
                "This layer's mask: black is hidden, white shows. Click it to paint on the mask: Paint hides the layer, the Eraser brings it back.");
            if (GUI.Button(r, UiExplanations.Content(new GUIContent("", tip)), GUIStyle.none))
            { int at = ownerIndex; Attempt(delegate { ActivateLayerAt(document, at); PaintOnMask(true); }); }
            if (Event.current.type != EventType.Repaint) return;
            r.y += 2;
            Color before = GUI.color;
            GUI.color = onMask ? Color.white : new Color(.36f, .44f, .58f, 1); GUI.DrawTexture(r, Texture2D.whiteTexture);
            Rect inside = new Rect(r.x + 1, r.y + 1, r.width - 2, r.height - 2);
            // By Claude (0.50.110): a small picture of the mask: white shows the layer, black hides it.
            GUI.color = Color.white; GUI.DrawTexture(inside, MaskThumbTexture(mask), ScaleMode.StretchToFill);
            if (!mask.Visible) { GUI.color = new Color(.9f, .3f, .3f, 1); GUI.DrawTexture(new Rect(inside.x, inside.center.y - 1, inside.width, 2), Texture2D.whiteTexture); }
            GUI.color = before;
        }

        // By Claude (0.50.110): the thumbnail samples the mask on a small grid (a few hundred lookups),
        // refreshed at most twice a second while the mask changes.
        private sealed class MaskThumb { internal Texture2D Texture; internal float At; internal int Tiles; internal bool Inverted; internal object Owner; }
        private readonly Dictionary<TexturePaintLayer, MaskThumb> maskThumbs = new Dictionary<TexturePaintLayer, MaskThumb>();
        private const int MaskThumbSize = 18;

        private Texture2D MaskThumbTexture(TexturePaintLayer mask)
        {
            MaskThumb thumb;
            float now = Time.realtimeSinceStartup;
            if (!maskThumbs.TryGetValue(mask, out thumb))
            {
                if (maskThumbs.Count > 32) ReleaseMaskThumbs();
                thumb = new MaskThumb { At = -10f, Tiles = -1 };
                maskThumbs[mask] = thumb;
            }
            if (!thumb.Texture)
            {
                thumb.Texture = new Texture2D(MaskThumbSize, MaskThumbSize, TextureFormat.RGBA32, false, false);
                thumb.Texture.name = "TP mask thumbnail"; thumb.Texture.hideFlags = HideFlags.HideAndDontSave;
                thumb.Texture.filterMode = FilterMode.Bilinear; thumb.Texture.wrapMode = TextureWrapMode.Clamp;
                thumb.At = -10f;
            }
            bool changed = thumb.Tiles != mask.Tiles.Count || thumb.Inverted != mask.MaskInverted || thumb.Owner != (object)document;
            if (!changed && now - thumb.At < (document.ActiveIsMask && document.Active == mask ? .5f : 2f)) return thumb.Texture;
            thumb.At = now; thumb.Tiles = mask.Tiles.Count; thumb.Inverted = mask.MaskInverted; thumb.Owner = document;
            int width = Math.Max(1, document.Width), height = Math.Max(1, document.Height), size = TexturePaintDocument.TileSize;
            int columns = (width + size - 1) / size;
            var pixels = new Color32[MaskThumbSize * MaskThumbSize];
            for (int ty = 0; ty < MaskThumbSize; ty++)
                for (int tx = 0; tx < MaskThumbSize; tx++)
                {
                    // Texture rows run from the bottom, like the thumbnail's.
                    int x = Math.Min(width - 1, (int)((tx + .5f) * width / MaskThumbSize)), y = Math.Min(height - 1, (int)((ty + .5f) * height / MaskThumbSize));
                    byte[] tile;
                    int hidden = 0;
                    if (mask.Tiles.TryGetValue((y / size) * columns + x / size, out tile) && tile != null)
                    {
                        int local = ((y % size) * size + x % size) * 8;
                        hidden = Math.Max(Math.Max(tile[local + 4], tile[local + 5]), Math.Max(tile[local + 6], tile[local + 7]));
                    }
                    if (mask.MaskInverted) hidden = 255 - hidden;
                    byte shown = (byte)(255 - hidden);
                    pixels[ty * MaskThumbSize + tx] = new Color32(shown, shown, shown, 255);
                }
            thumb.Texture.SetPixels32(pixels);
            thumb.Texture.Apply(false, false);
            return thumb.Texture;
        }

        private void ReleaseMaskThumbs()
        {
            foreach (var thumb in maskThumbs.Values) if (thumb.Texture) UnityEngine.Object.Destroy(thumb.Texture);
            maskThumbs.Clear();
        }

        // The row of switches under the active layer's name.
        private void DrawLayerSwitches(UiTheme theme, TexturePaintLayer layer, bool canCombine)
        {
            int ownerIndex = document.OwnerIndex(document.ActiveLayer);
            var owner = document.Layers[ownerIndex];
            var mask = document.MaskOf(ownerIndex);
            bool canMask = !owner.IsOriginal && !IsNormalTarget;
            bool narrow = layersWidth > 0 && layersWidth < 470;
            GUILayout.BeginHorizontal();
            GUI.enabled = canCombine && canMask && !Busy && !gesture && (mask != null || document.Layers.Count < TexturePaintDocument.MaxLayers);
            string maskTip = owner.IsOriginal ? "The Base texture layer cannot have a mask." : IsNormalTarget ? "Masks are not available for normal maps." :
                mask != null ? "This layer has a mask (its tools are below). Click to paint on the mask: Paint hides the layer, the Eraser brings it back." :
                document.Layers.Count >= TexturePaintDocument.MaxLayers ? "This texture already has 16 layers, masks included. Free a layer first." :
                "Add a mask: paint it to hide parts of this layer without erasing anything, and paint again to bring them back. Undo removes it.";
            if (GUILayout.Button(new GUIContent(mask != null ? " Mask" : " Add mask", mask != null ? theme.IconMaskOn : theme.IconMask, maskTip), mask != null ? theme.LayerToolOn : theme.LayerTool))
            {
                if (mask == null) Attempt(delegate { ApplyToMaskDocuments(owner, delegate(TexturePaintDocument d, int at) { if (d.MaskOf(at) == null) d.AddMask(at, null); }); });
                else Attempt(delegate { PaintOnMask(true); });
            }
            bool clipped = owner.ClipToBelow, canClip = document.CanClipAt(ownerIndex);
            GUI.enabled = canCombine && !Busy && !gesture && (clipped || canClip);
            string clipTip = owner.IsOriginal ? "The Base texture layer cannot be clipped." :
                clipped ? "Clipped: this layer only shows where the layer below it has paint. Click to show it everywhere again. Undo restores it." :
                canClip ? "Show this layer only where the layer below it has paint, like shading kept inside a printed logo. Nothing is erased. Undo turns it off." :
                "There is no painted layer below this one to clip to.";
            if (GUILayout.Button(new GUIContent(" Clip to layer below", clipped ? theme.IconClipOn : theme.IconClip, clipTip), clipped ? theme.LayerToolOn : theme.LayerTool))
            { int at = ownerIndex; bool value = !clipped; Attempt(delegate { document.SetClipToBelow(at, value); }); }
            if (narrow) { GUILayout.FlexibleSpace(); GUILayout.EndHorizontal(); GUILayout.BeginHorizontal(); }
            GUI.enabled = canCombine && !document.ActiveIsMask;
            if (GUILayout.Button(new GUIContent(" Lock transparency", owner.LockTransparency ? theme.IconShapeLock : theme.IconShapeOpen,
                owner.LockTransparency ? "Painting only recolors what is already painted on this layer; empty areas stay empty and the eraser does nothing. Click to unlock it. Undo also unlocks it."
                : "Recolor a painted shape without going outside it: painting, smearing, blurring and filling only change pixels that already have paint on this layer, and keep how see-through they are. Undo turns it off again."), theme.LayerTool))
            { int index = ownerIndex; bool lockShape = !owner.LockTransparency; Attempt(delegate { document.SetLayerLockTransparencyAt(index, lockShape); }); }
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            GUI.enabled = canCombine;
            if (mask != null) DrawMaskTools(theme, owner, ownerIndex, mask, canCombine);
        }

        private static readonly GUIContent[] PaintOnContent = {
            new GUIContent("Layer", "Paint on the layer itself."),
            new GUIContent("Mask", "Paint on the mask: Paint hides the layer, the Eraser brings it back. Brush opacity sets how much. Clone, Heal and the Eyedropper are not used on masks.")
        };

        private void DrawMaskTools(UiTheme theme, TexturePaintLayer owner, int ownerIndex, TexturePaintLayer mask, bool canCombine)
        {
            GUILayout.BeginVertical(theme.LayerMaskPanel);
            GUILayout.BeginHorizontal();
            GUILayout.Label(new GUIContent("Paint on", "Choose whether the brush paints this layer or its mask."), theme.LayerSliderLabel, GUILayout.ExpandWidth(false));
            GUI.enabled = canCombine && !Busy && !gesture;
            int pick = GUILayout.Toolbar(document.ActiveIsMask ? 1 : 0, PaintOnContent);
            if (pick != (document.ActiveIsMask ? 1 : 0)) { bool onMask = pick == 1; Attempt(delegate { PaintOnMask(onMask); }); }
            GUILayout.EndHorizontal();
            bool locked = owner.Locked;
            GUILayout.BeginHorizontal();
            GUI.enabled = canCombine && !Busy && !gesture;
            bool tint = mask.ShowTint;
            if (GUILayout.Button(new GUIContent(" Show mask on model", tint ? theme.IconMaskOn : theme.IconMask, tint
                ? "The hidden parts are tinted red on the model and in the 2D view. Click to hide the tint. It is only a view: saving and exports never include it."
                : "Tint the hidden parts red on the model and in the 2D view, so you can see the mask while you paint it. Saving and exports never include the tint."), tint ? theme.LayerToolOn : theme.LayerTool))
            { bool value = !tint; Attempt(delegate { foreach (var d in MaskDocuments(owner)) { int at = OwnerIndexIn(d, owner); if (at >= 0) d.SetMaskTint(at, value); } }); }
            GUI.enabled = canCombine && !Busy && !gesture && !locked;
            if (GUILayout.Button(new GUIContent(mask.Visible ? " Turn off" : " Turn on", mask.Visible
                ? "Ignore the mask for now, to compare. Its paint is kept. Undo turns it back on."
                : "Use the mask again."), theme.LayerTool))
            { bool value = !mask.Visible; Attempt(delegate { ApplyToMaskDocuments(owner, delegate(TexturePaintDocument d, int at) { d.SetMaskEnabled(at, value); }); }); }
            if (GUILayout.Button(new GUIContent(" Invert", "Swap what the mask shows and hides. Undo swaps it back."), theme.LayerTool))
                Attempt(delegate { ApplyToMaskDocuments(owner, delegate(TexturePaintDocument d, int at) { d.InvertMask(at); }); });
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            bool selection = HasViewedEffectSelection();
            GUI.enabled = canCombine && !Busy && !gesture && !locked && selection;
            if (GUILayout.Button(new GUIContent(" From selection", selection
                ? "Replace the mask with the current selection: only the selected area of this layer shows. Undo restores the previous mask."
                : "Select an area of this texture first."), theme.LayerTool))
            {
                Attempt(delegate
                {
                    byte[] pixels = CaptureMask(document, MultiMeshPainting);
                    if (pixels == null) throw new InvalidOperationException("Select an area of this texture first.");
                    int at = ownerIndex; document.SetMaskFromSelection(at, pixels);
                });
            }
            GUI.enabled = canCombine && !Busy && !gesture && !locked;
            if (GUILayout.Button(new GUIContent(" Apply to layer", "Make the hiding permanent: the hidden parts of the layer are removed and the mask goes away. Undo brings both back."), theme.LayerTool))
                Attempt(delegate { ApplyToMaskDocuments(owner, delegate(TexturePaintDocument d, int at) { d.ApplyMask(at); }); });
            if (GUILayout.Button(new GUIContent(" Delete mask", theme.IconDelete, "Remove the mask; everything it hid shows again. Undo restores it."), theme.LayerToolDanger))
                Attempt(delegate { ApplyToMaskDocuments(owner, delegate(TexturePaintDocument d, int at) { d.DeleteMask(at); }); });
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();
            GUI.enabled = canCombine;
            string note = "Paint hides the layer and the Eraser brings it back. Nothing is erased: delete the mask to get everything back.";
            if (locked) note = "Unlock the layer to change its mask. " + note;
            if (tint && !GpuEngineActive) note += " Show mask on model needs the GPU painting engine.";
            GUILayout.Label(note, theme.LayerMaskHint);
            GUILayout.EndVertical();
        }

        // "Active layer · Layer 1 · Mask" in white while painting a mask.
        private bool DrawMaskActiveLine(UiTheme theme)
        {
            if (document == null || !document.ActiveIsMask) return false;
            if (maskActiveLine == null) { maskActiveLine = new GUIStyle(theme.MeshHeading); maskActiveLine.normal.textColor = Color.white; maskActiveLine.wordWrap = true; }
            var owner = document.Layers[document.OwnerIndex(document.ActiveLayer)];
            GUILayout.Label("Active layer · " + owner.Name + " · Mask" + (document.Modified ? "  • unsaved" : "") + "    Paint hides · Eraser brings back · Brush opacity sets how much", maskActiveLine);
            return true;
        }
    }
}
