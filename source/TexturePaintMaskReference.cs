using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private bool DrawColorSelectionSource(UiTheme theme)
        {
            if (Event.current.type == EventType.Layout) RefreshActionSlots(SlotListPurpose.ColorSource);
            var binding = !PaintAcrossCheckedMeshes && mode == 0 && IsClothingPaintTarget ? ResolveClothingMask() : null;
            bool available = binding != null && (binding.HasSource || ColorMaskDocument(binding) != null);
            if (!available && preferClothingMask) SetColorSelectionSource(false);
            if (binding == null && colorSourceSlots.Count == 0 && customColorMode < 0) return false;
            string caption = customColorMode >= 0 ? "Match colors from · " + Modes[customColorMode] : "Match colors from";
            if (customColorMode >= 0 && PaintAcrossCheckedMeshes)
                GUILayout.Label(new GUIContent(caption + " · " + MultiColorScope(customColorMode), MultiColorScopeHint(customColorMode)), theme.MeshDetail);
            else GUILayout.Label(caption, theme.MeshDetail);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent(mode == 0 ? "Main texture" : "Current texture", "Match the colors in this texture and its visible paint layers."),
                preferClothingMask || customColorMode >= 0 ? theme.WrappedButton : theme.PendingWrappedButton)) SetColorSelectionSource(false);
            if (binding != null)
            {
                bool previous = GUI.enabled;
                GUI.enabled = previous && available;
                if (GUILayout.Button(new GUIContent("Clothing Color mask", available
                    ? "Pick a spot on the mesh or in its Main 2D view. Match colors from the material or Maker mask, including its open paint layers. Paint goes onto Main texture."
                    : binding.IsMaterialMask && binding.CanEdit
                        ? "This slot is empty. Open Color mask to create and paint a working mask, then return here to select its colors."
                        : "This clothing piece has no assigned or open Color mask to sample."),
                    preferClothingMask ? theme.PendingWrappedButton : theme.WrappedButton)) SetColorSelectionSource(true);
                GUI.enabled = previous;
            }
            DrawActionSlotButton(theme, SlotListPurpose.ColorSource);
            GUILayout.EndHorizontal();
            return preferClothingMask;
        }

        private void SetColorSelectionSource(bool useMask, int customMode = -1)
        {
            if (slotListPurpose == SlotListPurpose.ColorSource) slotListPurpose = SlotListPurpose.Closed;
            if (preferClothingMask == useMask && customColorMode == customMode && (customMode < 0 || customColorOwner == document)) return;
            customColorMode = customMode;
            customColorOwner = customMode < 0 ? null : document;
            preferClothingMask = useMask;
            // Preserve the selection for Ctrl-add. Only the old tolerance/flood
            // seed becomes stale when the meaning of its sampled RGB changes.
            colorSourcePixels = colorPreviousMask = null;
            colorSelectionPending = false;
        }

        private ClothingMaskReference CaptureCustomSelectionReference()
        {
            var material = LookupOriginalMaskMaterial(target, slot);
            Rect mapping;
            var source = ActionSlotDocument(customColorMode, SlotListPurpose.ColorSource, material, out mapping);
            if (source == null || customColorOwner != document)
                throw new System.InvalidOperationException("The selected source is no longer available on this material.");
            var image = AssignedPaintTexture(material, Properties[customColorMode]);
            EnsureWorkspaceGrowth((long)source.Width * source.Height * 4 + (long)document.Width * document.Height * 16);
            source.RecomposeDirty();
            return new ClothingMaskReference((byte[])source.Composite.Clone(), source.Width, source.Height, document.Width, document.Height,
                mapping.width, mapping.height, mapping.x, mapping.y, image.wrapMode == TextureWrapMode.Repeat, image.filterMode != FilterMode.Point, true);
        }

        private ClothingMaskReference CaptureClothingSelectionReference()
        {
            var binding = ResolveClothingMask();
            var edits = binding == null ? null : ColorMaskDocument(binding);
            Texture native = binding == null ? null : (edits == null ? binding.RefreshMask() : binding.Mask);
            if (edits == null && !native) return null;
            int width = edits == null ? native.width : edits.Width;
            int height = edits == null ? native.height : edits.Height;
            Vector2 scale, offset;
            string issue;
            if (mode == HairGlossMode && UsesHairGlossShaderMapping(SourceMaterial(), HairGlossProperty))
                throw new System.InvalidOperationException("Choose a color from Hair gloss. The clothing mask uses a different UV layout.");
            if (uvChannel != 0)
                throw new System.InvalidOperationException("Choose Primary UVs to match colors from the clothing mask. The mask uses the primary UV layout.");
            if (!binding.TryGetSelectionMapping(SourceMaterial(), out scale, out offset, out issue,
                surface == null ? null : surface.UV, surface == null ? null : surface.Triangles, width, height))
                throw new System.InvalidOperationException(issue);
            EnsureWorkspaceGrowth((long)width * height * 8 + (long)document.Width * document.Height * 16);
            byte[] pixels;
            if (edits != null)
            {
                edits.RecomposeDirty();
                pixels = edits.Composite;
            }
            else pixels = ReadPaintPixels(native);
            return new ClothingMaskReference(pixels, width, height, document.Width, document.Height,
                scale.x, scale.y, offset.x, offset.y,
                binding.Repeat, !native || native.filterMode != FilterMode.Point);
        }

        private IEnumerable<int> MatchColorMask(TexturePaintDocument owner, ClothingMaskReference reference, int operation)
        {
            selectingColors = true;
            pendingColorMaskBytes = reference.SnapshotBytes;
            try
            {
                byte[] mapped = new byte[owner.Width * owner.Height * 4];
                foreach (int work in reference.CopyInto(mapped)) yield return work;
                if (owner != document) yield break;
                colorSourcePixels = mapped;
                var request = new TextureColorSelection(mapped, owner.Width, owner.Height, colorSeedX, colorSeedY,
                    colorSelectionChannels, connectedColors, operation, colorPreviousMask);
                foreach (int work in ApplyColorSelection(owner, request, colorTolerance)) yield return work;
            }
            finally { selectingColors = false; pendingColorMaskBytes = 0; }
        }
    }
}
