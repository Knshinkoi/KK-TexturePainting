using System;
using System.Collections.Generic;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class OtherProjectItem
        {
            internal string Key, Name, Category;
            internal int AccessorySlot=-1;
            internal readonly List<WorkTexture> Open = new List<WorkTexture>();
            internal readonly List<TextureProjectEntry> SavedOnly = new List<TextureProjectEntry>();
        }

        private readonly List<OtherProjectItem> otherProjectItems = new List<OtherProjectItem>();
        private long otherInventoryVersion = -1;
        private Guid otherSavedRevision;

        private static OtherProjectItem FindOrAddOtherItem(Dictionary<string,OtherProjectItem> items, TextureProjectEntry entry)
        {
            // A repeated accessory can occupy two slots. A character part can have
            // the same asset name on two cards. Display names may be translated.
            string key = entry.GarmentGroupKey;
            OtherProjectItem item;
            if (!items.TryGetValue(key, out item))
            {
                item = new OtherProjectItem { Key = key, Name = entry.Garment, Category = OtherWorkCategory(entry), AccessorySlot=entry.IsAccessory?entry.ItemSlot:-1 };
                items.Add(key,item);
            }
            return item;
        }

        private static void RememberAccessoryGroup(Dictionary<string,HashSet<string>> known,TextureProjectEntry info)
        {
            if(!info.IsAccessory)return;
            HashSet<string> groups;
            if(!known.TryGetValue(info.ItemKey,out groups))known.Add(info.ItemKey,groups=new HashSet<string>());
            groups.Add(info.GarmentGroupKey);
        }

        private static bool OtherItemMissing(TextureProjectEntry info,Dictionary<string,HashSet<int>> equipped,
            Dictionary<string,HashSet<string>> known,HashSet<string> bound)
        {
            if(info.IsCharacter || bound.Contains(info.GarmentGroupKey))return false;
            HashSet<int> slots;
            if(!equipped.TryGetValue(info.ItemKey,out slots))return true;
            if(!info.IsAccessory || slots.Contains(info.ItemSlot))return false;
            // A sole saved copy can follow one matching equipped accessory to a different slot.
            return slots.Count!=1 || known[info.ItemKey].Count!=1;
        }

        private static void RememberEquippedItem(Dictionary<string,HashSet<int>> equipped,ProjectItem owner)
        {
            if(owner==null || owner.Character || owner.Key==null)return;
            HashSet<int> slots;
            if(!equipped.TryGetValue(owner.Key,out slots))equipped.Add(owner.Key,slots=new HashSet<int>());
            slots.Add(owner.Slot);
        }

        private void RefreshOtherProjectItems()
        {
            var open = OtherWorkTextures();
            if (otherInventoryVersion == workGarmentRevision && otherSavedRevision == activeProject.Revision) return;
            var items = new Dictionary<string,OtherProjectItem>(StringComparer.Ordinal);
            otherProjectItems.Clear();
            // An equipped item might have zero currently available meshes. Its catalog
            // identity still belongs to the equipped browser, including hidden objects.
            var equipped=new Dictionary<string,HashSet<int>>(StringComparer.Ordinal);
            if (studioOwner != null) RememberEquippedItem(equipped, studioOwner);
            if(character)
            {
                if(character.objClothes!=null)foreach(var root in character.objClothes)
                    if(root)RememberEquippedItem(equipped,ProjectOwnerAt(root.transform));
                if(character.objParts!=null)foreach(var root in character.objParts)
                    if(root)RememberEquippedItem(equipped,ProjectOwnerAt(root.transform));
                int slot=0;
                foreach(var root in KKAPI.Maker.AccessoriesApi.GetAccessoryObjects(character))
                {
                    if(root)RememberEquippedItem(equipped,MakeProjectItem(root.transform,slot,character.infoAccessory,"accessory",false));
                    slot++;
                }
            }
            var groupsByAsset=new Dictionary<string,HashSet<string>>(StringComparer.Ordinal);
            foreach(var loaded in namedTextures.Values)RememberAccessoryGroup(groupsByAsset,loaded.Info);
            foreach(var saved in activeProject.Entries)RememberAccessoryGroup(groupsByAsset,saved);
            var bound=new HashSet<string>(StringComparer.Ordinal);
            foreach(var row in open)if(row.Equipped)bound.Add(namedTextures[row.Key].Info.GarmentGroupKey);
            foreach (var row in open)
            {
                var record=namedTextures[row.Key];
                var info=record.Info;
                if(!OtherItemMissing(info,equipped,groupsByAsset,bound))continue;
                // The initial empty layer exists even when the user only browsed the slot.
                if(!HasMeaningfulTextureEdit(record))continue;
                var item = FindOrAddOtherItem(items,info);
                item.Open.Add(row);

            }
            // Loaded rows already belong to one of the two strips, including
            // hidden clothing variants and targets sharing a document.
            foreach (var saved in activeProject.Entries)
            {
                if (!namedTextures.ContainsKey(saved.Key) && !removedEmptyKeys.Contains(saved.Key) && OtherItemMissing(saved,equipped,groupsByAsset,bound)) FindOrAddOtherItem(items,saved).SavedOnly.Add(saved);
            }
            foreach (var item in items.Values)
            {
                item.SavedOnly.Sort(delegate(TextureProjectEntry a, TextureProjectEntry b)
                {
                    int result = StringComparer.OrdinalIgnoreCase.Compare(a.Mesh,b.Mesh);
                    if (result == 0) result = a.Slot.CompareTo(b.Slot);
                    if (result == 0) result = StringComparer.OrdinalIgnoreCase.Compare(a.TextureLabel,b.TextureLabel);
                    return result != 0 ? result : StringComparer.Ordinal.Compare(a.Key,b.Key);
                });
                otherProjectItems.Add(item);
            }
            otherProjectItems.Sort(delegate(OtherProjectItem a, OtherProjectItem b)
            {
                int slotOrder=a.AccessorySlot.CompareTo(b.AccessorySlot);
                if(slotOrder!=0)return slotOrder;
                int result = StringComparer.OrdinalIgnoreCase.Compare(a.Name,b.Name);
                return result != 0 ? result : StringComparer.Ordinal.Compare(a.Key,b.Key);
            });
            otherInventoryVersion = workGarmentRevision;
            otherSavedRevision = activeProject.Revision;
        }
    }
}
