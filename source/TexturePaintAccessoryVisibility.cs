using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        // A slot is keyed by its live root, so a replacement never inherits an eye toggle.
        private readonly Dictionary<Transform, bool> accessoryEyeHidden = new Dictionary<Transform, bool>();
        private readonly HashSet<Transform> accessoryVisibilityRoots = new HashSet<Transform>();
        private readonly HashSet<Transform> isolatedAccessoryRoots = new HashSet<Transform>();
        private readonly HashSet<Renderer> accessoryRenderersToHide = new HashSet<Renderer>();
        private readonly List<Renderer> accessoryRendererScratch = new List<Renderer>();
        private readonly List<Transform> accessoryRootRelease = new List<Transform>();
        private Transform isolatedAccessoryRoot;
        private Renderer observedAccessoryTarget;
        private bool accessoryIsolation, observedAccessoryMulti;
        private float nextAccessoryVisibilityCheck;

        private bool AccessoryIsolationActive { get { return accessoryIsolation; } }
        private bool HasAccessoryVisibilityOverrides
        {
            get { return accessoryIsolation || accessoryEyeHidden.Count > 0 || accessoryRenderersToHide.Count > 0; }
        }

        private bool IsAccessoryTemporarilyHidden(Transform root)
        {
            return root && (AccessoryHiddenByFullIsolation(root) || IsAccessoryHiddenInScopedView(root));
        }

        private bool AccessoryHiddenByFullIsolation(Transform root)
        {
            return HideEverythingElse && root && (!accessoryIsolation || !isolatedAccessoryRoots.Contains(root));
        }

        private bool IsAccessoryHiddenInScopedView(Transform root)
        {
            bool hidden;
            if (accessoryEyeHidden.TryGetValue(root, out hidden)) return hidden;
            return accessoryIsolation && (MultiMeshPainting ? !isolatedAccessoryRoots.Contains(root) : root != isolatedAccessoryRoot);
        }

        private bool CurrentAccessoryVisibilitySlot(Transform root)
        {
            return character && root && root != character.transform && root.IsChildOf(character.transform) &&
                ProjectAccessorySlot(root) >= 0;
        }

        private bool HasVisibleAccessoryRenderer(Transform root)
        {
            if (!root || !root.gameObject.activeInHierarchy) return false;
            root.GetComponentsInChildren<Renderer>(false, accessoryRendererScratch);
            foreach (var renderer in accessoryRendererScratch)
            {
                if (!RendererVisibleWithoutEditingFocus(renderer)) continue;
                if (AccessoryVisibilitySlotFor(renderer.transform) == root) return true;
            }
            return false;
        }

        private bool CanToggleEditingAccessoryVisibility(Transform root)
        {
            return !AccessoryHiddenByFullIsolation(root) && CurrentAccessoryVisibilitySlot(root) && HasVisibleAccessoryRenderer(root);
        }

        private bool CanIsolateAccessories(Transform browsedRoot)
        {
            if (!character) return false;
            if (!MultiMeshPainting) return CurrentAccessoryVisibilitySlot(browsedRoot) && HasVisibleAccessoryRenderer(browsedRoot);
            foreach (var row in EquippedChecklistRows())
                if (row.Checked && RendererVisibleWithoutEditingFocus(row.Renderer) &&
                    AccessoryVisibilitySlotFor(row.Renderer.transform)) return true;
            foreach (var item in multiTargets)
                if (RendererVisibleWithoutEditingFocus(item.Renderer) &&
                    AccessoryVisibilitySlotFor(item.Renderer.transform)) return true;
            return false;
        }

        private void SetAccessoryIsolation(bool isolate, Transform browsedRoot)
        {
            if (Busy || gesture || !character) return;
            if (isolate && !CanIsolateAccessories(browsedRoot)) return;
            accessoryIsolation = isolate;
            isolatedAccessoryRoot = isolate && !MultiMeshPainting ? browsedRoot : null;
            observedAccessoryTarget = target;
            observedAccessoryMulti = MultiMeshPainting;
            ApplyEditingAccessoryVisibility(isolate);
        }

        private void FollowAccessoryVisibilityBrowser(Transform browsedRoot)
        {
            if (!accessoryIsolation || MultiMeshPainting || Busy || gesture) return;
            ReadAccessoryVisibilityRoots();
            if (browsedRoot && !accessoryVisibilityRoots.Contains(browsedRoot)) return;
            accessoryIsolation = CurrentAccessoryVisibilitySlot(browsedRoot);
            isolatedAccessoryRoot = accessoryIsolation ? browsedRoot : null;
            observedAccessoryTarget = target;
            ApplyEditingAccessoryVisibility(false);
        }

        private void ToggleEditingAccessoryHidden(Transform root)
        {
            if (Busy || gesture || !CanToggleEditingAccessoryVisibility(root)) return;
            ReadAccessoryVisibilityRoots();
            if (!accessoryVisibilityRoots.Contains(root)) return;
            bool hide = !IsAccessoryTemporarilyHidden(root);
            bool hiddenByIsolation = accessoryIsolation &&
                (MultiMeshPainting ? !isolatedAccessoryRoots.Contains(root) : root != isolatedAccessoryRoot);
            if (hide == hiddenByIsolation) accessoryEyeHidden.Remove(root);
            else accessoryEyeHidden[root] = hide;
            ApplyEditingAccessoryVisibility(false);
        }

        private void RevealNewlyCheckedAccessory(Renderer renderer)
        {
            if (!accessoryIsolation || !renderer) return;
            var root = AccessoryVisibilitySlotFor(renderer.transform);
            if (!root) return;
            accessoryEyeHidden.Remove(root);
            ApplyEditingAccessoryVisibility(false);
        }

        private void RefreshEditingAccessoryVisibility()
        {
            if (!HasAccessoryVisibilityOverrides || !character || Busy || gesture) return;
            bool changed = observedAccessoryTarget != target || observedAccessoryMulti != MultiMeshPainting;
            if (!changed && Time.realtimeSinceStartup < nextAccessoryVisibilityCheck) return;
            if (accessoryIsolation && !MultiMeshPainting && changed && target)
            {
                isolatedAccessoryRoot = AccessoryVisibilitySlotFor(target.transform);
                accessoryIsolation = isolatedAccessoryRoot;
            }
            observedAccessoryTarget = target;
            observedAccessoryMulti = MultiMeshPainting;
            ApplyEditingAccessoryVisibility(false);
        }

        private void ReadAccessoryVisibilityRoots()
        {
            RuntimeGuards.CollectAccessoryPhysicsRoots(character, accessoryVisibilityRoots);
        }

        private Transform AccessoryVisibilitySlotFor(Transform node, bool useLiveRoots = false)
        {
            if (!character) return null;
            for (var part = node; part && part != character.transform; part = part.parent)
            {
                if (part.name.StartsWith("CF Highlight", System.StringComparison.OrdinalIgnoreCase) ||
                    part.name.StartsWith("Highlight_", System.StringComparison.OrdinalIgnoreCase)) return null;
                if (useLiveRoots ? accessoryVisibilityRoots.Contains(part) : CurrentAccessoryVisibilitySlot(part)) return part;
            }
            return null;
        }

        private void KeepCheckedAccessory(Renderer renderer)
        {
            if (!RendererVisibleWithoutEditingFocus(renderer)) return;
            var root = AccessoryVisibilitySlotFor(renderer.transform, true);
            if (root) isolatedAccessoryRoots.Add(root);
        }

        private void ApplyEditingAccessoryVisibility(bool showIsolatedRoots)
        {
            nextAccessoryVisibilityCheck = Time.realtimeSinceStartup + .45f;
            ReadAccessoryVisibilityRoots();
            isolatedAccessoryRoots.Clear();
            if (accessoryIsolation)
            {
                if (MultiMeshPainting)
                {
                    foreach (var row in EquippedChecklistRows())
                        if (row.Checked) KeepCheckedAccessory(row.Renderer);
                    foreach (var item in multiTargets) KeepCheckedAccessory(item.Renderer);
                }
                else if (isolatedAccessoryRoot && accessoryVisibilityRoots.Contains(isolatedAccessoryRoot))
                    isolatedAccessoryRoots.Add(isolatedAccessoryRoot);

                if (isolatedAccessoryRoots.Count == 0) accessoryIsolation = false;
                if (showIsolatedRoots)
                    foreach (var root in isolatedAccessoryRoots) accessoryEyeHidden.Remove(root);
            }

            accessoryRootRelease.Clear();
            foreach (var root in accessoryEyeHidden.Keys)
                if (!root || !accessoryVisibilityRoots.Contains(root)) accessoryRootRelease.Add(root);
            foreach (var root in accessoryRootRelease) accessoryEyeHidden.Remove(root);
            accessoryRootRelease.Clear();

            accessoryRenderersToHide.Clear();
            foreach (var root in accessoryVisibilityRoots)
            {
                if (!IsAccessoryHiddenInScopedView(root)) continue;
                root.GetComponentsInChildren<Renderer>(false, accessoryRendererScratch);
                foreach (var renderer in accessoryRendererScratch)
                    if (RendererVisibleWithoutEditingFocus(renderer) &&
                        AccessoryVisibilitySlotFor(renderer.transform, true) == root)
                        accessoryRenderersToHide.Add(renderer);
            }
            accessoryRendererScratch.Clear();
            ApplyEditingRendererVisibility();
        }

        private void RestoreEditingAccessoryVisibility()
        {
            ClearEditingAccessoryVisibility();
            ApplyEditingRendererVisibility();
        }

        private void ClearEditingAccessoryVisibility()
        {
            accessoryEyeHidden.Clear();
            accessoryVisibilityRoots.Clear();
            isolatedAccessoryRoots.Clear();
            accessoryRenderersToHide.Clear();
            accessoryRendererScratch.Clear();
            accessoryIsolation = false;
            isolatedAccessoryRoot = null;
            observedAccessoryTarget = null;
        }
    }
}
