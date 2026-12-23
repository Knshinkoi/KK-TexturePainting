using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private readonly Dictionary<Material,PaintMaterialLease> previewSources=new Dictionary<Material,PaintMaterialLease>();
        private float nextSourceCheck;
        private string paintSourceNotice;
        private TexturePaintDocument blockedSource;
        private bool PaintSourceBlocked { get { return document!=null && document==blockedSource; } }

        private void BeginPreviewSource(Material real,Material display)
        { previewSources[display]=new PaintMaterialLease(real,display,Properties.GetRange(FirstCustomTextureMode,Properties.Count-FirstCustomTextureMode)); }

        private void EndPreviewSource(Material display)
        {
            PaintMaterialLease lease;
            if(!display || !previewSources.TryGetValue(display,out lease))return;
            lease.Synchronize();
            previewSources.Remove(display);
        }

        private void BindDisplayTexture(Material display,string property,Texture image)
        {
            if(!display || !display.HasProperty(property))return;
            PaintMaterialLease lease;
            if(previewSources.TryGetValue(display,out lease))lease.Bind(property,image);
            else if(display.GetTexture(property)!=image)display.SetTexture(property,image);
        }

        private void RepairReplacedMaterial(Renderer renderer,int index,Material display)
        {
            if(!renderer || !display || index<0)return;
            Material material;
            if(index==0) material=renderer.sharedMaterial;
            else {var slots=renderer.sharedMaterials;material=index<slots.Length?slots[index]:null;}
            PaintMaterialLease lease;
            if(material && material!=display && previewSources.TryGetValue(display,out lease))lease.RepairDetachedCopy(material);
        }

        private void SyncPreviewMaterialChanges()
        {
            AdoptCopiedSinglePreview(); // By Claude (0.50.178): the same for single-mesh painting
            AdoptCopiedMultiMaterials(); // By Claude (0.43.11): before a copy is renamed below
            foreach(var lease in previewSources.Values)lease.Synchronize();
            RepairReplacedMaterial(previewRenderer,previewSlot,previewMaterial);
            foreach(var t in multiTargets)RepairReplacedMaterial(t.Renderer,t.Slot,t.Preview);
            foreach(var pair in referenceSlots)
            {
                var slotPreview=pair.Value;
                if(!slotPreview.Borrowed)RepairReplacedMaterial(slotPreview.Renderer,slotPreview.Index,slotPreview.Display);
            }
            // By Claude (0.50.177): the 0.50.175 repair of stray preview copies wrote into materials the plugin
            // does not own at every check and kept the source watch rebuilding the texture (a blinking loop).
            // Those images are only treated as placeholders now; closing the edits still cleans such copies.
        }

        private struct PaintSourceState
        {
            internal Material Material;
            internal Shader Shader;
            internal Texture Main, Overlay;
            internal int MainId, OverlayId, Width, Height, OverlayWidth, OverlayHeight;
            internal string Name, MaskKey;
            internal bool HasSlot, MaskSplit;
            // Nonzero for a garment image that the game repaints in place.
            internal int GeneratorState;
            internal Vector2 Scale, Offset, OverlayScale, OverlayOffset;

            internal static PaintSourceState Read(Material material,string property,Texture input,bool hasSlot)
            {
                PaintSourceState state=new PaintSourceState();
                state.Material=material; state.HasSlot=hasSlot;
                if(!material)return state;
                state.Shader=material.shader;state.Name=material.name;
                if(material.HasProperty(property)){state.Scale=material.GetTextureScale(property);state.Offset=material.GetTextureOffset(property);}
                state.Main=input;
                if(input){state.MainId=input.GetInstanceID();state.Width=input.width;state.Height=input.height;}
                if(property=="_MainTex" && material.HasProperty("_overtex1"))
                {
                    state.Overlay=AssignedPaintTexture(material,"_overtex1");
                    state.OverlayScale=material.GetTextureScale("_overtex1");state.OverlayOffset=material.GetTextureOffset("_overtex1");
                }
                if(state.Overlay){state.OverlayId=state.Overlay.GetInstanceID();state.OverlayWidth=state.Overlay.width;state.OverlayHeight=state.Overlay.height;}
                return state;
            }
            internal bool SameImage(PaintSourceState other)
            { return MainId==other.MainId && Width==other.Width && Height==other.Height; }
            internal bool SameOverlay(PaintSourceState other)
            { return OverlayId==other.OverlayId && OverlayWidth==other.OverlayWidth && OverlayHeight==other.OverlayHeight; }
            internal bool SameSlot(PaintSourceState other)
            {
                return Material == other.Material && Shader == other.Shader && HasSlot == other.HasSlot && MaskKey == other.MaskKey && MaskSplit == other.MaskSplit &&
                    Scale == other.Scale && Offset == other.Offset && OverlayScale == other.OverlayScale && OverlayOffset == other.OverlayOffset &&
                    SameImage(other) && SameOverlay(other);
            }
        }

        private DocumentEntry WatchedEntry(Renderer piece,int index,TexturePaintDocument working)
        {
            foreach(var e in documents.Values)
                if(e.Document==working && e.Slot==index && e.Renderer==piece)return e;
            if(working!=null && working.Property==ClothingMaskProperty)
                foreach(var record in namedTextures.Values)
                {
                    DocumentEntry owner;
                    if(record.Edit.Document==working && record.Edit.Renderer==piece && record.Info.Slot==index &&
                        documents.TryGetValue(record.RuntimeKey,out owner) && owner.Document==working) return owner;
                }
            return null;
        }

        // By Claude (0.43.11): short notes in BepInEx's output log.
        private static readonly BepInEx.Logging.ManualLogSource MaterialLog=BepInEx.Logging.Logger.CreateLogSource("Clothing Fit material check");

        private void SeedPaintSource(Renderer piece,int index,TexturePaintDocument working,Material material,Texture input)
        {
            if(IsOverlayProperty(working.Property)){nextSourceCheck=0;return;} // skin overlays come from the Skin Overlay Mod, not the material
            var entry=WatchedEntry(piece,index,working);
            if(entry!=null && !entry.SourceObserved && entry.Renderer==piece && entry.Slot==index)
            {
                entry.SourceObserved=true;
                entry.LastSource=ReadPaintSource(material,working.Property,input,true);
                if(working.Property==ClothingMaskProperty)
                {
                    var sourceMask=piece==target && slot==index && activeMaskBinding!=null ? activeMaskBinding : MultiMaskBinding(piece,index,material);
                    if(sourceMask!=null){entry.ObservedMask=sourceMask;entry.LastSource.MaskKey=sourceMask.Key;}
                }
                entry.ExpectedMaterialName=material?CleanMultiMaterialName(material.name):null;
            }
            if(working==document)
            {
                blockedSource=entry!=null && entry.SourceError!=null?working:null;
                paintSourceNotice=entry==null?null:entry.SourceError;
            }
            nextSourceCheck=0;
        }

        private void ResetPaintSourceWatch()
        {
            foreach(var e in documents.Values)if(e.SourceError==null)e.SourceObserved=false;
            nextSourceCheck=0;blockedSource=null;paintSourceNotice=null;
        }

        private void SyncPreviewEditsBeforeHandoff()
        {
            if(Busy || gesture)throw new InvalidOperationException("Finish the current stroke before sending textures.");
            nextSourceCheck=0;TickPaintSources();
        }

        private void TickPaintSources()
        {
            if(Busy || gesture || Time.realtimeSinceStartup<nextSourceCheck)return;
            nextSourceCheck=Time.realtimeSinceStartup+.4f;
            SyncPreviewMaterialChanges();
            bool updateView=false, updateGroup=false;
            resizedNote=null;
            blockedSource=null;paintSourceNotice=null;
            var refreshedMasks=new HashSet<TexturePaintDocument>();
            foreach(var entry in documents.Values)
            {
                if(entry.Document==null || !entry.Renderer || !OwnsPaintTransform(entry.Renderer.transform))continue;
                if(IsOverlayProperty(entry.Document.Property))continue;
                bool viewed=entry.Document==document && entry.Renderer==target && entry.Slot==slot;
                var original=LookupOriginalMaskMaterial(entry.Renderer,entry.Slot);
                string property=entry.Document.Property;
                ClothingColorMaskBinding mask=null;
                bool hasSlot=original && original.HasProperty(property);
                Texture input=AssignedPaintTexture(original,property);
                // By Claude (0.50.174): the game's undress mask on this mesh is a state, not a new image.
                // Keep the image this edit already follows (it never becomes or replaces the base).
                if(entry.SourceObserved && property!=ClothingMaskProperty && PlaceholderImage(input,property)) // 0.50.175: our own temporary images too
                {
                    if(viewed && entry.SourceError!=null){blockedSource=document;paintSourceNotice=entry.SourceError;}
                    continue;
                }
                if(property==ClothingMaskProperty)
                {
                    if(viewed)mask=ResolveClothingMask();
                    else if(entry.ObservedMask!=null && !entry.ObservedMask.NeedsMakerCheck && entry.ObservedMask.Current(character,entry.Renderer,entry.Slot,original))
                        mask=entry.ObservedMask;
                    else mask=ClothingColorMaskBinding.Find(character,entry.Renderer,entry.Slot,original,entry.ObservedMask);
                    entry.ObservedMask=mask;hasSlot=mask!=null && mask.CanEdit;input=mask==null?null:mask.Mask;
                }
                var next=ReadPaintSource(original,property,input,hasSlot);
                if(mask!=null)
                {
                    next.MaskKey=mask.Key;
                    next.MaskSplit=MaskAliasesDiverged(entry.Document,entry.Renderer,entry.Slot,original,mask);
                }
                var old=entry.LastSource;
                bool first=!entry.SourceObserved;
                bool sameSlot=!first && old.SameSlot(next);
                bool repainted=sameSlot && old.GeneratorState!=next.GeneratorState && old.GeneratorState!=0 && next.GeneratorState!=0;
                if(sameSlot && !repainted)
                {
                    entry.LastSource.GeneratorState=next.GeneratorState;
                    if((viewed || (property==ClothingMaskProperty && document==entry.Document)) && entry.SourceError!=null){blockedSource=document;paintSourceNotice=entry.SourceError;}
                    continue;
                }
                // By Claude (0.36.0): the game repaints garment colors into the same image.
                // Read it once the Maker controls have stopped changing for one check.
                if(repainted && entry.PendingGeneratorState!=next.GeneratorState)
                { entry.PendingGeneratorState=next.GeneratorState; continue; }
                entry.SourceObserved=true;
                entry.LastSource=next;
                try
                {
                    if(!first && old.MainId!=0 && next.MainId==0)entry.MissingImageBlocked=true;
                    if(!hasSlot)throw new InvalidOperationException("The current shader has no "+property+" slot. Your layers were kept. Choose another target or restore the slot.");
                    string actualName=CleanMultiMaterialName(original.name);
                    if (entry.ExpectedMaterialName==null)entry.ExpectedMaterialName=actualName;
                    if(entry.ExpectedMaterialName!=actualName)
                        throw new InvalidOperationException("A different material now occupies this slot. Your layers were kept. Restore the original material or save and close these edits.");
                    if(mask!=null && !CurrentMaskForDocument(entry.Document,entry.Renderer,entry.Slot,mask))
                        throw new InvalidOperationException("The garment now uses a different Color mask source. Your layers were kept. Choose its current Color mask target.");
                    bool recovering=entry.SourceError!=null;
                    bool mainChanged=(!first && (!old.SameImage(next) || repainted)) || (recovering && (next.Main || entry.MissingImageBlocked));
                    bool overlayChanged=entry.Document.Companion!=null && ((!first && !old.SameOverlay(next)) || recovering);
                    if(!first && mask==null && multiTargets.Exists(delegate(MultiPaintTarget item){return item.Document==entry.Document && (item.Renderer!=entry.Renderer || item.Slot!=entry.Slot) &&
                        !SameSharedImage(AssignedPaintTexture(LookupOriginalMaskMaterial(item.Renderer,item.Slot),property),next.Main,property);})) // By Claude (0.43.6): compare the painted slot, not always Main; 0.50.174: game undress masks
                        throw new InvalidOperationException("These materials no longer share one image. Your layers were kept. Choose their painting targets separately.");
                    // By Claude (0.50.174): name each mesh and its image, so a real mismatch can be found.
                    string split=!first && mask==null ? SharedSourceDifference(entry,property,input) : null;
                    if(next.MaskSplit || split!=null)
                        throw new InvalidOperationException("Meshes that shared this material's image now show different images" + (split!=null ? " (" + split + ")" : "") +
                            ". Your layers were kept. Restore the material or save and close these edits.");
                    bool newSize=false,ignored,quiet=false; // By Claude (0.50.177): quiet = same pixels, nothing else changed
                    if(mask!=null && refreshedMasks.Contains(entry.Document)) mainChanged=false;
                    byte[] mainPixels=mainChanged?ReplacementBase(entry.Document,next.Main,true,out newSize):null;
                    byte[] overlayPixels=overlayChanged?ReplacementBase(entry.Document.Companion,next.Overlay,false,out ignored):null;
                    if(mainPixels!=null && newSize)
                    {
                        bool painted=entry.Document.HasLayerPaint;
                        AdoptReplacementSize(entry.Document,next.Main,mainPixels);
                        resizedNote=" The new "+PropertyLabel(property)+" is "+next.Main.width+" × "+next.Main.height+" pixels"+
                            (painted?"; your layers were scaled to fit. Undo restores the previous size.":".");
                    }
                    else if(mainPixels!=null && repainted)
                    {
                        // A Maker color change is not a layer edit: keep the unsaved state.
                        if(entry.Document.ReplacementBaseDiffers(mainPixels))
                        { bool modified=entry.Document.Modified; entry.Document.RefreshBase(mainPixels); entry.Document.Modified=modified; }
                    }
                    // By Claude (0.50.177): another image with the same pixels is not a change; rebuilding the
                    // texture for it made the model blink at every check.
                    else if(mainPixels!=null && !entry.Document.ReplacementBaseDiffers(mainPixels))
                    {
                        mainChanged=false;
                        quiet=!overlayChanged && !recovering && SameApartFromImage(old,next);
                        if(quiet)foreach(var it in multiTargets)
                            if(it.Document==entry.Document && it.Renderer==entry.Renderer && it.Slot==entry.Slot && it.Source==old.Main)it.Source=next.Main;
                    }
                    else if(mainPixels!=null)entry.Document.RefreshBase(mainPixels);
                    if(overlayPixels!=null)entry.Document.Companion.RefreshBase(overlayPixels);
                    if(mask!=null && mainChanged) refreshedMasks.Add(entry.Document);
                    if(property=="_MainTex")entry.MainSource=next.Main;
                    if(viewed && mask!=null && activeMaskBinding!=null && mask.Key==activeMaskBinding.Key)activeMaskBinding=mask;
                    entry.SourceError=null;entry.MissingImageBlocked=false;
                    if(!first && !quiet)
                    {
                        updateView|=viewed || (mask!=null && document==entry.Document);
                        if(MultiMeshPainting)foreach(var it in multiTargets)
                            if(it.Document==entry.Document)updateGroup=true;
                    }
                }
                catch(Exception ex)
                {
                    entry.SourceError=ex.Message;
                    if(viewed || (MultiMeshPainting && multiTargets.Exists(delegate(MultiPaintTarget i){return i.Document==entry.Document;})))
                    { StopEditing();Message("Painting paused. "+entry.SourceError); }
                }
                if((viewed || (property==ClothingMaskProperty && document==entry.Document)) && entry.SourceError!=null){blockedSource=document;paintSourceNotice=entry.SourceError;}
            }
            if(MultiMeshPainting)
                foreach(var item in multiTargets)
                {
                    var entry=WatchedEntry(item.Renderer,item.Slot,item.Document);
                    if(entry!=null && entry.SourceError!=null){blockedSource=document;paintSourceNotice=entry.SourceError;break;}
                }
            if(updateView || updateGroup)
            {
                // Release former slot previews before adopting their replacement materials.
                try
                {
                    if(updateGroup)
                    {
                        ReleaseMultiPreviews();
                        foreach(var it in multiTargets)
                        {
                            var current=LookupOriginalMaskMaterial(it.Renderer,it.Slot);
                            // By Claude (0.43.5): checked meshes may paint a mask instead of Main texture.
                            bool main=it.Property=="_MainTex";
                            var maskBinding=it.Property==ClothingMaskProperty ? MultiMaskBinding(it.Renderer,it.Slot,current) : null;
                            if(it.Property==ClothingMaskProperty && !CurrentMaskForDocument(it.Document,it.Renderer,it.Slot,maskBinding))continue;
                            var image=maskBinding==null ? AssignedPaintTexture(current,it.Property) : maskBinding.Mask;
                            var observed=WatchedEntry(it.Renderer,it.Slot,it.Document);
                            bool compatible=image ? image.width==it.Document.Width && image.height==it.Document.Height : !main;
                            bool accepted=observed!=null && observed.SourceError==null && (!main || observed.LastSource.Main==image);
                            if((image || !main) && current && (compatible || accepted))
                            { it.Original=current;it.Source=image;if(maskBinding!=null)it.Mask=maskBinding; }
                        }
                    }
                    if(resizedNote!=null)RefreshResizedPreviews();
                    ClearReferencePreviews();DestroyTextures();ClearPaintCutouts();ClearInspectionUvCaches();
                    maskProbeUntil=0;
                    if(document!=null && target && !PaintSourceBlocked)
                    {document.DirtyAll();CaptureSurface();Upload();if(enabled && previewEnabled && !originalShown)ApplyPreview();}
                    if(updateGroup)RefreshMultiPose();
                    Message("Updated the material from the game. Your painting layers were kept."+(resizedNote??""));
                }
                catch(Exception ex){StopEditing();Message("Material refresh paused. "+ex.Message);}
            }
        }

        // By Claude (0.50.177): the slot is unchanged except for which image object (of the same size) it holds.
        private static bool SameApartFromImage(PaintSourceState old,PaintSourceState next)
        { var probe=next; probe.MainId=old.MainId; probe.Main=old.Main; return old.SameSlot(probe); }

        private byte[] ReplacementBase(TexturePaintDocument doc,Texture texture)
        { bool unused; return ReplacementBase(doc,texture,false,out unused); }
        private byte[] ReplacementBase(TexturePaintDocument doc,Texture texture,bool followSize,out bool newSize)
        {
            newSize=false;
            if(!texture)
                throw new InvalidOperationException(doc.Property==HairGlossProperty
                    ? "The assigned Hair gloss image was removed. Your layers were kept. Restore the image to resume painting."
                    : "The assigned "+doc.Property+" image was removed. Your layers were kept. Restore the image or save and close these edits to start a blank texture.");
            // The assigned skin includes the card artwork. Manual Refresh can rebuild
            // a clean skin from the generator; a material rebind alone cannot.
            if (doc.HasSeparatedSkinBase) return null;
            int fitWidth,fitHeight;WorkingSize(texture,out fitWidth,out fitHeight);
            if(TooLarge(texture) && !doc.AtlasExpanded && fitWidth==doc.Width && fitHeight==doc.Height)
                return ReadPaintPixels(texture,fitWidth,fitHeight); // By Claude (0.50.276): this edit is the reduced copy
            if(texture.width!=doc.Width || texture.height!=doc.Height)
            {
                // Consult the receipt before reading a differently sized image.
                if(IsMaterialEditorHandoff(doc,texture,null))return null;
                if(doc.AtlasExpanded)return ReadWorkingBase(doc,texture);
                if(!followSize || texture.width>4096 || texture.height>4096)
                    throw new InvalidOperationException("The assigned "+doc.Property+" is "+texture.width+" × "+texture.height+" pixels. Your edits use "+doc.Width+" × "+doc.Height+". Save and close these edits to start at the new size.");
                newSize=true;
                return ReadPaintPixels(texture);
            }
            byte[] pixels=ReadPaintPixels(texture);
            return IsMaterialEditorHandoff(doc,texture,pixels)?null:pixels;
        }
    }
}
