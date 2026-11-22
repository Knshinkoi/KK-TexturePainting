using System;
using System.Collections.Generic;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private bool removedWorkingItem;

        private HashSet<string> UnequippedItemKeys(string group)
        {
            var keys=new HashSet<string>(StringComparer.Ordinal);
            foreach(var info in activeProject.Entries)
                if(info.GarmentGroupKey==group && !removedEmptyKeys.Contains(info.Key))keys.Add(info.Key);
            foreach(var pair in namedTextures)
                if(pair.Value.Info.GarmentGroupKey==group && !pair.Value.CleanupHidden)keys.Add(pair.Key);
            return keys;
        }

        private void ConfirmRemoveUnequippedItem(OtherProjectItem item,string label)
        {
            var project=activeProject;
            var keys=UnequippedItemKeys(item.Key);
            AskProject("Remove "+label+" from “"+project.Name+"”?",
                "Remove "+keys.Count+" texture "+(keys.Count==1?"edit":"edits")+" and all their layers for this item? Save project to keep the removal. Your exported PNGs are kept.",
                "Remove item",delegate {
                    CheckProjectIdle();
                    if(activeProject!=project)throw new InvalidOperationException("The open project changed.");
                    InvalidateWorkGarments();
                    RefreshOtherProjectItems();
                    if(!otherProjectItems.Exists(i=>i.Key==item.Key) || !keys.SetEquals(UnequippedItemKeys(item.Key)))
                        throw new InvalidOperationException("The item or its edits changed. Check the list again.");
                    RemoveWorkingItem(item.Key);
                    Message("Removed "+label+" from Work. Save project to keep the change.");
                },null,null,true);
        }

        private void RemoveWorkingItem(string group)
        {
            var remove=new List<NamedTexture>();
            foreach(var record in namedTextures.Values)
                if(record.Info.GarmentGroupKey==group)remove.Add(record);
            foreach(var saved in activeProject.Entries)
                if(saved.GarmentGroupKey==group)removedEmptyKeys.Add(saved.Key);
            var docs=new HashSet<TexturePaintDocument>();
            foreach(var record in remove)
            {
                var doc=record.Edit.Document;
                docs.Add(doc);
                if(record.CleanupHidden)dormantCleanupCount--;
                namedTextures.Remove(record.Info.Key);
            }
            foreach(var record in remove)
            {
                // A slot key can be rebound or reused after a clothes change.
                string key=record.RuntimeKey;
                if(key==null)continue;
                bool retained=false;
                foreach(var peer in namedTextures.Values)
                    if(peer.RuntimeKey==key){retained=true;break;}
                if(retained)continue;
                DocumentEntry old;
                if(documents.TryGetValue(key,out old) && old.Document==record.Edit.Document)documents.Remove(key);
                MultiPaintAlias alias;
                if(multiAliases.TryGetValue(key,out alias) && alias.Entry.Document==record.Edit.Document)multiAliases.Remove(key);
            }
            foreach(var peer in namedTextures.Values)
            {
                var doc=peer.Edit.Document;
                if(!docs.Remove(doc))continue;
                bool registered=false;
                foreach(var existing in documents.Values)if(existing.Document==doc){registered=true;break;}
                if(!registered)
                {
                    // A surviving alias needs a document owner for Undo, memory accounting and closing.
                    string key=peer.RuntimeKey;
                    if(key==null || documents.ContainsKey(key))key="detached:"+Guid.NewGuid().ToString("N");
                    documents.Add(key,peer.Edit);
                }
            }
            foreach(var doc in docs)
            {
                if(doc==document)ChooseTarget(null,0,0,true);
                ReleaseCleanedDocument(doc);
            }
            if(checklist.RemoveAll(r=>r.Info.GarmentGroupKey==group)>0)
            {
                checklistDirty=true;
                foldedChecklistGroups.Remove(group);
                InvalidateChecklistBindings();
            }
            removedWorkingItem=true;
            browsedOtherItem=null;
            nextExportCount=0;
            InvalidateWorkGarments();
        }
    }
}
