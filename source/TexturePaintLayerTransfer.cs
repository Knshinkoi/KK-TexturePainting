using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    // By Claude (0.43.23). "Send layers to another texture": copy or move
    // painted layers to another texture of the same mesh with the same UVs
    // (for example Main texture -> Body overlay) and keep editing them there.
    // By Claude (0.50.125): also while several targets are checked (from the texture shown in 2D), and
    // one Undo reverses a whole send, on both textures.
    internal static class LayerTransfer
    {
        private const int TileSize = TexturePaintDocument.TileSize, TileBytes = TexturePaintDocument.TileBytes;

        // A new layer for the destination: resized when the textures differ in
        // size, and with alpha adapted between skin overlays (alpha is how
        // visible the paint is) and other textures (alpha is a data channel).
        internal static TexturePaintLayer Convert(TexturePaintLayer source, int sourceWidth, int sourceHeight, int width, int height, bool fromOverlay, bool toOverlay)
        {
            var layer = new TexturePaintLayer(source.Name) { Visible = source.Visible, Locked = source.Locked, Opacity = source.Opacity, Saturation = source.Saturation, Hue = source.Hue, LockTransparency = source.LockTransparency, Blend = source.Blend, Brightness = source.Brightness, Contrast = source.Contrast, Imported = source.Imported, Baked = source.Baked, IsMask = source.IsMask, MaskInverted = source.MaskInverted, ClipToBelow = source.ClipToBelow }; // By Claude (0.50.109): masks travel with their layer
            layer.SkinSource = source.SkinSource;
            layer.LinearSkinBlend = source.LinearSkinBlend;
            bool resize = sourceWidth != width || sourceHeight != height;
            bool alpha = fromOverlay != toOverlay;
            if (!resize)
            {
                // Tiles are copied on write by painting, so unchanged ones can be shared.
                foreach (var pair in source.Tiles)
                {
                    if (pair.Value == null) continue;
                    if (!alpha) { layer.Tiles.Add(pair.Key, pair.Value); continue; }
                    var tile = (byte[])pair.Value.Clone();
                    if (AdaptAlpha(tile, fromOverlay)) layer.Tiles.Add(pair.Key, tile);
                }
                return layer;
            }
            int sourceColumns = (sourceWidth + TileSize - 1) / TileSize, columns = (width + TileSize - 1) / TileSize;
            int rows = (height + TileSize - 1) / TileSize;
            float sx = sourceWidth / (float)width, sy = sourceHeight / (float)height;
            var wanted = new HashSet<int>();
            foreach (var pair in source.Tiles)
            {
                if (pair.Value == null) continue;
                int tx = pair.Key % sourceColumns, ty = pair.Key / sourceColumns;
                int x0 = Math.Max(0, (int)Math.Floor(tx * TileSize / sx) - 1), x1 = Math.Min(width - 1, (int)Math.Ceiling((tx + 1) * TileSize / sx) + 1);
                int y0 = Math.Max(0, (int)Math.Floor(ty * TileSize / sy) - 1), y1 = Math.Min(height - 1, (int)Math.Ceiling((ty + 1) * TileSize / sy) + 1);
                for (int y = y0 / TileSize; y <= y1 / TileSize && y < rows; y++)
                    for (int x = x0 / TileSize; x <= x1 / TileSize && x < columns; x++) wanted.Add(y * columns + x);
            }
            var cover = new float[4]; var premultiplied = new float[4];
            foreach (int key in wanted)
            {
                int tx = key % columns, ty = key / columns;
                byte[] tile = null;
                for (int ly = 0; ly < TileSize; ly++)
                {
                    int y = ty * TileSize + ly; if (y >= height) break;
                    for (int lx = 0; lx < TileSize; lx++)
                    {
                        int x = tx * TileSize + lx; if (x >= width) break;
                        float fx = (x + .5f) * sx - .5f, fy = (y + .5f) * sy - .5f;
                        int ix = Mathf.FloorToInt(fx), iy = Mathf.FloorToInt(fy);
                        float wx = fx - ix, wy = fy - iy;
                        for (int c = 0; c < 4; c++) { cover[c] = 0; premultiplied[c] = 0; }
                        Tap(source, sourceColumns, sourceWidth, sourceHeight, ix, iy, (1 - wx) * (1 - wy), cover, premultiplied);
                        Tap(source, sourceColumns, sourceWidth, sourceHeight, ix + 1, iy, wx * (1 - wy), cover, premultiplied);
                        Tap(source, sourceColumns, sourceWidth, sourceHeight, ix, iy + 1, (1 - wx) * wy, cover, premultiplied);
                        Tap(source, sourceColumns, sourceWidth, sourceHeight, ix + 1, iy + 1, wx * wy, cover, premultiplied);
                        if (cover[0] < .5f && cover[1] < .5f && cover[2] < .5f && cover[3] < .5f) continue;
                        if (tile == null) tile = new byte[TileBytes];
                        int at = (ly * TileSize + lx) * 8;
                        for (int c = 0; c < 4; c++)
                        {
                            tile[at + c] = cover[c] > .0001f ? (byte)Mathf.Clamp(Mathf.RoundToInt(premultiplied[c] / cover[c]), 0, 255) : (byte)0;
                            tile[at + 4 + c] = (byte)Mathf.Clamp(Mathf.RoundToInt(cover[c]), 0, 255);
                        }
                    }
                }
                if (tile == null) continue;
                if (!alpha || AdaptAlpha(tile, fromOverlay)) layer.Tiles.Add(key, tile);
            }
            return layer;
        }

        private static void Tap(TexturePaintLayer source, int columns, int width, int height, int x, int y, float weight, float[] cover, float[] premultiplied)
        {
            if (weight <= 0) return;
            x = Math.Max(0, Math.Min(width - 1, x)); y = Math.Max(0, Math.Min(height - 1, y));
            byte[] tile;
            if (!source.Tiles.TryGetValue((y / TileSize) * columns + x / TileSize, out tile) || tile == null) return;
            int at = ((y % TileSize) * TileSize + x % TileSize) * 8;
            for (int c = 0; c < 4; c++)
            {
                float coverage = tile[at + 4 + c] * weight;
                cover[c] += coverage; premultiplied[c] += tile[at + c] * coverage;
            }
        }

        // Returns false when the tile ends up empty.
        private static bool AdaptAlpha(byte[] tile, bool fromOverlay)
        {
            bool any = false;
            for (int at = 0; at < tile.Length; at += 8)
            {
                if (fromOverlay)
                {
                    // Overlay alpha becomes how strongly the color covers the texture.
                    float visible = tile[at + 7] > 0 ? tile[at + 3] / 255f : 1f;
                    for (int c = 0; c < 3; c++) tile[at + 4 + c] = (byte)Mathf.RoundToInt(tile[at + 4 + c] * visible);
                    tile[at + 3] = 0; tile[at + 7] = 0;
                }
                else if (tile[at + 7] == 0)
                {
                    // Painted color becomes visible on the transparent overlay.
                    byte strongest = Math.Max(tile[at + 4], Math.Max(tile[at + 5], tile[at + 6]));
                    if (strongest > 0) { tile[at + 3] = 255; tile[at + 7] = strongest; }
                }
                if (tile[at + 4] != 0 || tile[at + 5] != 0 || tile[at + 6] != 0 || tile[at + 7] != 0) any = true;
            }
            return any;
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private struct TransferTarget { internal int Mode, Overlay; internal string Label; }
        private sealed class TransferRequest
        {
            internal TexturePaintDocument Source; internal Renderer Piece; internal int Slot, StartMode, StartOverlay;
            internal List<int> Layers; internal TransferTarget Target; internal bool Move;
            internal bool Tint, TintMasksOnly; internal Color32 TintColor; // By Claude (0.43.57/0.43.58)
        }
        private bool layerTransferOpen;
        private readonly HashSet<TexturePaintLayer> layerTransferPicked = new HashSet<TexturePaintLayer>();
        private int layerTransferChoice = -1;
        private List<TransferTarget> transferTargets = new List<TransferTarget>();
        private TransferRequest pendingTransfer;

        private static bool NormalMode(int m) { return m == 6 || m == 7; }

        // Other textures of the same mesh and material slot.
        private List<TransferTarget> LayerTransferTargets(bool includeViewed = false)
        {
            var list = new List<TransferTarget>();
            if (document == null || !target) return list;
            Material material = LookupOriginalMaskMaterial(target, slot);
            if (!material) return list;
            foreach (int m in new[] { 0, 1, 2, 3, 6, 7, HairGlossMode })
                if ((includeViewed || m != mode) && SupportsPaintMode(material, target, slot, m))
                    list.Add(new TransferTarget { Mode = m, Label = Modes[m] });
            string problem;
            if ((includeViewed || mode != ClothingMaskMode) && (IsClothingPaintTarget || material.HasProperty(ClothingMaskProperty)) && !TryGetClothingMaskProblem(out problem))
                list.Add(new TransferTarget { Mode = ClothingMaskMode, Label = Modes[ClothingMaskMode] });
            int part = SkinPart(target, slot);
            if (part != 0)
            {
                SkinOverlayBridge.Initialize();
                if (SkinOverlayBridge.Available && SkinOverlayBridge.Ready(character))
                    foreach (int type in part == 1 ? new[] { SkinOverlayBridge.BodyOver, SkinOverlayBridge.BodyUnder } : new[] { SkinOverlayBridge.FaceOver, SkinOverlayBridge.FaceUnder })
                        if (includeViewed || !(mode == OverlayMode && overlayType == type)) list.Add(new TransferTarget { Mode = OverlayMode, Overlay = type, Label = OverlayLabel(type) });
            }
            return list;
        }

        // By Claude (0.43.80): panel false draws the button (in the "Whole stack" card),
        // true draws the open panel (full width under the cards).
        private void DrawLayerTransfer(UiTheme theme, bool panel)
        {
            bool before = GUI.enabled;
            if (!panel)
            {
                UpdateActionScope();
                bool focus = !MultiMeshPainting || (HasCheckedPaintFocus && !ChangingCheckedTargetsBlocked);
                GUI.enabled = before && focus && document != null && pendingTransfer == null;
                string sendHelp = MultiMeshPainting && !HasCheckedPaintFocus ? "Show a checked painting target in the 2D view to send its layers." :
                    "Copy or move painted layers from " + scopeName + " to another texture of the same material that uses the same UVs, for example from the Main texture to the Line mask, and keep editing them there." +
                    (MultiMeshPainting ? " Only that material receives them." : "");
                bool open = GUILayout.Toggle(layerTransferOpen, new GUIContent(" Send to another texture…", theme.IconSend, sendHelp), theme.LayerGroupButton);
                GUI.enabled = before;
                if (open != layerTransferOpen) OpenLayerPanel(open ? 3 : 0);
                return;
            }
            if (!layerTransferOpen || document == null) return;
            UpdateActionScope();
            GUILayout.Label(new GUIContent(" Send layers to another texture", theme.LayerGroupIcons[3]), theme.LayerGroupTitles[3]);
            if (Event.current.type == EventType.Layout)
            {
                transferTargets = LayerTransferTargets();
                RefreshActionSlots(SlotListPurpose.Transfer);
            }
            GUILayout.BeginVertical(theme.MeshPanel);
            GUILayout.Label("Layers to send:", theme.MeshDetail);
            int picked = 0;
            for (int i = document.Layers.Count - 1; i >= 0; i--)
            {
                var layer = document.Layers[i];
                if (layer.IsOriginal || layer.IsMask) continue; // By Claude (0.50.109): a mask goes with its layer
                bool on = layerTransferPicked.Contains(layer);
                bool next = GUILayout.Toggle(on, new GUIContent(layer.Name, "Tick to send this layer. It keeps its name, opacity and visibility."));
                if (next != on) { if (next) layerTransferPicked.Add(layer); else layerTransferPicked.Remove(layer); }
                if (next) picked++;
            }
            GUILayout.Label(customTransferMode >= 0 ? "Send to · " + Modes[customTransferMode] : "Send to:", theme.MeshDetail);
            if (transferTargets.Count == 0)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(transferSlots.Count == 0 ? "This mesh has no other texture to send to." : "Choose a custom texture.", theme.MeshDetail);
                DrawActionSlotButton(theme, SlotListPurpose.Transfer);
                GUILayout.EndHorizontal();
            }
            for (int i = 0; i < transferTargets.Count; i += 3)
            {
                GUILayout.BeginHorizontal();
                for (int j = i; j < i + 3 && j < transferTargets.Count; j++)
                {
                    // By Claude (0.50.125): names the mesh, the checked meshes that show the layers too, and the group switch.
                    bool grouped = MultiMeshPainting && MultiModeSupported(transferTargets[j].Mode);
                    string help = TransferDestinationText(transferTargets[j].Label, target ? TargetName(target, slot) : "this mesh",
                        grouped ? scopeMaterialSharers : null, MultiMeshPainting ? scopeMaterialOthers : 0, grouped && PaintAcrossCheckedMeshes);
                    if (GUILayout.Button(new GUIContent(transferTargets[j].Label, help), layerTransferChoice == j ? theme.SubTabSelected : theme.WrappedButton))
                    {
                        layerTransferChoice = j;
                        customTransferMode = -1;
                        if (slotListPurpose == SlotListPurpose.Transfer) slotListPurpose = SlotListPurpose.Closed;
                    }
                }
                if (i == 0) DrawActionSlotButton(theme, SlotListPurpose.Transfer);
                GUILayout.EndHorizontal();
            }
            TransferTarget destination;
            bool chosen = ChosenTransferTarget(out destination);
            if (chosen && NormalMode(destination.Mode) != document.IsNormalMap)
                GUILayout.Label("Color paint and normal-map paint use the colors differently, so the result will look odd. Send anyway only if you want that.", theme.MeshDetail);
            if (document.Companion != null)
                GUILayout.Label("Paint on the linked overtex1 layers is not sent. Move keeps layers that have overtex1 paint.", theme.MeshDetail);
            DrawTransferTint(theme, chosen ? destination.Mode : -1); // By Claude (0.43.57/0.43.58)
            GUILayout.BeginHorizontal();
            GUI.enabled = before && picked > 0 && chosen && !Busy && !gesture && pendingTransfer == null && !(MultiMeshPainting && ChangingCheckedTargetsBlocked) && (!transferTint || !TransferTintMasksOnly(destination.Mode) || LayerTint.HasColor(layerTintColor));
            if (GUILayout.Button(new GUIContent("Copy", "Add copies of the ticked layers on top of the chosen texture and switch to it. This texture keeps its layers. One Undo removes the copies.")))
                RequestLayerTransfer(false);
            if (GUILayout.Button(new GUIContent("Move", "Add the ticked layers on top of the chosen texture, remove them here, and switch to the chosen texture. One Undo puts them back here and removes them from the chosen texture.")))
                RequestLayerTransfer(true);
            GUI.enabled = before;
            if (GUILayout.Button(new GUIContent("Close", "Close without sending anything."))) { layerTransferOpen = false; layerTransferPicked.Clear(); }
            GUILayout.EndHorizontal();
            GUILayout.EndVertical();
        }

        private bool ChosenTransferTarget(out TransferTarget destination)
        {
            if (customTransferMode >= FirstCustomTextureMode && customTransferOwner == document && transferSlots.Contains(customTransferMode))
            {
                destination = new TransferTarget { Mode = customTransferMode, Label = Modes[customTransferMode] };
                return true;
            }
            bool valid = layerTransferChoice >= 0 && layerTransferChoice < transferTargets.Count;
            destination = valid ? transferTargets[layerTransferChoice] : new TransferTarget();
            return valid;
        }

        private void RequestLayerTransfer(bool move)
        {
            TransferTarget destination;
            if (document == null || !ChosenTransferTarget(out destination)) return;
            var indices = new List<int>();
            for (int i = 0; i < document.Layers.Count; i++)
                if (!document.Layers[i].IsOriginal && (layerTransferPicked.Contains(document.Layers[i]) ||
                    (document.Layers[i].IsMask && i > 0 && layerTransferPicked.Contains(document.Layers[i - 1])))) indices.Add(i); // By Claude (0.50.109): with its mask
            if (indices.Count == 0) return;
            pendingTransfer = new TransferRequest { Source = document, Piece = target, Slot = slot, StartMode = mode, StartOverlay = overlayType,
                Layers = indices, Target = destination, Move = move, Tint = transferTint, TintColor = layerTintColor, TintMasksOnly = TransferTintMasksOnly(destination.Mode) };
        }

        private void TickLayerTransfer()
        {
            var request = pendingTransfer;
            if (request == null || Busy || gesture || HasPendingConfirmation) return;
            pendingTransfer = null;
            try { RunLayerTransfer(request); }
            catch (Exception ex) { Message("Send layers: " + ex.Message); }
        }

        private void ReturnAfterTransfer(TransferRequest request)
        {
            try { overlayType = request.StartOverlay; ChangeViewedTexture(request.Piece, request.Slot, request.StartMode, false); }
            catch (Exception) { }
        }

        private void RunLayerTransfer(TransferRequest request)
        {
            var source = request.Source;
            if (!active || document != source || target != request.Piece || slot != request.Slot || (MultiMeshPainting && (!HasCheckedPaintFocus || ChangingCheckedTargetsBlocked)))
            { Message("Send layers: the texture changed before sending. Nothing was sent."); return; }
            Rect mapping;
            if (request.Target.Mode >= FirstCustomTextureMode && ActionSlotDocument(request.Target.Mode, SlotListPurpose.Transfer,
                LookupOriginalMaskMaterial(target, slot), out mapping) == null)
            { Message("Send layers: the destination texture is no longer available or its UV mapping changed."); return; }
            foreach (int index in request.Layers)
                if (index >= source.Layers.Count || source.Layers[index].IsOriginal) { Message("Send layers: the layer list changed. Nothing was sent."); return; }
            var moved = new List<int>(); var kept = new List<string>();
            if (request.Move)
                foreach (int index in request.Layers)
                {
                    if (source.Layers[index].Locked) { Message("Send layers: unlock \"" + source.Layers[index].Name + "\" before moving it, or use Copy."); return; }
                    if (source.Companion != null && source.Companion.LayerHasContent(index)) kept.Add(source.Layers[index].Name);
                    else moved.Add(index);
                }
            if (surface == null) { Message("Send layers: the mesh surface is not ready. Nothing was sent."); return; }
            source.EndStroke();
            object sourceBefore = source.UndoToken; // By Claude (0.50.125): one Undo for the whole send
            Vector2 scale = surface.Scale, offset = surface.Offset; int channel = surface.UvChannel;
            bool fromOverlay = IsOverlayProperty(source.Property);
            var layers = new List<TexturePaintLayer>();
            foreach (int index in request.Layers) layers.Add(source.Layers[index].Copy());

            if (request.Target.Mode == OverlayMode) overlayType = request.Target.Overlay;
            ChangeViewedTexture(request.Piece, request.Slot, request.Target.Mode, false);
            var destination = document;
            if (destination == null || destination == source || target != request.Piece || slot != request.Slot ||
                (request.Target.Mode >= FirstCustomTextureMode && destination.Property != Properties[request.Target.Mode]))
            { ReturnAfterTransfer(request); Message("Send layers: the " + request.Target.Label + " could not be opened. Nothing was sent."); return; }
            if (surface == null || surface.UvChannel != channel || (surface.Scale - scale).sqrMagnitude > 1e-10f || (surface.Offset - offset).sqrMagnitude > 1e-10f)
            { ReturnAfterTransfer(request); Message("Send layers: the " + request.Target.Label + " uses different UVs or tiling, so the layers would not line up. Nothing was sent."); return; }
            bool toOverlay = IsOverlayProperty(destination.Property);
            var built = new List<TexturePaintLayer>();
            foreach (var layer in layers) built.Add(LayerTransfer.Convert(layer, source.Width, source.Height, destination.Width, destination.Height, fromOverlay, toOverlay));
            if (request.Tint) foreach (var layer in built) LayerTint.Tint(layer, request.TintColor, request.TintMasksOnly); // By Claude (0.43.57): copies only
            object destinationBefore = destination.UndoToken;
            try { destination.AddPreparedLayers(built); }
            catch (Exception ex) { ReturnAfterTransfer(request); Message("Send layers: the " + request.Target.Label + " could not take the layers: " + ex.Message + ". Nothing was sent."); return; }
            destination.DirtyAll(); rename = destination.Active.Name;
            string removed = "";
            if (request.Move && moved.Count > 0)
            {
                try { source.RemoveLayers(moved); removed = " They were removed from the previous texture. One Undo puts them back there."; }
                catch (Exception ex) { removed = " They could not be removed from the previous texture (" + ex.Message + "), so they are still there too."; }
            }
            if (kept.Count > 0) removed += " Kept in the previous texture because they also have overtex1 paint: " + string.Join(", ", kept.ToArray()) + ".";
            multiHistory.RecordFinishedGroup(new List<TexturePaintDocument> { destination, source }, new List<object> { destinationBefore, sourceBefore },
                new List<object> { destination.UndoToken, source.UndoToken }, destination);
            layerTransferOpen = false; layerTransferPicked.Clear();
            string size = source.Width != destination.Width || source.Height != destination.Height
                ? " Resized from " + source.Width + "×" + source.Height + " to " + destination.Width + "×" + destination.Height + "." : "";
            Message((request.Move ? "Moved " : "Copied ") + built.Count + (built.Count == 1 ? " layer" : " layers") + " to the " + request.Target.Label + ". You are now editing it." + size + removed);
        }
    }
}
