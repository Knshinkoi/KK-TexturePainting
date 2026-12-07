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

        private bool skinIsolation, skinIsolationMulti;
        private Renderer skinIsolationMesh, skinIsolationTarget;
        private float nextSkinVisibilityCheck;
        private readonly HashSet<Renderer> skinIsolationKept=new HashSet<Renderer>();

        private static bool IsSkinBrowserItem(WorkGarment item)
        {
            return item!=null && (item.Category=="Body" || item.Category=="Face");
        }

        private void CollectSkinIsolationMeshes(Renderer browsed)
        {
            skinIsolationKept.Clear();
            if(!MultiMeshPainting)
            {
                if(RendererVisibleWithoutEditingFocus(browsed)) skinIsolationKept.Add(browsed);
                return;
            }
            foreach(var row in EquippedChecklistRows())
                if(row.Checked && RendererVisibleWithoutEditingFocus(row.Renderer)) skinIsolationKept.Add(row.Renderer);
            foreach(var item in multiTargets)
                if(RendererVisibleWithoutEditingFocus(item.Renderer)) skinIsolationKept.Add(item.Renderer);
        }

        private void SetSkinIsolation(bool isolate,Renderer browsed)
        {
            if(Busy || gesture || !character) return;
            CollectSkinIsolationMeshes(browsed);
            skinIsolation=isolate && skinIsolationKept.Count>0;
            skinIsolationMesh=skinIsolation ? browsed : null;
            skinIsolationTarget=target;
            skinIsolationMulti=MultiMeshPainting;
            nextSkinVisibilityCheck=Time.realtimeSinceStartup+.45f;
            ApplyEditingRendererVisibility();
        }

        private void FollowSkinIsolationBrowser(WorkGarment item)
        {
            if(!skinIsolation) return;
            if(!IsSkinBrowserItem(item)) { SetSkinIsolation(false,null); return; }
            if(MultiMeshPainting) return;
            LastWorkView last;
            Renderer mesh=lastViewedByItem.TryGetValue(item.Key,out last) ? last.Renderer : null;
            if(!RendererVisibleWithoutEditingFocus(mesh) || !item.Targets.Exists(row=>row.Renderer==mesh))
            {
                var first=item.Targets.Find(row=>RendererVisibleWithoutEditingFocus(row.Renderer));
                mesh=first==null ? null : first.Renderer;
            }
            SetSkinIsolation(true,mesh);
        }

        private void RefreshSkinIsolation()
        {
            if(!skinIsolation) return;
            bool changed=skinIsolationTarget!=target || skinIsolationMulti!=MultiMeshPainting;
            if(!changed && Time.realtimeSinceStartup<nextSkinVisibilityCheck) return;
            Renderer browsed=skinIsolationMesh;
            if(!MultiMeshPainting && changed && target)
            {
                if(!IsSkinBrowserItem(WorkItemFor(target))) { SetSkinIsolation(false,null); return; }
                browsed=target;
            }
            SetSkinIsolation(true,browsed);
        }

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
                         HideEverythingElse || skinIsolation || hiddenEditingRenderers.Count > 0; }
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
            RefreshSkinIsolation();
        }

        private void RestoreEditingVisibility()
        {
            HideEverythingElse = false;
            skinIsolation=false;
            skinIsolationMesh=skinIsolationTarget=null;
            skinIsolationKept.Clear();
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

            if (HideEverythingElse || skinIsolation) changed |= HideEditingRenderers(fullIsolationRenderersToHide);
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
            return HideEverythingElse || skinIsolation ? fullIsolationRenderersToHide.Contains(renderer) :
                accessoryRenderersToHide.Contains(renderer) || garmentRenderersToHide.Contains(renderer);
        }

        private bool EditingCharacterOwnsRenderer(Renderer renderer)
        {
            return renderer && character && renderer.GetComponentInParent<ChaControl>() == character;
        }

        private void CollectFullIsolationRenderers()
        {
            fullIsolationRenderersToHide.Clear();
            if (!HideEverythingElse && !skinIsolation) return;

            if(!skinIsolation) ReadAccessoryVisibilityRoots();
            Transform characterRoot = character.transform;
            characterRoot.GetComponentsInChildren<Renderer>(false, fullIsolationRendererScratch);
            foreach (var renderer in fullIsolationRendererScratch)
            {
                if (!RendererVisibleWithoutEditingFocus(renderer) || IsProjectGuide(renderer, characterRoot) ||
                    !EditingCharacterOwnsRenderer(renderer)) continue;
                if(skinIsolation)
                {
                    if(!skinIsolationKept.Contains(renderer)) fullIsolationRenderersToHide.Add(renderer);
                    continue;
                }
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
