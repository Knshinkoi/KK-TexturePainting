using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        // The 3D engine can keep a document as its working context even when
        // browsing an unchecked material. Do not present that document as selected.
        private string emptyViewReason;
        private string Empty2DViewMessage
        {
            get
            {
                if(!MultiMeshPainting)return target ? null : "No mesh material selected.";
                if(emptyViewReason==null && target && document!=null && WorkChecklistChecked(target,slot))return null;
                if(multiTargets.Count==0 && !EquippedChecklistRows().Exists(r=>r.Checked))return "No mesh material selected.";
                return emptyViewReason??"Check this material to view it in 2D.";
            }
        }

        private struct LastWorkView
        {
            internal Renderer Renderer;
            internal int Slot;
        }

        private readonly Dictionary<string,LastWorkView> lastViewedByItem=new Dictionary<string,LastWorkView>();

        private readonly Dictionary<Renderer,int> lastSlotByMesh=new Dictionary<Renderer,int>();

        private int RememberedWorkSlot(Renderer piece)
        {
            int selected;
            return lastSlotByMesh.TryGetValue(piece,out selected)?selected:-1;
        }

        private void ClearViewedMaterial()
        {
            if(MultiMeshPainting)
                emptyViewReason="No mesh material selected.";
            else if(target || document!=null)
                ChooseTarget(null,0,0,true);
        }

        private void RememberWorkView(WorkGarment item, Renderer piece, int materialSlot)
        {
            lastSlotByMesh[piece]=materialSlot;
            lastViewedByItem[item.Key]=new LastWorkView{Renderer=piece,Slot=materialSlot};
        }

        private WorkGarment WorkItemFor(Renderer piece)
        {
            if(!piece)return null;
            foreach(var item in WorkGarments())if(WorkGarmentContains(item,piece))return item;
            RefreshCharacterPartItems();
            return characterPartItems.Find(item=>item.Targets.Exists(t=>t.Renderer==piece));
        }

        private void FollowWorkGarment(WorkGarment item)
        {
            if(Busy || gesture)return;
            FollowSkinIsolationBrowser(item);
            if(!MultiMeshPainting)
            {
                FollowAccessoryVisibilityBrowser(item==null?null:item.AccessoryRoot);
                if(item==null || item.Slot<0)FollowGarmentVisibilityBrowser(-1,null);
            }
            WorkGarmentTarget next=null;
            if(item!=null)
            {
                LastWorkView last;
                bool remembered=lastViewedByItem.TryGetValue(item.Key,out last);
                if(!MultiMeshPainting && GarmentIsolationActive && item.Slot>=0)
                {
                    Renderer focusMesh=last.Renderer;
                    if(GarmentIsolationMeshesOnly && (!WorkGarmentContains(item,focusMesh) ||
                        !RendererVisibleWithoutEditingFocus(focusMesh)))
                    {
                        // An unvisited garment has no remembered mesh. Select a
                        // visible mesh in its browser without opening a material.
                        var first=item.Targets.Find(part=>RendererVisibleWithoutEditingFocus(part.Renderer));
                        focusMesh=first==null?null:first.Renderer;
                        browsedWorkMesh=focusMesh;
                        browsedWorkSlot=-1;
                        remembered=false;
                    }
                    FollowGarmentVisibilityBrowser(item.Slot,focusMesh);
                }
                foreach(var part in item.Targets)
                {
                    if(!part.Renderer || (!WorkMeshVisible(part.Renderer) && !showHiddenWorkMeshes))continue;
                    if(MultiMeshPainting && !WorkChecklistChecked(part.Renderer,part.Slot))continue;
                    if(MultiMeshPainting && next==null && !(remembered && last.Slot<0))next=part;
                    if(remembered && ReferenceEquals(part.Renderer,last.Renderer) && part.Slot==last.Slot)
                    {next=part;break;}
                }
            }
            if(next!=null){StartWorkGarmentTexture(next);return;}
            if(MultiMeshPainting)
                emptyViewReason=item==null?"Choose an item to view its checked materials.":"No painting target selected for "+item.Name+".";
            else ClearViewedMaterial();
        }

        private void FollowChangedCheck(Renderer piece,int materialSlot,bool add)
        {
            if(add)
            {
                if(target==piece && slot==materialSlot && document!=null)
                {
                    // Becoming checked must not replace an already viewed mask.
                    // A merged shared Main edit, however, must follow its new owner.
                    var applied=FindMultiTarget(piece,materialSlot);
                    if(mode==multiMode && applied!=null && document!=applied.Document)SelectMultiPreview(multiTargets.IndexOf(applied));
                    emptyViewReason=null;
                    SyncWorkBrowserTo2D(piece,materialSlot);
                    ResumeSelectedMaterial();
                }
                else ViewChecklistMain(piece,materialSlot);
            }
            else if(target==piece && slot==materialSlot && emptyViewReason==null)
            {
                if(!PaintAcrossCheckedMeshes && multiTargets.Count>0)FocusRemainingCheckedMaterial();
                else FollowWorkGarment(WorkItemFor(piece));
            }
        }

        private void FocusRemainingCheckedMaterial()
        {
            SelectMultiPreview(0);
            if(!HasCheckedPaintFocus)return;
            SyncWorkBrowserTo2D(target,slot);
            ResumeSelectedMaterial();
        }
    }
}
