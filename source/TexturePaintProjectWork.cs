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
            internal string RuntimeKey;
            internal bool BaseChanged, CleanupHidden;
            internal long LastViewed;
            internal int ExpectedWidth, ExpectedHeight, ExpectedOverlayWidth, ExpectedOverlayHeight;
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
                if(removedWorkingItem || checklistDirty || removedEmptyKeys.Count>0 || projectUvDirty)return true;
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
            return doc.HasContentUndo || doc.Layers.Count!=1 || layer.Tiles.Count!=0 || layer.Name!="Layer 1" ||
                !layer.Visible || layer.Locked || layer.Opacity!=1;
        }
        private void CheckProjectIdle()
        {
            if(Busy || gesture || (document != null && document.InStroke))
                throw new InvalidOperationException("Finish the current stroke before changing projects.");
        }
        private void ForgetNamedProject()
        {
            ClearBakeWorkspace();
            RestoreEditingVisibility();
            lastProjectSaveTime = -1f;
            removedWorkingItem=false;
            ResetProjectChecklist();
            ResetWardrobeView();
            ReleaseWorkGarments();
            CloseExportChecklist();
            ForgetProjectUv();
            wholeProjectCleanup=cleanupScopeOpen=false;cleanupReviewNote=null;
            activeProject=null; namedTextures.Clear(); removedEmptyKeys.Clear(); replacedProjectKeys.Clear(); dormantCleanupCount=0;workViewSerial=0; skippedProjectKeys.Clear(); closedProjectKeys.Clear(); projectUniform=-1; nextWardrobeCheck=0;
        }
        private void ClearProjectWork()
        {
            EndUvEditing(); EndProjectUv();
            ClearConfirmation(); EndUvEditing(); DisposeEyedropper(); StopEditing(); CancelJobs(); RestorePreview(); DestroyTextures();
            LeaveMultiPainting(); multiHistory.Clear(); multiAliases.Clear();
            foreach(var edit in documents.Values) edit.Document.MemoryAllowance=null;
            documents.Clear(); target=null; surface=null; companionSurface=null; companionCache=null; document=null;
            activeMaskBinding=null; maskProbeRenderer=null; maskProbeUntil=0; ClearClothingMaskLookup();
            slot=mode=0; projectPath=lastExport=""; hasHover=hasMirroredHover=false;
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
            ClearProjectWork(); activeProject=created;
            projectUniform=character ? character.fileStatus.coordinateType : -1;
            BeginProjectUv(null);
            StartProjectPhysicsPause(); // By Claude (0.50.64)
            Message("Choose a mesh and texture to start painting. Save project before changing Uniform Type.");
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
            var added=new NamedTexture{Info=info,RuntimeKey=key,Edit=new DocumentEntry{Document=edit.Document,Renderer=piece,Slot=index,MainSource=edit.MainSource}};
            SetCleanupBaseSize(added,material,input);
            namedTextures.Add(info.Key,added);
            InvalidateWorkGarments();
        }
        private static string PropertyLabel(string property)
        {
            if(IsOverlayProperty(property))return OverlayLabel(OverlayTypeOf(property));
            int index=Array.IndexOf(Properties,property);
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
                    DocumentEntry bound;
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
            try { TextureProjectStore.SaveWithCleanupEvidence(activeProject,writes,knownPaint,SnapshotChecklist(),removals,witnessedUntouched); removedEmptyKeys.Clear();checklistDirty=false;removedWorkingItem=false;cleanupReviewNote=null;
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
            Message("Saved "+activeProject.Name+"."+(removals.Count==0?" Edits for unequipped garments were kept.":
                " Applied "+removals.Count+" staged texture "+(removals.Count==1?"removal.":"removals.")));
            SaveProjectUv();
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
            int key=unchecked((int)WardrobeRootHash(WardrobeRootHash(WorkAccessoryFingerprint(WardrobeRootHash(1,character.objClothes)),character.objParts),character.objHair));
            if(key==wardrobeFingerprint)return;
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
            if(!ProjectOpen || !character)return;
            ApplyReturningProjectUvs();
            foreach(var t in namedTextures.Values)
            {
                if(t.Edit.Renderer && t.Edit.Renderer.transform.IsChildOf(character.transform))continue;
                string state;var matches=FindProjectTargets(t.Info,out state);
                if(state!="Equipped" || matches.Count!=1)continue;
                var piece=matches[0]; var mat=MultiOriginalMaterial(piece,t.Info.Slot);
                ClothingColorMaskBinding mask;
                Texture input; string nextKey=ProjectTextureKey(t.Info,piece,mat,out mask,out input);
                EnsureDistinctProjectSlot(nextKey,t);
                RebaseProjectTexture(t.Edit.Document,input,t.Info.Property,TextureProjectStore.SentImage(activeProject,t.Info.Key));
                if(t.Edit.Document.Companion!=null)
                    RebaseProjectTexture(t.Edit.Document.Companion,AssignedPaintTexture(mat,"_overtex1"),"_overtex1",TextureProjectStore.SentImage(activeProject,t.Info.Key+"/overtex1"));
                string previous=null;
                foreach(var p in documents)if(p.Value.Document==t.Edit.Document && !p.Value.Renderer){previous=p.Key;break;}
                if(previous!=null)documents.Remove(previous);
                t.Edit.Renderer=piece;t.Edit.Slot=t.Info.Slot;t.Edit.MainSource=t.Info.Property=="_MainTex"?input:null;
                InvalidateWorkGarments();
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
                if(other!=arriving && other.Info.Key!=arriving.Info.Key && other.RuntimeKey==key && other.Edit.Renderer)
                    throw new IOException("Two project edits match this equipped slot. Choose which one to open in Projects.");
        }
        // By Claude (0.50.49, audit #7): leftOutItems = garments unticked in Projects (ProjectItemIdentity).
        internal void OpenNamedProject(TextureProject opening,Dictionary<string,Renderer> matches,ICollection<string> leftOutItems=null)
        {
            CheckProjectIdle();
            if(opening==null || matches==null || (opening.Checklist==null && opening.Entries.Count!=0 && matches.Count==0))
                throw new InvalidOperationException("None of the saved textures can be loaded here.");
            var layouts = ReadProjectUvLayouts(opening);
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
                var next=ReadProjectTexture(opening,info,piece,staged,true);
                staged.Add(next);changed|=next.BaseChanged;
            }
            if(opening.Checklist==null && opening.Entries.Count!=0 && staged.Count==0)throw new InvalidOperationException("No compatible texture is available.");
            ClearProjectWork();activeProject=opening;projectUniform=character?character.fileStatus.coordinateType:-1;
            foreach(var key in skip)skippedProjectKeys.Add(key);
            string uvNote=BeginProjectUv(layouts);
            foreach(var working in staged)AttachProjectTexture(working);
            LoadProjectChecklist(opening.Checklist,leftOutItems);
            StartProjectPhysicsPause(); // By Claude (0.50.64)
            Message("Opened "+opening.Name+" with "+staged.Count+" loaded texture edits."+(changed?" A base texture changed. Its saved layers now use the currently equipped texture.":"")+uvNote);
        }
        private void AttachProjectTexture(NamedTexture working)
        {
            namedTextures.Add(working.Info.Key,working);
            InvalidateWorkGarments();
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
        private NamedTexture ReadProjectTexture(TextureProject opening,TextureProjectEntry info,Renderer piece,List<NamedTexture> staged,bool switching)
        {
            Material mat=MultiOriginalMaterial(piece,info.Slot);Texture input;ClothingColorMaskBinding mask;
            string key=ProjectTextureKey(info,piece,mat,out mask,out input);
            var edit=new DocumentEntry{Renderer=piece,Slot=info.Slot,MainSource=info.Property=="_MainTex"?input:null};
            var result=new NamedTexture{Info=info.Copy(),Edit=edit,RuntimeKey=key};
            long stagedPixels=0,stagedBytes=0;var seen=new HashSet<TexturePaintDocument>();
            foreach(var other in staged)
            {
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
            result.BaseChanged=RebaseProjectTexture(doc,input,info.Property,TextureProjectStore.SentImage(opening,info.Key));
            doc.Identity=mask!=null?mask.EditIdentity:MaterialIdentity(piece,info.Slot,mat);
            if(doc.Companion!=null)
            {
                var overlay=AssignedPaintTexture(mat,"_overtex1");
                if(!overlay)throw new IOException("The linked overtex1 texture is unavailable on "+info.Garment+".");
                result.BaseChanged|=RebaseProjectTexture(doc.Companion,overlay,"_overtex1",TextureProjectStore.SentImage(opening,info.Key+"/overtex1"));doc.Companion.Identity=doc.Identity;
            }
            return result;
        }
        // A saved share needs the image that both meshes display now, not only the same file.
        private bool SameSavedSource(string property,Texture input,NamedTexture other)
        {
            if(property=="_MainTex")return input && input==other.Edit.MainSource;
            if(!other.Edit.Renderer)return false;
            return input==AssignedPaintTexture(MultiOriginalMaterial(other.Edit.Renderer,other.Info.Slot),property);
        }
        private static bool RebaseProjectTexture(TexturePaintDocument doc,Texture input,string property,string receipt=null)
        {
            if(property=="_overtex1" && !input)throw new IOException("The linked overtex1 texture is unavailable.");
            // Hair gloss starts from an assigned image. Preserve the saved base if
            // the shader still has the slot but its assignment was removed.
            if(property==HairGlossProperty && !input)return false;
            byte[] fresh;
            bool resized=input && (input.width!=doc.Width || input.height!=doc.Height);
            if(resized && MatchesSentImage(receipt,doc,input,null))return false;
            if(input)fresh=ReadPaintPixels(input,doc.Width,doc.Height);
            else
            {
                fresh=new byte[doc.Original.Length];
                if(property=="_MainTex"||string.Equals(property,"_AlphaMask",StringComparison.OrdinalIgnoreCase))
                    for(int i=0;i<fresh.Length;i++)fresh[i]=255;
                else if(property==ClothingMaskProperty)for(int i=3;i<fresh.Length;i+=4)fresh[i]=255;
            }
            if(!resized && MatchesSentImage(receipt,doc,input,fresh))return false;
            for(int i=0;i<fresh.Length;i++)if(fresh[i]!=doc.Original[i])
            {
                bool modified=doc.Modified;
                doc.RefreshBase(fresh); doc.Modified=modified; doc.RecomposeDirty();return true;
            }
            return false;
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
