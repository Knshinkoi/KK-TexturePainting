using System;
using System.Collections.Generic;
using System.IO;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintDocument
    {
        internal TextureProjectLayerLink[] ProjectLayerLinks()
        {
            List<TextureProjectLayerLink> links = null;
            for (int i = 0; i < Layers.Count; i++)
            {
                var layer = Layers[i];
                if (layer.LinkGroupId == null) continue;
                if (links == null) links = new List<TextureProjectLayerLink>();
                links.Add(new TextureProjectLayerLink(i, new Guid(layer.LinkGroupId), layer.LinkGroupNumber));
            }
            return links == null ? null : links.ToArray();
        }

        internal void RestoreProjectLayerLinks(TextureProjectEntry entry)
        {
            if (!entry.HasLayerLinks) return;
            if (entry.LayerCount != Layers.Count) throw new IOException("The saved linked layers do not match this texture's layer stack.");
            foreach (var link in entry.LayerLinks)
            {
                var layer = Layers[link.Layer];
                if (layer.IsOriginal) throw new IOException("The protected Base texture layer cannot be a linked layer.");
                layer.LinkGroupId = link.Id.ToString("N");
                layer.LinkGroupNumber = link.Number;
            }
        }
    }

    internal sealed partial class TexturePaintingPanel
    {
        private List<TextureProjectEntry> LinkedLayerMembers(string groupId)
        {
            var members = new List<TextureProjectEntry>();
            if (activeProject == null || string.IsNullOrEmpty(groupId)) return members;
            foreach (var record in namedTextures.Values)
            {
                if (record.CleanupHidden) continue;
                foreach (var layer in record.Edit.Document.Layers)
                    if (layer.LinkGroupId == groupId) { members.Add(record.Info); break; }
            }
            // Closed/unequipped members can be listed from the project inventory without
            // allocating or decompressing their textures. Open stacks include unsaved edits.
            Guid id = new Guid(groupId);
            foreach (var entry in activeProject.Entries)
            {
                if (!entry.HasLayerLinks || namedTextures.ContainsKey(entry.Key) || removedEmptyKeys.Contains(entry.Key) ||
                    replacedProjectKeys.ContainsValue(entry.Key)) continue;
                foreach (var link in entry.LayerLinks)
                    if (link.Id == id) { members.Add(entry); break; }
            }
            return members;
        }
    }
}
