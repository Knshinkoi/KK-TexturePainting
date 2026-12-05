using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        // ChaFileDefine.ClothesKind order. The slot survives replacing the item.
        private static readonly string[] WorkClothesCategories =
            {"Top","Bottom","Bra","Underwear","Gloves","Pantyhose","Legwear","Indoor Shoes","Outdoor Shoes"};

        private sealed class WorkGarment
        {
            internal string Key, Name, Category;
            internal int Slot;
            internal int AccessorySlot=-1;
            internal Transform AccessoryRoot;
            internal bool Equipped { get { return true; } }
            internal readonly List<WorkTexture> Textures = new List<WorkTexture>();
            internal readonly List<WorkGarmentTarget> Targets = new List<WorkGarmentTarget>();
        }

        private sealed class WorkGarmentTarget
        {
            internal Renderer Renderer;
            internal int Slot, ClothingSlot;
            internal string Mesh, Material;
            internal string MultiTargetIssue;
            internal float NextAvailabilityCheck;
        }

        // Koikatsu changes clothing state by toggling renderers or their parent
        // objects. Camera visibility would incorrectly exclude offscreen meshes.
        private static bool WorkMeshVisible(Renderer r)
        {
            return r && r.enabled && r.gameObject.activeInHierarchy;
        }

        private int EquippedClothingSlot(Renderer r)
        {
            if(!character || !r) return -1;
            for(Transform t=r.transform;t && t!=character.transform;t=t.parent)
            {
                if(ProjectAccessorySlot(t)>=0)return -1;
                if(ProjectRootSlot(character.objParts,t)>=0)return 0;
                int slot=ProjectRootSlot(character.objClothes,t);
                if(slot>=0)return slot;
            }
            return -1;
        }

        private WorkGarment[] BuildEquippedWorkGarments()
        {
            var result=new WorkGarment[WorkClothesCategories.Length];
            if (studioOwner != null)
            {
                var item = new WorkGarment { Key = studioOwner.Key, Name = studioOwner.Name, Category = "Studio item", Slot = 0 };
                foreach (var entry in targets) if (entry.Renderer && OwnsPaintTransform(entry.Renderer.transform)) AddWorkMaterials(item, entry.Renderer, -1);
                result[0] = item;
                return result;
            }
            if(!character || character.objClothes==null)return result;
            for(int i=0;i<Math.Min(result.Length,character.objClothes.Length);i++)
            {
                GameObject root=character.objClothes[i];
                if(!root)continue;
                var catalog=character.infoClothes;
                var item=catalog!=null && i<catalog.Length ? catalog[i] : null;
                if(item==null)
                {
                    var component=root.GetComponent<ListInfoComponent>();
                    if(component)item=component.data;
                }
                // ID zero in each clothing catalog is the empty item. Its
                // placeholder root can still exist, even with the name translated.
                if(item==null || item.Id<=0)continue;
                string name=item.Name;
                if(String.IsNullOrEmpty(name) || name=="0")name=root.name;
                result[i]=new WorkGarment{Key="clothing:"+i,Slot=i,Name=ProjectLabels.Display(name),Category=WorkClothesCategories[i]};
            }
            // The normal target list includes inactive alternatives and skips CF's guide renderers.
            foreach(var targetEntry in targets)
            {
                var r=targetEntry.Renderer;
                int clothing=EquippedClothingSlot(r);
                if(clothing<0 || clothing>=result.Length || result[clothing]==null)continue;
                AddWorkMaterials(result[clothing],r,clothing);
            }
            return result;
        }

        private float nextMaterialSlotCheck;

        private void TickWorkMaterialSlots()
        {
            if (Time.realtimeSinceStartup < nextMaterialSlotCheck) return;
            nextMaterialSlotCheck = Time.realtimeSinceStartup + .5f;
            bool changed = false;
            foreach (var item in targets)
            {
                if (!item.Renderer) continue;
                int count = item.Renderer.sharedMaterials.Length;
                if (count == item.MaterialCount) continue;
                item.MaterialCount = count;
                changed = true;
            }
            if (!changed) return;
            InvalidateWorkGarments();
            InvalidateChecklistBindings();
            nextExportCount = 0;
            if (!target || document == null) return;
            foreach (var record in namedTextures.Values)
            {
                if (record.Edit.Renderer != target || record.Info.Slot != slot || record.Edit.Document != document) continue;
                if (!EquippedForProjectExport(target, slot, record.Info.ItemKey, record.Info.Material))
                    ChooseTarget(null, 0, 0, true);
                break;
            }
        }

        private void AddWorkMaterials(WorkGarment owner,Renderer r,int clothingSlot)
        {
            var mesh=ClothingUvController.MeshForRenderer(r);
            if(!mesh || mesh.subMeshCount==0)return;
            int count=r.sharedMaterials.Length;
            for(int i=0;i<count;i++)
            {
                Material m=MultiOriginalMaterial(r,i);
                if(m && mesh.GetTopology(PaintingMeshIdentity.SubmeshForMaterial(mesh,i))==MeshTopology.Triangles)
                    owner.Targets.Add(new WorkGarmentTarget{Renderer=r,Slot=i,ClothingSlot=clothingSlot,Mesh=r.name,Material=CleanMultiMaterialName(m.name)});
            }
        }
    }
}
