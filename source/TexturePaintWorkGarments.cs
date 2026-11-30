using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private sealed class WorkTexture
        {
            internal TexturePaintingPanel Panel;
            internal Renderer Renderer;
            internal TexturePaintDocument Document;
            internal string Key, Property, Garment, Category, Mesh, Material, Label;
            internal int Slot;
            internal bool Equipped, Shared;
            internal bool Current { get { return Equipped && Panel.Empty2DViewMessage==null && Panel.document==Document && Panel.target==Renderer && Panel.slot==Slot; } }
        }

        private readonly List<WorkGarment> workGarments=new List<WorkGarment>();
        private readonly List<WorkTexture> otherWorkTextures=new List<WorkTexture>();
        private readonly List<WorkTexture> viewEdits=new List<WorkTexture>();
        private long viewEditsRevision=-1;
        private bool viewEditsInMulti;
        private readonly Dictionary<Renderer,int> workRendererSlots=new Dictionary<Renderer,int>();
        private bool workGarmentsValid;
        private TextureProject workGarmentProject;
        private int workGarmentEditCount, workWardrobeFingerprint;
        private long workGarmentRevision;
        // Catalog data can arrive after Unity has created the clothing root.
        private readonly ListInfoBase[] workCatalog=new ListInfoBase[WorkClothesCategories.Length];
        private readonly int[] workCatalogIds=new int[WorkClothesCategories.Length];
        private readonly string[] workCatalogNames=new string[WorkClothesCategories.Length];
        private float nextWorkCatalogCheck;

        private void InvalidateWorkGarments() { workGarmentsValid=false;viewEdits.Clear();viewEditsRevision=-1; }

        private void ReleaseWorkGarments()
        {
            InvalidateWorkGarments();
            workGarmentProject=null;
            workGarments.Clear();otherWorkTextures.Clear();workRendererSlots.Clear();
            Array.Clear(workCatalog,0,workCatalog.Length);Array.Clear(workCatalogNames,0,workCatalogNames.Length);
            nextWorkCatalogCheck=0;
        }

        private bool WorkCatalogChanged()
        {
            bool changed=false;
            var items=character?character.infoClothes:null;
            bool checkValues=!workGarmentsValid || Time.realtimeSinceStartup>=nextWorkCatalogCheck;
            if(checkValues)nextWorkCatalogCheck=Time.realtimeSinceStartup+.5f;
            for(int i=0;i<workCatalog.Length;i++)
            {
                var item=items!=null && i<items.Length ? items[i] : null;
                bool newRecord=!ReferenceEquals(workCatalog[i],item);
                if(!newRecord && !checkValues)continue;
                int id=item!=null?item.Id:0;
                string name=item!=null?item.Name:null;
                if(newRecord || workCatalogIds[i]!=id || workCatalogNames[i]!=name)
                {
                    workCatalog[i]=item;workCatalogNames[i]=name;workCatalogIds[i]=id;changed=true;
                }
            }
            return changed;
        }

        private List<WorkGarment> WorkGarments()
        {
            bool catalogChanged=WorkCatalogChanged();
            if(workGarmentsValid && workGarmentProject==activeProject && workWardrobeFingerprint==wardrobeFingerprint &&
                workGarmentEditCount==namedTextures.Count && !catalogChanged)return workGarments;
            var slots=BuildEquippedWorkGarments();
            workGarments.Clear(); otherWorkTextures.Clear(); workRendererSlots.Clear();
            foreach(var garment in slots)if(garment!=null)
            {
                workGarments.Add(garment);
                foreach(var part in garment.Targets)workRendererSlots[part.Renderer]=garment.Slot;
            }
            var firstUser=new Dictionary<TexturePaintDocument,WorkTexture>();
            foreach(var record in namedTextures.Values)
            {
                if(record.CleanupHidden)continue;
                var info=record.Info;
                var edit=record.Edit;
                bool equipped=EquippedForProjectExport(edit.Renderer,edit.Slot,info.ItemKey,info.Material);
                int i;
                var clothing=equipped && workRendererSlots.TryGetValue(edit.Renderer,out i)?slots[i]:null;
                var row=new WorkTexture {Panel=this,Renderer=edit.Renderer,Document=edit.Document,Key=info.Key,
                    Mesh=info.Mesh,Material=info.Material,Slot=info.Slot,Property=info.Property,Equipped=equipped,
                    Garment=clothing!=null?clothing.Name:info.Garment,Category=clothing!=null?clothing.Category:OtherWorkCategory(info),
                    Label=info.Property=="_MainTex"?"Main texture":info.TextureLabel};
                WorkTexture first;
                if(firstUser.TryGetValue(row.Document,out first)){first.Shared=true;row.Shared=true;}
                else firstUser.Add(row.Document,row);
                if(clothing!=null)clothing.Textures.Add(row);else otherWorkTextures.Add(row);
            }
            foreach(var garment in workGarments)garment.Textures.Sort(CompareWorkTextures);
            otherWorkTextures.Sort(CompareWorkTextures);
            workGarmentProject=activeProject;workWardrobeFingerprint=wardrobeFingerprint;
            workGarmentEditCount=namedTextures.Count;workGarmentsValid=true;
            workGarmentRevision++;
            return workGarments;
        }

        private void RebuildViewEdits()
        {
            var garments = WorkGarments();
            if (viewEditsRevision == workGarmentRevision && viewEditsInMulti == MultiMeshPainting) return;
            viewEditsInMulti=MultiMeshPainting;
            viewEdits.Clear();
            foreach (var garment in garments) viewEdits.AddRange(garment.Textures);
            foreach (var row in OtherWorkTextures()) if (row.Equipped) viewEdits.Add(row);
            viewEdits.Sort(CompareWorkTextures);
            // Several material slots can refer to one editable image. Visit it once.
            var seen = new HashSet<TexturePaintDocument>();
            viewEdits.RemoveAll(row => !row.Renderer || (MultiMeshPainting && !WorkChecklistChecked(row.Renderer,row.Slot)) || !seen.Add(row.Document));
            viewEditsRevision = workGarmentRevision;
        }

        private static string OtherWorkCategory(TextureProjectEntry info)
        {
            if(info.ItemKey.StartsWith("studio-item:",StringComparison.Ordinal))return "Studio item";
            if(info.IsAccessory)return "Accessory";
            if(info.IsCharacter)
            {
                if(info.ItemKey.StartsWith("hair:",StringComparison.Ordinal))return "Hair";
                if(info.ItemKey=="character:Body")return "Body";
                if(info.ItemKey=="character:Face")return "Face";
                return "Other";
            }
            // Multipart top entries carry either a composite key or the part's own catalog key.
            if(info.ItemKey.IndexOf(':')<0 || info.ItemKey.StartsWith("clothing part:",StringComparison.Ordinal))return WorkClothesCategories[0];
            return info.ItemSlot>=0 && info.ItemSlot<WorkClothesCategories.Length?WorkClothesCategories[info.ItemSlot]:"Other";
        }

        private static int CompareWorkTextures(WorkTexture a,WorkTexture b)
        {
            int result=StringComparer.OrdinalIgnoreCase.Compare(a.Garment,b.Garment);
            if(result==0)result=StringComparer.OrdinalIgnoreCase.Compare(a.Mesh,b.Mesh);
            if(result==0)result=a.Slot.CompareTo(b.Slot);
            if(result==0)result=Array.IndexOf(Properties,a.Property).CompareTo(Array.IndexOf(Properties,b.Property));
            return result!=0?result:StringComparer.Ordinal.Compare(a.Key,b.Key);
        }

        private List<WorkTexture> OtherWorkTextures() {WorkGarments();return otherWorkTextures;}

        private bool WorkGarmentContains(WorkGarment garment,Renderer piece)
        {
            int index;
            return garment!=null && piece && workRendererSlots.TryGetValue(piece,out index) && index==garment.Slot;
        }

        private void StartWorkGarmentTexture(WorkGarmentTarget item)
        {
            if(Busy || gesture)return;
            var mat=item.Renderer?MultiOriginalMaterial(item.Renderer,item.Slot):null;
            if(!mat || EquippedClothingSlot(item.Renderer)!=item.ClothingSlot || CleanMultiMaterialName(mat.name)!=item.Material)
                throw new InvalidOperationException("The garment changed. Choose its mesh and material again.");
            if(MultiMeshPainting && !WorkChecklistChecked(item.Renderer,item.Slot))
            {
                emptyViewReason="Check this material to view it in 2D.";
                return;
            }
            int next=0;
            while(next<ClothingMaskMode && !mat.HasProperty(Properties[next]))next++;
            // By Claude (0.43.6): moving to another mesh keeps the texture type that is
            // shown now, instead of opening a Main texture edit nobody asked for.
            if(target==item.Renderer && slot==item.Slot && document!=null)next=mode;
            else if(document!=null && Empty2DViewMessage==null && mode!=ClothingMaskMode && mode!=OverlayMode && SupportsPaintMode(mat,item.Renderer,item.Slot,mode))next=mode;
            else if(MultiMeshPainting && SupportsPaintMode(mat,item.Renderer,item.Slot,multiMode))next=multiMode;
            ChangeViewedTexture(item.Renderer,item.Slot,next);

        }

        private void CloseWorkTexture(WorkTexture row)
        {
            // An alias may not have its own document key. Close the same underlying
            // document that the old texture list would have closed, including its aliases.
            string key=null;
            foreach(var pair in documents)if(pair.Value.Document==row.Document){key=pair.Key;break;}
            if(key!=null)CloseWorkingDocument(key);
        }
    }
}
