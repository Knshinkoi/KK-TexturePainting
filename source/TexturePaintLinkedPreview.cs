using System;
using System.Collections.Generic;
using UnityEngine;
namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private Texture2D companionTexture;
        private readonly List<int> companionDirtyTiles=new List<int>();
        private int companionTileIndex;
        private bool companionPending;
        private float companionPresent;
        private void DestroyCompanionTexture()
        {
            if(companionTexture)UnityEngine.Object.Destroy(companionTexture);companionTexture=null;
            companionDirtyTiles.Clear();companionTileIndex=0;companionPending=false;companionPresent=0;
        }
        private void UploadCompanion()
        {
            TexturePaintDocument child=document==null?null:document.Companion;
            if(child==null)
            {
                // Undo may remove a companion introduced by Add saved layers.
                // Restore only our private assignment; respect another tool's
                // replacement, then release the detached CPU/GPU previews.
                if(previewMaterial&&previewMaterial.HasProperty("_overtex1"))
                {
                    Texture assigned=previewMaterial.GetTexture("_overtex1");
                    if(assigned&&(assigned==companionTexture||(gpuLinked!=null&&assigned==gpuLinked.Preview)))
                        BindLiveTexture("_overtex1",originalMaterial&&originalMaterial.HasProperty("_overtex1")?originalMaterial.GetTexture("_overtex1"):null);
                }
                RetireGpuTarget(ref gpuLinked);DestroyCompanionTexture();return;
            }
            if(!companionTexture||companionTexture.width!=child.Width||companionTexture.height!=child.Height)
            {
                DestroyCompanionTexture();companionTexture=new Texture2D(child.Width,child.Height,TextureFormat.RGBA32,false,false);
                companionTexture.hideFlags=HideFlags.HideAndDontSave;companionTexture.name="CF private overtex1 preview";
                // A retained overlay remains visible with linked painting off,
                // even though no painting mapping is prepared for it.
                Material source=target?SourceMaterial():originalMaterial;
                Texture assigned=source&&source.HasProperty(child.Property)?source.GetTexture(child.Property):null;
                companionTexture.wrapMode=companionSurface!=null?(companionSurface.Repeat?TextureWrapMode.Repeat:TextureWrapMode.Clamp):assigned?assigned.wrapMode:TextureWrapMode.Repeat;
                companionTexture.LoadRawTextureData(child.Original);companionTexture.Apply(false,false);child.DirtyAll();
            }
            if(companionTileIndex>=companionDirtyTiles.Count&&child.HasDirty){child.TakeDirtyTiles(companionDirtyTiles);companionTileIndex=0;}
            composeClock.Reset();composeClock.Start();
            while(companionTileIndex<companionDirtyTiles.Count&&composeClock.ElapsedMilliseconds<2)
            {
                int x0,y0,x1,y1;child.GetTileBounds(companionDirtyTiles[companionTileIndex++],out x0,out y0,out x1,out y1);child.RecomposeRegion(x0,y0,x1,y1);
                int length=(x1-x0)*(y1-y0);Color32[] pixels;
                if(!uploadBuffers.TryGetValue(length,out pixels)){pixels=new Color32[length];uploadBuffers.Add(length,pixels);}
                int j=0;byte[] bytes=child.Composite;for(int y=y0;y<y1;y++)for(int x=x0;x<x1;x++){int a=(y*child.Width+x)*4;pixels[j++]=new Color32(bytes[a],bytes[a+1],bytes[a+2],bytes[a+3]);}
                companionTexture.SetPixels32(x0,y0,x1-x0,y1-y0,pixels);companionPending=true;
            }
            if(companionPending&&(Time.realtimeSinceStartup>=companionPresent||(!Busy&&!gesture&&companionTileIndex>=companionDirtyTiles.Count&&!child.HasDirty)))
            {companionTexture.Apply(false,false);companionPending=false;companionPresent=Time.realtimeSinceStartup+1f/30f;}
        }
        private void ComposeCompanion()
        {
            TexturePaintDocument child=document==null?null:document.Companion;if(child==null)return;
            child.RecomposeRegion(0,0,child.Width,child.Height);child.ClearDirty();
            companionDirtyTiles.Clear();companionTileIndex=0;
            if(companionTexture){companionTexture.LoadRawTextureData(child.Composite);companionTexture.Apply(false,false);}companionPending=false;
        }
        private bool CompanionNeedsUpload { get { return document!=null&&document.Companion!=null&&(document.Companion.HasDirty||companionTileIndex<companionDirtyTiles.Count||companionPending); } }
        private void RefreshSourceTexture()
        {
            // By Claude (0.50.124): Paint across multiple meshes refreshes the texture shown in 2D.
            if (MultiMeshPainting && !HasCheckedPaintFocus) { Message("Show a checked painting target in the 2D view to refresh its texture."); return; }
            if (MultiMeshPainting && ChangingCheckedTargetsBlocked) throw new InvalidOperationException("Let the current stroke or placement finish before refreshing the texture.");
            SyncPreviewEditsBeforeHandoff();
            if(PaintSourceBlocked)throw new InvalidOperationException(paintSourceNotice);
            ClearInspectionUvCaches();
            if(document==null||!target)return;if(Busy||gesture)throw new InvalidOperationException("Let the current stroke finish before refreshing the texture.");
            ClearPaintCutouts();
            Material source=SourceMaterial();
            if(mode==ClothingMaskMode)
            {
                var binding=ResolveClothingMask();
                if(binding==null || activeMaskBinding==null || binding.Key!=activeMaskBinding.Key)
                    throw new InvalidOperationException("The garment no longer uses the same color mask. Choose its current painting target again.");
                Texture mask=binding.RefreshMask();
                if(!mask && binding.IsMaterialMask && binding.CanEdit)
                { Message("No color mask is assigned. Your working mask and its layers were kept."); return; }
                if(MaskAliasesDiverged(document,target,slot,source,binding))
                    throw new InvalidOperationException("These materials no longer share one Color mask. Your layers were kept.");
                if(MultiMeshPainting)CheckMultiRefreshShared(mask);
                var sourcePixels=ReplacementBase(document,mask);
                if(sourcePixels!=null)document.RefreshBase(sourcePixels);
                bool refreshedGroup=MultiMeshPainting && AdoptMultiRefresh(mask);
                DestroyTextures();document.DirtyAll();CaptureSurface();Upload();
                if(MultiMeshPainting)FinishMultiRefresh(refreshedGroup); // By Claude (0.50.124)
                Message("Refreshed the garment's assigned color mask. Your painting layers were kept.");
                return;
            }
            Texture input=AssignedPaintTexture(source,document.Property);
            if(!input){Message("No image is assigned to "+document.Property+". Your current working texture and layers were kept.");return;}
            if(MultiMeshPainting)CheckMultiRefreshShared(input); // By Claude (0.50.124)
            Texture overlay=source.HasProperty("_overtex1")?source.GetTexture("_overtex1"):null;
            if(document.Companion!=null&&!overlay)throw new InvalidOperationException("The linked overtex1 image is no longer assigned. Restore it or save and close these edits first. Neither source image was replaced.");
            // Validate the mapping before replacing either immutable base.
            TexturePaintSurface refreshedOverlay=null;Material mapping=source;
            bool refreshLinked=mode==0&&overlay&&(document.Companion!=null||(paintOvertex1&&!mainTransparency));
            if(refreshLinked)refreshedOverlay=TexturePaintMaterialMapping.CreateOverlaySurface(target,slot,mapping,
                document.Companion!=null?document.Companion.Width:overlay.width,document.Companion!=null?document.Companion.Height:overlay.height);
            byte[] pixels;
            if (document.HasSeparatedSkinBase)
            {
                int part = SkinPart(target, slot);
                if (part == 0 || SkinMainIsReplaced(part))
                {
                    Message("Kept the separated skin base. The current material has its own Main texture.");
                    return;
                }
                byte[] underOnly, full, overOnly;
                CaptureSkinLayerStages(part, document.AtlasBaseWidth, document.AtlasBaseHeight, false, false,
                    out pixels, out underOnly, out full, out overOnly);
                if (document.AtlasExpanded) pixels = document.AtlasReplacementBase(pixels);
            }
            else pixels = ReplacementBase(document, input);
            byte[] overlayPixels=!refreshLinked?null:document.Companion!=null?ReplacementBase(document.Companion,overlay):ReadPaintPixels(overlay);
            if(mode==0&&overlayPixels!=null&&document.Companion==null)
            {
                EnsureDocumentBudget(overlay.width,overlay.height,false);
                var prepared=new TexturePaintDocument(overlay.width,overlay.height,overlayPixels,document.Identity,"_overtex1",true);
                prepared.Layers.Clear();foreach(var layer in document.Layers)prepared.Layers.Add(layer.EmptyCompanion());
                prepared.FillOriginalPartners();
                prepared.ActiveLayer=document.ActiveLayer;document.AttachCompanion(prepared);overlayPixels=null;
            }
            if (pixels!=null) document.RefreshBase(pixels);
            if (overlayPixels!=null && document.Companion!=null)
                document.Companion.RefreshBase(overlayPixels);
            if(mode==0)foreach(var entry in documents.Values)if(entry.Document==document){entry.MainSource=input;break;}
            bool group=MultiMeshPainting && AdoptMultiRefresh(input); // By Claude (0.50.124)
            companionSurface=null;companionCache=null;DestroyTextures();document.DirtyAll();Upload();CaptureSurface();companionSurface=refreshedOverlay;
            if(MultiMeshPainting)FinishMultiRefresh(group);
            if(refreshedOverlay!=null){companionStatus="Main color painting also paints overtex1; saving edits keeps both, and PNG export creates both images.";}
            Message("Refreshed the assigned source texture"+(group && scopeSharers.Count>0?" on every checked mesh that shares it":"")+". Your painting layers were kept.");
        }
    }
}
