using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.36.0). The source watch notices a different image object in a
    // material slot. Garment Main textures are different: the game creates one
    // render texture per clothing part and repaints new colors and patterns into
    // that same object, so its identity never changes. Track the generator's
    // inputs instead; this costs a few property reads per check and no readback.
    internal sealed partial class TexturePaintingPanel
    {
        private const BindingFlags GeneratorFields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static readonly FieldInfo GeneratorMaterialField = typeof(CustomTextureCreate).GetField("matCreate", GeneratorFields);
        private static readonly FieldInfo GeneratorMainField = typeof(CustomTextureCreate).GetField("texMain", GeneratorFields);
        private string resizedNote;

        private PaintSourceState ReadPaintSource(Material material,string property,Texture input,bool hasSlot)
        {
            var state=PaintSourceState.Read(material,property,input,hasSlot);
            state.GeneratorState=SourceGeneratorState(property,input);
            return state;
        }

        // Zero when the image is not a live garment generator output.
        private int SourceGeneratorState(string property,Texture input)
        {
            if(property!="_MainTex" || !(input is RenderTexture) || !character || GeneratorMaterialField==null)return 0;
            var generator=FindClothesGenerator(input);
            if(generator==null || !generator.CreateInitEnd)return 0;
            var creator=GeneratorMaterialField.GetValue(generator) as Material;
            if(!creator)return 0;
            var main=GeneratorMainField==null?null:GeneratorMainField.GetValue(generator) as Texture;
            return unchecked(GeneratorStateStamp(creator,main)*2+1);
        }

        private CustomTextureCreate FindClothesGenerator(Texture output)
        {
            var tables=new[]{character.ctCreateClothes,character.ctCreateClothesSub};
            foreach(var table in tables)
            {
                if(table==null)continue;
                foreach(CustomTextureCreate generator in table)
                    if(generator!=null && generator.GetCreateTexture()==output)return generator;
            }
            return null;
        }

        // A material slot now holds an image of another size. Follow it: the base is
        // replaced and existing layers are resampled, as one Undo step.
        private void AdoptReplacementSize(TexturePaintDocument doc,Texture texture,byte[] pixels)
        {
            long growth=8L*((long)texture.width*texture.height-(long)doc.Width*doc.Height);
            if(growth>0 && WorkspaceBytes(true)+growth>WorkspacePixelBudget)
                throw new InvalidOperationException("The assigned "+doc.Property+" is now "+texture.width+" × "+texture.height+
                    " pixels, which exceeds the painting workspace pixel limit. Your layers were kept. Save and close another texture edit, then choose this target again.");
            doc.AdoptBase(texture.width,texture.height,pixels);
        }
    }

    internal sealed partial class TexturePaintDocument
    {
        // By Claude (0.36.0). Replace the base with an image of any size. Layers are
        // resampled with the same filter as the ×2 / ½ controls; Undo restores both.
        internal void AdoptBase(int width,int height,byte[] pixels)
        {
            if(width<1 || height<1 || width>4096 || height>4096 || pixels==null || pixels.LongLength!=(long)width*height*4)
                throw new InvalidOperationException("The replacement image size is not supported (maximum 4096 × 4096). Your layers were kept.");
            EndStroke(); CommitOpacity(); SyncCompanion();
            bool sameSize=width==Width && height==Height;
            long estimate=(long)width*height*(ColorSelectionMask==null?8:9);
            if (UvBaseCoverage != null) estimate += (long)width * height * 4 + (width * height + 7) / 8;
            long newTiles=(long)((width+TileSize-1)/TileSize)*((height+TileSize-1)/TileSize);
            if(!sameSize)foreach(var layer in Layers)estimate+=(layer.IsOriginal?newTiles:ResizedTileKeys(layer,width,height).Count)*TileBytes;
            CheckOperationMemory(estimate);
            byte[] nextCoverage = ResizeUvBaseCoverage(width, height);
            if (nextCoverage != null)
                pixels = sameSize ? PreserveUvBase(pixels) : ResizeBase(width, height, (byte[])pixels.Clone(), nextCoverage);
            var change=new Change {
                OldLayers=CopyLayers(), NewLayers=new List<TexturePaintLayer>(), OldActive=ActiveLayer, NewActive=ActiveLayer,
                OldResolution=new ResolutionState { Width=Width, Height=Height, Original=Original, Selection=ColorSelectionMask, UvBaseCoverage=UvBaseCoverage, AtlasX=atlasX, AtlasY=atlasY, AtlasRepeats=atlasRepeats },
                NewResolution=new ResolutionState { Width=width, Height=height, Original=pixels, Selection=ResizeColorSelection(width,height), UvBaseCoverage=nextCoverage, AtlasX=atlasX, AtlasY=atlasY, AtlasRepeats=atlasRepeats }
            };
            // An untouched Original texture layer is rebuilt from the new image after
            // installation; an edited one is resampled like any other layer.
            var refill=new List<int>();
            for(int i=0;i<Layers.Count;i++)
            {
                var layer=Layers[i];
                if(!sameSize && layer.IsOriginal && OriginalDiffs(layer).Count==0)
                {
                    change.NewLayers.Add(new TexturePaintLayer(layer.Name) { IsOriginal=true, Locked=layer.Locked, Visible=layer.Visible, Opacity=layer.Opacity,Saturation = layer.Saturation, Hue = layer.Hue, LockTransparency = layer.LockTransparency, Brightness = layer.Brightness, Contrast = layer.Contrast, Imported=layer.Imported, Baked=layer.Baked });
                    refill.Add(i);
                }
                else change.NewLayers.Add(sameSize?layer.Copy():ResizeLayer(layer,width,height));
            }
            if(LayerBytes(change.NewLayers)+refill.Count*newTiles*TileBytes>MaxEditableBytes)
                throw new InvalidOperationException("The resized layers would exceed the editable texture size limit. Your layers were kept. Combine visible layers or close unused layers first.");
            change.Bytes=Original.LongLength+pixels.LongLength+LayerBytes(change.OldLayers)+LayerBytes(change.NewLayers)+
                (ColorSelectionMask==null?0:ColorSelectionMask.LongLength+change.NewResolution.Selection.LongLength);
            change.Bytes += UvCoverageHistoryBytes(change);
            var node=new LinkedListNode<Change>(change);
            PrepareResizeInstallation(change)();
            foreach(int i in refill)
            {
                // Fill the Undo snapshot and the live layer with the same tiles.
                var stored=change.NewLayers[i];
                FillOriginalLayer(stored); stored.Differs=new HashSet<int>();
                Layers[i].Tiles.Clear(); foreach(var pair in stored.Tiles)Layers[i].Tiles.Add(pair.Key,pair.Value);
                Layers[i].Differs=new HashSet<int>(); Layers[i].ContentPixels=-1;
            }
            if(refill.Count!=0){ change.Bytes+=refill.Count*newTiles*TileBytes; estimateDirty=true; DirtyAll(); }
            Push(change,node); Modified=true;
        }
    }
}
