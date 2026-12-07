using System;
using System.Collections.Generic;
using ExtensibleSaveFormat;
using UnityEngine;

namespace ClothingFitPreview
{
    public sealed partial class ClothingUvController
    {
        // Snapshot sparse card data, never geometry. A private renderer copy can
        // be unloaded between outfits. It is not the session baseline.
        private readonly Dictionary<int, PluginData> loadedOutfits = new Dictionary<int, PluginData>();
        private readonly Dictionary<CharacterUvPart, PluginData> loadedParts = new Dictionary<CharacterUvPart, PluginData>();
        internal int LoadedGeneration { get; private set; }

        internal static PluginData CopyLoadedPatches(PluginData saved)
        {
            if (saved == null) return null;
            var copy = new PluginData { version = saved.version };
            foreach (var item in saved.data)
            {
                var bytes = item.Value as byte[];
                if (bytes != null) copy.data[item.Key] = (byte[])bytes.Clone();
            }
            return copy;
        }

        private void SnapshotLoadedCard()
        {
            loadedOutfits.Clear();
            loadedParts.Clear();
            LoadedGeneration++;
            if (!ChaControl || ChaControl.chaFile == null) return;
            RememberLoadedPart(CharacterUvPart.Body, GetBodyExtData());
            RememberLoadedPart(CharacterUvPart.Face, GetFaceExtData());
            RememberLoadedPart(CharacterUvPart.Hair, GetHairExtData()); // By Claude (0.50.162)
            if (ChaControl.chaFile.coordinate == null) return;
            for (int i=0;i<ChaControl.chaFile.coordinate.Length;i++)
            {
                if (ChaControl.chaFile.coordinate[i] != null)
                    RememberLoadedOutfit(i, GetClothesExtData(i));
            }
        }

        private void RememberLoadedOutfit(int outfit, PluginData data)
        {
            if (!loadedOutfits.ContainsKey(outfit))
                loadedOutfits.Add(outfit,CopyLoadedPatches(data));
        }

        private void RememberLoadedPart(CharacterUvPart part, PluginData data)
        {
            if (!loadedParts.ContainsKey(part)) loadedParts.Add(part, CopyLoadedPatches(data));
        }

        internal Vector2[] LoadedLayout(Renderer renderer, int channel)
        {
            string issue;
            if (!CanEdit(ChaControl,renderer,out issue)) throw new InvalidOperationException(issue);
            CharacterUvPart characterPart = PartOf(ChaControl,renderer);
            if (characterPart != CharacterUvPart.None) return LoadedPartLayout(renderer,characterPart,channel);
            int outfit = ChaControl.fileStatus.coordinateType;
            // By Claude (0.50.162): clothing and accessories, both saved with the outfit.
            string path = PathFor(renderer,false);
            if (path == null) throw new InvalidOperationException("Wait for the "+PieceName(ChaControl,renderer)+" to finish loading.");
            var visible = MeshForRenderer(renderer);
            Binding owned;
            Mesh source = active.TryGetValue(renderer,out owned) && owned.Copy == visible ? owned.Source : visible;
            string key = path+PaintingMeshIdentity.Topology(source)+"|"+channel;
            RememberLoadedOutfit(outfit, GetClothesExtData(-1));
            var loaded = loadedOutfits[outfit];
            if (loaded != null && loaded.version != Format)
                throw new InvalidOperationException("This saved UV layout uses a different version.");
            Vector2[] values = channel == 0 ? source.uv : source.uv2;
            if (!ClothingUvPatch.TryLoadedLayout(values,WorkingPatch(key),Patch(loaded,key),out values))
                throw new InvalidOperationException("This "+(IsAccessoryPiece(ChaControl,renderer)?"accessory":"garment")+" no longer matches the UV layout in the loaded card.");
            return values;
        }

        private Vector2[] LoadedPartLayout(Renderer renderer, CharacterUvPart part, int channel)
        {
            Mesh source = SourceForEdit(renderer);
            string path = PartRendererKey(ChaControl,renderer,part);
            if (path == null) throw new InvalidOperationException("Wait for the "+PieceName(ChaControl,renderer)+" to finish loading.");
            string key = path+PaintingMeshIdentity.Topology(source)+"|"+channel;
            RememberLoadedPart(part, GetPartData(part));
            var loaded = loadedParts[part];
            if (loaded != null && loaded.version != Format)
                throw new InvalidOperationException("This saved UV layout uses a different version.");
            Vector2[] values = channel == 0 ? source.uv : source.uv2;
            if (!ClothingUvPatch.TryLoadedLayout(values,WorkingPatch(key),Patch(loaded,key),out values))
                throw new InvalidOperationException("This "+PieceName(ChaControl,renderer)+" no longer matches the UV layout in the loaded card.");
            return values;
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private Vector2[] resetForPositions, loadedUvPositions;
        private bool resetDiffers;
        private int resetGeneration, resetOutfit;

        private bool CanResetLoadedUvs()
        {
            if (!UvEditing || !UvTargetCurrent()) return false;
            var controller = character.GetComponent<ClothingUvController>();
            if (!controller) return false;
            int outfit=character.fileStatus.coordinateType;
            if (resetForPositions == uvPositions && resetGeneration == controller.LoadedGeneration && resetOutfit == outfit)
                return resetDiffers || (loadedUvPositions != null && loadedUvPositions.Length == uvPositions.Length && HasUvResetBackup());
            resetForPositions=uvPositions;
            resetGeneration=controller.LoadedGeneration;
            resetOutfit=outfit;
            loadedUvPositions=null;resetDiffers=false;
            try { loadedUvPositions=LoadedUvParts(controller); }
            catch (InvalidOperationException ex) { Message(ex.Message); return false; }
            if (loadedUvPositions.Length != uvPositions.Length) return false;
            for(int i=0;i<uvPositions.Length;i++)
                if (!ClothingUvPatch.Equal(loadedUvPositions[i],uvPositions[i])) {resetDiffers=true;break;}
            return resetDiffers || HasUvResetBackup();
        }

        private void AskResetLoadedUvs()
        {
            if (!CanResetLoadedUvs()) return;
            var before = uvPositions;
            var loaded = loadedUvPositions;
            bool body = ClothingUvController.PartOf(character,target) != CharacterUvPart.None;
            bool expanded = uvEditChannel == 0 && document != null && document.AtlasExpanded;
            bool restoreTextures = HasUvResetBackup();
            RequestConfirmation("Restore the "+(uvEditChannel==0?"Primary":"Secondary")+" UVs for "+UvEditMeshNames()+
                (body?" on this character":" in this outfit")+" to the layout from the loaded card? This resets every island of "+(uvParts.Count>1?"these meshes":"this mesh")+ (restoreTextures ? ". Affected textures and layers will return to their state before the first backed-up UV copy or move. Linked mesh layouts will reset with them. Undo UV brings back the layout, copied pixels and later paint." : expanded ? ". This older atlas has no pre-expansion backup. Reset only the UVs and keep the expanded texture?" : ". There is no saved UV texture backup for this layout. The texture will keep its current pixels."),
                delegate {
                    if (before == uvPositions && CanResetLoadedUvs() && loaded == loadedUvPositions)
                    {
                        if (restoreTextures || HasUvResetBackup()) Attempt(delegate { ResetRoomTextures(); });
                        else ApplyUvEdit((Vector2[])loaded.Clone());
                    }
                },true);
        }
    }
}
