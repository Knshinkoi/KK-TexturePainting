using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class NamedTexture
        {
            internal TextureProjectEntry Info;
            internal DocumentEntry Edit;
            internal string RuntimeKey, SelectionBindingKey, MaskEditIdentity;
            internal bool BaseChanged, CleanupHidden;
            internal long LastViewed;
            internal int ExpectedWidth, ExpectedHeight, ExpectedOverlayWidth, ExpectedOverlayHeight;
            internal StartingTemplate ExpectedStart; // By Claude (0.50.290): what this empty slot starts with by itself; null when it holds an image
        }
        private readonly Dictionary<string,NamedTexture> namedTextures = new Dictionary<string,NamedTexture>();
        private readonly HashSet<string> skippedProjectKeys = new HashSet<string>();
        private readonly HashSet<string> closedProjectKeys = new HashSet<string>();
        private TextureProject activeProject;
        private int projectUniform = -1, wardrobeFingerprint;
        private float nextWardrobeCheck;
        internal TextureProject ActiveProject { get { return activeProject; } }
        internal bool ProjectOpen { get { return activeProject != null; } }
        internal string ActiveProjectName { get { return ProjectOpen ? activeProject.Name : ""; } }
        internal bool ProjectDirty
        {
            get
            {
                if(selectionSlotsDirty || removedWorkingItem || checklistDirty || removedEmptyKeys.Count>0 || projectUvDirty || Paths.Dirty)return true;
                foreach (var t in namedTextures.Values)
                    if (NeedsNamedSave(t)) return true;
                return false;
            }
        }
        private static bool ChangedLayers(TexturePaintDocument doc)
        {
            return doc.Modified || (doc.Companion != null && doc.Companion.Modified);
        }
        private static bool NeedsNamedSave(NamedTexture t)
        {
            var doc=t.Edit.Document;
            if(ChangedLayers(doc))return true;
            if(t.Info.Payload!=Guid.Empty)return false;
            // Newly added aliases of already-saved artwork carry content even after a fresh load with no Undo history.
            var layer=doc.Active;
            return doc.HasContentUndo || doc.Layers.Count!=1 || layer.LinkGroupId!=null || layer.Tiles.Count!=0 || layer.Name!="Layer 1" ||
                !layer.Visible || layer.Locked || layer.Opacity!=1;
        }
        private void CheckProjectIdle()
        {
            if(Busy || gesture || (document != null && document.InStroke))
                throw new InvalidOperationException("Finish the current stroke before changing projects.");
        }
        private void ForgetNamedProject()
        {
            ResetCustomSlotMenu();
            ReleaseCustomSlotReferences(null);
            multiColorAll = true;
            ClearBakeWorkspace();
            RestoreEditingVisibility();
            lastProjectSaveTime = -1f;
            autosaveDue = -1f;
            autosaveIntervalMenu = null;
            ClearAutosaveStatus();
            removedWorkingItem=false;
            ResetProjectChecklist();
            ResetWardrobeView();
            ReleaseWorkGarments();
            CloseExportChecklist();
            EndProjectUv();
            ClearSelectionSlots();
            ClearPaths(); // By Claude (0.50.284)
            wholeProjectCleanup=cleanupScopeOpen=false;cleanupReviewNote=null;
            acceptedLargeTextures.Clear(); // By Claude (0.50.276)
            activeProject=null; namedTextures.Clear(); removedEmptyKeys.Clear(); replacedProjectKeys.Clear(); dormantCleanupCount=0;workViewSerial=0; skippedProjectKeys.Clear(); closedProjectKeys.Clear(); projectUniform=-1; nextWardrobeCheck=0;
        }
        private void ClearProjectWork()
        {
            EndUvEditing(); EndProjectUv();
            ResetMeshSendStatus(); // By Claude (0.50.141): SENT tags belong to one project session
            ClearConfirmation(); DisposeEyedropper(); StopEditing(); CancelJobs(); RestorePreview(); DestroyTextures();
            LeaveMultiPainting(); multiHistory.Clear(); multiAliases.Clear();
            foreach(var edit in documents.Values) edit.Document.MemoryAllowance=null;
            ClearSelectionMasters(); // By Claude (0.50.235)
            documents.Clear(); target=null; surface=null; companionSurface=null; companionCache=null; document=null;
            activeMaskBinding=null; maskProbeRenderer=null; maskProbeUntil=0; ClearClothingMaskLookup();
            slot=mode=0; projectPath=lastExport=""; hasHover=hasMirroredHover=false;
            selectionOutlineWidth = DefaultSelectionOutlineWidth;
            colorSelectionOpacity = DefaultSelectionFillOpacity;
            ForgetNamedProject();
        }
        internal void CloseNamedProject()
        {
            CheckProjectIdle(); ClearProjectWork(); Message("Painting project closed.");
        }
        internal void CreateNamedProject(string name)
        {
            CheckProjectIdle();
            var created=TextureProjectStore.New(OutputFolder,name);
            created.RequestedLibraryFolder=libraryFolder;
            created.CreatedForItem=studioItem!=null;
            created.CreatedFor=created.CreatedForItem ? "" : ProjectCharacterName();
            ClearProjectWork(); activeProject=created;
            ApplyNewProjectGuideDefaults(); // By Claude (0.50.130)
            colorPatternLayout = FabricUvPatternLayout;
            projectUniform=character ? character.fileStatus.coordinateType : -1;
            BeginProjectUv(null);
            StartProjectPhysicsPause(); // By Claude (0.50.64)
            Message("Choose a mesh and texture to start painting.");
        }
        private void RegisterProjectTexture(DocumentEntry edit,Renderer piece,int index,Material material,string property)
        {
            if(!ProjectOpen)throw new InvalidOperationException("Open or create a project before painting.");
            foreach(var record in namedTextures.Values)
                if(record.Edit.Renderer==piece && record.Edit.Slot==index && record.Info.Property==property && record.Edit.Document==edit.Document)return;
            var info=DescribeProjectTarget(piece,index,material,property,PropertyLabel(property));
            NamedTexture previous;
            if(namedTextures.TryGetValue(info.Key,out previous))
            {
                if(previous.Edit.Document!=edit.Document)
                    throw new InvalidOperationException("This project already contains another edit for that texture. Reopen it from the texture list.");
                return;
            }
            foreach(var existing in activeProject.Entries)
                if(existing.Key==info.Key)
                    if(!removedEmptyKeys.Contains(info.Key))throw new InvalidOperationException("This project already has saved edits for that texture. Open the project with that target included.");
            ClothingColorMaskBinding mask;
            Texture input;
            string key=ProjectTextureKey(info,piece,material,out mask,out input);
            var added=new NamedTexture{Info=info,RuntimeKey=key,MaskEditIdentity=mask==null?null:mask.EditIdentity,Edit=new DocumentEntry{Document=edit.Document,Renderer=piece,Slot=index,MainSource=edit.MainSource}};
            SetCleanupBaseSize(added,material,input);
            namedTextures.Add(info.Key,added);
            InvalidateWorkGarments();
        }
        private static string PropertyLabel(string property)
        {
            if(IsOverlayProperty(property))return OverlayLabel(OverlayTypeOf(property));
            int index=Properties.IndexOf(property);
            return index<0 ? property : Modes[index];
        }
        private void BindReturningProjectTarget(Renderer piece,int index,Material material,string property,string key,Texture input)
        {
            if(!ProjectOpen)return;
            foreach(var record in namedTextures.Values)
            {
                var edit=record.Edit;
                if(edit.Renderer==piece && edit.Slot==index && record.Info.Property==property)
                {
                    if(!material || CleanMultiMaterialName(material.name)!=record.Info.Material)
                        throw new InvalidOperationException("A different material now occupies this slot. Your layers were kept. Restore the original material or save and close these edits.");
                    DocumentEntry bound;
                    if(property==ClothingMaskProperty)
                    {
                        var mask=ClothingColorMaskBinding.Find(character,piece,index,material);
                        if(!RecordMatchesMask(record,mask) || MaskAliasesDiverged(edit.Document,piece,index,material,mask) ||
                            documents.TryGetValue(key,out bound) && bound.Document!=edit.Document)
                            throw new InvalidOperationException("This material no longer shares the saved Color mask. The existing layers were kept.");
                    }
                    if(documents.TryGetValue(key,out bound) && bound.Document==edit.Document)return;
                    multiAliases.Remove(key); documents[key]=edit; record.RuntimeKey=key; return;
                }
            }
            // Unity can reuse a destroyed object's instance ID. Never use such a slot to attach old layers.
            DocumentEntry stale;
            if(documents.TryGetValue(key,out stale) && !stale.Renderer)
            {
                documents.Remove(key); documents["detached:"+Guid.NewGuid().ToString("N")]=stale;
            }
            if(multiAliases.ContainsKey(key))multiAliases.Remove(key);
            foreach(var item in activeProject.Entries)
            {
                if(removedEmptyKeys.Contains(item.Key) || !closedProjectKeys.Contains(item.Key) || item.Slot!=index || item.Property!=property)continue;
                string state; var matches=FindProjectTargets(item,out state);
                if(state=="Equipped" && matches.Count==1 && matches[0]==piece){closedProjectKeys.Remove(item.Key);skippedProjectKeys.Remove(item.Key);}
            }
            SyncReturningProjectTargets();
        }
        private void ForgetProjectTexture(TexturePaintDocument doc)
        {
            ReleaseCustomSlotReferences(doc);
            var remove=new List<string>();
            foreach(var pair in namedTextures)if(pair.Value.Edit.Document==doc)
            {
                if(pair.Value.CleanupHidden)dormantCleanupCount--;
                remove.Add(pair.Key);
            }
            foreach(var key in remove){namedTextures.Remove(key);skippedProjectKeys.Add(key);closedProjectKeys.Add(key);}
            if(remove.Count>0)InvalidateWorkGarments();
        }
        internal void SaveNamedProject()
        {
            WriteNamedProject(true);
            ClearAutosaveStatus();
            ScheduleNextAutosave();
        }

        private void WriteNamedProject(bool announce)
        {
            if (BakeDecisionPending) throw new InvalidOperationException(FinishBakeFirst);
            CheckProjectIdle();
            if(!ProjectOpen)throw new InvalidOperationException("Choose a project first.");
            RestoreChangedCleanupEntries();
            var writes=new List<TextureProjectWrite>();
            var flags=new Dictionary<TexturePaintDocument,bool>();
            var groups=new Dictionary<TexturePaintDocument,string>();
            var knownPaint=new Dictionary<string,bool>(StringComparer.Ordinal);
            var witnessedUntouched=new Dictionary<string,Guid>(StringComparer.Ordinal);
            // Every mesh sharing a changed document is written together, so all of
            // them get one shared group and one layer file and reopen as one edit.
            var changedDocs=new HashSet<TexturePaintDocument>();
            foreach(var t in namedTextures.Values)
                if(!t.CleanupHidden && NeedsNamedSave(t))changedDocs.Add(t.Edit.Document);
            foreach(var t in namedTextures.Values)
            {
                var doc=t.Edit.Document;
                if(t.CleanupHidden)continue;
                if(!changedDocs.Contains(doc))
                {
                    if(t.Info.Payload!=Guid.Empty)
                    {
                        bool painted=t.Info.HasPaint ?? doc.HasLayerPaint;
                        if(!t.Info.HasPaint.HasValue)knownPaint[t.Info.Key]=painted;
                        if(!painted && HasUntouchedTextureState(t) && HasCleanupSource(t))witnessedUntouched[t.Info.Key]=t.Info.Payload;
                    }
                    continue;
                }
                var info=t.Info.Copy();
                info.HasPaint=doc.HasLayerPaint;
                info.LayerLinks=doc.ProjectLayerLinks();
                info.LayerCount=doc.Layers.Count; info.SavedIdentity=doc.Identity;
                // By Claude (0.43.34): who and when, shown in the Projects inspector.
                info.SavedAt=DateTime.Now.Ticks; info.CharacterName=ProjectCharacterName();
                if(info.IsCharacter)info.BodyName=ProjectBodyName();
                string group;
                if(!groups.TryGetValue(doc,out group))groups.Add(doc,group=Guid.NewGuid().ToString("N"));
                info.SharedGroup=group;
                flags[doc]=doc.Modified;
                if(doc.Companion!=null)flags[doc.Companion]=doc.Companion.Modified;
                var write=new TextureProjectWrite(info,delegate(Stream stream){doc.Save(stream);},doc);
                write.Preview=delegate{return ProjectTexturePreview(doc);}; // By Claude (0.50.45)
                writes.Add(write);
            }
            var removals=ProjectRemovals(writes); // By Claude (0.43.34): includes replaced saved textures
            try {
                if (selectionSlotsDirty)
                {
                    Action<Stream> write = selectionSlots.Count == 0 ? null : (Action<Stream>)WriteProjectSelections;
                    TextureProjectStore.SaveWithSelections(activeProject,writes,knownPaint,SnapshotChecklist(),removals,witnessedUntouched,write);
                    selectionSlotsDirty = false;
                }
                else TextureProjectStore.SaveWithCleanupEvidence(activeProject,writes,knownPaint,SnapshotChecklist(),removals,witnessedUntouched);
                removedEmptyKeys.Clear();checklistDirty=false;removedWorkingItem=false;cleanupReviewNote=null;
                foreach(string gone in removals){skippedProjectKeys.Remove(gone);closedProjectKeys.Remove(gone);}
                var settled=new List<string>();foreach(var pair in replacedProjectKeys)if(removals.Contains(pair.Value))settled.Add(pair.Key);
                foreach(string done in settled)replacedProjectKeys.Remove(done); }
            catch { foreach(var pair in flags)pair.Key.Modified=pair.Value; throw; }
            foreach(var saved in activeProject.Entries)
            {
                NamedTexture working;
                if(namedTextures.TryGetValue(saved.Key,out working))working.Info=saved.Copy();
            }
            foreach(var doc in flags.Keys)doc.Modified=false;
            TextureProjectStore.FlushSends(activeProject);
            try { SaveProjectUv(); } finally { SaveProjectPaths(); } // By Claude (0.50.284): paths too
            if (announce) Message("Saved "+activeProject.Name+"."+(removals.Count==0?" Edits for unequipped garments were kept.":
                " Applied "+removals.Count+" staged texture "+(removals.Count==1?"removal.":"removals.")));
        }
        private static long WardrobeRootHash(long hash,GameObject[] roots)
        {
            if(roots!=null)foreach(var root in roots)hash=unchecked(hash*31+(root ? root.GetInstanceID() : 0));
            return hash;
        }
        private void TickProjectWardrobe()
        {
            if(Time.realtimeSinceStartup<nextWardrobeCheck)return;
            nextWardrobeCheck=Time.realtimeSinceStartup+.5f;
            if(projectUniform<0)projectUniform=character.fileStatus.coordinateType;
            bool acquiredPreview=StartProjectPreview();
            int key=unchecked((int)WardrobeRootHash(WardrobeRootHash(WorkAccessoryFingerprint(WardrobeRootHash(1,character.objClothes)),character.objParts),character.objHair));
            if(key==wardrobeFingerprint && !acquiredPreview && !ProjectCoordinateChanged)return;
            wardrobeFingerprint=key;
            RefreshTargets();
            // A removed renderer may survive under the character for another
            // frame. Its old document remains saved, but may no longer be shown.
            if(target && document!=null)
                foreach(var record in namedTextures.Values)
                    if(record.Edit.Document==document && record.Edit.Renderer==target && record.Info.Slot==slot &&
                        !EquippedForProjectExport(target,slot,record.Info.ItemKey,record.Info.Material))
                    {
                        if(MultiMeshPainting)emptyViewReason="No mesh material selected.";
                        else ChooseTarget(null,0,0,true);
                        break;
                    }
            try { SyncReturningProjectTargets(); }
            catch(Exception ex) { Message("Some project edits could not be reopened. "+ex.Message); }
        }
        private void SyncReturningProjectTargets()
        {
            if(!ProjectOpen || !PaintRoot)return;
            ApplyReturningProjectUvs();
            foreach(var t in namedTextures.Values)
            {
                if(t.Edit.Renderer && OwnsPaintTransform(t.Edit.Renderer.transform))continue;
                string state;var matches=FindProjectTargets(t.Info,out state);
                if(state!="Equipped" || matches.Count!=1)continue;
                var piece=matches[0]; var mat=MultiOriginalMaterial(piece,t.Info.Slot);
                ClothingColorMaskBinding mask;
                Texture input; string nextKey=ProjectTextureKey(t.Info,piece,mat,out mask,out input);
                EnsureDistinctProjectSlot(nextKey,t);
                if(mask!=null && MaskAliasesDiverged(t.Edit.Document,piece,t.Info.Slot,mat,mask))
                    throw new IOException("The returning material no longer shares the other meshes' Color mask. Its layers were kept.");
                RebaseProjectTexture(t.Edit.Document,input,t.Info.Property,TextureProjectStore.SentImage(activeProject,t.Info.Key));
                if(t.Edit.Document.Companion!=null)
                    RebaseProjectTexture(t.Edit.Document.Companion,AssignedPaintTexture(mat,"_overtex1"),"_overtex1",TextureProjectStore.SentImage(activeProject,t.Info.Key+"/overtex1"));
                string previous=null;
                foreach(var p in documents)if(p.Value.Document==t.Edit.Document && !p.Value.Renderer){previous=p.Key;break;}
                if(previous!=null)documents.Remove(previous);
                t.Edit.Renderer=piece;t.Edit.Slot=t.Info.Slot;t.Edit.MainSource=t.Info.Property=="_MainTex"?input:null;
                InvalidateWorkGarments();
                if(mask!=null) t.MaskEditIdentity=mask.EditIdentity;
                // A shared direct mask can have one material identity per renderer. Keep the
                // shared document's stable identity and retain the slot-specific identity above.
                if(mask==null || !HasOtherLiveMaskSlot(t.Edit.Document,piece,t.Info.Slot))
                    t.Edit.Document.Identity=mask!=null?mask.EditIdentity:MaterialIdentity(piece,t.Info.Slot,mat);
                if(t.Edit.Document.Companion!=null)t.Edit.Document.Companion.Identity=t.Edit.Document.Identity;
                documents[nextKey]=t.Edit;t.RuntimeKey=nextKey;
            }
            foreach(var info in activeProject.Entries)
            {
                if(namedTextures.ContainsKey(info.Key) || skippedProjectKeys.Contains(info.Key) || removedEmptyKeys.Contains(info.Key))continue;
                string state;var matches=FindProjectTargets(info,out state);
                if(matches.Count!=1 || state!="Equipped")continue;
                var working=ReadProjectTexture(activeProject,info,matches[0],new List<NamedTexture>(namedTextures.Values),false);
                EnsureDistinctProjectSlot(working.RuntimeKey,working);
                AttachProjectTexture(working);
            }
        }
        private void EnsureDistinctProjectSlot(string key,NamedTexture arriving)
        {
            foreach(var other in namedTextures.Values)
                if(other!=arriving && other.Info.Key!=arriving.Info.Key && other.RuntimeKey==key && other.Edit.Renderer &&
                    !(other.Info.Property==ClothingMaskProperty && arriving.Info.Property==ClothingMaskProperty &&
                    other.Edit.Document==arriving.Edit.Document && (other.Edit.Renderer!=arriving.Edit.Renderer || other.Info.Slot!=arriving.Info.Slot)))
                    throw new IOException("Two project edits match this equipped slot. Choose which one to open in Projects.");
        }
        // By Claude (0.50.49, audit #7): leftOutItems = garments unticked in Projects (ProjectItemIdentity).
        internal void OpenNamedProject(TextureProject opening,Dictionary<string,Renderer> matches,ICollection<string> leftOutItems=null)
        {
            OpenProjectFromDisk(opening,matches,leftOutItems,ReadProjectUvLayouts(opening));
        }

        private void OpenProjectFromDisk(TextureProject opening,Dictionary<string,Renderer> matches,ICollection<string> leftOutItems,ProjectUvLayouts layouts)
        {
            CheckProjectIdle();
            if(opening==null || matches==null || (opening.Checklist==null && opening.Entries.Count!=0 && matches.Count==0))
                throw new InvalidOperationException("None of the saved textures can be loaded here.");
            var staged=new List<NamedTexture>();var skip=new List<string>();bool changed=false;
            foreach(var info in opening.Entries)
            {
                Renderer piece;
                if(!matches.TryGetValue(info.Key,out piece) || !piece)
                {
                    string state; FindProjectTargetsOnLayout(info, out state, layouts);
                    if(state=="Choose accessory" || state=="Confirm character" || state=="Equipped")skip.Add(info.Key);
                    continue;
                }
                string verified; var available=FindProjectTargetsOnLayout(info, out verified, layouts);
                if(!available.Contains(piece))throw new InvalidOperationException("Equipped clothing changed. Inspect the project and open it again.");
                var next=ReadProjectTexture(opening,info,piece,staged,true,layouts.Reloading);
                staged.Add(next);changed|=next.BaseChanged;
            }
            if(opening.Checklist==null && opening.Entries.Count!=0 && staged.Count==0)throw new InvalidOperationException("No compatible texture is available.");
            var savedSlots = ReadProjectSelections(opening);
            int chosenPath; string pathError; var savedPaths = ReadProjectPaths(opening, out chosenPath, out pathError); // By Claude (0.50.284)
            ClearProjectWork();
            selectionSlots.AddRange(savedSlots);
            selectionSlotCount = savedSlots.Count;
            activeProject=opening;projectUniform=character?character.fileStatus.coordinateType:-1;
            foreach(var key in skip)skippedProjectKeys.Add(key);
            string uvNote=BeginProjectUv(layouts);
            Paths.Load(savedPaths, chosenPath); // By Claude (0.50.284)
            pathsUnreadable = pathError != null;
            if (pathError != null) uvNote += " Its saved paths could not be read (" + pathError + "). That file is kept.";
            foreach(var working in staged)AttachProjectTexture(working);
            LoadProjectChecklist(opening.Checklist,leftOutItems);
            StartProjectPhysicsPause(); // By Claude (0.50.64)
            Message((layouts.Reloading?"Reloaded ":"Opened ")+opening.Name+" with "+staged.Count+" loaded texture edits."+(changed?" A base texture changed. Its saved layers now use the currently equipped texture.":"")+uvNote);
        }
        private void AttachProjectTexture(NamedTexture working)
        {
            namedTextures.Add(working.Info.Key,working);
            InvalidateWorkGarments();
            DocumentEntry registered;
            if(working.Info.Property!=ClothingMaskProperty || !documents.TryGetValue(working.RuntimeKey,out registered) ||
                !registered.Renderer || registered.Document!=working.Edit.Document)
                documents[working.RuntimeKey]=working.Edit;
            var edit=working.Edit;
            var material=MultiOriginalMaterial(edit.Renderer,edit.Slot);
            Texture source=AssignedPaintTexture(material,working.Info.Property);
            if(working.Info.Property==ClothingMaskProperty)
            {
                var mask=ClothingColorMaskBinding.Find(character,edit.Renderer,edit.Slot,material);
                if(mask!=null)source=mask.Mask;
            }
            SetCleanupBaseSize(working,material,source);
            SeedPaintSource(edit.Renderer,edit.Slot,edit.Document,material,source);
            RegisterDocumentBudget(working.Edit.Document);
        }
        private string ProjectTextureKey(TextureProjectEntry info,Renderer piece,Material mat,out ClothingColorMaskBinding mask,out Texture input)
        {
            mask=null;
            if(info.Property==ClothingMaskProperty)
            {
                mask=ClothingColorMaskBinding.Find(character,piece,info.Slot,mat);
                if(mask==null||!mask.CanEdit)throw new IOException("The equipped garment has no matching color mask.");
                input=mask.Mask; return MaskDocumentKey(mask);
            }
            if(IsOverlayProperty(info.Property))
            {
                // Skin overlays have a transparent base and no material slot.
                SkinOverlayBridge.Initialize();
                if(!SkinOverlayBridge.Available||!SkinOverlayBridge.Ready(character))throw new IOException(SkinOverlayBridge.Problem??"The Skin Overlay Mod is not ready on this character.");
                if(SkinPart(piece,info.Slot)==0)throw new IOException("The body or face skin material for "+OverlayLabel(OverlayTypeOf(info.Property))+" was not found.");
                input=null;return piece.GetInstanceID()+":"+info.Slot+":"+info.Property;
            }
            if(!mat||!mat.HasProperty(info.Property))throw new IOException("The equipped material no longer supports "+info.TextureLabel+".");
            input=AssignedPaintTexture(mat,info.Property);
            if(info.Property==HairGlossProperty && input)
            {
                string problem=HairGlossSourceProblem(input);
                if(problem!=null)throw new IOException(problem);
            }
            return piece.GetInstanceID()+":"+info.Slot+":"+info.Property;
        }
        private NamedTexture ReadProjectTexture(TextureProject opening,TextureProjectEntry info,Renderer piece,List<NamedTexture> staged,bool switching,bool useSavedBase=false)
        {
            Material mat=MultiOriginalMaterial(piece,info.Slot);Texture input;ClothingColorMaskBinding mask;
            string key=ProjectTextureKey(info,piece,mat,out mask,out input);
            if(IsCustomTextureProperty(info.Property))RegisterCustomTextureMode(info.Property);
            var edit=new DocumentEntry{Renderer=piece,Slot=info.Slot,MainSource=info.Property=="_MainTex"?input:null};
            var result=new NamedTexture{Info=info.Copy(),Edit=edit,RuntimeKey=key,MaskEditIdentity=mask==null?null:mask.EditIdentity};
            long stagedPixels=0,stagedBytes=0;var seen=new HashSet<TexturePaintDocument>();
            foreach(var other in staged)
            {
                if(mask!=null && SavedMaskAlias(info,piece,mat,mask,other))
                { edit.Document=other.Edit.Document; return result; }
                if(other.RuntimeKey==key && other.Info.Key!=info.Key)
                    throw new IOException("Two saved entries would use the same equipped slot. Choose separate targets.");
                if(info.Property!=ClothingMaskProperty && other.Info.Property==info.Property &&
                    info.SharedGroup==other.Info.SharedGroup && !string.IsNullOrEmpty(info.SharedGroup) &&
                    other.Info.Payload==info.Payload && SameSavedSource(info.Property,input,other) &&
                    SharePaintBinding(piece,mat,other.Edit.Renderer,MultiOriginalMaterial(other.Edit.Renderer,other.Info.Slot)))
                { edit.Document=other.Edit.Document;return result; }
                if(switching && seen.Add(other.Edit.Document)){stagedPixels+=other.Edit.Document.PixelBytes;stagedBytes+=other.Edit.Document.EstimatedBytes;}
            }
            if((switching?seen.Count:DistinctDocumentCount())>=MaximumWorkingProjects)throw new IOException("Too many loaded textures for the painting memory budget.");
            long incomingPixels=0;
            using(var stream=TextureProjectStore.OpenTexture(opening,info))
            {
                edit.Document=TexturePaintDocument.Load(stream,info.SavedIdentity,info.Property,delegate(int width,int height){
                    incomingPixels+=(long)width*height*8;
                    if(WorkspaceBytes(true)+stagedPixels+incomingPixels>WorkspacePixelBudget)
                        throw new IOException("There is not enough painting memory to open these textures. Close other texture edits first.");
                    EnsureWorkspaceGrowth(stagedBytes+incomingPixels*2);
                },delegate(long bytes){EnsureWorkspaceGrowth(stagedBytes+incomingPixels*2+bytes);});
            }
            var doc=edit.Document;
            doc.RestoreProjectLayerLinks(info);
            if(!useSavedBase) result.BaseChanged=RebaseProjectTexture(doc,input,info.Property,TextureProjectStore.SentImage(opening,info.Key));
            doc.Identity=mask!=null?mask.EditIdentity:MaterialIdentity(piece,info.Slot,mat);
            if(doc.Companion!=null)
            {
                var overlay=AssignedPaintTexture(mat,"_overtex1");
                if(!overlay)throw new IOException("The linked overtex1 texture is unavailable on "+info.Garment+".");
                if(!useSavedBase) result.BaseChanged|=RebaseProjectTexture(doc.Companion,overlay,"_overtex1",TextureProjectStore.SentImage(opening,info.Key+"/overtex1"));
                doc.Companion.Identity=doc.Identity;
            }
            return result;
        }
        // A saved share needs the image that both meshes display now, not only the same file.
        private bool SameSavedSource(string property,Texture input,NamedTexture other)
        {
            if(property=="_MainTex")return input && input==other.Edit.MainSource;
            if(!other.Edit.Renderer)return false;
            return SameSharedImage(input,AssignedPaintTexture(MultiOriginalMaterial(other.Edit.Renderer,other.Info.Slot),property),property); // By Claude (0.50.174)
        }
        private static bool RebaseProjectTexture(TexturePaintDocument doc,Texture input,string property,string receipt=null)
        {
            if (doc.HasSeparatedSkinBase) return false;
            if(property=="_overtex1" && !input)throw new IOException("The linked overtex1 texture is unavailable.");
            // Hair gloss starts from an assigned image. Preserve the saved base if
            // the shader still has the slot but its assignment was removed.
            if(!input && (property==HairGlossProperty || IsCustomTextureProperty(property)))return false;
            byte[] fresh;
            bool resized=input && (input.width!=doc.Width || input.height!=doc.Height);
            if(resized && MatchesSentImage(receipt,doc,input,null))return false;
            if(input)fresh=ReadWorkingBase(doc,input);
            else if(doc.AtlasExpanded)return false; // The project contains the base for an unassigned map.
            else if(KeepsSavedStart(doc,property))return false; // By Claude (0.50.290)
            else fresh=CreateUnassignedTextureBase(property,doc.Width,doc.Height);
            if(!resized && MatchesSentImage(receipt,doc,input,fresh))return false;
            if(doc.ReplacementBaseDiffers(fresh))
            {
                bool modified=doc.Modified;
                doc.RefreshBase(fresh); doc.Modified=modified; doc.RecomposeDirty();return true;
            }
            return false;
        }
        // By Claude (0.50.290): the slot is still empty and the saved image under the layers is one plain color: that is
        // the start the user painted on, whatever an empty slot starts with now.
        private static bool KeepsSavedStart(TexturePaintDocument doc,string property)
        { Color32 color; return StartingTemplate.Eligible(property) && doc.StartColor(out color); }
        private static byte[] ReadWorkingBase(TexturePaintDocument doc, Texture input)
        {
            if (doc.AtlasExpanded && (input.width != doc.Width || input.height != doc.Height))
            {
                // The garment may still supply the original image. It occupies just the
                // original panel of the wider/taller canvas, including after a project reload.
                return doc.AtlasReplacementBase(ReadPaintPixels(input, doc.AtlasBaseWidth, doc.AtlasBaseHeight));
            }
            return ReadPaintPixels(input, doc.Width, doc.Height);
        }
        private static string SentFingerprint(int width,int height,byte[] pixels)
        {
            using(var hash=System.Security.Cryptography.SHA256.Create())
                return width+"x"+height+":"+Convert.ToBase64String(hash.ComputeHash(pixels));
        }
        private static bool MatchesSentImage(string receipt,TexturePaintDocument doc,Texture input,byte[] pixels)
        {
            if(string.IsNullOrEmpty(receipt)||!input)return false;
            string versions=";"+receipt+";";
            if(versions.IndexOf(";"+input.width+"x"+input.height+":",StringComparison.Ordinal)<0)return false;
            // A previous project save can have different canvas dimensions from the sent image.
            if(pixels==null)pixels=ReadPaintPixels(input);
            return MatchesSentPixels(receipt,input.width,input.height,pixels);
        }
        private static bool MatchesSentPixels(string receipt,int width,int height,byte[] pixels)
        { return (";"+receipt+";").IndexOf(";"+SentFingerprint(width,height,pixels)+";",StringComparison.Ordinal)>=0; }
    }
}
