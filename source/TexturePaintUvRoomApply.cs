using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        // Keep only geometry and identities in the history callback. Project documents
        // keep their own pixel history and can be closed independently of this ledger.
        private sealed class RoomGeometryHistory
        {
            internal TextureProject Project;
            internal ChaControl Character;
            internal List<RoomMesh> Meshes = new List<RoomMesh>();
        }

        private void ApplyUvIslandRoom(UvRoomPlan plan)
        {
            if (plan == null || multiHistory.IsOpen || Busy || gesture || !UvTargetCurrent()) throw new InvalidOperationException("Finish the current edit first.");
            bool colors=uvColorsOpen, wasEnabled=enabled;
            var docs=new List<TexturePaintDocument>();
            var before=new List<object>();
            var after=new List<object>();
            var installs=new List<Action>();
            long reserved=0, pixelGrowth=0;
            RoomMesh island=plan.Meshes.Find(m=>m.Piece==plan.IslandOwner);
            var geometry=new RoomGeometryHistory { Character=character, Project=activeProject };
            var openBefore=new Dictionary<string,DocumentEntry>(documents);
            var namedBefore=new Dictionary<string,NamedTexture>(namedTextures);
            var aliasesBefore=new Dictionary<string,MultiPaintAlias>(multiAliases);
            var closedBefore=new HashSet<string>(closedProjectKeys);
            var skippedBefore=new HashSet<string>(skippedProjectKeys);
            bool committed=false;
            foreach(var mesh in plan.Meshes)
                if(!SameValues(mesh.Before,mesh.After)) geometry.Meshes.Add(new RoomMesh {
                    Piece=mesh.Piece, Original=mesh.Original, Before=mesh.Before, After=mesh.After });
            StashUvHistory();
            uvRoomRestoreOwner=plan.IslandOwner;
            uvRoomRestoreVertex=plan.Selected[0];
            uvRoomRestoreRedo=new List<object>(uvRedo);
            try
            {
                foreach(var image in plan.Images)
                {
                    if(!plan.Layout.Expands && image.SelectedFaces.Count==0)continue;
                    RoomMap map=image.First;
                    // Prefer an already open copy so a saved edit can never be shadowed
                    // by a fresh base on another slot with the same output.
                    foreach(var candidate in image.Owners) if(candidate.Known!=null){map=candidate;break;}
                    OpenRoomTexture(map.Owner.Piece,map.Owner.Slot,map.Mode);
                    if(HasPendingConfirmation) { ClearConfirmation(); throw new InvalidOperationException("Open and resolve the saved "+Modes[map.Mode]+" edit before making room."); }
                    if(document==null || target!=map.Owner.Piece || slot!=map.Owner.Slot || mode!=map.Mode || document.Property!=Properties[map.Mode] ||
                        (map.Known!=null && document!=map.Known) || document.Width!=map.Width || document.Height!=map.Height)
                        throw new InvalidOperationException("The "+Modes[map.Mode]+" texture changed. Open it and review the move again.");
                    var working=document;
                    if(docs.Contains(working))throw new InvalidOperationException("Two materials resolved to the same image unexpectedly. Open their textures and review again.");
                    RegisterRoomAliases(image,map,working);
                    var faces=image.SelectedFaces.ToArray();
                    var moved=new List<int>();
                    for(int f=0;f<faces.Length;f+=3)moved.Add(f);
                    long extra;
                    int plannedWidth=plan.Layout.WidthFor(map.Width);
                    var install=working.PrepareIslandAtlasSize(plannedWidth,map.Height,delegate(TexturePaintDocument input,int outputWidth,int outputHeight)
                    {
                        if(faces.Length==0)return null;
                        input.RecomposeDirty();
                        int written;
                        var copied=UvTextureCopy.BuildAtlas(input.Composite,input.Width,input.Height,outputWidth,outputHeight,Vector2.one,Vector2.zero,
                            map.Repeat,island.Before,island.After,faces,moved,
                            bytes=>AllowWorkspaceGrowth(reserved+bytes),out written);
                        if(written==0)throw new InvalidOperationException("The island did not cover any pixels on "+Modes[map.Mode]+".");
                        return copied;
                    },out extra,child=>map.Repeat,true);
                    reserved+=extra;
                    EnsureWorkspaceGrowth(reserved);
                    pixelGrowth+=(long)(plannedWidth-map.Width)*map.Height*8;
                    if(WorkspaceBytes(true)+pixelGrowth>WorkspacePixelBudget)throw new InvalidOperationException("The expanded canvases exceed the painting pixel budget.");
                    docs.Add(working);before.Add(working.UndoToken);installs.Add(install);
                }
                if(docs.Count==0 || !RoomGeometryReady(geometry,true))
                    throw new InvalidOperationException("The selected mesh or a shared UV layout changed before the move.");
                for(int i=0;i<docs.Count;i++)
                    if(docs[i].InStroke || docs[i].UndoToken!=before[i])throw new InvalidOperationException("A texture changed before the move.");
                // Restore focus before committing, so a failed target switch cannot leave
                // a successful move with no active document or Undo entry.
                RestoreRoomFocus(plan,wasEnabled);
                if(document!=plan.Viewed) throw new InvalidOperationException("The original painting target is no longer available.");
                CommitRoomGeometry(geometry,true);
                try
                {
                    for(int i=0;i<installs.Count;i++) { installs[i](); after.Add(docs[i].UndoToken); }
                    multiHistory.RecordFinishedGroup(docs,before,after,plan.Viewed,delegate(bool forward)
                    {
                        if(RoomGeometryReady(geometry,forward))return true;
                        Message("The outfit or its UV layout changed. Restore it before undoing or redoing this move.");
                        return false;
                    },forward=>CommitRoomGeometry(geometry,forward),RefreshRoomGeometry);
                    committed=true;
                }
                catch
                {
                    for(int i=docs.Count-1;i>=0;i--)if(docs[i].UndoToken!=before[i])docs[i].Undo();
                    CommitRoomGeometry(geometry,false); RefreshRoomGeometry();
                    throw;
                }
                uvRoomStepPending=new RoomStep{Token=plan.Viewed.UndoToken};
                uvRoomRestoreRedo=null;
                RefreshResizedPreviews();
                RefreshRoomGeometry();
                Message("Moved the island with its pixels. Save the project to keep editing later. To keep the result on the outfit, send UV changes to the character, send the affected textures to Material Editor, then save the card or coordinate.");
            }
            finally
            {
                uvCopyKeep=null;
                try { if(target!=plan.Focus || slot!=plan.Slot || mode!=plan.Mode || document!=plan.Viewed) RestoreRoomFocus(plan,wasEnabled); }
                finally
                {
                    if(!committed)
                    {
                        // Opening a material normally registers it for saving. Discard
                        // registrations made only to prepare a move that never happened.
                        documents.Clear();foreach(var entry in openBefore)documents.Add(entry.Key,entry.Value);
                        namedTextures.Clear();foreach(var entry in namedBefore)namedTextures.Add(entry.Key,entry.Value);
                        multiAliases.Clear();foreach(var entry in aliasesBefore)multiAliases.Add(entry.Key,entry.Value);
                        closedProjectKeys.Clear();closedProjectKeys.UnionWith(closedBefore);
                        skippedProjectKeys.Clear();skippedProjectKeys.UnionWith(skippedBefore);
                        InvalidateWorkGarments();
                    }
                    if(!uvEditActive){uvCopyReopen=true;uvCopyReopenColors=colors;}
                }
            }
        }

        private void RestoreRoomFocus(UvRoomPlan plan,bool resume)
        {
            OpenRoomTexture(plan.Focus,plan.Slot,plan.Mode);
            if(document!=null){SyncWorkBrowserTo2D(plan.Focus,plan.Slot);if(resume) ResumeSelectedMaterial();}
        }

        private void OpenRoomTexture(Renderer piece,int index,int paintMode)
        {
            // Switching maps for this UV0 operation should never create a
            // secondary-UV companion or add its link to an existing Undo stack.
            bool link=paintOvertex1;
            try { paintOvertex1=false; ChooseTarget(piece,index,paintMode,true); }
            finally { paintOvertex1=link; }
        }

        private void RegisterRoomAliases(RoomImage image,RoomMap primary,TexturePaintDocument working)
        {
            string property=Properties[primary.Mode];
            string key=primary.Mask==null?MultiDocumentKey(primary.Owner.Piece,primary.Owner.Slot,property):MaskDocumentKey(primary.Mask);
            var original=ExistingMultiEntry(key,primary.Source);
            if(original==null || original.Document!=working) throw new InvalidOperationException("The shared texture is no longer open.");
            foreach(var alias in image.Owners)
            {
                if(alias==primary)continue;
                string aliasKey=alias.Mask==null?MultiDocumentKey(alias.Owner.Piece,alias.Owner.Slot,property):MaskDocumentKey(alias.Mask);
                var existing=ExistingMultiEntry(aliasKey,alias.Source);
                if(existing!=null && existing.Document!=working)
                    throw new InvalidOperationException("A shared material has independent saved edits. Resolve those edits before making room.");
                if(alias.Mask!=null && aliasKey==key)
                {
                    RegisterProjectTexture(original,alias.Owner.Piece,alias.Owner.Slot,alias.Owner.Material,property);
                    continue;
                }
                if(existing==null)
                {
                    BindReturningProjectTarget(alias.Owner.Piece,alias.Owner.Slot,alias.Owner.Material,property,aliasKey,alias.Source);
                    existing=ExistingMultiEntry(aliasKey,alias.Source);
                    if(existing!=null && existing.Document!=working) throw new InvalidOperationException("A shared slot has its own saved texture edits.");
                }
                if(existing==null)AttachSharedMaterial(original,alias.Owner.Piece,alias.Owner.Slot,alias.Owner.Material,property,aliasKey);
            }
        }

        private bool RoomGeometryReady(RoomGeometryHistory history,bool forward)
        {
            if(history.Character!=character || history.Project!=activeProject || !character)return false;
            foreach(var mesh in history.Meshes)
            {
                if(!mesh.Piece || !mesh.Original || ClothingUvController.OriginalMeshFor(character,mesh.Piece)!=mesh.Original)return false;
                var current=ClothingUvController.MeshForRenderer(mesh.Piece);
                if(!current || !current.isReadable || !SameValues(current.uv,forward?mesh.Before:mesh.After))return false;
            }
            return true;
        }

        private void CommitRoomGeometry(RoomGeometryHistory history,bool forward)
        {
            if(!RoomGeometryReady(history,forward))throw new InvalidOperationException("The mesh layout changed. Restore its UVs before undoing or redoing this step.");
            int applied=0;
            try
            {
                foreach(var mesh in history.Meshes)
                {
                    ClothingUvController.Commit(character,mesh.Piece,0,forward?mesh.After:mesh.Before);
                    applied++;
                    NoteProjectUvEdit(mesh.Piece,0);
                }
            }
            catch
            {
                for(int i=applied-1;i>=0;i--)
                {
                    var mesh=history.Meshes[i];
                    ClothingUvController.Commit(character,mesh.Piece,0,forward?mesh.Before:mesh.After);
                    NoteProjectUvEdit(mesh.Piece,0);
                }
                throw;
            }
        }

        private void RefreshRoomGeometry()
        {
            RefreshPaintingDimensions();
            ClearInspectionUvCaches(); ClearTextureGeometryCaches(); InvalidateGpuSeams(); ReleaseGpuTargets();
            if(uvEditActive && uvPositions!=null)
            {
                var current=(Vector2[])uvPositions.Clone();
                foreach(var part in uvParts)
                {
                    part.Mesh=ClothingUvController.MeshForRenderer(part.Renderer);
                    Vector2[] coordinates=uvEditChannel==0?part.Mesh.uv:part.Mesh.uv2;
                    Array.Copy(coordinates,0,current,part.Offset,part.Count);
                }
                uvPositions=current; uvEditMesh=uvParts[0].Mesh; uvOverlayDirty=true; uvOverlaps.Clear(); uvStacked.Clear();
                activeStackedVertex=-1; uvCopyFrom=MainUvSlice(); uvCopyDone.Clear(); uvCopyCountedFor=null;
            }
            if(document!=null && target) CaptureSurface();
            if(MultiMeshPainting)RefreshMultiPose();
            nextUpload=0; RefreshModelPictureAfterUvChange();
        }

        private bool MoveRoomStep(RoomStep step,bool forward)
        {
            var doc=HistoryDocument;
            if(doc==null || (forward?doc.RedoToken:doc.UndoToken)!=step.Token ||
                !(forward?multiHistory.CanRedo(doc):multiHistory.CanUndo(doc)))
            {Message("The UV move and its textures must be undone or redone together. Check for later edits.");return false;}
            MoveTextureHistory(forward);
            return (forward?doc.UndoToken:doc.RedoToken)==step.Token;
        }
    }
}
