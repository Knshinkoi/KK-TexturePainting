using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        // Reference slots never enter the brush surface list or the 2D document ring.
        // A slot already owned by the brush borrows its live material; other slots
        // get a private material so shared assets and MaterialEditor originals stay clean.
        private sealed class ReferenceSlot
        {
            internal Renderer Renderer;
            internal int Index;
            internal Material Original, Display;
            internal bool Borrowed;
            internal readonly Dictionary<string,ReferenceImage> Properties=new Dictionary<string,ReferenceImage>();
            internal readonly HashSet<string> Seen=new HashSet<string>();
            internal readonly Dictionary<string,int> PadVersions=new Dictionary<string,int>();
        }

        private sealed class ReferenceImage
        {
            internal TexturePaintDocument Document;
            internal Texture2D Pixels;
            internal Material Generator;
            internal RenderTexture Generated;
            internal int SourceWidth, SourceHeight, OutputWidth, OutputHeight;
            internal bool Reduced;
            internal long Bytes;
            internal byte[] ReducedPixels;
            internal long Revision=-1;
            internal int PadVersion=-1; // By Claude (0.44.3)
            internal long ChangeSequence=-1; // By Claude (0.50.12): the document's change log position last read
            internal byte[] Padded; // By Claude (0.50.12): the padded picture, kept between strokes
            internal int GeneratorStamp;
            internal int Users;
            internal Texture Source;
            internal TextureWrapMode Wrap;
            internal FilterMode Filter;
            internal bool UsesPadding, LayerPriorityPadding;
            internal ReferencePad Pad;
            internal Texture Display { get { return Generated ? (Texture)Generated : Pixels; } }
        }

        private bool singleReferences = true, multiReferences = true, referenceScopeOpen;
        private int referenceScope = 2; // mesh / garment / project
        private static readonly string[] ReferenceScopes={"On this mesh","On this garment","In this project"};
        private static readonly string[] ReferenceHelp={"Show painted materials on this mesh. Hidden meshes stay hidden.",
            "Show painted materials on visible meshes belonging to the same equipped item.",
            "Show painted materials on visible, equipped project items. Items missing from the character stay unloaded."};
        private float nextReferenceRefresh;
        private readonly Dictionary<long,ReferenceSlot> referenceSlots=new Dictionary<long,ReferenceSlot>();
        private readonly Dictionary<NamedTexture,ClothingColorMaskBinding> referenceMasks=new Dictionary<NamedTexture,ClothingColorMaskBinding>();
        private readonly HashSet<NamedTexture> seenMasks=new HashSet<NamedTexture>();
        private readonly List<NamedTexture> staleMasks=new List<NamedTexture>();
        private readonly List<long> endedReferenceSlots=new List<long>();
        private readonly List<string> endedReferenceProperties=new List<string>();
        private long referenceBytes;
        private bool compactReferencePreviews, referencePreviewsWaitingForMemory, referencePreviewFailed;
        private float nextReferenceFailureNote;
        private string lastReferenceFailure;
        private readonly System.Diagnostics.Stopwatch referenceUploadClock=new System.Diagnostics.Stopwatch();
        private bool uploadedReference, refreshingReferencePreviews;

        private bool ReferenceScopeIncludes(Renderer piece,ProjectItem owner,ProjectItem current,int clothingSlot)
        {
            if(MultiMeshPainting || referenceScope==2 || piece==target)return true;
            if(referenceScope==0 || current==null)return false;
            // Multipart tops (including separate collars) belong to the same garment.
            return clothingSlot>=0 ? EquippedClothingSlot(piece)==clothingSlot : owner.Root==current.Root;
        }

        private Material ReferenceSource(Renderer piece,int index,Material material)
        {
            if(referenceSlots.Count==0 || !piece)return material;
            ReferenceSlot entry;
            return referenceSlots.TryGetValue(ChecklistSlot(piece,index),out entry) && entry.Display==material?entry.Original:material;
        }

        private bool BrushOwnsProperty(Renderer piece,int index,string property)
        {
            if(MultiMeshPainting)
            {
                var member=FindMultiTarget(piece,index);
                if(member!=null && (mode==multiMode || !UsesFocusedPreview(member)))
                {
                    if(property==member.Property)return true;
                    if(member.Mask!=null && !member.Mask.IsMaterialMask && property=="_MainTex" &&
                        (UsesFocusedPreview(member) ? clothingMaskPreviewRt : member.BoundPreview))return true;
                }
            }
            if(piece!=previewRenderer || index!=previewSlot || !previewMaterial || document==null)return false;
            return property==document.Property || (property=="_MainTex" && clothingMaskPreviewRt) ||
                (document.Companion!=null && property==document.Companion.Property);
        }

        private void UpdateReferencePreviews()
        {
            // Other meshes sharing the current document always show it while
            // previewing, even when other material edits are not displayed.
            bool all=MultiMeshPainting?multiReferences:singleReferences;
            // By Claude (0.37.1): in multi-mesh mode, unchecked meshes that share a checked
            // texture also show it, as they do in single-mesh mode.
            bool siblings=!all && (MultiMeshPainting ? multiTargets.Count>0 : document!=null && sharedMeshCount>0);
            if(!active || !enabled || !previewEnabled || originalShown || !ProjectOpen || !(all || siblings))
            { if(referenceSlots.Count!=0 || referenceMasks.Count!=0)ClearReferencePreviews();return; }
            if(Time.realtimeSinceStartup<nextReferenceRefresh || gesture || Busy)return;
            nextReferenceRefresh=Time.realtimeSinceStartup+.25f;
            compactReferencePreviews=referencePreviewsWaitingForMemory=referencePreviewFailed=false;
            refreshingReferencePreviews = true;
            try
            {
                foreach(var entry in referenceSlots.Values)entry.Seen.Clear();
                seenMasks.Clear();
                referenceUploadClock.Reset();referenceUploadClock.Start();uploadedReference=false;
                var owner=ProjectOwner(target);
                int clothingSlot=target?EquippedClothingSlot(target):-1;
                // Give the active material's other maps first use of the available memory.
                for(int pass=0;pass<2;pass++)
                {
                    foreach(var record in namedTextures.Values)
                    {
                        bool focused=record.Edit.Renderer==target && record.Edit.Slot==slot;
                        if(focused!=(pass==0))continue;
                        try { UpdateReferenceRecord(record,all,owner,clothingSlot); }
                        catch(Exception ex) { ReportReferenceFailure(record.Info.Material,ex); }
                    }
                }
                Material[] copies=null;
                endedReferenceSlots.Clear();
                foreach(var pair in referenceSlots)
                {
                    var entry=pair.Value;
                    endedReferenceProperties.Clear();
                    foreach(var property in entry.Properties)
                    {
                        if(!entry.Seen.Contains(property.Key))endedReferenceProperties.Add(property.Key);
                        else if(property.Value.Reduced)compactReferencePreviews=true;
                    }
                    foreach(var property in endedReferenceProperties)DropReferenceImage(entry,property,ref copies);
                    if(entry.Properties.Count==0)endedReferenceSlots.Add(pair.Key);
                }
                foreach(long key in endedReferenceSlots)RemoveReferenceSlot(key,ref copies);
                staleMasks.Clear();
                foreach(var r in referenceMasks.Keys)if(!seenMasks.Contains(r))staleMasks.Add(r);
                foreach(var r in staleMasks)referenceMasks.Remove(r);
                staleMasks.Clear();
            }
            catch(Exception ex) { ReportReferenceFailure("material preview refresh",ex); }
            finally { refreshingReferencePreviews = false; }
            if(referencePreviewFailed || referencePreviewsWaitingForMemory)
                nextReferenceRefresh=Math.Max(nextReferenceRefresh,Time.realtimeSinceStartup+1f);
            if(!referencePreviewFailed)lastReferenceFailure=null;
        }

        private void UpdateReferenceRecord(NamedTexture record,bool all,ProjectItem owner,int clothingSlot)
        {
            var piece=record.Edit.Renderer;
            var working=record.Edit.Document;
            if(!all && !PaintedNow(working))return;
            // A texture without paint can still show an image being placed.
            if(!WorkMeshVisible(piece) || !(working.HasLayerPaint || (PlacementOnModel && placement.Document==working)))return;
            var item=ProjectOwner(piece);
            if(item==null || item.Key!=record.Info.ItemKey || item.Slot!=record.Info.ItemSlot ||
                (all && !ReferenceScopeIncludes(piece,item,owner,clothingSlot)))return;
            int index=record.Edit.Slot;
            var live=piece.sharedMaterials;
            if(index<0 || index>=live.Length || !live[index])return;
            var watched=WatchedEntry(piece,index,working);
            if(watched!=null && watched.SourceError!=null)return;
            var original=MultiOriginalMaterial(piece,index);
            if(!original || CleanMultiMaterialName(original.name)!=record.Info.Material)return;
            TryReferenceDocument(record,piece,index,original,live[index],working);
            var child=working.Companion;
            if(child!=null && child.HasLayerPaint)TryReferenceDocument(record,piece,index,original,piece.sharedMaterials[index],child);
        }

        private void TryReferenceDocument(NamedTexture record,Renderer piece,int index,Material original,Material live,TexturePaintDocument doc)
        {
            try { ReferenceDocument(record,piece,index,original,live,doc); }
            catch(Exception ex) { ReportReferenceFailure(record.Info.Material+" "+doc.Property,ex); }
        }

        private void ReportReferenceFailure(string context,Exception ex)
        {
            referencePreviewFailed=true;
            string issue="Could not show "+context+": "+ex.Message;
            float now=Time.realtimeSinceStartup;
            if(now<nextReferenceFailureNote || issue==lastReferenceFailure)return;
            nextReferenceFailureNote=now+5f;
            lastReferenceFailure=issue;
            MaterialLog.LogWarning(issue);
            Message(issue);
        }

        private void ReferenceDocument(NamedTexture record,Renderer piece,int index,Material original,Material live,TexturePaintDocument doc)
        {
            string property=doc.Property;
            ClothingColorMaskBinding maker=null;
            if(property==ClothingMaskProperty)
            {
                // Released Maker inputs may require a real asset lookup. Reuse its
                // positive/negative asset cache exactly as the active editor does.
                ClothingColorMaskBinding mask;
                if(!referenceMasks.TryGetValue(record,out mask) || mask==null || !mask.Current(character,piece,index,original) || mask.NeedsMakerCheck)
                    referenceMasks[record]=mask=ClothingColorMaskBinding.Find(character,piece,index,original,mask);
                seenMasks.Add(record);
                if(mask==null || MaskDocumentKey(mask)!=record.RuntimeKey || !mask.CanPreview(original))return;
                if(!mask.IsMaterialMask)
                {
                    // The generator outputs Main texture. A live or separately edited
                    // Main texture at this slot has precedence over its generated base.
                    property="_MainTex";maker=mask;
                    foreach(var other in namedTextures.Values)
                        if(other.Edit.Renderer==piece && other.Edit.Slot==index && other.Info.Property==property && other.Edit.Document.HasLayerPaint)return;
                }
            }
            if(!original.HasProperty(property) || BrushOwnsProperty(piece,index,property))return;
            bool primary=!PaintAcrossCheckedMeshes && piece==target && index==slot;
            var member=MultiMeshPainting?FindMultiTarget(piece,index):null;
            Material brushMaterial=piece==previewRenderer && index==previewSlot ? previewMaterial : member!=null?member.Preview:null;
            if((primary || member!=null) && !brushMaterial)return; // Brush is still preparing this slot.
            long key=ChecklistSlot(piece,index);
            ReferenceSlot entry;
            // Binding a ready image is cheap, even after this frame's upload budget is spent.
            // Keep already displayed images intact when their updates need to wait.
            bool canUpload=!uploadedReference || referenceUploadClock.ElapsedMilliseconds<3;
            if(referenceSlots.TryGetValue(key,out entry))
            {
                if(entry.Original!=original || entry.Display!=live || entry.Borrowed!=(brushMaterial!=null))
                {
                    Material[] copies=null;RemoveReferenceSlot(key,ref copies);nextReferenceRefresh=0;return;
                }
            }
            var output=maker==null?null:maker.Output;
            int outputWidth=output?output.width:0, outputHeight=output?output.height:0;
            Texture source=maker==null?original.GetTexture(property):maker.Mask;
            TextureWrapMode wrap=source?source.wrapMode:TextureWrapMode.Repeat;
            FilterMode filter=source?source.filterMode:FilterMode.Bilinear;
            bool padding=maker==null && UsesReferencePadding(record,doc);
            ReferenceImage image=null;
            if(entry!=null && entry.Properties.TryGetValue(property,out image) &&
               (image.Document!=doc || !image.Pixels || image.SourceWidth!=doc.Width || image.SourceHeight!=doc.Height ||
                (maker==null)!=(!image.Generated) || image.OutputWidth!=outputWidth || image.OutputHeight!=outputHeight ||
                (maker==null && !SameReferenceSource(image,source,wrap,filter)) ||
                (image.Users>1 && image.ReducedPixels==null && image.UsesPadding!=padding)))
            { Material[] copies=null;DropReferenceImage(entry,property,ref copies);image=null; }

            if(image!=null && padding && image.Users>1 && image.ReducedPixels==null)
            {
                int checkedVersion;
                if(!entry.PadVersions.TryGetValue(property,out checkedVersion) || checkedVersion!=referencePadVersion)
                {
                    // A layout change can give the slots different padding. Check each
                    // binding independently before changing the image anyone else uses.
                    var previousPairs=image.Pad==null?null:image.Pad.Pairs;
                    var pad=FindReferencePad(record,doc,canUpload);
                    if(pad==null && !canUpload)
                    {entry.Seen.Add(property);nextReferenceRefresh=0;return;}
                    if(pad==null || !SameReferencePadding(pad.Pairs,previousPairs))
                    { Material[] copies=null;DropReferenceImage(entry,property,ref copies);image=null; }
                    else image.Pad=pad;
                }
            }

            int width=0,height=0,displayWidth=0,displayHeight=0;
            bool attach=image==null;
            if(!attach && maker==null && image.Users<=1 && image.ReducedPixels==null &&
                canUpload && ReferenceLayoutChanged(image,padding))
            {
                // A slot which retained its private copy can rejoin one of its old
                // neighbors if both maps still match after the layout change.
                var shared=FindSharedReferenceImage(record,doc,source,wrap,filter,padding,true,image);
                if(shared!=null && !shared.Reduced)
                {
                    Material[] copies=null;DropReferenceImage(entry,property,ref copies);
                    image=shared;attach=true;
                }
            }
            if(image==null)
            {
                if(maker==null)
                    image=FindSharedReferenceImage(record,doc,source,wrap,filter,padding,canUpload,null);
                if(image==null || image.Reduced)
                {
                    long available=WorkspaceBudget-WorkspaceBytes(false);
                    bool fits=maker==null
                        ? ReferencePreviewBudget.TryFit(doc.Width,doc.Height,available,out width,out height)
                        : ReferencePreviewBudget.TryFit(doc.Width,doc.Height,outputWidth,outputHeight,available,
                            out width,out height,out displayWidth,out displayHeight);
                    if(image!=null && canUpload && fits && (width>image.Pixels.width || height>image.Pixels.height))image=null;
                    if(image==null && !fits){referencePreviewsWaitingForMemory=true;return;}
                }
            }

            bool changed=image==null || image.Revision!=doc.GpuRevision ||
                (maker==null && image.ReducedPixels==null && ReferenceLayoutChanged(image,padding));
            if(changed && !canUpload)
            {
                if(!attach)entry.Seen.Add(property);
                nextReferenceRefresh=0;
                return;
            }

            if(entry==null)
            {
                entry=new ReferenceSlot{Renderer=piece,Index=index,Original=original,Display=brushMaterial,Borrowed=brushMaterial!=null};
                if(!entry.Borrowed)
                {
                    var materials=piece.sharedMaterials;
                    if(index>=materials.Length || materials[index]!=original)return;
                    entry.Display=new Material(original){name=original.name+" [CF temporary paint preview]",hideFlags=HideFlags.HideAndDontSave};
                    referenceSlots.Add(key,entry);
                    BeginPreviewSource(original,entry.Display);
                    materials[index]=entry.Display;piece.sharedMaterials=materials;
                }
                else referenceSlots.Add(key,entry);
            }
            if(!entry.Display.HasProperty(property))return;
            if(image==null)
            {
                image=AllocateReferenceImage(doc,source,maker,width,height,displayWidth,displayHeight,wrap,filter);
                referenceBytes+=image.Bytes;
            }
            if(attach)
            {
                entry.Properties.Add(property,image);
                image.Users++;
            }
            if(changed)
            {
                // Do not consume dirty tiles owned by the regular painter or linked image.
                // By Claude (0.50.12): read the document's own change log instead, and recompose only
                // the area changed since this image's last refresh (everything the first time, after
                // padding changes, or when the change is not known by area).
                int cx0,cy0,cx1,cy1;long sequence;
                bool part=doc.ReferenceChangeSince(image.ChangeSequence,out cx0,out cy0,out cx1,out cy1,out sequence) &&
                    image.PadVersion==referencePadVersion && image.Revision>=0;
                if(!part){cx0=cy0=0;cx1=doc.Width;cy1=doc.Height;}
                if(cx1>cx0 && cy1>cy0)doc.RecomposeRegion(cx0,cy0,cx1,cy1);
                byte[] pixels=doc.Composite;
                if(image.ReducedPixels!=null)
                {
                    ReferencePreviewBudget.Downsample(pixels,doc.Width,doc.Height,image.Pixels.width,image.Pixels.height,image.ReducedPixels);
                    pixels=image.ReducedPixels;
                }
                else if(maker==null)
                {
                    var pad=!padding?null:image.Users>1 && image.Pad!=null && image.Pad.Pairs!=null
                        ? image.Pad : FindReferencePad(record,doc,true);
                    if(image.Pad!=pad)ReleaseReferencePadding(image);
                    image.UsesPadding=padding;
                    image.Pad=pad;
                    pixels=ReferencePaddedPixels(doc,image,pad,cx0,cy0,cx1,cy1);
                }
                image.Pixels.LoadRawTextureData(pixels);image.Pixels.Apply(false,false);
                image.Revision=doc.GpuRevision;image.PadVersion=referencePadVersion;image.ChangeSequence=sequence;
                uploadedReference=true;
            }
            if(maker!=null)
            {
                int stamp=GeneratorStamp(maker);
                if(changed || stamp!=image.GeneratorStamp)
                {
                    BlitClothingMask(maker,image.Generator,image.Pixels,image.Generated);
                    image.GeneratorStamp=stamp;
                }
            }
            // By Claude (0.41.2): while an image is placed, show its preview here too.
            BindDisplayTexture(entry.Display,property,maker==null?PlacementReferenceSource(doc,image.Display):image.Display);
            entry.Seen.Add(property);
            if(maker==null && image.ReducedPixels==null)entry.PadVersions[property]=referencePadVersion;
        }

        private bool ReferenceLayoutChanged(ReferenceImage image,bool padding)
        {
            return image.UsesPadding!=padding || (padding && image.PadVersion!=referencePadVersion);
        }

        private static bool SameReferenceSource(ReferenceImage image,Texture source,TextureWrapMode wrap,FilterMode filter)
        {
            // Sharing the original also keeps restoration of detached Material Editor copies unambiguous.
            return image.Source==source && (!source || (image.Wrap==wrap && image.Filter==filter));
        }

        private ReferenceImage FindSharedReferenceImage(NamedTexture record,TexturePaintDocument doc,Texture source,
            TextureWrapMode wrap,FilterMode filter,bool padding,bool canUpload,ReferenceImage excluded)
        {
            ReferenceImage best=null;
            ReferencePad pad=null;
            bool lookedForPad=false;
            foreach(var slotPreview in referenceSlots.Values)
            {
                ReferenceImage candidate;
                if(!slotPreview.Properties.TryGetValue(doc.Property,out candidate) || candidate==excluded || candidate.Document!=doc ||
                    !candidate.Pixels || candidate.Generated || candidate.Revision<0 ||
                    (!canUpload && candidate.Revision!=doc.GpuRevision) ||
                    candidate.SourceWidth!=doc.Width || candidate.SourceHeight!=doc.Height ||
                    !SameReferenceSource(candidate,source,wrap,filter))continue;
                if(candidate.Reduced)
                {
                    if(best==null || (long)candidate.Pixels.width*candidate.Pixels.height>(long)best.Pixels.width*best.Pixels.height)
                        best=candidate;
                    continue;
                }
                if(ReferenceLayoutChanged(candidate,padding))continue;
                if(!padding)return candidate;
                if(candidate.Pad==null || candidate.Pad.Pairs==null)continue;
                if(!lookedForPad)
                {
                    pad=FindReferencePad(record,doc,canUpload);
                    lookedForPad=true;
                }
                // Each slot keeps its own seam map. Share the image only when the
                // maps are known and identical, including the order of their writes.
                if(pad!=null && SameReferencePadding(pad.Pairs,candidate.Pad.Pairs))return candidate;
            }
            return best;
        }

        private static bool SameReferencePadding(uint[] left,uint[] right)
        {
            if(left==null || right==null || left.Length!=right.Length)return false;
            if(ReferenceEquals(left,right))return true;
            for(int i=0;i<left.Length;i++)if(left[i]!=right[i])return false;
            return true;
        }

        private static ReferenceImage AllocateReferenceImage(TexturePaintDocument doc,Texture source,ClothingColorMaskBinding maker,
            int width,int height,int displayWidth,int displayHeight,TextureWrapMode wrap,FilterMode filter)
        {
            var output=maker==null?null:maker.Output;
            bool scaledInput=width!=doc.Width || height!=doc.Height;
            var image=new ReferenceImage{Document=doc,SourceWidth=doc.Width,SourceHeight=doc.Height,
                OutputWidth=output?output.width:0,OutputHeight=output?output.height:0,
                Source=source,Wrap=wrap,Filter=filter};
            image.Reduced=scaledInput || (output && (displayWidth!=output.width || displayHeight!=output.height));
            image.Bytes=ReferencePreviewBudget.Bytes(width,height,displayWidth,displayHeight,scaledInput);
            try
            {
                image.Pixels=new Texture2D(width,height,TextureFormat.RGBA32,false,false);
                image.Pixels.name="CF reference texture";image.Pixels.hideFlags=HideFlags.HideAndDontSave;
                if(source){image.Pixels.wrapMode=wrap;image.Pixels.filterMode=filter;}
                if(scaledInput)image.ReducedPixels=new byte[width*height*4];
                if(maker!=null)
                {
                    image.Generator=new Material(maker.Creator){hideFlags=HideFlags.HideAndDontSave};
                    image.Generated=new RenderTexture(displayWidth,displayHeight,0,output.format,output.sRGB?RenderTextureReadWrite.sRGB:RenderTextureReadWrite.Linear);
                    image.Generated.hideFlags=HideFlags.HideAndDontSave;image.Generated.wrapMode=output.wrapMode;image.Generated.filterMode=output.filterMode;
                    if(!image.Generated.Create())throw new InvalidOperationException("There is not enough texture memory for the clothing color preview.");
                }
                return image;
            }
            catch { DestroyReferenceImage(image);throw; }
        }

        private static void DestroyReferenceImage(ReferenceImage image)
        {
            if(image.Generated)UnityEngine.Object.Destroy(image.Generated);
            if(image.Generator)UnityEngine.Object.Destroy(image.Generator);
            if(image.Pixels)UnityEngine.Object.Destroy(image.Pixels);
        }

        // By Claude (0.44.3): painted textures that aren't selected show the same edge padding
        // as the exported PNG (before, their live view had none, so seams could show a line).
        // The padding map is kept per texture until the settings or its mesh layout change.
        // By Claude (0.50.12): one map per texture AND mesh slot (two meshes sharing a texture no longer
        // replace each other's map), kept when a preview image is dropped; the stamp still checks the
        // padding settings, mesh, slot, UV set and texture size.
        private sealed class ReferencePad
        {
            internal TexturePaintDocument Document;
            internal int Renderer, Slot;
            internal long Stamp;
            internal uint[] Pairs;
            internal long Bytes { get { return Pairs==null?0:Pairs.LongLength*sizeof(uint); } }
        }
        private readonly List<ReferencePad> referencePads=new List<ReferencePad>();
        private bool UsesReferencePadding(NamedTexture record,TexturePaintDocument doc)
        {
            return exportPadding && doc==record.Edit.Document && doc.Property!=ClothingMaskProperty &&
                !IsOverlayProperty(doc.Property) && !doc.IsNormalMap;
        }

        private ReferencePad FindReferencePad(NamedTexture record,TexturePaintDocument doc,bool canBuild)
        {
            int rendererId=record.Edit.Renderer.GetInstanceID();
            long stamp=((long)referencePadVersion<<32)^rendererId*31L^record.Edit.Slot^uvChannel*7919L^((long)doc.Width<<20)^doc.Height;
            ReferencePad pad=referencePads.Find(p=>p.Document==doc && p.Renderer==rendererId && p.Slot==record.Edit.Slot);
            // By Claude (0.50.122): a slot of the paused group (UV editor) shares the group's padding map.
            if(UvGroupActive && doc==document && InUvGroup(record.Edit.Renderer,record.Edit.Slot))
            {
                if(!canBuild && (pad==null || pad.Pairs==null))return null;
                EnsureGpuSeams();
                if(gpuSeamPairs!=null)
                {
                    long groupStamp=unchecked(stamp*31L+gpuSeamRevision*104729L+0x6A09E667L);
                    if(pad!=null && pad.Stamp==groupStamp && pad.Pairs!=null)return pad;
                    if(!canBuild)return pad;
                    if(pad!=null)RemoveReferencePad(pad);
                    pad=new ReferencePad{Document=doc,Renderer=rendererId,Slot=record.Edit.Slot,Stamp=groupStamp,Pairs=gpuSeamPairs};
                    referencePads.Add(pad);
                    referenceBytes+=gpuSeamPairs.LongLength*sizeof(uint);
                    if(referencePads.Count>16)RemoveReferencePad(referencePads[0]);
                    return pad;
                }
            }
            if(pad==null || pad.Stamp!=stamp || pad.Pairs==null)
            {
                if(!canBuild)return null;
                if(pad!=null)RemoveReferencePad(pad);
                // Leave room for the padding map's temporary masks as well as the image.
                if(WorkspaceBudget-WorkspaceBytes(false) < doc.Composite.LongLength + (long)doc.Width*doc.Height*3)
                    return null;
                uint[] pairs;
                try
                {
                    string warning;
                    pairs=ProjectSeamPairs(record,doc,null,out warning);
                }
                catch(Exception ex)
                {
                    MaterialLog.LogWarning("Preview edge padding was skipped for "+doc.Property+": "+ex.Message);
                    pairs=new uint[0];
                }
                long pairBytes=pairs.LongLength*sizeof(uint);
                if(pairBytes+doc.Composite.LongLength>WorkspaceBudget-WorkspaceBytes(false))return null;
                pad=new ReferencePad{Document=doc,Renderer=rendererId,Slot=record.Edit.Slot,Stamp=stamp,Pairs=pairs};
                referencePads.Add(pad);
                referenceBytes+=pairBytes;
                if(referencePads.Count>16)RemoveReferencePad(referencePads[0]);
            }
            return pad;
        }

        private byte[] ReferencePaddedPixels(TexturePaintDocument doc,ReferenceImage image,ReferencePad pad,int x0,int y0,int x1,int y1)
        {
            if(pad==null || pad.Pairs==null || pad.Pairs.Length==0){ ReleaseReferencePadding(image); return doc.Composite; }
            bool allocating=image.Padded==null;
            if(allocating && doc.Composite.LongLength>WorkspaceBudget-WorkspaceBytes(false))return doc.Composite;
            bool layerPriority = doc.UsesLayerPriorityPadding;
            if(allocating || image.LayerPriorityPadding != layerPriority){x0=y0=0;x1=doc.Width;y1=doc.Height;}
            image.Padded=doc.PaddedPixelsInto(pad.Pairs,image.Padded,x0,y0,x1,y1);
            image.LayerPriorityPadding=layerPriority;
            if(allocating)referenceBytes+=image.Padded.LongLength;
            return image.Padded;
        }

        private void ReleaseReferencePadding(ReferenceImage image)
        {
            if(image.Padded==null)return;
            referenceBytes-=image.Padded.LongLength;
            image.Padded=null;
        }

        private void RemoveReferencePad(ReferencePad pad)
        {
            referenceBytes-=pad.Bytes;
            referencePads.Remove(pad);
            pad.Pairs=null; // Images may outlive the cached map. Do not retain its array through them.
        }

        // The document(s) the brush is painting right now.
        private bool PaintedNow(TexturePaintDocument doc)
        {
            if(!PaintAcrossCheckedMeshes)return doc==document;
            foreach(var item in multiTargets)if(item.Document==doc)return true;
            return false;
        }

        private struct ReferenceReclaimCandidate
        {
            internal long Key;
            internal ReferenceSlot Slot;
            internal string Property;
        }

        private sealed class ReferenceReclaimImage
        {
            internal ReferenceImage Image;
            internal int Priority;
            internal readonly List<ReferenceReclaimCandidate> Bindings=new List<ReferenceReclaimCandidate>();
        }

        private bool ReclaimReferencePreviewMemory(long needed)
        {
            // Recomposition of a registered document can ask for memory while its
            // optional image is being prepared. Let that preview wait for spare space.
            if (refreshingReferencePreviews || needed > referenceBytes) return false;

            long reclaimable = 0;
            foreach (var pad in referencePads) reclaimable += pad.Bytes;
            var entries = new Dictionary<ReferenceImage,ReferenceReclaimImage>();
            foreach (var pair in referenceSlots)
            {
                foreach (var property in pair.Value.Properties)
                {
                    var image = property.Value;
                    ReferenceReclaimImage group;
                    if(!entries.TryGetValue(image,out group))
                    {
                        reclaimable+=image.Bytes+(image.Padded==null?0:image.Padded.LongLength);
                        group=new ReferenceReclaimImage{Image=image};
                        entries.Add(image,group);
                    }
                    int priority=pair.Value.Borrowed?2:(PaintedNow(image.Document)?1:0);
                    group.Priority=Math.Max(group.Priority,priority);
                    group.Bindings.Add(new ReferenceReclaimCandidate{Key=pair.Key,Slot=pair.Value,Property=property.Key});
                }
            }
            // Leave the existing scene intact if its optional images can't make the edit fit.
            if (reclaimable < needed) return false;

            long targetBytes = referenceBytes - needed;
            while (referenceBytes > targetBytes && referencePads.Count != 0)
                RemoveReferencePad(referencePads[0]);
            foreach (var image in entries.Keys)
            {
                if (referenceBytes <= targetBytes) return true;
                ReleaseReferencePadding(image);
            }
            if (referenceBytes <= targetBytes) return true;

            // Keep more useful previews when possible and release the largest copy
            // at the same priority to avoid touching several unaffected materials.
            var images=new List<ReferenceReclaimImage>(entries.Values);
            images.Sort(delegate(ReferenceReclaimImage a, ReferenceReclaimImage b)
            {
                int order = a.Priority.CompareTo(b.Priority);
                return order == 0 ? b.Image.Bytes.CompareTo(a.Image.Bytes) : order;
            });
            referencePreviewsWaitingForMemory = true;
            nextReferenceRefresh = Math.Max(nextReferenceRefresh, Time.realtimeSinceStartup + 1f);
            Material[] copies = null;
            foreach (var image in images)
            {
                if (referenceBytes <= targetBytes) break;
                foreach(var candidate in image.Bindings)
                    try
                    {
                        if(candidate.Slot.Properties.Count==1)
                            RemoveReferenceSlot(candidate.Key,ref copies);
                        else
                            DropReferenceImage(candidate.Slot,candidate.Property,ref copies);
                    }
                    catch(Exception ex) { ReportReferenceFailure(candidate.Property,ex); }
            }
            return referenceBytes <= targetBytes;
        }

        private void DropReferenceImage(ReferenceSlot entry,string property,ref Material[] copies)
        {
            var image=entry.Properties[property];
            Texture temporary=image.Display;
            Texture source=entry.Original && entry.Original.HasProperty(property)?entry.Original.GetTexture(property):null;
            if(entry.Display && entry.Display.HasProperty(property))
            {
                Texture shown=entry.Display.GetTexture(property);
                if((temporary && shown==temporary) || (placementRt && shown==placementRt))
                    BindDisplayTexture(entry.Display,property,source);
            }
            if(image.Users<=1)
            {
                if(temporary)
                {
                    if(copies==null)copies=Resources.FindObjectsOfTypeAll<Material>();
                    foreach(var material in copies)
                        if(material && material!=entry.Display && material.HasProperty(property) &&
                            material.GetTexture(property)==temporary)material.SetTexture(property,source);
                }
                ReleaseReferencePadding(image); // The padding map stays cached while useful.
                referenceBytes=Math.Max(0,referenceBytes-image.Bytes);
                DestroyReferenceImage(image);
            }
            image.Users--;
            entry.Properties.Remove(property);
            entry.Seen.Remove(property);
            entry.PadVersions.Remove(property);
        }

        private void RemoveReferenceSlot(long key,ref Material[] copies)
        {
            var entry=referenceSlots[key];
            if(!entry.Borrowed){RepairReplacedMaterial(entry.Renderer,entry.Index,entry.Display);EndPreviewSource(entry.Display);}
            foreach(string property in new List<string>(entry.Properties.Keys))DropReferenceImage(entry,property,ref copies);
            if(!entry.Borrowed && entry.Display)
            {
                if(entry.Renderer)
                {
                    var materials=entry.Renderer.sharedMaterials;
                    if(entry.Index<materials.Length && materials[entry.Index]==entry.Display){materials[entry.Index]=entry.Original;entry.Renderer.sharedMaterials=materials;}
                }
                // A tool may still have this material object selected. Restore it
                // before retiring it, just as we do for the regular brush preview.
                if(entry.Original)
                {entry.Display.shader=entry.Original.shader;entry.Display.CopyPropertiesFromMaterial(entry.Original);entry.Display.name=entry.Original.name;}
                RetirePreviewMaterial(entry.Display,entry.Renderer);
            }
            referenceSlots.Remove(key);
        }
        private void ClearReferencePreviews()
        {
            while(referencePads.Count!=0)RemoveReferencePad(referencePads[referencePads.Count-1]);
            nextReferenceRefresh=0;
            compactReferencePreviews=referencePreviewsWaitingForMemory=referencePreviewFailed=false;
            referenceMasks.Clear();seenMasks.Clear();staleMasks.Clear();
            if(referenceSlots.Count==0)return;
            Material[] copies=null;
            foreach(long key in new List<long>(referenceSlots.Keys))RemoveReferenceSlot(key,ref copies);
            referenceBytes=0;
        }
        private void ReleaseReferenceSlot(Renderer piece,int index)
        {
            if(referenceSlots.Count==0 || !piece)return;
            long key=ChecklistSlot(piece,index);
            if(referenceSlots.ContainsKey(key)){Material[] copies=null;RemoveReferenceSlot(key,ref copies);nextReferenceRefresh=0;}
        }
    }
}
