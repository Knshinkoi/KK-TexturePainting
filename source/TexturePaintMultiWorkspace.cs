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
            internal string Property = "_MainTex"; // By Claude (0.43.5): the texture slot painted on this mesh
            internal Material Original, Preview;
            internal Texture BoundPreview;
            internal TexturePaintSurface Surface;
            internal TexturePaintDocument Document;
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
                if (!MultiMeshPainting || multiTargets.Count < 2) return false;
                var first = multiTargets[0].Renderer;
                for (int i = 1; i < multiTargets.Count; i++)
                    if (multiTargets[i].Renderer != first) return true;
                return false;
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
        // By Claude (0.43.5): the brush on the model follows the texture type shown
        // in 2D view. Main texture (color or transparency), Alpha, Line and Detail
        // masks can be painted across meshes; other types stay 2D-only for now.
        // By Claude (0.50.13): Normal map (6) and Detail normal map (7) too. Color mask (4)
        // and Skin overlay (5) stay 2D-only. Hair gloss requires an assigned image.
        private int multiMode;
        private string MultiProperty { get { return Properties[multiMode]; } }
        private static bool MultiModeSupported(int m) { return (m >= 0 && m <= 3) || m == 6 || m == 7 || m == HairGlossMode; }
        private bool MultiPaintsMainColor { get { return multiMode == 0 && !mainTransparency; } }
        private TexturePaintDocument HistoryDocument { get { return MultiMeshPainting && Empty2DViewMessage!=null ? (multiTargets.Count>0?multiTargets[0].Document:null) : document; } }
        private bool CanMultiUndo { get { return multiHistory.CanUndo(HistoryDocument); } }
        private bool CanMultiRedo { get { return multiHistory.CanRedo(HistoryDocument); } }
        private void MultiUndo() { MoveTextureHistory(false); }
        private void MultiRedo() { MoveTextureHistory(true); }
        private void MoveTextureHistory(bool forward)
        {
            int before=TexturePaintDocument.ResolutionRevision;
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
            if(TexturePaintDocument.ResolutionRevision!=before)RefreshResizedPreviews();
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
            if (!character || !piece || !piece.transform.IsChildOf(character.transform)) return "Choose a mesh on the current character.";
            if (!RendererVisibleWithoutEditingFocus(piece)) return "Show this mesh before adding it.";
            Material material=MultiOriginalMaterial(piece,index);
            if (material && !PaintSurfaceVisibility.DrawsPaintSurface(piece, material))
                return "This surface only casts shadows. Choose a visible material to paint.";
            string property=MultiProperty;
            if (!material || !material.HasProperty(property)) return "This material has no "+Modes[multiMode]+" slot.";
            Texture tex=AssignedPaintTexture(material,property);
            if (multiMode==HairGlossMode) return HairGlossSourceProblem(tex);
            if (tex && !(tex is Texture2D || tex is RenderTexture)) return "This "+Modes[multiMode]+" image cannot be read for painting.";
            if (tex && (tex.width>4096 || tex.height>4096)) return "This image exceeds the 4096-pixel painting limit.";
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
            if(d.Modified || d.CanUndo || d.CanRedo || d.InStroke || d.HasPendingOpacity || d.ColorSelectionMask!=null ||
                d.Companion!=null || d.Layers.Count!=1)return false;
            var layer=d.Active;
            return layer.Name=="Layer 1" && layer.Visible && !layer.Locked && layer.Opacity==1 && layer.Saturation==1 && !layer.HasAdjustments && !layer.Imported && layer.Tiles.Count==0;
        }

        private void JoinPristineMultiEntry(string key,Texture tex,DocumentEntry empty,DocumentEntry shared)
        {
            if(!PristineMultiDocument(empty.Document) || (multiMode==0 && empty.MainSource!=tex))
                throw new InvalidOperationException("These meshes have separate edits for the same image. Save and close one set before painting them together.");
            if(!documents.ContainsKey(key))
                throw new InvalidOperationException("This slot already belongs to a different shared working texture. Close that set of edits first.");
            documents.Remove(key);
            InvalidateWorkGarments();
            foreach(var record in namedTextures.Values)
                if(record.Edit.Document==empty.Document)record.Edit.Document=shared.Document;
            foreach(var alias in multiAliases.Values)if(alias.Entry==empty)alias.Entry=shared;
            empty.Document.MemoryAllowance=null;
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
            if(!MultiMeshPainting)return;
            if(multiHistory.IsOpen)CancelJobs(false);
            StopEditing();
            ReleaseGpuTargets();
            multiGpuStatus="";
            InvalidateMultiOccluders(true);
            multiTargets.Clear();
            multiPaintEnabled=false;emptyViewReason=null;viewEditsRevision=-1;
        }

        private void SetMultiTarget(Renderer piece,int index,bool selected)
        {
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
            Texture tex=AssignedPaintTexture(material,property);
            var geometry=new TexturePaintSurface();
            CaptureFocusedPaintSurface(geometry, piece, index, material, property);
            if(geometry.MissingHairGlossUvs)throw new InvalidOperationException(MissingHairGlossUvsMessage);
            SetMultiSurfaceMapping(geometry, material, property, tex);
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
            if(entry==null && ResolveProjectRival(piece,index,material,property,delegate{ApplyMultiTarget(piece,index,true,revealAccessory);}))return;
            if(entry==null)entry=ExistingMultiEntry(key,tex);
            // By Claude (0.43.87): a texture with a selected area can be checked; painting stays inside it.
            if(entry==null)
            {
                int width=tex?tex.width:1024,height=tex?tex.height:1024;
                EnsureDocumentBudget(width,height);
                byte[] pixels;
                if(tex)pixels=ReadPaintPixels(tex);
                else
                {
                    // Same blank start as single-mesh painting: white Alpha mask, black Line/Detail mask.
                    pixels=new byte[width*height*4];
                    if(multiMode<2)for(int i=0;i<pixels.Length;i++)pixels[i]=255;
                    // By Claude (0.50.13): a missing normal map starts flat (no relief), as in single-mesh painting.
                    if(multiMode==6 || multiMode==7)NormalPaintMath.FillFlat(pixels,QualitySettings.activeColorSpace==ColorSpace.Linear);
                }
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
            var member = new MultiPaintTarget { Renderer=piece, Slot=index, Document=entry.Document, Original=material, Source=tex, Property=property, Surface=geometry };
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
                if(tool==4)tool=0; // Smear uses a single texture and stroke direction.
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
            NotePaintForPathUndo(); // By Claude (0.43.65)
            ResetWrapStrokeMode();
            if(!PaintAcrossCheckedMeshes || !textureGeometryReady)throw new InvalidOperationException("Wait for the selected surfaces to be ready.");
            if(!MultiModeSupported(mode))
                throw new InvalidOperationException(Modes[mode]+" can't be painted across meshes. Paint it in the 2D view, or turn off Paint across multiple meshes.");
            if(mode==6 || mode==7)ConfigureNormalDocument(); // By Claude (0.50.13): relief settings on every checked normal map
            if(mode!=multiMode)throw new InvalidOperationException("The checked meshes are still being prepared for "+Modes[mode]+". Try again in a moment.");
            var touched=new HashSet<TexturePaintDocument>();
            AdoptCopiedMultiMaterials(); // By Claude (0.43.12)
            foreach(var item in multiTargets)
            {
                item.VisibleAtStrokeStart=item.Visible;
                if(!item.Visible)continue;
                if(!MultiTargetCurrent(item))throw new InvalidOperationException("A selected material changed. Check the painting targets.");
                if(item.Document.Active.Locked || !item.Document.Active.Visible)
                    throw new InvalidOperationException("Choose an unlocked, visible layer on each checked texture.");
                touched.Add(item.Document);
            }
            gpuStroke=false;gpuCommitting=false;gpuDecided=false;gpuSubmitted=false;
            multiGpuBook=null;multiGpuStrokeTargets.Clear();
            multiHistory.BeginNamedStroke(touched, HistoryDocument, actionName ?? BrushHistoryLabel);
        }

        private bool MultiTargetCurrent(MultiPaintTarget item)
        {
            if(!item.Renderer || !item.Original || !item.Renderer.transform.IsChildOf(character.transform))return false;
            return MultiOriginalMaterial(item.Renderer,item.Slot)==item.Original && AssignedPaintTexture(item.Original,item.Property)==item.Source;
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
                SetMultiSurfaceMapping(item.Surface, item.Original, item.Property, item.Source);
                BindPaintFaceSelection(item.Document, item.Renderer, item.Slot, item.Original, item.Surface);
            }
            SyncMultiRestrictions(); // By Claude (0.43.89): each mesh limited to its own selected faces
            try { ApplyCheckedAlphaCutouts(); }
            catch (Exception ex)
            {
                checkedAlphaPassThrough=false;checkedAlphaImages.Clear();checkedAlphaBindings.Clear();
                Message("Brush pass-through for checked meshes was turned off: "+ex.Message);
            }
            InvalidateMultiOccluders();
        }

        private static void SetMultiSurfaceMapping(TexturePaintSurface geometry, Material material, string property, Texture image)
        {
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
            rebindChecklist=true;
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
