using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        // Saved entries are removed only by the normal atomic Save project operation.
        private readonly HashSet<string> removedEmptyKeys=new HashSet<string>(StringComparer.Ordinal);
        private long workViewSerial;
        private int dormantCleanupCount;
        private float nextCleanupReclaim;
        private bool cleanupBrowserSlotVisible, wholeProjectCleanup, cleanupScopeOpen;
        private string cleanupReviewNote;
        private static readonly GUIContent[] CleanupScopes =
        {
            new GUIContent("This material","Both cleanup buttons use the selected mesh and material slot."),
            new GUIContent("Whole project","Both cleanup buttons use every item in this project, including unequipped items.")
        };

        private sealed class WholeProjectCleanupPlan
        {
            internal readonly List<NamedTexture> Loaded = new List<NamedTexture>();
            internal readonly List<string> Unloaded = new List<string>();
            internal readonly HashSet<string> Keys = new HashSet<string>(StringComparer.Ordinal);
            internal readonly HashSet<string> Items = new HashSet<string>(StringComparer.Ordinal);
            internal int Skipped;
        }

        private enum CleanupStatus { Edited, Untouched, Unverified }

        private static void SetCleanupBaseSize(NamedTexture record,Material material,Texture input)
        {
            record.ExpectedWidth=record.ExpectedHeight=record.ExpectedOverlayWidth=record.ExpectedOverlayHeight=0;
            record.ExpectedStart=null;
            // An unassigned HairGloss slot can still be displaying a saved base.
            if(record.Info.Property==HairGlossProperty && !input)return;
            Texture source=input;
            if(!source && record.Info.Property==ClothingMaskProperty)source=AssignedPaintTexture(material,"_MainTex");
            int w=source?source.width:1024,h=source?source.height:1024;
            if(!input && record.Info.Property==ClothingMaskProperty)
            {
                if(source==Texture2D.whiteTexture || source==Texture2D.blackTexture)w=h=1024;
                int longest=Math.Max(w,h);
                if(longest>4096){w=Math.Max(1,(int)Math.Round(w*4096.0/longest));h=Math.Max(1,(int)Math.Round(h*4096.0/longest));}
            }
            if(!input && StartingTemplate.Eligible(record.Info.Property)) // By Claude (0.50.290)
            { record.ExpectedStart=StartingTemplates.Start(ShaderName(material),record.Info.Property);w=record.ExpectedStart.Width;h=record.ExpectedStart.Height; }
            LargeTexture.Fit(w,h,out w,out h); // By Claude (0.50.276): a reduced copy is not an edit
            record.ExpectedWidth=w;record.ExpectedHeight=h;
            var linked=AssignedPaintTexture(material,"_overtex1");
            if(linked){record.ExpectedOverlayWidth=linked.width;record.ExpectedOverlayHeight=linked.height;}
        }

        private static bool IsUntouchedLayerStack(TexturePaintDocument doc,int width,int height)
        {
            if(doc.Width!=width || doc.Height!=height || doc.Modified || doc.CanRedo || doc.CanUndo ||
                doc.InStroke || doc.HasPendingOpacity || doc.ColorSelectionMask!=null || doc.Layers.Count!=1)return false;
            var layer=doc.Active;
            return string.IsNullOrEmpty(layer.LinkGroupId) && layer.Name=="Layer 1" && layer.Visible && !layer.Locked && layer.Opacity==1 && layer.Saturation==1 && layer.Hue==0 && !layer.LockTransparency &&
                !layer.HasAdjustments && !layer.IsOriginal && layer.Blend==0 && layer.Tiles.Count==0;
        }

        private static bool HasUntouchedTextureState(NamedTexture record)
        {
            var doc=record.Edit.Document;
            // By Claude (0.50.290): a start the user chose is an edit, even with nothing painted on it.
            if(record.ExpectedStart!=null && !doc.StartsAs(record.ExpectedStart))return false;
            return !record.BaseChanged && IsUntouchedLayerStack(doc,record.ExpectedWidth,record.ExpectedHeight) &&
                (doc.Companion==null || IsUntouchedLayerStack(doc.Companion,record.ExpectedOverlayWidth,record.ExpectedOverlayHeight));
        }

        private static bool HasMeaningfulTextureEdit(NamedTexture record)
        {
            return (record.Info.Payload!=Guid.Empty && record.Info.HasPaint!=false) || !HasUntouchedTextureState(record);
        }

        private bool HasCleanupSource(NamedTexture record)
        {
            return record.Info.Property!=HairGlossProperty || !record.Edit.Renderer ||
                AssignedPaintTexture(MultiOriginalMaterial(record.Edit.Renderer,record.Edit.Slot),HairGlossProperty);
        }

        private bool HasUnloadedCleanupSource(TextureProjectEntry entry)
        {
            if(entry.Property!=HairGlossProperty || !character)return true;
            // A still-equipped slot without an assigned gloss texture can
            // rely on the saved image for its only editable copy.
            string state;
            foreach(var renderer in FindProjectTargets(entry,out state))
                if(!AssignedPaintTexture(MultiOriginalMaterial(renderer,entry.Slot),HairGlossProperty))return false;
            return true;
        }

        private void NoteWorkTextureViewed(Renderer piece,int materialSlot,TexturePaintDocument doc)
        {
            foreach(var record in namedTextures.Values)
                if(record.Edit.Renderer==piece && record.Edit.Slot==materialSlot && record.Edit.Document==doc)
                {
                    record.LastViewed=++workViewSerial;
                    if(record.CleanupHidden)RestoreCleanupEntry(record);
                    return;
                }
        }

        private void RestoreCleanupEntry(NamedTexture record)
        {
            record.CleanupHidden=false;dormantCleanupCount--;
            // Reusing an empty buffer does not undo a pending cleanup on disk.
            // Save writes a new entry if a stroke or another real edit has been made.
            InvalidateWorkGarments();
            nextExportCount=0;
        }

        private void RestoreChangedCleanupEntries()
        {
            if(dormantCleanupCount==0)return;
            foreach(var record in namedTextures.Values)
                if(record.CleanupHidden && HasMeaningfulTextureEdit(record))RestoreCleanupEntry(record);
        }

        private void ReclaimUnusedCleanupBuffers()
        {
            if(dormantCleanupCount==0 || Time.realtimeSinceStartup<nextCleanupReclaim)return;
            nextCleanupReclaim=Time.realtimeSinceStartup+1;
            List<NamedTexture> unused=null;
            foreach(var record in namedTextures.Values)
            {
                if(!record.CleanupHidden || record.Edit.Document==document)continue;
                var doc=record.Edit.Document;
                if(multiTargets.Exists(t=>t.Document==doc))continue;
                bool inUse=false;
                foreach(var peer in namedTextures.Values)
                    if(!peer.CleanupHidden && peer.Edit.Document==doc){inUse=true;break;}
                if(inUse)continue;
                if(unused==null)unused=new List<NamedTexture>();
                unused.Add(record);
            }
            if(unused==null)return;
            foreach(var record in unused)
            {
                dormantCleanupCount--;
                namedTextures.Remove(record.Info.Key);
                ReleaseCleanedDocument(record.Edit.Document);
            }
        }

        private bool HasCleanupMaterial { get { return cleanupBrowserSlotVisible && chooserGarment!=null && browsedWorkMesh && browsedWorkSlot>=0; } }

        private bool WorkCleanupInScope(NamedTexture record)
        {
            return !record.CleanupHidden && HasCleanupMaterial &&
                record.Edit.Renderer==browsedWorkMesh && record.Edit.Slot==browsedWorkSlot &&
                EquippedForProjectExport(record.Edit.Renderer,record.Edit.Slot,record.Info.ItemKey,record.Info.Material);
        }

        private void DrawEmptyTextureCleanup(UiTheme theme)
        {
            bool ready=wholeProjectCleanup;
            // Use the open slot's existing rows. Project-wide checks run only on click.
            if(!wholeProjectCleanup && HasCleanupMaterial)
                foreach(var row in chooserGarment.Textures)
                {
                    NamedTexture rec;
                    if(WorkRowInChosenMaterial(row) && namedTextures.TryGetValue(row.Key,out rec) &&
                        !HasMeaningfulTextureEdit(rec) && HasCleanupSource(rec)){ready=true;break;}
                }
            string help=wholeProjectCleanup ?
                "Review the number of untouched entries across this project, including unequipped items. Confirm the cleanup, then Save project to keep it." :
                ready ? "Close untouched textures listed for this mesh and material slot. Paint, resized textures and adjusted layers are kept. Save project to keep the cleaned list." :
                "Choose a material with untouched texture entries. A new empty first layer counts as untouched.";
            bool before=GUI.enabled;
            GUILayout.BeginHorizontal();
            if(GUILayout.Button(new GUIContent(CleanupScopes[wholeProjectCleanup?1:0].text+(cleanupScopeOpen?"  ▲":"  ▼"),
                "Set the scope for both texture cleanup buttons."),theme.SubTabSelected,GUILayout.Width(140)))
                cleanupScopeOpen=!cleanupScopeOpen;
            GUI.enabled=before && ready;
            bool remove=GUILayout.Button(new GUIContent("Remove textures with no edits",help),theme.WrappedButton);
            GUI.enabled=before && ProjectOpen && (wholeProjectCleanup || HasCleanupMaterial) && !Busy && !gesture && !finishStroke && bakePreview==null && bakeJob==null && !Placing;
            bool removePaint=GUILayout.Button(new GUIContent("Remove painted textures…",
                wholeProjectCleanup ? "Review textures with painted layers throughout the project, including unequipped items." :
                "Review painted textures for this mesh and material slot. The confirmation identifies other slots sharing those edits."),theme.DangerWrappedButton);
            GUI.enabled=before;
            GUILayout.EndHorizontal();
            if(cleanupScopeOpen)
            {
                GUILayout.BeginHorizontal();
                for(int i=0;i<CleanupScopes.Length;i++)
                {
                    bool whole=i==1;
                    if(GUILayout.Button(CleanupScopes[i],wholeProjectCleanup==whole?theme.SubTabSelected:theme.SubTab))
                    {wholeProjectCleanup=whole;cleanupScopeOpen=false;cleanupReviewNote=null;}
                }
                GUILayout.EndHorizontal();
            }
            if(!String.IsNullOrEmpty(cleanupReviewNote))
                GUILayout.Label(cleanupReviewNote,theme.MeshDetail);
            if(removePaint){cleanupScopeOpen=false;Attempt(ReviewPaintedRemoval);return;}
            if(!remove)return;
            cleanupScopeOpen=false;
            if(wholeProjectCleanup)Attempt(ReviewWholeProjectCleanup);
            else Attempt(RemoveUntouchedWorkTextures);
        }

        private void RemoveUntouchedWorkTextures()
        {
            CheckProjectIdle();
            var remove=new List<NamedTexture>();
            NamedTexture fallback=null;
            bool removesView=false;
            foreach(var record in namedTextures.Values)
            {
                if(!WorkCleanupInScope(record))continue;
                if(HasMeaningfulTextureEdit(record) || !HasCleanupSource(record))
                {
                    if(fallback==null || record.LastViewed>fallback.LastViewed)fallback=record;
                    continue;
                }
                remove.Add(record);
                removesView|=record.Edit.Document==document && record.Edit.Renderer==target && record.Edit.Slot==slot && Empty2DViewMessage==null;
            }
            if(remove.Count==0)return;
            if(removesView)MoveCleanupView(fallback);
            if(fallback==null)ClearBrowsedWorkSlot();
            foreach(var rec in remove)PruneUntouchedRecord(rec);
            InvalidateWorkGarments();nextExportCount=0;
            Message("Removed "+remove.Count+" untouched texture "+(remove.Count==1?"entry.":"entries."));
        }

        private static CleanupStatus UnloadedTextureCleanupStatus(TextureProjectEntry saved, HashSet<string> provenUntouched)
        {
            // HasPaint alone can't distinguish native dimensions or a default layer
            // from a resized texture or a layer with only setting changes.
            if(saved.HasLayerLinks || saved.HasPaint==true || saved.LayerCount>1)return CleanupStatus.Edited;
            return saved.Payload!=Guid.Empty && saved.LayerCount==1 && provenUntouched.Contains(saved.Key)
                ?CleanupStatus.Untouched:CleanupStatus.Unverified;
        }

        private WholeProjectCleanupPlan PlanWholeProjectCleanup()
        {
            var plan=new WholeProjectCleanupPlan();
            var provenUntouched=TextureProjectStore.ReadUntouchedPayloads(activeProject);
            foreach(var record in namedTextures.Values)
            {
                if(record.CleanupHidden || HasMeaningfulTextureEdit(record) || !HasCleanupSource(record))continue;
                plan.Loaded.Add(record);
                plan.Keys.Add(record.Info.Key);
                plan.Items.Add(record.Info.GarmentGroupKey);
            }
            foreach(var saved in activeProject.Entries)
            {
                if(namedTextures.ContainsKey(saved.Key) || removedEmptyKeys.Contains(saved.Key) || replacedProjectKeys.ContainsValue(saved.Key))continue;
                var status=UnloadedTextureCleanupStatus(saved,provenUntouched);
                if(status==CleanupStatus.Untouched && !HasUnloadedCleanupSource(saved))status=CleanupStatus.Unverified;
                if(status==CleanupStatus.Unverified)plan.Skipped++;
                if(status!=CleanupStatus.Untouched)continue;
                plan.Unloaded.Add(saved.Key);
                plan.Keys.Add(saved.Key);
                plan.Items.Add(saved.GarmentGroupKey);
            }
            return plan;
        }

        private void ReviewWholeProjectCleanup()
        {
            CheckProjectIdle();
            var project=activeProject;
            if(project==null)return;
            cleanupReviewNote=null;
            TextureProjectStore.VerifyCleanupProject(project);
            var review=PlanWholeProjectCleanup();
            string skipped=review.Skipped==0 ? "" :
                " Could not verify "+review.Skipped+" unopened "+(review.Skipped==1?"entry. It will be skipped.":"entries. They will be skipped.");
            if(review.Keys.Count==0)
            {
                cleanupReviewNote="0 verified untouched textures in this project."+skipped;
                Message(cleanupReviewNote);
                return;
            }
            Guid revision=project.Revision;
            string count=review.Keys.Count+" untouched "+(review.Keys.Count==1?"texture":"textures");
            string items=review.Items.Count+" "+(review.Items.Count==1?"item":"items");
            AskProject("Remove "+count+" across "+items+"?",
                "Reviews the entire project, including unequipped items. Save project to keep the removals."+skipped,
                "Remove "+count,delegate {
                    CheckProjectIdle();
                    if(activeProject!=project || project.Revision!=revision)
                        throw new InvalidOperationException("The open project changed. Review the cleanup again.");
                    TextureProjectStore.VerifyCleanupProject(project);
                    var current=PlanWholeProjectCleanup();
                    if(current.Skipped!=review.Skipped || !current.Keys.SetEquals(review.Keys))
                        throw new InvalidOperationException("The cleanup list changed. Review it again.");
                    ApplyWholeProjectCleanup(current);
                    cleanupReviewNote="Removed "+count+" from Work. Save project to keep the cleanup."+skipped;
                    Message(cleanupReviewNote);
                },null,null,true);
        }

        private void ApplyWholeProjectCleanup(WholeProjectCleanupPlan plan)
        {
            bool removesView=target && Empty2DViewMessage==null &&
                plan.Loaded.Exists(record=>record.Edit.Document==document && record.Edit.Renderer==target && record.Edit.Slot==slot);
            if(removesView)
            {
                NamedTexture fallback=null;
                foreach(var record in namedTextures.Values)
                    if(!record.CleanupHidden && !plan.Keys.Contains(record.Info.Key) &&
                        record.Edit.Renderer==target && record.Edit.Slot==slot && CleanupTextureMode(record.Info.Property)>=0 &&
                        EquippedForProjectExport(record.Edit.Renderer,record.Edit.Slot,record.Info.ItemKey,record.Info.Material) &&
                        (fallback==null || record.LastViewed>fallback.LastViewed))fallback=record;
                bool clearBrowse=fallback==null && browsedWorkMesh==target && browsedWorkSlot==slot;
                MoveCleanupView(fallback);
                if(clearBrowse)ClearBrowsedWorkSlot();
            }
            foreach(var rec in plan.Loaded)PruneUntouchedRecord(rec);
            foreach(string key in plan.Unloaded)removedEmptyKeys.Add(key);
            InvalidateWorkGarments();nextExportCount=0;
        }

        private static int CleanupTextureMode(string property)
        {
            if(IsOverlayProperty(property))return OverlayMode;
            if(String.Equals(property,"_AlphaMask",StringComparison.OrdinalIgnoreCase))return 1;
            return Properties.IndexOf(property);
        }

        private void MoveCleanupView(NamedTexture fallback)
        {
            if(fallback!=null)
            {
                int next=CleanupTextureMode(fallback.Info.Property);
                if(next<0)throw new InvalidOperationException("Choose an edited texture on this material before cleaning its entries.");
                if(next==OverlayMode)overlayType=OverlayTypeOf(fallback.Info.Property);
                ChangeViewedTexture(fallback.Edit.Renderer,fallback.Edit.Slot,next,false);
                if(document!=fallback.Edit.Document)throw new InvalidOperationException("The material changed. Choose its texture again.");
            }
            else if(MultiMeshPainting && multiTargets.Count>0)
            {
                // Keep the 3D working document and checkmarks while the 2D canvas is blank.
                var primary=FindMultiTarget(target,slot);
                if(primary==null)primary=multiTargets[0];
                if(document!=primary.Document)SelectMultiPreview(multiTargets.IndexOf(primary));
                emptyViewReason="No mesh material selected.";
            }
            else ChooseTarget(null,0,0,true);
        }

        private void PruneUntouchedRecord(NamedTexture rec)
        {
            if(rec.Info.Payload!=Guid.Empty)
            {
                removedEmptyKeys.Add(rec.Info.Key);
                rec.Info=rec.Info.Copy();rec.Info.Payload=Guid.Empty;
            }
            var doc=rec.Edit.Document;
            bool retained=doc==document || multiTargets.Exists(t=>t.Document==doc);
            if(!retained)
                foreach(var sibling in namedTextures.Values)
                    if(sibling!=rec && sibling.Edit.Document==doc){retained=true;break;}
            if(retained)
            {
                // A shared or checked image is backing live brush targets. Its row returns on the next edit.
                rec.CleanupHidden=true;dormantCleanupCount++;
            }
            else
            {
                namedTextures.Remove(rec.Info.Key);
                ReleaseCleanedDocument(doc);
            }
        }

        private void ReleaseCleanedDocument(TexturePaintDocument doc)
        {
            ForgetMultiDocument(doc);
            var keys=new List<string>();
            foreach(var pair in documents)if(pair.Value.Document==doc)keys.Add(pair.Key);
            foreach(string key in keys)documents.Remove(key);
            doc.MemoryAllowance=null;
        }
    }
}
