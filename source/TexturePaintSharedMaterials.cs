using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.35.0). Several meshes of one item can use the same material.
    // The game customizes clothes through renderer.material, which gives every
    // renderer its own instance of slot 0, so the Material objects differ even
    // when they display one image. Material Editor applies a texture by formatted
    // material name across the whole item, so such meshes really have one slot.
    // A name alone is not proof: unrelated materials may share a generic name.
    // Meshes share one working document only when they belong to the same item,
    // use the same formatted material name and currently show the same image.
    internal sealed partial class TexturePaintingPanel
    {
        private int sharedMeshCount, shownSharedMeshCount;
        private string sharedMeshNames = ""; // By Claude (0.50.172): which meshes share the shown texture

        private static string SharedMaterialName(Material material)
        { return material ? FormattedSendMaterial(material.name.Replace(" [CF temporary paint preview]","")) : ""; }

        // Callers compare the assigned images; this decides whether two material
        // slots are one Material Editor destination on the same equipped item.
        private bool SameMaterialDestination(Renderer a, Material first, Renderer b, Material second)
        {
            if(!a || !b || !first || !second)return false;
            if(a==b && first==second)return true;
            var ownerA=ProjectOwner(a);
            var ownerB=ProjectOwner(b);
            if(ownerA==null || ownerB==null || ownerA.Root!=ownerB.Root)return false;
            if(first==second)return true;
            // Body and face materials are matched by name across the whole character
            // hierarchy, so a same-named body material is not a reliable shared slot.
            if(ownerA.Character && ownerA.Slot<0)return false;
            string name=SharedMaterialName(first);
            return name.Length!=0 && name==SharedMaterialName(second);
        }

        // Returns an open document that already edits this material's image on
        // another mesh of the same item, or null when there is none.
        private DocumentEntry SharedMaterialEntry(Renderer piece,int index,Material material,string property,Texture input)
        {
            if(!ProjectOpen || !PaintRoot || !piece || !material || property==ClothingMaskProperty)return null;
            foreach(var entry in documents.Values)
            {
                var doc=entry.Document;
                var other=entry.Renderer;
                if(doc==null || doc.Property!=property || !other || (other==piece && entry.Slot==index) ||
                    !OwnsPaintTransform(other.transform))continue;
                var otherMaterial=MultiOriginalMaterial(other,entry.Slot);
                if(!otherMaterial || !SameSharedImage(AssignedPaintTexture(otherMaterial,property),input,property))continue; // By Claude (0.50.174)
                if(SameMaterialDestination(piece,material,other,otherMaterial))return entry;
            }
            return null;
        }

        // Records the mesh as another user of the shared document, so project
        // saving, Work badges, the source watch and exports all see both meshes.
        private DocumentEntry AttachSharedMaterial(DocumentEntry sibling,Renderer piece,int index,Material material,string property,string key)
        {
            RegisterProjectTexture(sibling,piece,index,material,property);
            DocumentEntry attached=null;
            foreach(var record in namedTextures.Values)
                if(record.Edit.Renderer==piece && record.Edit.Slot==index && record.Info.Property==property && record.Edit.Document==sibling.Document)
                { attached=record.Edit; record.RuntimeKey=key; break; }
            if(attached==null)
                attached=new DocumentEntry{Document=sibling.Document,Renderer=piece,Slot=index,MainSource=property=="_MainTex"?sibling.MainSource:null};
            multiAliases.Remove(key);
            documents[key]=attached;
            return attached;
        }

        // By Claude (0.38.2): link every other mesh of the item that shows this
        // same image as soon as the texture is opened, instead of waiting until
        // that mesh is opened once. The shared-texture notice, Show other meshes,
        // live previews and saving then see all of them from the start.
        private void AttachUnopenedSiblings(DocumentEntry entry,Material material,string property,Texture input, bool includeEmpty = false)
        {
            if(entry==null || entry.Document==null || !ProjectOpen || !PaintRoot || !target || !material || (!input && !includeEmpty) ||
                property==ClothingMaskProperty || activeMaskBinding!=null)return;
            var owner=ProjectOwner(target);
            if(owner==null || !owner.Root || (owner.Character && owner.Slot<0))return;
            foreach(var other in owner.Root.GetComponentsInChildren<Renderer>(true))
            {
                if(!other || !OwnsPaintTransform(other.transform))continue;
                int count=other.sharedMaterials.Length;
                for(int i=0;i<count;i++)
                {
                    if(other==target && i==slot)continue;
                    string key=other.GetInstanceID()+":"+i+":"+property;
                    if(documents.ContainsKey(key) || (!includeEmpty && multiAliases.ContainsKey(key)))continue;
                    try
                    {
                        Material otherMaterial=MultiOriginalMaterial(other,i);
                        if(!otherMaterial || !otherMaterial.HasProperty(property) || !SameSharedImage(AssignedPaintTexture(otherMaterial,property),input,property))continue; // By Claude (0.50.174)
                        if(!SameMaterialDestination(target,material,other,otherMaterial))continue;
                        // A mesh with its own saved edits keeps them; it is joined the usual way when opened.
                        BindReturningProjectTarget(other,i,otherMaterial,property,key,input);
                        if(documents.ContainsKey(key))continue;
                        AttachSharedMaterial(entry,other,i,otherMaterial,property,key);
                    }
                    catch(Exception){ }
                }
            }
        }

        // By Claude (0.50.172): the same meshes SharedMeshCount counts, as "mesh · Slot N · material".
        private string SharedMeshNames(TexturePaintDocument doc,Renderer piece,int index)
        {
            if(doc==null || !PaintRoot)return "";
            var seen=new HashSet<long>();
            var names=new List<string>();
            Action<Renderer,int> add=delegate(Renderer renderer,int slotIndex)
            {
                if(!seen.Add(((long)renderer.GetInstanceID()<<8)^slotIndex))return;
                var material=MultiOriginalMaterial(renderer,slotIndex);
                names.Add(renderer.name+" · Slot "+(slotIndex+1)+(material?" · "+CleanMultiMaterialName(material.name):""));
            };
            foreach(var entry in documents.Values)
            {
                if(entry.Document!=doc || !entry.Renderer || (entry.Renderer==piece && entry.Slot==index) ||
                    !OwnsPaintTransform(entry.Renderer.transform))continue;
                add(entry.Renderer,entry.Slot);
            }
            if(doc.Property==ClothingMaskProperty)
                foreach(var named in namedTextures.Values)
                    if(OtherEquippedMaskSlot(named,doc,piece,index))add(named.Edit.Renderer,named.Info.Slot);
            return string.Join(", ",names.ToArray());
        }

        private int SharedMeshCount(TexturePaintDocument doc,Renderer piece,int index)
        {
            if(doc==null || !PaintRoot)return 0;
            var seen=new HashSet<long>();
            foreach(var entry in documents.Values)
            {
                if(entry.Document!=doc || !entry.Renderer || (entry.Renderer==piece && entry.Slot==index) ||
                    !OwnsPaintTransform(entry.Renderer.transform))continue;
                seen.Add(((long)entry.Renderer.GetInstanceID()<<8)^entry.Slot);
            }
            if(doc.Property==ClothingMaskProperty)
                foreach(var named in namedTextures.Values)
                    if(OtherEquippedMaskSlot(named,doc,piece,index))
                        seen.Add(((long)named.Edit.Renderer.GetInstanceID()<<8)^named.Info.Slot);
            return seen.Count;
        }

        // Shared meshes count once against the open-texture limit.
        private int DistinctDocumentCount()
        {
            var seen=new HashSet<TexturePaintDocument>();
            foreach(var entry in documents.Values)if(entry.Document!=null)seen.Add(entry.Document);
            return seen.Count;
        }

        // True when another mesh using this document now shows a different image.
        private bool SharedSourceDiverged(DocumentEntry watched,string property,Texture input)
        {
            if(property==ClothingMaskProperty || !PaintRoot)return false;
            foreach(var entry in documents.Values)
            {
                if(entry==watched || entry.Document!=watched.Document || !entry.Renderer ||
                    (entry.Renderer==watched.Renderer && entry.Slot==watched.Slot) ||
                    !OwnsPaintTransform(entry.Renderer.transform))continue;
                if(!SameSharedImage(AssignedPaintTexture(LookupOriginalMaskMaterial(entry.Renderer,entry.Slot),property),input,property))return true; // By Claude (0.50.174)
            }
            return false;
        }
    }
}
