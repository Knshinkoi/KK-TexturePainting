using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private void DrawViewNavigation(UiTheme theme)
        {
            RebuildViewEdits();

            int index = Empty2DViewMessage==null ? viewEdits.FindIndex(row => row.Document == document) : -1;
            bool previous = GUI.enabled;
            bool canStep = viewEdits.Count > 0 && (index < 0 || viewEdits.Count > 1);
            int direction = 0;
            GUILayout.BeginHorizontal();
            GUI.enabled = previous && canStep;
            if (GUILayout.Button(new GUIContent("◀", "Edit the previous texture. In multi-mesh mode the arrows visit checked materials only."), GUILayout.Width(44))) direction = -1;
            GUI.enabled = previous;
            GUILayout.Label(new GUIContent(index >= 0 ? "Edited texture  ·  " + (index+1) + " of " + viewEdits.Count : viewEdits.Count==0 ? "No edited textures" : "Edited textures  ·  " + viewEdits.Count + " available",
                "Browse open edits on equipped items. In multi-mesh mode, only edits on checked material slots are included."), theme.MeshDetail);
            GUILayout.FlexibleSpace();
            GUI.enabled = previous && canStep;
            if (GUILayout.Button(new GUIContent("▶", "Edit the next open texture. The brush and layers follow the new target. In project-wide preview, unchanged material previews can stay in place."), GUILayout.Width(44))) direction = 1;
            GUI.enabled = previous;
            GUILayout.EndHorizontal();
            if (direction == 0) return;
            int next = index < 0 ? (direction > 0 ? 0 : viewEdits.Count-1) : (index+direction+viewEdits.Count)%viewEdits.Count;
            Attempt(delegate { ViewWorkTexture(viewEdits[next], true); });
        }

        // By Claude (0.50.128): any texture of this material shown in 2D, not only the Main texture
        // (the Painting targets badge disappeared on Color mask, Alpha mask and the others).
        private bool IsViewedIn2D(Renderer renderer,int materialSlot)
        {
            return Empty2DViewMessage==null && document != null && renderer == target && materialSlot == slot;
        }

        private void ViewChecklistMain(Renderer renderer,int materialSlot)
        {
            if (!renderer || Busy || gesture || (MultiMeshPainting && !WorkChecklistChecked(renderer,materialSlot))) return;
            // By Claude (0.43.5): while painting across meshes, show the type the brush paints.
            int wanted=MultiMeshPainting?multiMode:0;
            if (!(Empty2DViewMessage==null && document!=null && mode==wanted && renderer==target && materialSlot==slot)) ChangeViewedTexture(renderer,materialSlot,wanted);
            else {SyncWorkBrowserTo2D(renderer,materialSlot);ResumeSelectedMaterial();}
        }

        private void ChangeViewedTexture(Renderer renderer,int materialSlot,int nextMode,bool carrySelection=true,
            TexturePaintDocument arrowDocument=null, bool fromTextureTab=false)
        {
            if (Busy || gesture) return;
            if(MultiMeshPainting && !WorkChecklistChecked(renderer,materialSlot))return;
            if (MultiMeshPainting && nextMode >= FirstCustomTextureMode)
            {
                string problem = CustomMultiSlotProblem(MultiOriginalMaterial(renderer,materialSlot),Properties[nextMode]);
                if (problem != null) { Message(problem); return; }
            }
            // By Claude (0.50.276): an image too large to paint asks before anything changes.
            if (AskToReduceView(renderer, materialSlot, nextMode, delegate { if (renderer) ChangeViewedTexture(renderer, materialSlot, nextMode, carrySelection, arrowDocument, fromTextureTab); })) return;
            emptyViewReason=null;
            if(renderer==target && materialSlot==slot && nextMode==mode && document!=null &&
                (nextMode!=OverlayMode || document.Property==OverlayProperty(overlayType)))
            { NoteWorkTextureViewed(renderer,materialSlot,document);SyncWorkBrowserTo2D(renderer,materialSlot);ResumeSelectedMaterial(); return; }
            // By Claude (0.43.5): the checked meshes follow the newly shown texture type.
            bool switching=MultiMeshPainting && MultiModeSupported(nextMode) && nextMode!=multiMode;
            string property = nextMode == OverlayMode ? OverlayProperty(overlayType) : Properties[nextMode];
            var selections = carrySelection ? CaptureTextureSwitchSelections(renderer, materialSlot, switching) : null;
            Action open = null;
            open = delegate
            {
                var incoming = arrowDocument;
                if (fromTextureTab && renderer && DirectNavigationTexture(property))
                {
                    DocumentEntry entry;
                    if (documents.TryGetValue(MultiDocumentKey(renderer, materialSlot, property), out entry))
                        incoming = entry.Document;
                }
                bool retain = CanRetainNavigationReferences(renderer, materialSlot, property, incoming, fromTextureTab);
                var project = activeProject;
                var owner = PaintRoot;
                bool completed = false;
                try
                {
                    if (switching) SwitchMultiMode(nextMode, retain);
                    if (nextMode == OverlayMode) overlayType = OverlayTypeOf(property);
                    ChooseTarget(renderer, materialSlot, nextMode, true, open, retain);
                    if (document == null && HasPendingConfirmation) return;
                    if (switching) { FinishMultiModeSwitch(); KeepLeftOutFaces(selections); } // By Claude (0.50.297): + faces of meshes without this slot
                    CarryTextureSwitchSelections(selections, renderer, materialSlot, property, switching);
                    if (document == null) return;
                    SyncWorkBrowserTo2D(renderer, materialSlot);
                    ResumeSelectedMaterial();
                    completed = !retain || ((incoming == null || document == incoming) && document.Property == property &&
                        target == renderer && slot == materialSlot && activeProject == project && PaintRoot == owner &&
                        !HasPendingConfirmation && ActiveArrowPreviewBound());
                }
                finally
                {
                    if (retain && !completed) ClearReferencePreviews();
                }
            };
            open();
        }

        private void ViewWorkTexture(WorkTexture row, bool fromPreviewArrow=false)
        {
            if (Busy || gesture) return;
            if(MultiMeshPainting && !WorkChecklistChecked(row.Renderer,row.Slot))return;
            NamedTexture record;
            if (!namedTextures.TryGetValue(row.Key,out record) || record.Edit.Document != row.Document ||
                !EquippedForProjectExport(record.Edit.Renderer,record.Edit.Slot,record.Info.ItemKey,record.Info.Material))
                throw new InvalidOperationException("Equip the original item to view this texture.");
            int next = string.Equals(row.Property,"_AlphaMask",StringComparison.OrdinalIgnoreCase) ? 1 : Properties.IndexOf(row.Property);
            if (IsOverlayProperty(row.Property)) { overlayType = OverlayTypeOf(row.Property); next = OverlayMode; }
            if (next < 0) throw new InvalidOperationException("This texture uses an unrecognized painting target.");
            if (next == ClothingMaskMode)
            {
                var binding = ClothingColorMaskBinding.Find(character,row.Renderer,row.Slot,LookupOriginalMaskMaterial(row.Renderer,row.Slot));
                if (binding == null || MaskDocumentKey(binding) != record.RuntimeKey || !RecordMatchesMask(record,binding))
                    throw new InvalidOperationException("The color mask changed. Choose the new target on this item.");
            }
            ChangeViewedTexture(row.Renderer,row.Slot,next,true,fromPreviewArrow ? row.Document : null);
        }

        private bool CanRetainNavigationReferences(Renderer renderer, int materialSlot, string property,
            TexturePaintDocument incoming, bool fromTextureTab)
        {
            if (document == null || Busy || gesture || document.InStroke ||
                (incoming == null ? !fromTextureTab : incoming.InStroke || incoming.Property != property) ||
                !InProjectWork || !CanEditTarget || !editingWanted || !previewEnabled || !RetainNavigationPreviewScope() ||
                HasEditingVisibilityOverrides || originalShown || UvEditing || placement != null ||
                bakePreview != null || bakeJob != null || HasPendingConfirmation ||
                brushSelecting || selectingColors || normalsStroke || normalsGizmoDrag ||
                !WorkMeshVisible(renderer) || !OwnsPaintTransform(renderer.transform) ||
                (character && character.fileStatus.coordinateType != projectUniform) || !ActiveArrowPreviewBound())
                return false;
            if (fromTextureTab)
            {
                // Tabs change the texture on the current material. Ordinary shader
                // properties have no Maker color-mask or skin-overlay handoff.
                if (renderer != target || materialSlot != slot ||
                    !DirectNavigationTexture(document.Property) || !DirectNavigationTexture(property)) return false;
            }
            else if (!OrdinaryArrowTexture(document.Property) || !OrdinaryArrowTexture(property)) return false;

            bool unrelated = false;
            foreach (var entry in referenceSlots.Values)
            {
                bool outgoing = entry.Renderer == target && entry.Index == slot;
                if (entry.Borrowed && !outgoing) return false;
                if (!outgoing && (entry.Renderer != renderer || entry.Index != materialSlot) &&
                    entry.Renderer && entry.Display && entry.Original) unrelated = true;
            }
            if (!unrelated || !ArrowSourceCurrent(target, slot, document)) return false;
            if (incoming != null) return ArrowSourceCurrent(renderer, materialSlot, incoming);
            // A tab may open a new texture. Reuse unrelated previews only for
            // a valid shader slot that does not need an existing alias rebound.
            var source = LookupOriginalMaskMaterial(renderer, materialSlot);
            return source && source.HasProperty(property) &&
                ExistingMultiEntry(MultiDocumentKey(renderer, materialSlot, property), AssignedPaintTexture(source, property)) == null;
        }

        private bool RetainNavigationPreviewScope()
        {
            if (!MultiMeshPainting) return singleReferences && referenceScope == 2 && multiTargets.Count == 0;
            if (!multiReferences || multiTargets.Count != 1) return false;
            var member = multiTargets[0];
            if (member.Renderer != target || member.Slot != slot || member.Preview) return false;
            // An unavailable checked slot might become paintable on the new
            // texture type. Only preserve references for an actual single check.
            foreach (var row in EquippedChecklistRows())
                if (row.Checked && row.Renderer && (row.Renderer != target || row.Info.Slot != slot)) return false;
            return true;
        }

        private static bool DirectNavigationTexture(string property)
        {
            return OrdinaryArrowTexture(property) || property == Properties[1] || property == Properties[6] ||
                property == Properties[7] || property == HairGlossProperty;
        }

        private static bool OrdinaryArrowTexture(string property)
        {
            return property == "_MainTex" || property == "_LineMask" || property == "_DetailMask";
        }

        private bool ActiveArrowPreviewBound()
        {
            if (!enabled || !target || target != previewRenderer || slot != previewSlot || !previewMaterial)
                return false;
            if (slot == 0) return target.sharedMaterial == previewMaterial;
            var materials = target.sharedMaterials;
            return slot >= 0 && slot < materials.Length && materials[slot] == previewMaterial;
        }

        private bool ArrowSourceCurrent(Renderer renderer, int materialSlot, TexturePaintDocument working)
        {
            // Require the exact loaded document this slot would reopen. Aliases
            // that still need rebinding take the normal target-change route.
            DocumentEntry entry;
            string key = renderer.GetInstanceID() + ":" + materialSlot + ":" + working.Property;
            if (!documents.TryGetValue(key, out entry) || entry.Document != working || entry.Renderer != renderer ||
                entry.Slot != materialSlot || !entry.SourceObserved || entry.SourceError != null) return false;
            try
            {
                var material = LookupOriginalMaskMaterial(renderer, materialSlot);
                if (!material || !material.HasProperty(working.Property) ||
                    CleanMultiMaterialName(material.name) != entry.ExpectedMaterialName) return false;
                var source = ReadPaintSource(material, working.Property, AssignedPaintTexture(material, working.Property), true);
                return entry.LastSource.SameSlot(source) && entry.LastSource.GeneratorState == source.GeneratorState;
            }
            catch (UnityException) { return false; }
        }
    }
}
