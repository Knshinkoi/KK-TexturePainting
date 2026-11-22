using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private readonly List<WorkGarment> characterPartItems=new List<WorkGarment>();
        private long characterPartRevision=-1;

        // Only build this index when its browser is opened. Use the same material
        // slots and edit records as the wardrobe so either route opens the same layers.
        private void RefreshCharacterPartItems()
        {
            var other=OtherWorkTextures();
            if(characterPartRevision==workGarmentRevision)return;
            characterPartItems.Clear();
            var byOwner=new Dictionary<Transform,WorkGarment>();
            var byRenderer=new Dictionary<Renderer,WorkGarment>();
            foreach(var t in targets)
            {
                var r=t.Renderer;
                if(!r || workRendererSlots.ContainsKey(r))continue;
                var owner=ProjectOwner(r);
                if(owner==null || !owner.Root)continue;
                if(owner.Accessory && owner.Key!=null && owner.Key.StartsWith("accessory:catalog:120:",StringComparison.Ordinal))continue;
                WorkGarment item;
                if(!byOwner.TryGetValue(owner.Root,out item))
                {
                    string category=owner.Accessory?"Accessory":
                        owner.Key!=null && owner.Key.StartsWith("hair:",StringComparison.Ordinal)?"Hair":
                        owner.Key=="character:Face"?"Face":owner.Key=="character:Body"?"Body":"Other";
                    string display=owner.Accessory && owner.Name==owner.Root.name && string.IsNullOrEmpty(owner.Key)
                        ? "Accessory" : ProjectLabels.Display(owner.Name);
                    item=new WorkGarment{Key="part:"+owner.Root.GetInstanceID(),Name=display,
                        Category=category,Slot=-1,AccessorySlot=owner.Accessory?owner.Slot:-1,
                        AccessoryRoot=owner.Accessory?owner.Root:null};
                    byOwner.Add(owner.Root,item);
                }
                AddWorkMaterials(item,r,EquippedClothingSlot(r));
                byRenderer.Add(r,item);
            }
            foreach(var item in byOwner.Values)if(item.Targets.Count>0)characterPartItems.Add(item);
            characterPartItems.Sort(delegate(WorkGarment a, WorkGarment b)
            {
                int order=StringComparer.OrdinalIgnoreCase.Compare(a.Category,b.Category);
                if(order==0 && a.AccessorySlot>=0)order=a.AccessorySlot.CompareTo(b.AccessorySlot);
                if(order==0)order=StringComparer.OrdinalIgnoreCase.Compare(a.Name,b.Name);
                return order==0?StringComparer.Ordinal.Compare(a.Key,b.Key):order;
            });
            foreach(var row in other)
            {
                WorkGarment item;
                if(row.Equipped && row.Renderer && byRenderer.TryGetValue(row.Renderer,out item))item.Textures.Add(row);
            }
            characterPartRevision=workGarmentRevision;
        }

        private static bool PartMatchesSearch(string displayName,WorkGarment item,string search)
        {
            if(displayName.IndexOf(search,StringComparison.OrdinalIgnoreCase)>=0)return true;
            foreach(var material in item.Targets)
                if(material.Mesh.IndexOf(search,StringComparison.OrdinalIgnoreCase)>=0 ||
                    material.Material.IndexOf(search,StringComparison.OrdinalIgnoreCase)>=0)return true;
            return false;
        }
    }
}
