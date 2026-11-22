using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private readonly HashSet<Renderer> hiddenEditingRenderers = new HashSet<Renderer>();
        private readonly List<Renderer> editingRendererRelease = new List<Renderer>();
        private readonly HashSet<Renderer> fullIsolationRenderersToHide = new HashSet<Renderer>();
        private readonly List<Renderer> fullIsolationRendererScratch = new List<Renderer>();

        private bool HideEverythingElse { get; set; }

        private bool CanHideEverythingElse
        {
            get { return character && (AccessoryIsolationActive || GarmentIsolationActive); }
        }

        private void SetHideEverythingElse(bool hide)
        {
            if (Busy || gesture || hide == HideEverythingElse || (hide && !CanHideEverythingElse)) return;
            HideEverythingElse = hide;
            ApplyEditingRendererVisibility();
        }

        private bool HasEditingVisibilityOverrides
        {
            // Work also owns the scope picked while garment isolation is off.
            get { return HasAccessoryVisibilityOverrides || GarmentIsolationActive || GarmentIsolationMeshesOnly ||
                         HideEverythingElse || hiddenEditingRenderers.Count > 0; }
        }

        private bool RendererVisibleWithoutEditingFocus(Renderer renderer)
        {
            return renderer && renderer.gameObject.activeInHierarchy &&
                (renderer.enabled || hiddenEditingRenderers.Contains(renderer));
        }

        private void RefreshEditingVisibility()
        {
            RefreshEditingAccessoryVisibility();
            RefreshEditingGarmentVisibility();
        }

        private void RestoreEditingVisibility()
        {
            HideEverythingElse = false;
            ClearEditingAccessoryVisibility();
            ClearEditingGarmentVisibility();
            GarmentIsolationMeshesOnly = false;
            ApplyEditingRendererVisibility();
        }

        private void ApplyEditingRendererVisibility()
        {
            if (!CanHideEverythingElse) HideEverythingElse = false;
            CollectFullIsolationRenderers();
            bool changed = false;
            foreach (var renderer in hiddenEditingRenderers)
            {
                if (!renderer || !ShouldHideEditingRenderer(renderer) || !EditingCharacterOwnsRenderer(renderer))
                    editingRendererRelease.Add(renderer);
            }
            foreach (var renderer in editingRendererRelease)
            {
                hiddenEditingRenderers.Remove(renderer);
                if (!renderer || renderer.enabled) continue;
                // Keep the game's native visibility from parent active state
                // and release only renderer flags changed by the editor.
                renderer.enabled = true;
                changed = true;
            }
            editingRendererRelease.Clear();

            if (HideEverythingElse) changed |= HideEditingRenderers(fullIsolationRenderersToHide);
            else
            {
                changed |= HideEditingRenderers(accessoryRenderersToHide);
                changed |= HideEditingRenderers(garmentRenderersToHide);
            }
            if (!changed) return;

            InvalidateSingleBlockers();
            InvalidateMultiOccluders();
            hasHover = hasMirroredHover = false;
            textureGeometryReady = false;
            nextCapture = 0;
            nextReferenceRefresh = 0;
            ClearTextureGeometryCaches();
        }

        private bool ShouldHideEditingRenderer(Renderer renderer)
        {
            return HideEverythingElse ? fullIsolationRenderersToHide.Contains(renderer) :
                accessoryRenderersToHide.Contains(renderer) || garmentRenderersToHide.Contains(renderer);
        }

        private bool EditingCharacterOwnsRenderer(Renderer renderer)
        {
            return renderer && character && renderer.GetComponentInParent<ChaControl>() == character;
        }

        private void CollectFullIsolationRenderers()
        {
            fullIsolationRenderersToHide.Clear();
            if (!HideEverythingElse) return;

            ReadAccessoryVisibilityRoots();
            Transform characterRoot = character.transform;
            characterRoot.GetComponentsInChildren<Renderer>(false, fullIsolationRendererScratch);
            foreach (var renderer in fullIsolationRendererScratch)
            {
                if (!RendererVisibleWithoutEditingFocus(renderer) || IsProjectGuide(renderer, characterRoot) ||
                    !EditingCharacterOwnsRenderer(renderer)) continue;
                var accessoryRoot = AccessoryVisibilitySlotFor(renderer.transform, true);
                bool keep = accessoryRoot
                    ? !AccessoryHiddenByFullIsolation(accessoryRoot) && !IsAccessoryHiddenInScopedView(accessoryRoot)
                    : GarmentIsolationActive && GarmentIsolationKeepsRenderer(renderer, EquippedClothingSlot(renderer));
                if (!keep) fullIsolationRenderersToHide.Add(renderer);
            }
            fullIsolationRendererScratch.Clear();
        }

        private bool HideEditingRenderers(HashSet<Renderer> renderers)
        {
            bool changed = false;
            foreach (var renderer in renderers)
            {
                if (!renderer || !renderer.enabled || !EditingCharacterOwnsRenderer(renderer)) continue;
                hiddenEditingRenderers.Add(renderer);
                renderer.enabled = false;
                changed = true;
            }
            return changed;
        }
    }
}
