using System;
using System.Collections.Generic;
using System.Diagnostics;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        // Each non-primary texture has a single private preview, even when
        // several slots use it with different UV offsets or scales.
        private sealed class MultiPaintImage
        {
            internal Texture2D Texture;
            internal readonly List<int> Tiles=new List<int>();
            internal int NextTile;
        }
        private readonly Dictionary<TexturePaintDocument,MultiPaintImage> multiImages=new Dictionary<TexturePaintDocument,MultiPaintImage>();
        private readonly Stopwatch multiUploadClock=new Stopwatch();
        private float nextMultiUpload,nextMultiTargetValidation;

        private long MultiPreviewBytes()
        {
            long bytes=0;
            foreach(var pair in multiImages)bytes+=(long)pair.Key.Width*pair.Key.Height*8;
            return bytes + SharedPaddedPreviewBytes() + multiMaskPreviewBytes;
        }

        private bool ActiveMultiTargetsCurrent()
        {
            // During queued work, check immediately rather than painting into a
            // replacement or a mesh that was hidden when the gesture started.
            if(!multiHistory.IsOpen && Time.realtimeSinceStartup<nextMultiTargetValidation)return true;
            nextMultiTargetValidation=Time.realtimeSinceStartup+.2f;
            AdoptCopiedMultiMaterials(); // By Claude (0.43.12): a copy made by the game is not a changed target
            foreach(var item in multiTargets)
                if(!MultiTargetCurrent(item) || (multiHistory.IsOpen && item.Visible!=item.VisibleAtStrokeStart))return false;
            return true;
        }

        private Texture PreviewForTarget(MultiPaintTarget item)
        {
            if(item.Document==document)
                return GpuPreviewCurrent(gpuMain) ? (Texture)gpuMain.Preview : paintedTexture;
            var gpu = ExtraGpuPreview(item.Document);
            if (gpu) return gpu;
            MultiPaintImage image;
            if(!multiImages.TryGetValue(item.Document,out image))
            {
                var working=item.Document;
                EnsureWorkspaceGrowth((long)working.Width*working.Height*8);
                image=new MultiPaintImage();
                multiImages.Add(working,image);
                image.Texture=new Texture2D(working.Width,working.Height,TextureFormat.RGBA32,false,false);
                image.Texture.name="CF private multi-mesh paint preview";image.Texture.hideFlags=HideFlags.HideAndDontSave;
                if(item.Source){image.Texture.wrapMode=item.Source.wrapMode;image.Texture.filterMode=item.Source.filterMode;}
                image.Texture.LoadRawTextureData(working.Composite);image.Texture.Apply(false,false);
            }
            return image.Texture;
        }

        private Texture ExtraGpuPreview(TexturePaintDocument working)
        {
            GpuPaintTarget extra;
            return multiGpuExtras.TryGetValue(working, out extra) && extra.Ready && extra.Preview &&
                (extra.Revision == working.GpuRevision || (gpuStroke && multiGpuStrokeTargets.Contains(extra)))
                ? extra.Preview : null;
        }

        private void UpdateMultiPreviews()
        {
            if(!active || !enabled || !previewEnabled || originalShown)
            { ReleaseMultiPreviews();return; }
            if(!textureGeometryReady)return;
            BindVisibleMultiPreviews();
            if (!exportPadding || !PaintAcrossCheckedMeshes) ReleaseSharedPaddedPreviews();
            UploadMultiPreviewChanges();
        }

        private void BindVisibleMultiPreviews()
        {
            if(!previewMaterial && paintedTexture && UsesFocusedPreview(FindMultiTarget(target,slot)))ApplyPreview();
            foreach(var item in multiTargets)
            {
                if (!item.Visible) continue;
                bool focused = UsesFocusedPreview(item);
                if (item.Mask != null)
                {
                    // The focused slot is painted through ApplyPreview/ApplyGpuPreview,
                    // including the generator, direct masks and temporary placements.
                    if (focused) continue;
                    if (!item.Mask.CanPreview(item.Original) || (!item.Mask.IsMaterialMask && !item.Mask.Base))
                    {
                        if (item.Preview && item.BoundPreview)
                        {
                            string property = MultiDisplayProperty(item);
                            BindDisplayTexture(item.Preview, property, item.Original && item.Original.HasProperty(property) ? item.Original.GetTexture(property) : null);
                            item.BoundPreview = null;
                        }
                        continue;
                    }
                }
                if (focused && (!previewMaterial || item.Document != document || mode != multiMode ||
                    !previewMaterial.HasProperty(item.Property))) continue;
                var texture = PreviewForTarget(item);
                if (!texture) continue;
                bool wasPadded = focused && IsSharedPaddedPreview(previewMaterial.GetTexture(item.Property));
                var model = SharedPaddedModelImage(item, texture);
                model = PlacementReferenceSource(item.Document, model);
                if (focused)
                {
                    if (model != texture || wasPadded)
                        BindDisplayTexture(previewMaterial, item.Property, model);
                    continue;
                }
                texture=model; // By Claude (0.50.111): the other checked meshes on the placed texture show the image too
                if(!item.Preview)
                {
                    ReleaseReferenceSlot(item.Renderer,item.Slot);
                    var materials=item.Renderer.sharedMaterials;
                    if(item.Slot>=materials.Length || materials[item.Slot]!=item.Original)
                        throw new InvalidOperationException("A selected material changed. Recheck the target list.");
                    item.Preview=new Material(item.Original);
                    item.Preview.name=item.Original.name+" [CF temporary paint preview]";
                    item.Preview.hideFlags=HideFlags.HideAndDontSave;
                    BeginPreviewSource(item.Original,item.Preview);
                    materials[item.Slot]=item.Preview;item.Renderer.sharedMaterials=materials;
                }
                if (item.Mask != null)
                {
                    texture = PlacementReferenceSource(item.Document, texture);
                    if (!item.Mask.IsMaterialMask) texture = MultiGeneratedMaskImage(item, texture);
                }
                BindDisplayTexture(item.Preview,MultiDisplayProperty(item),texture);item.BoundPreview=texture;
            }
        }

        private void UploadMultiPreviewChanges()
        {
            if(Time.realtimeSinceStartup<nextMultiUpload)return;
            nextMultiUpload=Time.realtimeSinceStartup+1f/30f;
            multiUploadClock.Reset();multiUploadClock.Start();
            foreach(var pair in multiImages)
            {
                var working=pair.Key;var image=pair.Value;
                if(image.NextTile==image.Tiles.Count && working.HasDirty)
                {working.TakeDirtyTiles(image.Tiles);image.NextTile=0;}
                int start=image.NextTile;
                while(image.NextTile<image.Tiles.Count)
                {
                    int x0,y0,x1,y1;
                    working.GetTileBounds(image.Tiles[image.NextTile++],out x0,out y0,out x1,out y1);
                    working.RecomposeRegion(x0,y0,x1,y1);
                    UpdateRawCpuChannelRegion(working, x0, y0, x1, y1);
                    int length=(x1-x0)*(y1-y0);
                    Color32[] band;
                    if(!uploadBuffers.TryGetValue(length,out band))uploadBuffers[length]=band=new Color32[length];
                    int n=0;byte[] bytes=working.Composite;
                    for(int y=y0;y<y1;y++)for(int x=x0;x<x1;x++)
                    {
                        int at=(y*working.Width+x)*4;
                        band[n++]=new Color32(bytes[at],bytes[at+1],bytes[at+2],bytes[at+3]);
                    }
                    image.Texture.SetPixels32(x0,y0,x1-x0,y1-y0,band);
                    if(multiUploadClock.ElapsedMilliseconds>=3)break;
                }
                if(start!=image.NextTile)
                {
                    image.Texture.Apply(false,false);
                    if (working.Property == ClothingMaskProperty) DirtyMultiClothingMask(working);
                }
            }
        }

        // By Claude (0.43.12): the game customizes clothes through renderer.material. When a
        // checked mesh shows our temporary preview, Unity answers that call by copying the
        // preview, and the copy becomes the mesh's own material. 0.43.11 put a fresh preview on
        // top of that copy, but the next call copied it again, so the preview kept reloading.
        // Now the copy itself becomes our preview. Unity hands the same copy back next time, so
        // no further copies are made, and the real material underneath never changes.
        private readonly Dictionary<Renderer,int> adoptedMaterialCopies=new Dictionary<Renderer,int>();
        private float adoptedMaterialWindow;

        private void AdoptCopiedMultiMaterials()
        {
            if(!MultiMeshPainting || multiTargets.Count==0)return;
            if(Time.realtimeSinceStartup-adoptedMaterialWindow>10f){adoptedMaterialWindow=Time.realtimeSinceStartup;adoptedMaterialCopies.Clear();}
            // The mesh shown in the 2D view uses the single-mesh preview.
            if(previewMaterial && previewRenderer && originalMaterial)
            {
                var slots=previewRenderer.sharedMaterials;
                var copied=previewSlot<slots.Length?slots[previewSlot]:null;
                if(FindMultiTarget(previewRenderer,previewSlot)!=null && IsCopyOf(copied,previewMaterial,originalMaterial) &&
                    AllowCopyAdoption(previewRenderer))
                    previewMaterial=TakeOverPreviewCopy(previewMaterial,copied,originalMaterial,previewRenderer);
            }
            foreach(var item in multiTargets)
            {
                if(!item.Preview || !item.Renderer || !item.Original)continue;
                var materials=item.Renderer.sharedMaterials;
                var copy=item.Slot<materials.Length?materials[item.Slot]:null;
                if(!IsCopyOf(copy,item.Preview,item.Original) || !AllowCopyAdoption(item.Renderer))continue;
                item.Preview=TakeOverPreviewCopy(item.Preview,copy,item.Original,item.Renderer);
            }
        }

        // Only a copy Unity made from our own preview carries its name plus " (Instance)".
        private static bool IsCopyOf(Material copy,Material preview,Material original)
        { return copy && copy!=preview && copy!=original && copy.name==preview.name+" (Instance)"; }

        private Material TakeOverPreviewCopy(Material preview,Material copy,Material original,Renderer renderer)
        {
            // The copy already shows our painting images; watch it instead of the old preview.
            EndPreviewSource(preview);
            copy.name=preview.name;
            BeginPreviewSource(original,copy);
            // Retire the old preview the same way as when painting stops.
            preview.shader=original.shader;preview.CopyPropertiesFromMaterial(original);preview.name=original.name;
            RetirePreviewMaterial(preview,renderer);
            return copy;
        }

        private bool AllowCopyAdoption(Renderer renderer)
        {
            int count;adoptedMaterialCopies.TryGetValue(renderer,out count);
            if(count>=5)return false; // Keeps happening: let the normal safety check stop editing.
            adoptedMaterialCopies[renderer]=count+1;
            MaterialLog.LogInfo("The game made its own copy of the preview on "+renderer.name+"; painting continues on that copy."+
                (count+1>=5?" It was copied 5 times in 10 seconds; editing will stop if it happens again.":""));
            return true;
        }

        private void ReleaseMultiPreviews()
        {
            Material[] loaded=null;
            foreach(var item in multiTargets)
            {
                if(!item.Preview)continue;
                RepairReplacedMaterial(item.Renderer,item.Slot,item.Preview);EndPreviewSource(item.Preview);
                ReleaseReferenceSlot(item.Renderer,item.Slot);
                Material owned=item.Preview;
                if(item.Renderer)
                {
                    var materials=item.Renderer.sharedMaterials;
                    if(item.Slot<materials.Length && materials[item.Slot]==owned)
                    {materials[item.Slot]=item.Original;item.Renderer.sharedMaterials=materials;}
                }
                // Clean any copy made by a material editor while previewing.
                if(item.Original && item.BoundPreview)
                {
                    if(loaded==null)loaded=Resources.FindObjectsOfTypeAll<Material>();
                    MultiPaintImage cpu;multiImages.TryGetValue(item.Document,out cpu);
                    GpuPaintTarget gpu;
                    if(item.Document==document)gpu=gpuMain;else multiGpuExtras.TryGetValue(item.Document,out gpu);
                    var cpuTexture=item.Document==document?paintedTexture:cpu!=null?cpu.Texture:null;
                    string property = MultiDisplayProperty(item);
                    foreach(var material in loaded)
                    {
                        if(!material || material==item.Original || material==previewMaterial || !material.HasProperty(property))continue;
                        var current=material.GetTexture(property);
                        if(current && (current==item.BoundPreview || current==cpuTexture || (gpu!=null && current==gpu.Preview)))
                            material.SetTexture(property,item.Original.GetTexture(property));
                    }
                }
                if(item.Original)
                {owned.shader=item.Original.shader;owned.CopyPropertiesFromMaterial(item.Original);owned.name=item.Original.name;}
                RetirePreviewMaterial(owned,item.Renderer);
                item.Preview=null;item.BoundPreview=null;
            }
            foreach(var pair in multiImages)
            {
                // Preserve detached dirty tiles for export or reopening.
                if(pair.Value.NextTile<pair.Value.Tiles.Count)pair.Key.DirtyAll();
                if(pair.Value.Texture)UnityEngine.Object.Destroy(pair.Value.Texture);
            }
            multiImages.Clear();
            foreach (var preview in multiMaskPreviews.Values) ReleaseMultiMaskImage(preview, ref loaded);
            multiMaskPreviews.Clear();
            ReleaseSharedPaddedPreviews();
        }
    }
}
