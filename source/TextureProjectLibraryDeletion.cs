using System;
using System.Collections.Generic;
using System.IO;

namespace ClothingFitPreview
{
    internal sealed partial class TextureProjectLibrary
    {
        internal sealed class Deletion
        {
            internal Guid Parent;
            internal readonly List<Folder> Selected = new List<Folder>();
            internal readonly HashSet<Guid> Branch = new HashSet<Guid>();
            internal readonly List<TextureProject> Explicit = new List<TextureProject>();
            internal readonly List<TextureProject> All = new List<TextureProject>();
            internal int Unreadable;
        }

        internal Deletion PlanDeletion(Guid parent, ICollection<Guid> selected, ICollection<string> explicitPaths,
            IList<TextureProject> projects)
        {
            var plan = new Deletion { Parent = parent };
            foreach (Folder folder in Children(parent))
                if (selected.Contains(folder.Id)) plan.Selected.Add(folder);
            if (plan.Selected.Count == 0 || plan.Selected.Count != selected.Count)
                throw new IOException("The folder selection changed. Refresh and select the folders again.");
            foreach (Folder folder in folders.Values)
            {
                Guid ancestor = folder.Id;
                while (ancestor != Guid.Empty && !selected.Contains(ancestor)) ancestor = Parent(ancestor);
                if (ancestor != Guid.Empty) plan.Branch.Add(folder.Id);
            }
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var project in projects)
            {
                bool chosen = explicitPaths.Contains(project.Folder);
                if (chosen) plan.Explicit.Add(project);
                if (chosen || plan.Branch.Contains(FolderOf(project)))
                {
                    plan.All.Add(project);
                    paths.Add(Path.GetFileName(project.Folder));
                }
            }
            if (plan.Explicit.Count != explicitPaths.Count)
                throw new IOException("A selected project is no longer available. Refresh the list.");
            foreach (var placement in placements)
            {
                if (!plan.Branch.Contains(placement.Value.Folder) || paths.Contains(placement.Key)) continue;
                string path = Path.Combine(Root,placement.Key);
                if (File.Exists(Path.Combine(path,"project.cfindex")) && Identity(path,false)==placement.Value.Identity)
                    plan.Unreadable++;
            }
            return plan;
        }

        internal TextureProjectLibrary ApplyDeletion(Deletion plan, bool keepContents, TextureProject open)
        {
            return Change(delegate(TextureProjectLibrary current)
            {
                if (!keepContents && plan.Unreadable != 0)
                    throw new IOException("A folder contains an unreadable project. Use Keep contents to preserve it.");
                List<TextureProject> deleting = keepContents ? plan.Explicit : plan.All;
                var leases=new List<TextureProjectStore.PreparedDeletion>();
                try
                {
                    foreach (TextureProject project in deleting)
                        leases.Add(TextureProjectStore.PrepareDeletion(Root,project,open));
                    foreach (var deletion in leases)
                    {
                        deletion.Commit();
                        current.placements.Remove(Path.GetFileName(deletion.Current.Folder));
                    }
                }
                finally { foreach (var lease in leases) lease.Dispose(); }
                if (keepContents)
                {
                    // Free all sibling names first so a departing folder cannot cause a spurious rename.
                    foreach (Folder folder in plan.Selected) current.folders.Remove(folder.Id);
                    foreach (Folder folder in plan.Selected) current.LiftFolder(folder.Id,plan.Parent);
                }
                else
                {
                    foreach (Guid id in plan.Branch) current.folders.Remove(id);
                    var remove = new List<string>();
                    foreach (var pair in current.placements)
                        if (plan.Branch.Contains(pair.Value.Folder)) remove.Add(pair.Key);
                    foreach (string key in remove) current.placements.Remove(key);
                }
            },true);
        }
    }
}
