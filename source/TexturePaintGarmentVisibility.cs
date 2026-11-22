using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private readonly HashSet<int> isolatedClothingSlots = new HashSet<int>();
        private readonly HashSet<Renderer> isolatedGarmentMeshes = new HashSet<Renderer>();
        private readonly HashSet<Renderer> garmentRenderersToHide = new HashSet<Renderer>();
        private readonly List<Renderer> garmentRendererScratch = new List<Renderer>();
        private int isolatedClothingSlot = -1;
        private Renderer isolatedGarmentMesh, observedGarmentTarget;
        private bool observedGarmentMulti;
        private float nextGarmentVisibilityCheck;

        private bool GarmentIsolationActive { get; set; }
        private bool GarmentIsolationMeshesOnly { get; set; }

        private int VisibleClothingSlot(Renderer renderer)
        {
            return RendererVisibleWithoutEditingFocus(renderer) ? EquippedClothingSlot(renderer) : -1;
        }

        private bool GarmentIsolationKeepsRenderer(Renderer renderer, int clothingSlot)
        {
            return GarmentIsolationMeshesOnly ? isolatedGarmentMeshes.Contains(renderer) : isolatedClothingSlots.Contains(clothingSlot);
        }

        private bool CanIsolateGarments(int clothingSlot, Renderer browsedMesh, bool meshesOnly)
        {
            if (!character) return false;
            if (MultiMeshPainting)
            {
                foreach (var item in multiTargets)
                    if (VisibleClothingSlot(item.Renderer) >= 0) return true;
                foreach (var row in EquippedChecklistRows())
                    if (row.Checked && VisibleClothingSlot(row.Renderer) >= 0) return true;
                return false;
            }

            if (clothingSlot < 0) return false;
            if (VisibleClothingSlot(browsedMesh) == clothingSlot) return true;
            if (meshesOnly) return false;
            foreach (var item in targets)
                if (VisibleClothingSlot(item.Renderer) == clothingSlot) return true;
            return false;
        }

        private void SetGarmentIsolation(bool isolate, int clothingSlot, Renderer browsedMesh, bool meshesOnly)
        {
            if (Busy || gesture || !character) return;
            if (isolate && !CanIsolateGarments(clothingSlot, browsedMesh, meshesOnly)) return;
            GarmentIsolationMeshesOnly = meshesOnly;
            if (!isolate)
            {
                RestoreEditingGarmentVisibility();
                return;
            }

            GarmentIsolationActive = true;
            isolatedClothingSlot = clothingSlot;
            isolatedGarmentMesh = browsedMesh;
            observedGarmentTarget = target;
            observedGarmentMulti = MultiMeshPainting;
            ApplyEditingGarmentVisibility();
        }

        private void FollowGarmentVisibilityBrowser(int clothingSlot, Renderer browsedMesh)
        {
            if (!GarmentIsolationActive || MultiMeshPainting || Busy || gesture) return;
            if (clothingSlot == isolatedClothingSlot &&
                (!GarmentIsolationMeshesOnly || browsedMesh == isolatedGarmentMesh)) return;
            if (!CanIsolateGarments(clothingSlot, browsedMesh, GarmentIsolationMeshesOnly))
            {
                RestoreEditingGarmentVisibility();
                return;
            }

            isolatedClothingSlot = clothingSlot;
            isolatedGarmentMesh = browsedMesh;
            observedGarmentTarget = target;
            ApplyEditingGarmentVisibility();
        }

        private void RefreshEditingGarmentVisibility()
        {
            if (!GarmentIsolationActive || !character || Busy || gesture) return;
            bool modeChanged = observedGarmentMulti != MultiMeshPainting;
            bool targetChanged = observedGarmentTarget != target;
            if (!modeChanged && !targetChanged && Time.realtimeSinceStartup < nextGarmentVisibilityCheck) return;
            if (!MultiMeshPainting && (modeChanged || (targetChanged && target)))
            {
                isolatedClothingSlot = VisibleClothingSlot(target);
                isolatedGarmentMesh = target;
            }
            observedGarmentTarget = target;
            observedGarmentMulti = MultiMeshPainting;
            ApplyEditingGarmentVisibility();
        }

        private void KeepGarmentReceiver(Renderer renderer)
        {
            int clothingSlot = VisibleClothingSlot(renderer);
            if (clothingSlot < 0) return;
            if (GarmentIsolationMeshesOnly) isolatedGarmentMeshes.Add(renderer);
            else isolatedClothingSlots.Add(clothingSlot);
        }

        private void ApplyEditingGarmentVisibility()
        {
            if (!GarmentIsolationActive) return;
            nextGarmentVisibilityCheck = Time.realtimeSinceStartup + .45f;
            isolatedClothingSlots.Clear();
            isolatedGarmentMeshes.Clear();
            if (MultiMeshPainting)
            {
                foreach (var row in EquippedChecklistRows())
                    if (row.Checked) KeepGarmentReceiver(row.Renderer);
                foreach (var item in multiTargets) KeepGarmentReceiver(item.Renderer);
            }
            else if (CanIsolateGarments(isolatedClothingSlot, isolatedGarmentMesh, GarmentIsolationMeshesOnly))
            {
                if (GarmentIsolationMeshesOnly) isolatedGarmentMeshes.Add(isolatedGarmentMesh);
                else isolatedClothingSlots.Add(isolatedClothingSlot);
            }

            if (isolatedClothingSlots.Count == 0 && isolatedGarmentMeshes.Count == 0)
            {
                RestoreEditingGarmentVisibility();
                return;
            }

            garmentRenderersToHide.Clear();
            CollectHiddenGarmentRenderers(character.objClothes);
            CollectHiddenGarmentRenderers(character.objParts);
            garmentRendererScratch.Clear();
            ApplyEditingRendererVisibility();
        }

        private void CollectHiddenGarmentRenderers(GameObject[] roots)
        {
            if (roots == null) return;
            foreach (var root in roots)
            {
                if (!root || root == character.objBody || root == character.objHead ||
                    !root.activeInHierarchy || root.transform == character.transform ||
                    !root.transform.IsChildOf(character.transform)) continue;

                root.transform.GetComponentsInChildren<Renderer>(false, garmentRendererScratch);
                foreach (var renderer in garmentRendererScratch)
                {
                    int clothingSlot = VisibleClothingSlot(renderer);
                    if (clothingSlot < 0 || IsProjectGuide(renderer, character.transform)) continue;
                    if (!GarmentIsolationKeepsRenderer(renderer, clothingSlot))
                        garmentRenderersToHide.Add(renderer);
                }
            }
        }

        private void RestoreEditingGarmentVisibility()
        {
            ClearEditingGarmentVisibility();
            ApplyEditingRendererVisibility();
        }

        private void ClearEditingGarmentVisibility()
        {
            GarmentIsolationActive = false;
            isolatedClothingSlot = -1;
            isolatedGarmentMesh = observedGarmentTarget = null;
            isolatedClothingSlots.Clear();
            isolatedGarmentMeshes.Clear();
            garmentRenderersToHide.Clear();
            garmentRendererScratch.Clear();
        }
    }
}
