using System;
using System.Collections.Generic;
using System.IO;

namespace ClothingFitPreview
{
    // A browser folder is a collection. The projects keep their on-disk paths, including exports.
    internal sealed partial class TextureProjectLibrary
    {
        internal sealed class Folder
        {
            internal Guid Id, Parent;
            internal string Name;
        }

        private sealed class Placement
        {
            internal Guid Folder, Identity;
        }

        private const string Catalog = "folders.cflibrary";
        internal const string IdentityFile = "project.cflibraryid";
        private const int Magic = 0x314C4654, MaxCount = 65536;
        private readonly Dictionary<Guid,Folder> folders = new Dictionary<Guid,Folder>();
        private readonly Dictionary<string,Placement> placements = new Dictionary<string,Placement>(StringComparer.OrdinalIgnoreCase);
        internal readonly string Root;
        private Guid revision;

        private TextureProjectLibrary(string root) { Root = Path.GetFullPath(root); }
        internal bool Contains(Guid id) { return id == Guid.Empty || folders.ContainsKey(id); }
        internal Guid Parent(Guid id) { return id == Guid.Empty ? Guid.Empty : folders[id].Parent; }

        internal string FolderPath(Guid id)
        {
            var parts = new List<string>();
            while (id != Guid.Empty)
            {
                Folder node;
                if (!folders.TryGetValue(id, out node) || parts.Count >= 32)
                    throw new IOException("Invalid project folder hierarchy.");
                parts.Add(node.Name);
                id = node.Parent;
            }
            parts.Reverse();
            return parts.Count == 0 ? "Projects" : "Projects / " + String.Join(" / ", parts.ToArray());
        }

        internal List<Folder> Children(Guid parent)
        {
            var result = new List<Folder>();
            foreach (Folder f in folders.Values) if (f.Parent == parent) result.Add(f);
            result.Sort(delegate(Folder a, Folder b) { return NaturalCompare(a.Name,b.Name); });
            return result;
        }

        internal Guid FolderOf(TextureProject project)
        {
            Placement p;
            if (!placements.TryGetValue(Path.GetFileName(project.Folder), out p)) return Guid.Empty;
            return Identity(project.Folder, false) == p.Identity ? p.Folder : Guid.Empty;
        }

        private static Guid ReadGuid(BinaryReader r)
        {
            byte[] bytes = r.ReadBytes(16);
            if (bytes.Length != 16) throw new EndOfStreamException();
            return new Guid(bytes);
        }

        internal static TextureProjectLibrary Load(string root)
        {
            var library = new TextureProjectLibrary(root);
            string file = Path.Combine(root,Catalog);
            if (!File.Exists(file)) return library;
            using (var r = new BinaryReader(new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read | FileShare.Delete)))
            {
                if (r.BaseStream.Length > 16 * 1024 * 1024 || r.ReadInt32() != Magic) throw new IOException("Unrecognized project folder catalog.");
                library.revision = ReadGuid(r);
                int count = ReadCount(r);
                for (int i=0; i<count; i++)
                {
                    var f = new Folder { Id=ReadGuid(r), Parent=ReadGuid(r), Name=r.ReadString() };
                    if (f.Id==Guid.Empty || library.folders.ContainsKey(f.Id) || !ValidName(f.Name)) throw new IOException("Invalid project folder.");
                    library.folders.Add(f.Id,f);
                }
                foreach (Folder f in library.folders.Values) library.FolderPath(f.Id);
                count=ReadCount(r);
                for (int i=0; i<count; i++)
                {
                    string name=r.ReadString();
                    var p = new Placement { Folder=ReadGuid(r), Identity=ReadGuid(r) };
                    if (!ValidNameForPlacement(name) || !library.folders.ContainsKey(p.Folder) || library.placements.ContainsKey(name) || p.Identity == Guid.Empty)
                        throw new IOException("Invalid project folder assignment.");
                    library.placements.Add(name,p);
                }
                if (r.BaseStream.Position!=r.BaseStream.Length) throw new IOException("Invalid project folder catalog.");
            }
            return library;
        }

        private static int ReadCount(BinaryReader r)
        {
            int count=r.ReadInt32();
            if (count<0 || count>MaxCount) throw new IOException("Invalid project folder catalog size.");
            return count;
        }

        private static bool ValidNameForPlacement(string name)
        {
            return !String.IsNullOrEmpty(name) && name!="." && name!=".." &&
                name.IndexOfAny(Path.GetInvalidFileNameChars())<0 && Path.GetFileName(name)==name;
        }

        // The stable lock serializes Maker and Studio. A failed edit never publishes half a list.
        private TextureProjectLibrary Change(Action<TextureProjectLibrary> edit, bool checkRevision)
        {
            Directory.CreateDirectory(Root);
            using (new FileStream(Path.Combine(Root,Catalog+".lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))
            {
                TextureProjectLibrary current=Load(Root);
                if (checkRevision && current.revision != revision) throw new IOException("The project folders changed. Refresh the list and try again.");
                edit(current);
                current.revision=Guid.NewGuid();
                string file=Path.Combine(Root,Catalog), temp=file+"."+current.revision.ToString("N")+".tmp";
                try
                {
                    using (var w=new BinaryWriter(new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)))
                    {
                        if (current.folders.Count>MaxCount || current.placements.Count>MaxCount) throw new IOException("The project folder catalog is full.");
                        w.Write(Magic); w.Write(current.revision.ToByteArray()); w.Write(current.folders.Count);
                        foreach (Folder f in current.folders.Values) { w.Write(f.Id.ToByteArray()); w.Write(f.Parent.ToByteArray()); w.Write(f.Name); }
                        w.Write(current.placements.Count);
                        foreach (var p in current.placements) { w.Write(p.Key); w.Write(p.Value.Folder.ToByteArray()); w.Write(p.Value.Identity.ToByteArray()); }
                    }
                    if (File.Exists(file)) File.Replace(temp,file,null); else File.Move(temp,file);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
                return current;
            }
        }

        private static bool ValidName(string name)
        {
            return !String.IsNullOrEmpty(name) && name.Length<=70 && name!= "." && name!= ".."
                && name.Trim()==name && name.IndexOfAny(Path.GetInvalidFileNameChars())<0;
        }

        private bool NameUsed(Guid parent,string name)
        {
            foreach (Folder f in folders.Values)
                if (f.Parent==parent && String.Equals(f.Name,name,StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        internal TextureProjectLibrary Create(Guid parent, string name, Guid id)
        {
            name=(name??"").Trim();
            if (!ValidName(name)) throw new IOException("Enter a folder name of 1 to 70 characters without slashes or special filename characters.");
            return Change(delegate(TextureProjectLibrary lib)
            {
                if (!lib.Contains(parent)) throw new IOException("The parent folder no longer exists.");
                if (lib.NameUsed(parent,name)) throw new IOException("A folder with that name already exists here.");
                lib.folders.Add(id,new Folder { Id=id, Parent=parent, Name=name });
                lib.FolderPath(id);
            },true);
        }

        // By Claude (0.50.97): rename a folder. Only the catalog changes; projects stay where they are on disk.
        internal TextureProjectLibrary Rename(Guid id, string name)
        {
            name=(name??"").Trim();
            if (id==Guid.Empty || !Contains(id)) throw new IOException("Choose a project folder first.");
            if (!ValidName(name)) throw new IOException("Enter a folder name of 1 to 70 characters without slashes or special filename characters.");
            return Change(delegate(TextureProjectLibrary lib)
            {
                Folder f;
                if (!lib.folders.TryGetValue(id,out f)) throw new IOException("The folder no longer exists. Refresh the list.");
                foreach (Folder other in lib.folders.Values)
                    if (other.Id!=id && other.Parent==f.Parent && String.Equals(other.Name,name,StringComparison.OrdinalIgnoreCase))
                        throw new IOException("A folder with that name already exists here.");
                f.Name=name;
            },true);
        }

        internal TextureProjectLibrary Dissolve(Guid id)
        {
            if (id==Guid.Empty || !Contains(id)) throw new IOException("Choose a project folder first.");
            return Change(delegate(TextureProjectLibrary lib) { lib.LiftFolder(id,lib.Parent(id)); },true);
        }

        private void LiftFolder(Guid id,Guid parent)
        {
            var children=Children(id);
            folders.Remove(id);
            foreach (Folder f in children)
            {
                string basis=f.Name;
                for (int n=2;NameUsed(parent,f.Name);n++)
                {
                    string suffix=" ("+n+")";
                    f.Name=basis.Substring(0,Math.Min(basis.Length,70-suffix.Length))+suffix;
                }
                f.Parent=parent;
            }
            var remove=new List<string>();
            foreach (var p in placements)
            {
                if (p.Value.Folder!=id) continue;
                if (parent==Guid.Empty) remove.Add(p.Key); else p.Value.Folder=parent;
            }
            foreach (string key in remove) placements.Remove(key);
        }

        private static Guid Identity(string folder,bool create)
        {
            string marker=Path.Combine(folder,IdentityFile);
            if (File.Exists(marker))
            {
                using (var r=new BinaryReader(new FileStream(marker,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete)))
                {
                    if (r.BaseStream.Length!=16) throw new IOException("Invalid project library identifier in "+Path.GetFileName(folder)+".");
                    return ReadGuid(r);
                }
            }
            if (!create) return Guid.Empty;
            Guid id=Guid.NewGuid();
            string temp=marker+"."+id.ToString("N")+".tmp";
            try { File.WriteAllBytes(temp,id.ToByteArray()); File.Move(temp,marker); }
            finally { if (File.Exists(temp)) File.Delete(temp); }
            return id;
        }

        private void Assign(string path,Guid dest)
        {
            string key=Path.GetFileName(path);
            if (dest==Guid.Empty) placements.Remove(key);
            else placements[key]=new Placement { Folder=dest, Identity=Identity(path,true) };
        }

        internal TextureProjectLibrary Move(IList<TextureProject> projects,Guid dest)
        {
            return Change(delegate(TextureProjectLibrary lib)
            {
                if (!lib.Contains(dest)) throw new IOException("The destination folder no longer exists.");
                foreach (TextureProject p in projects)
                {
                    if (p==null || !p.IsSaved || !String.Equals(Path.GetDirectoryName(Path.GetFullPath(p.Folder)).TrimEnd(Path.DirectorySeparatorChar),Root.TrimEnd(Path.DirectorySeparatorChar),StringComparison.OrdinalIgnoreCase) ||
                        (File.GetAttributes(p.Folder)&FileAttributes.ReparsePoint)!=0)
                        throw new IOException("A selected project is outside the library or unavailable. Refresh the list.");
                    using (new FileStream(Path.Combine(p.Folder,".saving"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))
                    {
                        if (!TextureProjectStore.IsCurrentLibraryProject(p)) throw new IOException("A selected project changed. Refresh the list and try again.");
                        lib.Assign(p.Folder,dest);
                    }
                }
            },true);
        }

        // A project can be created in one host while its folder is dissolved in the other.
        // Saving the work still succeeds and the project is discoverable at the root.
        internal static void PlaceNew(string path,Guid dest)
        {
            if (dest==Guid.Empty) return;
            new TextureProjectLibrary(Path.GetDirectoryName(path)).Change(delegate(TextureProjectLibrary lib)
            {
                if (lib.Contains(dest)) lib.Assign(path,dest);
            },false);
        }

        internal static int NaturalCompare(string a,string b)
        {
            int i=0,j=0;
            while(i<a.Length && j<b.Length)
            {
                if (a[i]>='0' && a[i]<='9' && b[j]>='0' && b[j]<='9')
                {
                    int ae=i,be=j;
                    while (ae<a.Length && a[ae]>='0' && a[ae]<='9') ae++;
                    while (be<b.Length && b[be]>='0' && b[be]<='9') be++;
                    int az=i,bz=j;
                    while (az<ae-1 && a[az]=='0') az++;
                    while (bz<be-1 && b[bz]=='0') bz++;
                    int c=(ae-az).CompareTo(be-bz);
                    if (c==0) c=String.CompareOrdinal(a,az,b,bz,ae-az);
                    if (c!=0) return c;
                    i=ae; j=be;
                }
                else
                {
                    int c=Char.ToUpperInvariant(a[i]).CompareTo(Char.ToUpperInvariant(b[j]));
                    if (c!=0) return c;
                    i++; j++;
                }
            }
            int suffix=(a.Length-i).CompareTo(b.Length-j);
            return suffix!=0?suffix:StringComparer.OrdinalIgnoreCase.Compare(a,b);
        }
    }
}
