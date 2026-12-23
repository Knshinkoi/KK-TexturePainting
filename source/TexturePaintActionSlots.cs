using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private readonly List<int> transferSlots = new List<int>();
        private readonly List<int> colorSourceSlots = new List<int>();
        private int customTransferMode = -1, customColorMode = -1;
        private TexturePaintDocument customColorOwner, customTransferOwner, actionSlotOwner;
        private Renderer actionSlotRenderer;
        private int actionMaterialIndex, actionSlotFrame;
        private bool actionSlotDetached;
        private float actionSlotY;
        private bool IsActionSlotList { get { return slotListPurpose == SlotListPurpose.Transfer || slotListPurpose == SlotListPurpose.ColorSource; } }
        private List<int> ActionSlotChoices { get { return slotListPurpose == SlotListPurpose.Transfer ? transferSlots : colorSourceSlots; } }
        internal bool HasDetachedActionSlotList { get { return IsActionSlotList && actionSlotDetached; } }

        private void ReleaseCustomSlotReferences(TexturePaintDocument closing)
        {
            if (closing == null || customColorOwner == closing) SetColorSelectionSource(false);
            if (closing == null || customTransferOwner == closing)
            {
                customTransferOwner = null;
                customTransferMode = -1;
            }
            if (closing == null || lastMultiColorFocus == closing) lastMultiColorFocus = null;
            if (closing == null || actionSlotOwner == closing)
            {
                actionSlotOwner = null;
                actionSlotRenderer = null;
                if (IsActionSlotList) slotListPurpose = SlotListPurpose.Closed;
            }
        }

        // Only project textures opened on the displayed mesh/material qualify. Guide history
        // also contains names read directly from the shader, so it isn't a list of editing targets.
        private TexturePaintDocument ActionSlotDocument(int id, SlotListPurpose purpose, Material material, out Rect mapping)
        {
            mapping = new Rect();
            if (id < FirstCustomTextureMode || id >= Properties.Count) return null;
            foreach (var record in namedTextures.Values)
                if (record.Info.Property == Properties[id] && ActionSlotCompatible(record, purpose, material, out mapping))
                    return record.Edit.Document;
            return null;
        }

        private bool ActionSlotCompatible(NamedTexture record, SlotListPurpose purpose, Material material, out Rect mapping)
        {
            mapping = new Rect();
            var edit = record.Edit;
            if (document == null || !target || !material || surface == null || record.CleanupHidden || edit == null || edit.Document == null ||
                edit.Renderer != target || edit.Slot != slot || edit.Document == document || edit.MissingImageBlocked || !string.IsNullOrEmpty(edit.SourceError)) return false;
            string property = record.Info.Property;
            if (document.Property == property || !material.HasProperty(property) || UsesHairGlossShaderMapping(material, document.Property) ||
                surface.UvChannel != PaintUvChannel(material, property, uvChannel)) return false;
            Texture image = AssignedPaintTexture(material, property);
            // By Claude (0.50.275): layers can also be sent to an opened slot that has no image yet.
            if (image ? !(image is Texture2D) && !(image is RenderTexture) : purpose != SlotListPurpose.Transfer) return false;
            Vector2 scale = material.GetTextureScale(property), offset = material.GetTextureOffset(property);
            if (!GuideCoordinates(surface.Scale, surface.Offset, scale, offset, out mapping)) return false;
            if (purpose == SlotListPurpose.Transfer)
                return (scale - surface.Scale).sqrMagnitude <= 1e-10f && (offset - surface.Offset).sqrMagnitude <= 1e-10f;
            return image.wrapMode == TextureWrapMode.Repeat || image.wrapMode == TextureWrapMode.Clamp;
        }

        private void RefreshActionSlots(SlotListPurpose purpose)
        {
            bool transfer = purpose == SlotListPurpose.Transfer;
            var choices = transfer ? transferSlots : colorSourceSlots;
            if (!transfer && PaintAcrossCheckedMeshes)
            {
                RefreshMultiColorSources(false);
                return;
            }
            if (!transfer) lastMultiColorFocus = null;
            choices.Clear();
            if (Properties.Count > FirstCustomTextureMode && target && document != null)
            {
                var material = LookupOriginalMaskMaterial(target, slot);
                foreach (var record in namedTextures.Values)
                {
                    if (record.CleanupHidden || record.Edit == null || record.Edit.Renderer != target || record.Edit.Slot != slot) continue;
                    int id = Properties.IndexOf(record.Info.Property);
                    Rect mapping;
                    if (id >= FirstCustomTextureMode && !choices.Contains(id) && ActionSlotCompatible(record, purpose, material, out mapping))
                        choices.Add(id);
                }
                choices.Sort();
            }
            if (transfer && customTransferMode >= 0 && (customTransferOwner != document || !choices.Contains(customTransferMode))) customTransferMode = -1;
            // If the source disappears on the same document, keep its name selected. A click
            // reports it unavailable until the user picks another source or Current texture.
            if (!transfer && customColorMode >= 0 && customColorOwner != document) SetColorSelectionSource(false);
        }

        private void DrawActionSlotButton(UiTheme theme, SlotListPurpose purpose)
        {
            bool transfer = purpose == SlotListPurpose.Transfer;
            bool available = (transfer ? transferSlots : colorSourceSlots).Count != 0;
            bool enabledBefore = GUI.enabled;
            GUI.enabled = enabledBefore && available;
            var label = new GUIContent("▶", available ? (transfer ? "Choose an opened custom texture to send layers to." : "Choose an opened custom texture to match colors from.")
                : "Open a compatible custom texture on " + (!transfer && PaintAcrossCheckedMeshes ? "a checked material" : "this material") + " first.");
            bool clicked = GUILayout.Button(label, available ? theme.CustomSlotArrowLit : theme.CustomSlotArrow, GUILayout.Width(32));
            GUI.enabled = enabledBefore;
            if (clicked)
            {
                ToggleSlotList(purpose);
                actionSlotOwner = document;
                actionSlotRenderer = target;
                actionMaterialIndex = slot;
                actionSlotDetached = transfer ? layersFloating : toolsFloating;
                actionSlotFrame = Time.frameCount;
            }
            if (slotListPurpose == purpose && Event.current.type == EventType.Repaint)
            {
                actionSlotY = SlotButtonScreenY();
                actionSlotFrame = Time.frameCount;
            }
        }

        private bool TryActionSlotHost(Rect main, out Rect host)
        {
            bool transfer = slotListPurpose == SlotListPurpose.Transfer;
            bool floating = transfer ? layersFloating : toolsFloating;
            host = floating ? (transfer ? floatingLayersBounds : floatingToolsBounds) : main;
            if (floating != actionSlotDetached || host.width <= 0 || target != actionSlotRenderer || slot != actionMaterialIndex ||
                document != actionSlotOwner || ActionSlotChoices.Count == 0 || Time.frameCount - actionSlotFrame > 2) return false;
            if (transfer) return layerTransferOpen && (floating ? layersFloatVisible && !layersFloatMinimized : layersSection);
            return PickingSelectionColor && (floating ? floatingVisible && !floatingMinimized : toolsSection);
        }

        private void ChooseActionSlot(int id)
        {
            Rect mapping;
            bool groupSource = slotListPurpose == SlotListPurpose.ColorSource && PaintAcrossCheckedMeshes;
            if (groupSource) RefreshMultiColorSources(true);
            if (document != actionSlotOwner || target != actionSlotRenderer || slot != actionMaterialIndex ||
                (groupSource ? !colorSourceSlots.Contains(id) : ActionSlotDocument(id, slotListPurpose, LookupOriginalMaskMaterial(target, slot), out mapping) == null))
            {
                slotListPurpose = SlotListPurpose.Closed;
                Message("The texture is no longer available on this material.");
                return;
            }
            if (slotListPurpose == SlotListPurpose.Transfer)
            {
                customTransferOwner = document;
                customTransferMode = id;
                layerTransferChoice = -1;
            }
            else SetColorSelectionSource(false, id);
            slotListPurpose = SlotListPurpose.Closed;
        }
    }
}
