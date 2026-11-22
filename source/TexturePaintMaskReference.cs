using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private bool DrawColorSelectionSource(UiTheme theme)
        {
            if (mode != 0) return false;
            var binding = IsClothingPaintTarget ? ResolveClothingMask() : null;
            if (binding == null)
            {
                SetColorSelectionSource(false);
                return false;
            }
            bool available = binding.HasSource || ColorMaskDocument(binding) != null;
            if (!available) SetColorSelectionSource(false);
            GUILayout.Label("Match colors from", theme.MeshDetail);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button(new GUIContent("Main texture", "Match the colors in this texture and its visible paint layers."),
                preferClothingMask ? theme.WrappedButton : theme.PendingWrappedButton)) SetColorSelectionSource(false);
            bool previous = GUI.enabled;
            GUI.enabled = previous && available;
            if (GUILayout.Button(new GUIContent("Clothing Color mask", available
                ? "Pick a spot on the mesh or in its Main 2D view. Match colors from the material or Maker mask, including its open paint layers. Paint goes onto Main texture."
                : binding.IsMaterialMask && binding.CanEdit
                    ? "This slot is empty. Open Color mask to create and paint a working mask, then return here to select its colors."
                    : "This clothing piece has no assigned or open Color mask to sample."),
                preferClothingMask ? theme.PendingWrappedButton : theme.WrappedButton)) SetColorSelectionSource(true);
            GUI.enabled = previous;
            GUILayout.EndHorizontal();
            return preferClothingMask;
        }

        private void SetColorSelectionSource(bool useMask)
        {
            if (preferClothingMask == useMask) return;
            preferClothingMask = useMask;
            // Preserve the selection for Ctrl-add. Only the old tolerance/flood
            // seed becomes stale when the meaning of its sampled RGB changes.
            colorSourcePixels = colorPreviousMask = null;
            colorSelectionPending = false;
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
