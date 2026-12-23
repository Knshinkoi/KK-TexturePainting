using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class MultiPaintTarget
        {
            internal Renderer Renderer;
            internal int Slot;
            internal Texture Source;
            internal ClothingColorMaskBinding Mask;
            internal string Property = "_MainTex"; // By Claude (0.43.5): the texture slot painted on this mesh
            internal Material Original, Preview;
            internal Texture BoundPreview;
            internal TexturePaintSurface Surface;
            internal TexturePaintDocument Document;
            internal uint[] SkinStrokePairs;
            internal long SkinStrokeFingerprint;
            internal int SkinStrokePadVersion;
            internal bool VisibleAtStrokeStart;
            internal bool Visible { get { return Renderer && Renderer.enabled && Renderer.gameObject.activeInHierarchy; } }
        }

        private sealed class MultiPaintAlias
        {
            internal Texture Source;
            internal DocumentEntry Entry;
        }

        private readonly List<MultiPaintTarget> multiTargets = new List<MultiPaintTarget>();
        private readonly Dictionary<string,MultiPaintAlias> multiAliases = new Dictionary<string,MultiPaintAlias>();
        private readonly MultiPaintHistory multiHistory = new MultiPaintHistory();
        private bool multiPaintEnabled;
        private bool MultiMeshPainting { get { return multiPaintEnabled; } }
        private bool PaintAcrossCheckedMeshes
        {
            get
            {
                // By Claude (0.50.119): two or more checked material slots paint together, also when they
                // are slots of one mesh (user request: a checked slot that only took paint while shown in
                // 2D looked broken). One checked slot keeps single-mesh painting. Each target is one
                // renderer + slot, so the count alone decides.
                return MultiMeshPainting && multiTargets.Count >= 2;
            }
        }

        private bool HasCheckedPaintFocus
        {
            get
            {
                if (emptyViewReason != null || !target || document == null) return false;
                var activeTarget = FindMultiTarget(target, slot);
                return activeTarget != null && (mode != multiMode || activeTarget.Document == document);
            }
        }
        private bool ChangingCheckedTargetsBlocked
        {
            get
            {
                return Busy || gesture || normalsStroke || normalsGizmoDrag || placement != null ||
                    multiHistory.IsOpen || (document != null && document.InStroke);
            }
        }
        // The checked slots follow the texture type displayed in 2D. Skin overlays own a separate canvas.
        private int multiMode;
        private string MultiProperty { get { return Properties[multiMode]; } }
        private static bool MultiModeSupported(int m)
        {
            return m >= 0 && m < Properties.Count && m != OverlayMode;
        }

        private static string CustomMultiSlotProblem(Material material, string property)
        {
            if (!material || !material.HasProperty(property)) return "This material has no " + property + " slot.";
            var image = AssignedPaintTexture(material, property);
            // By Claude (0.50.275): user request. An empty slot is fine: it opens on a white canvas,
            // like the empty built-in slots. Callers that must read an image check for one themselves.
            if (!image) return null;
            var rendered = image as RenderTexture;
            if (!(image is Texture2D) && (!rendered || rendered.dimension != UnityEngine.Rendering.TextureDimension.Tex2D))
                return property + " is not a 2D texture.";
            if (rendered && (!rendered.IsCreated() || rendered.format == RenderTextureFormat.Depth || rendered.format == RenderTextureFormat.Shadowmap))
                return property + " has no readable color image.";
            if (image.width < 1 || image.height < 1) return property + " has no image pixels.";
            return null;
        }
        private bool MultiPaintsMainColor { get { return multiMode == 0 && !mainTransparency; } }
        private TexturePaintDocument HistoryDocument { get { return MultiMeshPainting && Empty2DViewMessage!=null ? (multiTargets.Count>0?multiTargets[0].Document:null) : document; } }
        private bool CanMultiUndo { get { return !BakeDecisionPending && (linkedSettings != null || multiHistory.CanUndo(HistoryDocument)); } }
        private bool CanMultiRedo { get { return !BakeDecisionPending && linkedSettings == null && multiHistory.CanRedo(HistoryDocument); } }
        private void MultiUndo() { MoveTextureHistory(false); }
        private void MultiRedo() { MoveTextureHistory(true); }
        private void MoveTextureHistory(bool forward)
        {
            if (linkedSettings != null) CommitLayerSettings();
            int before=TexturePaintDocument.ResolutionRevision;
            var viewedBase = document == null ? null : document.Original;
            var linkedBase = document == null || document.Companion == null ? null : document.Companion.Original;
            FlushSelectionRecord(); // By Claude (0.43.34)
            var history = HistoryDocument;
            var selectionBefore = new Dictionary<TexturePaintDocument, int>();
            if (history != null) selectionBefore[history] = history.SelectionRevision;
            if (MultiMeshPainting)
                foreach (var item in multiTargets) selectionBefore[item.Document] = item.Document.SelectionRevision;
            if (forward) multiHistory.Redo(history); else multiHistory.Undo(history);
            foreach (var previous in selectionBefore)
                if (previous.Key.SelectionRevision != previous.Value)
                {
                    AfterSelectionHistory();
                    if (MultiMeshPainting) SyncMultiRestrictions();
                    break;
                }
            if (TexturePaintDocument.ResolutionRevision != before)
            {
                bool viewedChanged = document != null && (document.Original != viewedBase ||
                    (document.Companion == null ? null : document.Companion.Original) != linkedBase);
                RefreshResizedPreviews(viewedChanged);
            }
            nextUpload=0;
        }

        private MultiPaintTarget FindMultiTarget(Renderer piece, int index)
        {
            foreach (var item in multiTargets)
                if (item.Renderer == piece && item.Slot == index) return item;
            return null;
        }

        private bool MultiTargetSelected(Renderer piece, int index) { return FindMultiTarget(piece,index)!=null; }

        private bool IsPrimaryGroupPreview(MultiPaintTarget item)
        {
            return item != null && mode == multiMode && item.Renderer == target && item.Slot == slot && item.Document == document;
        }

        private bool UsesFocusedPreview(MultiPaintTarget item)
        {
            return PaintAcrossCheckedMeshes ? IsPrimaryGroupPreview(item) :
                item != null && item.Renderer == target && item.Slot == slot && document != null;
        }

        private Material MultiOriginalMaterial(Renderer piece, int index)
        {
            var item=FindMultiTarget(piece,index);
            Material material=LookupOriginalMaskMaterial(piece,index);
            return item!=null && item.Preview && material==item.Preview ? item.Original : material;
        }

        private string MultiTargetProblem(Renderer piece, int index)
        {
            if (!piece || !OwnsPaintTransform(piece.transform)) return "Choose a mesh on the active painting target.";
            if (!RendererVisibleWithoutEditingFocus(piece)) return "Show this mesh before adding it.";
            Material material=MultiOriginalMaterial(piece,index);
            if (material && !PaintSurfaceVisibility.DrawsPaintSurface(piece, material))
                return "This surface only casts shadows. Choose a visible material to paint.";
            string property=MultiProperty;
            if (multiMode >= FirstCustomTextureMode) return CustomMultiSlotProblem(material, property);
            if (multiMode == ClothingMaskMode)
                return MultiMaskProblem(MultiMaskBinding(piece, index, material));
            if (!material || !material.HasProperty(property)) return "This material has no "+Modes[multiMode]+" slot.";
            Texture tex=AssignedPaintTexture(material,property);
            if (multiMode==HairGlossMode) return HairGlossSourceProblem(tex);
            if (tex && !(tex is Texture2D || tex is RenderTexture)) return "This "+Modes[multiMode]+" image cannot be read for painting.";
            return null;
        }

        // The same source pixels may be assigned to independent garment materials.
        // Only a shared binding on the same equipped item owns common working layers.
        // Callers also require the same assigned image. Per-renderer instances of one
        // material count as shared when Material Editor would treat them as one slot.
        private bool SharePaintBinding(Renderer a, Material first, Renderer b, Material second)
        { return SameMaterialDestination(a,first,b,second); }

        private static string MultiDocumentKey(Renderer piece,int index,string property)
        { return piece.GetInstanceID()+":"+index+":"+property; }

        private DocumentEntry ExistingMultiEntry(string key, Texture tex)
        {
            DocumentEntry entry;
            if(documents.TryGetValue(key,out entry)) return entry;
            MultiPaintAlias alias;
            if(multiAliases.TryGetValue(key,out alias) && alias.Source==tex) return alias.Entry;
            return null;
        }

        private static bool PristineMultiDocument(TexturePaintDocument d)
        {
            if(d.LoadedFromFile || d.Modified || d.CanUndo || d.CanRedo || d.InStroke || d.HasPendingOpacity || d.ColorSelectionMask!=null ||
                d.Companion!=null || d.Layers.Count!=1)return false;
            var layer=d.Active;
            return string.IsNullOrEmpty(layer.LinkGroupId) && layer.Name=="Layer 1" && layer.Visible && !layer.Locked && layer.Opacity==1 && layer.Saturation==1 && layer.Hue==0 && !layer.LockTransparency && !layer.HasAdjustments && !layer.Imported && !layer.Baked && layer.SkinSource==SkinLayerSource.None && layer.Tiles.Count==0;
        }

        private void JoinPristineMultiEntry(string key,Texture tex,DocumentEntry empty,DocumentEntry shared)
        {
            var oldDocument = empty.Document;
            if(!PristineMultiDocument(oldDocument) || (multiMode==0 && empty.MainSource!=tex))
                throw new InvalidOperationException("These meshes have separate edits for the same image. Save and close one set before painting them together.");
            if(!documents.ContainsKey(key))
                throw new InvalidOperationException("This slot already belongs to a different shared working texture. Close that set of edits first.");
            documents.Remove(key);
            InvalidateWorkGarments();
            foreach(var record in namedTextures.Values)
                if(record.Edit.Document==oldDocument)record.Edit.Document=shared.Document;
            foreach(var alias in multiAliases.Values)if(alias.Entry==empty)alias.Entry=shared;
            oldDocument.MemoryAllowance=null;
        }

        private void SetMultiPaint(bool on)
        {
            if(on==MultiMeshPainting)return;
            if(ChangingCheckedTargetsBlocked)throw new InvalidOperationException("Finish the current edit before changing checklist mode.");
            if(!on)
            {
                bool wasEditing=enabled;
                bool wasEmpty=Empty2DViewMessage!=null;
                LeaveMultiPainting();
                ChangedChecklistMode(false);
                emptyViewReason=null;
                if(wasEmpty)ChooseTarget(null,0,0,true);
                RefreshEditingGarmentVisibility();
                if(wasEditing && CanEditTarget){enabled=true;nextUpload=0;if(previewEnabled)ApplyPreview();}
                return;
            }
            // By Claude (0.43.89): selected faces and selected areas both stay when painting across meshes.
            multiMode=MultiModeSupported(mode)?mode:0;
            bool seed=target && document!=null && MultiTargetProblem(target,slot)==null;
            bool resume=enabled;
            StopEditing(); ReleaseGpuTargets();
            multiPaintEnabled=true;
            linkMultiLayers=true; // By Claude (0.50.118): Link layer creation and deletion starts on (user request)
            emptyViewReason=target?null:"No mesh material selected.";
            try
            {
                if(seed)
                {
                    ApplyMultiTarget(target,slot,true);
                    RememberChecklistTarget(target,slot,true);
                    SyncWorkBrowserTo2D(target,slot);
                }
                ChangedChecklistMode(true);
                RefreshChecklistMembership(true);
                RefreshEditingGarmentVisibility();
                if(!seed && target && !WorkChecklistChecked(target,slot))
                    emptyViewReason="Check this material to view it in 2D.";
            }
            catch { LeaveMultiPainting();throw; }
            if(resume && !enabled && CanEditTarget)
            {
                enabled=true;nextUpload=0;
                if(previewEnabled)ApplyPreview();
            }
        }

        private void LeaveMultiPainting()
        {
            if (linkedSettings != null) CommitLayerSettings();
            if(!MultiMeshPainting)return;
            if(multiHistory.IsOpen)CancelJobs(false);
            StopEditing();
            ReleaseGpuTargets();
            multiGpuStatus="";
            InvalidateMultiOccluders(true);
            multiTargets.Clear();
            leftOutFaces.Clear(); // By Claude (0.50.297)
            multiMaskLookups.Clear();
            multiPaintEnabled=false;emptyViewReason=null;viewEditsRevision=-1;
        }

        private void SetMultiTarget(Renderer piece,int index,bool selected)
        {
            // By Claude (0.50.276): checking a material whose image is too large asks first.
            if(selected && !ChangingCheckedTargetsBlocked && AskToReduce(new List<Texture>{LargeTextureWaiting(piece,index,multiMode)},delegate{SetMultiTarget(piece,index,true);},null))return;
            SetTargetMembership(piece,index,selected);
            FollowChangedCheck(piece,index,selected);
        }

        private void SetTargetMembership(Renderer piece,int index,bool selected)
        {
            bool newlyChecked = selected && !WorkChecklistChecked(piece,index);
            ApplyMultiTarget(piece,index,selected,newlyChecked);
            RememberChecklistTarget(piece,index,selected);
            if(!selected)ApplyEditingGarmentVisibility();
        }

        private void ApplyMultiTarget(Renderer piece,int index,bool selected,bool revealAccessory=false)
        {
            if(!MultiMeshPainting || ChangingCheckedTargetsBlocked)
                throw new InvalidOperationException("Finish the current edit before changing checked meshes.");
            var previous=FindMultiTarget(piece,index);
            if(selected==(previous!=null))return;
            if(!selected)
            {
                if(multiTargets.Count==1)
                {
                    ClearMultiBindings();
                    return;
                }
                if(previewRenderer==piece && previewSlot==index)RestorePreview();
                ReleaseMultiPreviews();multiTargets.Remove(previous);
                RefreshMultiPose();return;
            }
            string issue=MultiTargetProblem(piece,index);
            if(issue!=null)throw new InvalidOperationException(issue);
            Material material=MultiOriginalMaterial(piece,index);
            string property=MultiProperty;
            var mask = multiMode == ClothingMaskMode ? MultiMaskBinding(piece, index, material) : null;
            Texture tex = mask != null ? mask.Mask : CustomAlphaMaskFromSiblings(piece,index,material,property,AssignedPaintTexture(material,property)); // By Claude (0.50.174)
            var geometry=new TexturePaintSurface();
            CaptureFocusedPaintSurface(geometry, piece, index, material, property);
            if(geometry.MissingHairGlossUvs)throw new InvalidOperationException(MissingHairGlossUvsMessage);
            SetMultiSurfaceMapping(geometry, material, property, tex, mask);
            DocumentEntry entry = mask != null ? BindMultiMask(piece, index, material, mask, revealAccessory) :
                BindMultiProperty(piece, index, material, property, tex, revealAccessory);
            if (entry == null) return;
            var member = new MultiPaintTarget { Renderer=piece, Slot=index, Document=entry.Document, Original=material, Source=tex, Property=property, Surface=geometry, Mask=mask };
            if (IsPrimaryGroupPreview(member) && surface != null) member.Surface = surface;
            BindPaintFaceSelection(entry.Document, piece, index, material, member.Surface);
            multiTargets.Add(member);
            if(revealAccessory)RevealNewlyCheckedAccessory(piece);
            ApplyEditingGarmentVisibility();
            if(multiTargets.Count==1 && (document==null || !target))
            {
                mainTransparency=false;
                try { SelectMultiPreview(0); if(target && emptyViewReason==null)SyncWorkBrowserTo2D(target,slot); }
                catch { ClearMultiBindings();throw; }
            }
            RefreshMultiPose();
        }

        private DocumentEntry BindMultiProperty(Renderer piece, int index, Material material, string property, Texture tex, bool revealAccessory)
        {
            string key=MultiDocumentKey(piece,index,property);
            BindReturningProjectTarget(piece,index,material,property,key,tex);
            DocumentEntry entry=ExistingMultiEntry(key,tex);
            if(multiMode==0)CheckMultiBase(entry,tex);
            foreach(var item in multiTargets)
            {
                if(item.Source!=tex || !SharePaintBinding(piece,material,item.Renderer,item.Original))continue;
                DocumentEntry shared=ExistingMultiEntry(MultiDocumentKey(item.Renderer,item.Slot,property),tex);
                if(shared==null)throw new InvalidOperationException("The shared texture edits were closed. Choose the painting targets again.");
                if(entry!=null && shared.Document!=entry.Document)JoinPristineMultiEntry(key,tex,entry,shared);
                entry=shared;break;
            }
            if(entry==null)
            {
                // An unchecked mesh of this item may already edit the same material image.
                var sibling=SharedMaterialEntry(piece,index,material,property,tex);
                if(sibling!=null && (multiMode!=0 || sibling.MainSource==tex))entry=sibling;
            }
            // By Claude (0.43.34): continue a texture already saved for this mesh instead of starting a second one.
            if(entry==null && ResolveProjectRival(piece,index,material,property,delegate{ApplyMultiTarget(piece,index,true,revealAccessory);}))return null;
            if(entry==null)entry=ExistingMultiEntry(key,tex);
            // By Claude (0.43.87): a texture with a selected area can be checked; painting stays inside it.
            if(entry==null)
            {
                int width=1024,height=1024;
                if(tex){CheckLargeTexture(tex);WorkingSize(tex,out width,out height);} // By Claude (0.50.276)
                else UnassignedStartSize(property,material,out width,out height); // By Claude (0.50.290)
                EnsureDocumentBudget(width,height);
                byte[] pixels=tex?ReadPaintPixels(tex,width,height):UnassignedStart(property,material,out width,out height);
                var working=new TexturePaintDocument(width,height,pixels,MaterialIdentity(piece,index,material),property,true);
                RegisterDocumentBudget(working);
                entry=new DocumentEntry{Document=working,Renderer=piece,Slot=index,MainSource=multiMode==0?tex:null};
                RegisterProjectTexture(entry,piece,index,material,property);
                documents.Add(key,entry);
            }
            else if(!documents.ContainsKey(key))
            {
                RegisterProjectTexture(entry,piece,index,material,property);
                multiAliases[key]=new MultiPaintAlias{Source=tex,Entry=entry};
            }
            return entry;
        }

        private void ClearMultiSelection()
        {
            ClearMultiBindings();
            UncheckEquippedChecklist();
            ApplyEditingGarmentVisibility();
            emptyViewReason="No mesh material selected.";
        }

        private void ClearMultiBindings(bool retainProjectReferences = false)
        {
            if(Busy || gesture)throw new InvalidOperationException("Finish the current stroke before clearing the targets.");
            StopEditingCore(retainProjectReferences);
            ReleaseGpuTargets();
            multiTargets.Clear();
            multiGpuStatus="";
            InvalidateMultiOccluders(true);
        }

        private static void CheckMultiBase(DocumentEntry entry, Texture tex)
        {
            if(entry!=null && entry.MainSource!=tex)
                throw new InvalidOperationException("The material now uses a different Main texture. Save and close its earlier edits before adding this mesh.");
        }

        private void RefreshMultiPose()
        {
            if(PaintAcrossCheckedMeshes)
            {
                if(previewMaterial && !IsPrimaryGroupPreview(FindMultiTarget(target,slot)))RestorePreview();
            }
            ReleaseGpuTargets();
            if(dynamics!=null){dynamics.Dispose();dynamics=null;}
            textureGeometryReady=false;nextCapture=0;hasHover=hasMirroredHover=false;
            InvalidateMultiOccluders();
            InvalidateSingleBlockers();
        }

        private void SelectMultiPreview(int index)
        {
            if(Busy || gesture || index<0 || index>=multiTargets.Count)return;
            var next=multiTargets[index];if(next.Renderer==target && next.Slot==slot && next.Document==document && mode==multiMode)return;
            bool resume=enabled;
            ChooseTarget(next.Renderer,next.Slot,multiMode,true);
            if(document!=next.Document)throw new InvalidOperationException("The selected material changed. Reopen its painting target.");
            next.Surface=surface;
            if(resume)ResumeSelectedMaterial();
        }

        private void BeginMultiStroke(string actionName = null)
        {
            groupedSmearDab = null;
            NotePaintForPathUndo(); // By Claude (0.43.65)
            ResetWrapStrokeMode();
            if(!PaintAcrossCheckedMeshes || !textureGeometryReady)throw new InvalidOperationException("Wait for the selected surfaces to be ready.");
            if(!MultiModeSupported(mode))
                throw new InvalidOperationException(Modes[mode]+" can't be painted across meshes. Paint it in the 2D view, or turn off Paint across multiple meshes.");
            if(mode==6 || mode==7)ConfigureNormalDocument(); // By Claude (0.50.13): relief settings on every checked normal map
            if(mode!=multiMode)throw new InvalidOperationException("The checked meshes are still being prepared for "+Modes[mode]+". Try again in a moment.");
            SyncMultiRestrictions();
            var touched=new HashSet<TexturePaintDocument>();
            AdoptCopiedMultiMaterials(); // By Claude (0.43.12)
            foreach(var item in multiTargets)
            {
                if(!item.Visible)continue;
                if(!MultiTargetCurrent(item))throw new InvalidOperationException("A selected material changed. Check the painting targets.");
                if(item.Document.Active.Locked || !item.Document.Active.Visible || item.Document.Layers[item.Document.OwnerIndex(item.Document.ActiveLayer)].Locked)
                    throw new InvalidOperationException("Choose an unlocked, visible layer on each checked texture.");
                // By Claude (0.50.109): one stroke paints either layers or masks, never a mix.
                if(item.Document.ActiveIsMask!=document.ActiveIsMask)
                    throw new InvalidOperationException(document.ActiveIsMask ? "Some checked textures are set to paint on their layer. Turn on Link layer creation, deletion and settings, or choose Paint on: Mask on each checked texture."
                        : "Some checked textures are set to paint on a mask. Choose Paint on: Layer on each of them first.");
                touched.Add(item.Document);
            }
            gpuStroke=false;gpuCommitting=false;gpuDecided=false;gpuSubmitted=false;
            multiGpuBook=null;multiGpuStrokeTargets.Clear();
            BeginCheckedPaintHistory(touched, actionName ?? BrushHistoryLabel, true);
        }

        private void BeginCheckedPaintHistory(IEnumerable<TexturePaintDocument> touched, string actionName, bool modelStroke = false)
        {
            // Validation runs on every tick of a queued stroke or fill. Include
            // checked slots with no selection, whose visibility is also checked.
            foreach (var item in multiTargets) item.VisibleAtStrokeStart = item.Visible;
            multiHistory.BeginNamedStroke(touched, HistoryDocument, actionName);
            if (modelStroke)
            {
                try
                {
                    foreach (var working in touched) working.SetSkinStrokeSeams(DirectSkinStrokeSeams(working));
                }
                catch { multiHistory.Cancel(); throw; }
            }
        }

        private bool MultiTargetCurrent(MultiPaintTarget item)
        {
            if(!item.Renderer || !item.Original || !OwnsPaintTransform(item.Renderer.transform))return false;
            if (MultiOriginalMaterial(item.Renderer,item.Slot) != item.Original) return false;
            if (item.Mask != null)
                return item.Mask.Current(character, item.Renderer, item.Slot, item.Original) && item.Mask.Mask == item.Source &&
                    CurrentCheckedMaskOwner(item);
            var shown = AssignedPaintTexture(item.Original,item.Property);
            return shown==item.Source || PlaceholderImage(shown,item.Property); // By Claude (0.50.174, 0.50.175): game undress masks and our own temporary images
        }

        private void CaptureMultiSurfaces()
        {
            try { CaptureCheckedPaintSurfaces(); }
            catch (TexturePaintSurface.MissingSecondaryUvsException)
            {
                // A group shares one UV choice. Rebuild the whole group so an
                // earlier mesh cannot keep the secondary mapping.
                FallBackToPrimaryPaintUvs();
                CaptureSurface();
                CaptureCheckedPaintSurfaces();
            }
        }

        private void CaptureCheckedPaintSurfaces()
        {
            foreach(var item in multiTargets)
            {
                if(!item.Visible)continue;
                if(!MultiTargetCurrent(item))throw new InvalidOperationException("A selected mesh or material changed. Remove it from the group or choose a new target.");
                if(IsPrimaryGroupPreview(item)){item.Surface=surface;continue;}
                if(item.Surface==surface)item.Surface=new TexturePaintSurface();
                CaptureMappedPaintSurface(item.Surface,item.Renderer,item.Slot,item.Original,item.Property,uvChannel);
                // As in single-mesh painting, Alpha mask and Main transparency strokes can reach surfaces they currently hide.
                item.Surface.Surface.Cutout=multiMode==1 || (multiMode==0 && mainTransparency) ? null :
                    ResolvePaintCutout(item.Renderer,item.Slot,ClothingUvController.MeshForRenderer(item.Renderer),item.Original,
                    item.Surface.UvChannel==0?item.Surface.UV:null);
                SetMultiSurfaceMapping(item.Surface, item.Original, item.Property, item.Source, item.Mask);
                BindPaintFaceSelection(item.Document, item.Renderer, item.Slot, item.Original, item.Surface);
            }
            SyncMultiRestrictions();
            try { ApplyCheckedAlphaCutouts(); }
            catch (Exception ex)
            {
                checkedAlphaPassThrough=false;checkedAlphaImages.Clear();checkedAlphaBindings.Clear();
                Message("Brush pass-through for checked meshes was turned off: "+ex.Message);
            }
            InvalidateMultiOccluders();
        }

        private static void SetMultiSurfaceMapping(TexturePaintSurface geometry, Material material, string property, Texture image,
            ClothingColorMaskBinding binding)
        {
            if (binding != null)
            {
                binding.MeshToMask(material, out geometry.Scale, out geometry.Offset, geometry.UV, geometry.Triangles);
                geometry.Repeat = binding.Repeat;
                return;
            }
            geometry.Scale = material.GetTextureScale(property);
            geometry.Offset = material.GetTextureOffset(property);
            geometry.Repeat = !image || image.wrapMode == TextureWrapMode.Repeat;
        }

        // By Claude (0.43.5): called before the 2D view changes texture type while
        // painting across meshes. The checked meshes are rebound to that type by
        // the checklist refresh; meshes without that slot are listed as unavailable.
        private void SwitchMultiMode(int next, bool retainProjectReferences)
        {
            if(!MultiMeshPainting || !MultiModeSupported(next) || next==multiMode)return;
            if(Busy || gesture)throw new InvalidOperationException("Finish your stroke first.");
            ClearMultiBindings(retainProjectReferences);
            multiMode=next;
        }

        private void FinishMultiModeSwitch()
        {
            if(!MultiMeshPainting)return;
            foreach(var row in checklist)row.BindFailure=null;
            // By Claude (0.50.127): a texture type switch does not change which meshes are worn, so the rows
            // keep the meshes they are linked to. Finding them again from their saved identity dropped a
            // checked body whose saved character no longer matched the loaded card (user report). The
            // character check still runs when a project opens or the outfit changes.
            nextChecklistCheck=0;
            RefreshChecklistMembership(true);
            int missing=0;
            foreach(var row in EquippedChecklistRows())if(row.Checked && row.Problem!=null)missing++;
            if(missing>0)Message(missing+(missing==1?" checked material is":" checked materials are")+" left out of "+Modes[multiMode]+" painting. The checklist shows why.");
        }

        private void ForgetMultiDocument(TexturePaintDocument closing)
        {
            if(multiTargets.Exists(item=>item.Document==closing))LeaveMultiPainting();
            multiHistory.Forget(closing);
            var keys=new List<string>();
            foreach(var alias in multiAliases)if(alias.Value.Entry.Document==closing)keys.Add(alias.Key);
            foreach(string key in keys)multiAliases.Remove(key);
        }
    }
}
