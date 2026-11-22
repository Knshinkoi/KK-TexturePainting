using System;
using System.Collections.Generic;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        // This list owns only identities. GPU targets and documents can be released
        // while the item is absent or group painting is switched off.
        private sealed class ChecklistRow
        {
            internal TextureProjectEntry Info;
            internal Renderer Renderer;
            internal bool Checked;
            internal string Problem, BindFailure;
        }

        private readonly List<ChecklistRow> checklist=new List<ChecklistRow>();
        private readonly List<ChecklistRow> equippedChecklist=new List<ChecklistRow>();
        private readonly HashSet<string> foldedChecklistGroups=new HashSet<string>(StringComparer.Ordinal);
        private bool checklistConfigured, checklistDirty, rebindChecklist=true;
        private float nextChecklistCheck;
        private readonly Dictionary<long,ChecklistRow> boundChecklist=new Dictionary<long,ChecklistRow>();
        private static long ChecklistSlot(Renderer piece,int slot) { return ((long)piece.GetInstanceID()<<32)|(uint)slot; }
        private bool WorkChecklistChecked(Renderer mesh,int materialSlot)
        {
            ChecklistRow row;
            return mesh && boundChecklist.TryGetValue(ChecklistSlot(mesh,materialSlot),out row) && row.Renderer==mesh
                ? row.Checked : MultiTargetSelected(mesh,materialSlot);
        }

        private bool ChecklistConfigured { get { return checklistConfigured; } }

        private void ResetProjectChecklist()
        {
            checklist.Clear();equippedChecklist.Clear();boundChecklist.Clear();
            foldedChecklistGroups.Clear();
            checklistDirty=checklistConfigured=false;
            leftOutChecklistRows.Clear(); // By Claude (0.50.49)
            InvalidateChecklistBindings();
        }

        // By Claude (0.50.49, audit #7): rows of garments the user unticked in Projects before opening.
        // They stay unticked for this session, so the restored checklist doesn't bind them and reopen
        // the garment's saved texture. A save still writes them as they were saved, unless the user
        // ticked the mesh again (which reopens its saved texture on purpose).
        private readonly HashSet<ChecklistRow> leftOutChecklistRows=new HashSet<ChecklistRow>();

        private void LeaveOutChecklistRows(ICollection<string> leftOutItems)
        {
            if(leftOutItems==null || leftOutItems.Count==0)return;
            foreach(var row in checklist)
                if(row.Checked && leftOutItems.Contains(ProjectItemIdentity(row.Info)))
                { row.Checked=false; leftOutChecklistRows.Add(row); }
            if(leftOutChecklistRows.Count>0)InvalidateChecklistBindings();
        }

        // The garment (catalog item and accessory slot) a saved texture or checklist row belongs to.
        private static string ProjectItemIdentity(TextureProjectEntry e)
        { return e.ItemKey+"|"+(e.IsAccessory?e.ItemSlot.ToString(System.Globalization.CultureInfo.InvariantCulture):"")+"|"+e.CharacterKey; }

        private void InvalidateChecklistBindings()
        {
            rebindChecklist=true;nextChecklistCheck=0;viewEditsRevision=-1;
        }

        private TextureProjectChecklist SnapshotChecklist()
        {
            if(!checklistConfigured)return null;
            var snapshot=new TextureProjectChecklist{Enabled=MultiMeshPainting};
            foreach(var row in checklist)
                snapshot.Rows.Add(new TextureProjectChecklist.Entry{Info=row.Info.Copy(),Checked=row.Checked || leftOutChecklistRows.Contains(row)});
            return snapshot;
        }

        private void LoadProjectChecklist(TextureProjectChecklist saved,ICollection<string> leftOutItems=null)
        {
            if(saved==null)return;
            checklistConfigured=true;
            foreach(var entry in saved.Rows)
                checklist.Add(new ChecklistRow{Info=entry.Info.Copy(),Checked=entry.Checked});
            multiPaintEnabled=saved.Enabled;
            LeaveOutChecklistRows(leftOutItems); // By Claude (0.50.49, audit #7)
            InvalidateChecklistBindings();
        }

        private void ChangedChecklistMode(bool on)
        {
            checklistConfigured=true;checklistDirty=true;
            InvalidateChecklistBindings();
        }

        private void RememberChecklistTarget(Renderer mesh,int materialSlot,bool value)
        {
            var row=checklist.Find(x=>x.Renderer==mesh && x.Info.Slot==materialSlot);
            if(row==null && value)
            {
                // Registration already computed path, UV signature and stable catalog ID.
                TextureProjectEntry info=null;
                foreach(var record in namedTextures.Values)
                    if(record.Edit.Renderer==mesh && record.Info.Slot==materialSlot && record.Info.Property=="_MainTex")
                    { info=record.Info;break; }
                if(info==null)info=DescribeProjectTarget(mesh,materialSlot,MultiOriginalMaterial(mesh,materialSlot),"_MainTex","Main texture");
                row=checklist.Find(x=>x.Info.Key==info.Key);
                if(row==null){row=new ChecklistRow{Info=info.Copy()};checklist.Add(row);}
                row.Renderer=mesh;
            }
            if(row==null)return;
            if(value)leftOutChecklistRows.Remove(row); // By Claude (0.50.49): ticked again on purpose
            boundChecklist[ChecklistSlot(mesh,materialSlot)]=row;
            if(row.Checked!=value){row.Checked=value;checklistDirty=true;}
            row.BindFailure=null;
            nextChecklistCheck=0;viewEditsRevision=-1;
        }

        private Renderer EquippedChecklistMatch(TextureProjectEntry info)
        {
            string status;
            var matches=FindProjectTargets(info,out status);
            if(info.IsCharacter && status!="Equipped")return null;
            Renderer result=null;
            foreach(var piece in matches)
            {
                var owner=ProjectOwner(piece);
                if(owner==null || owner.Slot!=info.ItemSlot)continue;
                // An accessory with the same catalog ID in a different slot is a
                // different target. Never resolve ambiguous duplicates by draw order.
                if(result)return null;
                result=piece;
            }
            return result;
        }

        private static int CompareChecklistRows(ChecklistRow a,ChecklistRow b)
        {
            var left=a.Info;var right=b.Info;
            int cmp=left.IsAccessory.CompareTo(right.IsAccessory);
            if(cmp==0)cmp=left.IsCharacter.CompareTo(right.IsCharacter);
            if(cmp==0)cmp=left.ItemSlot.CompareTo(right.ItemSlot);
            if(cmp==0)cmp=StringComparer.Ordinal.Compare(left.ItemKey,right.ItemKey);
            if(cmp==0)cmp=StringComparer.Ordinal.Compare(left.CharacterKey,right.CharacterKey);
            if(cmp==0)cmp=StringComparer.Ordinal.Compare(left.MeshPath,right.MeshPath);
            return cmp!=0?cmp:left.Slot.CompareTo(right.Slot);
        }

        private void RefreshChecklistMembership(bool force)
        {
            if(!MultiMeshPainting || !ProjectOpen || !character || HasPendingConfirmation || ChangingCheckedTargetsBlocked)return;
            if(!force && !rebindChecklist && Time.realtimeSinceStartup<nextChecklistCheck)return;
            nextChecklistCheck=Time.realtimeSinceStartup+.45f;
            bool resolve=rebindChecklist;
            rebindChecklist=false;
            equippedChecklist.Clear();boundChecklist.Clear();
            foreach(var row in checklist)
            {
                if(resolve)
                {
                    row.Renderer=EquippedChecklistMatch(row.Info);
                    row.BindFailure=null;
                }
                if(!row.Renderer)continue;
                equippedChecklist.Add(row);boundChecklist[ChecklistSlot(row.Renderer,row.Info.Slot)]=row;
                string issue=MultiTargetProblem(row.Renderer,row.Info.Slot);
                if(issue!=null)row.BindFailure=null;
                row.Problem=issue??row.BindFailure;
            }
            equippedChecklist.Sort(CompareChecklistRows);
            // Stale renderers can linger after a clothing swap. Remove stale or
            // unavailable members before adding replacements, without clearing intent.
            for(int i=multiTargets.Count-1;i>=0;i--)
            {
                var member=multiTargets[i];
                if(!equippedChecklist.Exists(x=>x.Renderer==member.Renderer && x.Info.Slot==member.Slot && x.Checked && x.Problem==null))
                {
                    // Do not hand a stale rendering target to ChooseTarget. Start
                    // the new group from verified rows, with editing paused.
                    ClearChangedMultiBindings();break;
                }
            }
            foreach(var row in equippedChecklist)
            {
                if(!row.Checked || row.Problem!=null || MultiTargetSelected(row.Renderer,row.Info.Slot))continue;
                try { ApplyMultiTarget(row.Renderer,row.Info.Slot,true); }
                catch(Exception ex)
                {
                    row.BindFailure=row.Problem=ex.Message;
                    Message("Could not restore "+row.Info.Mesh+" · "+row.Info.Material+": "+ex.Message);
                }
            }
            if(!PaintAcrossCheckedMeshes && multiTargets.Count>0 && emptyViewReason==null && !HasCheckedPaintFocus)
                FocusRemainingCheckedMaterial();
        }

        private List<ChecklistRow> EquippedChecklistRows()
        {
            // Membership changes and texture allocation run in Tick or explicit
            // actions, never from a Repaint. Destroyed rows disappear immediately.
            return equippedChecklist;
        }

        // A clothing change can land between a list refresh and the user's click.
        private bool StillEquipped(ChecklistRow row)
        {
            var owner=ProjectOwner(row.Renderer);
            return owner!=null && owner.Key==row.Info.ItemKey && owner.Slot==row.Info.ItemSlot;
        }

        private void SetChecklistRow(ChecklistRow row,bool check)
        {
            if(!MultiMeshPainting || !checklist.Contains(row) || !StillEquipped(row) || Busy || gesture)return;
            if(check && MultiTargetProblem(row.Renderer,row.Info.Slot)!=null)return;
            SetMultiTarget(row.Renderer,row.Info.Slot,check);
        }

        private void SelectAllChecklistRows()
        {
            ChecklistRow latest=null;
            foreach(var row in equippedChecklist)
                if(row.Renderer && !row.Checked && row.Problem==null && StillEquipped(row))
                {SetTargetMembership(row.Renderer,row.Info.Slot,true);latest=row;}
            if(latest!=null)FollowChangedCheck(latest.Renderer,latest.Info.Slot,true);
        }

        private void UncheckEquippedChecklist()
        {
            viewEditsRevision=-1;
            foreach(var row in checklist)if(row.Checked && StillEquipped(row)){row.Checked=false;checklistDirty=true;}
            nextChecklistCheck=0;
        }

        private void ClearUncheckedChecklistRows()
        {
            if(Busy || gesture)return;
            for(int i=equippedChecklist.Count-1;i>=0;i--)
            {
                var row=equippedChecklist[i];
                if(row.Checked || !StillEquipped(row))continue;
                boundChecklist.Remove(ChecklistSlot(row.Renderer,row.Info.Slot));
                checklist.Remove(row);equippedChecklist.RemoveAt(i);
                checklistDirty=true;
            }
        }
    }
}
