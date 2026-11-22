using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ClothingFitPreview
{
    internal sealed class TextureProjectEntry
    {
        internal string Key, ItemKey, Garment, Mesh, Material, Property, TextureLabel, Geometry, CharacterKey, MeshPath;
        internal string SavedIdentity, SharedGroup;
        // By Claude (0.43.34): inventory version 4. Empty/zero in older projects.
        internal string CharacterName = "", BodyName = "";
        internal long SavedAt;
        internal int Slot, MeshCount, VertexCount, LayerCount, ItemSlot;
        internal bool IsAccessory, IsCharacter;
        // Null means a legacy index whose layers have not yet been inspected.
        internal bool? HasPaint;
        internal string GarmentGroupKey
        {
            get { return ItemKey.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + ItemKey + "|" + ItemSlot.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + CharacterKey; }
        }
        internal Guid Payload;
        internal TextureProjectEntry Copy() { return (TextureProjectEntry)MemberwiseClone(); }

        internal TextureProjectEntry WithPayload(Guid payload)
        {
            var copy = Copy();
            copy.Payload = payload;
            return copy;
        }
    }

    internal sealed class TextureProjectChecklist
    {
        internal sealed class Entry { internal TextureProjectEntry Info; internal bool Checked; }
        internal bool Enabled;
        internal readonly List<Entry> Rows=new List<Entry>();
    }

    internal sealed class TextureProject
    {
        internal string Folder { get; set; }
        internal string DisplayName;
        internal string Name { get { return DisplayName ?? Path.GetFileName(Folder); } }
        internal Guid Revision;
        internal TextureProjectChecklist Checklist;
        internal bool OwnsFolder;
        internal string RequestedName;
        internal bool IsSaved { get { return Revision != Guid.Empty; } }
        internal List<TextureProjectEntry> Entries = new List<TextureProjectEntry>();
        // Explicit Material Editor sends can occur after the last project save.
        // Keep only fingerprints here; editable layers still use their saved base.
        internal readonly Dictionary<string,string> PendingSends = new Dictionary<string,string>();
        internal Dictionary<string,string> SavedSends;
        internal TextureProject(string folder) { Folder = folder; }
    }

    internal sealed class TextureProjectWrite
    {
        internal readonly TextureProjectEntry Entry;
        internal readonly Action<Stream> Write;
        internal readonly object SharedDocument;
        // By Claude (0.50.45): a small picture of the saved texture for the Projects inspector
        // (RGBA rows, bottom row first, as Unity stores textures). Optional; null writes none.
        internal Func<TexturePreviewImage> Preview;
        internal TextureProjectWrite(TextureProjectEntry entry, Action<Stream> write, object sharedDocument = null)
        {
            Entry = entry; Write = write; SharedDocument = sharedDocument;
        }
    }

    // By Claude (0.50.45)
    internal sealed class TexturePreviewImage
    {
        internal int Width, Height;
        internal byte[] Rgba;
    }

    // Indexes are lightweight inventories. Payloads are immutable, existing single-texture
    // edits files. No reader sees new entries until the complete index is committed.
    internal static partial class TextureProjectStore
    {
        private const string IndexName = "project.cfindex", PayloadDirectory = "textures";
        // Version 4 (By Claude, 0.43.34): each entry adds character name, body
        // (uncensor) name and save time; a flag then says whether a checklist follows.
        private const int Magic = 0x50465443, Version = 4, MaxEntries = 8192, MaxStringBytes = 8192;
        private const long MaxIndexBytes = 16 * 1024 * 1024;
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        private const string SendFile = "material-editor.cfsent";

        private static Dictionary<string,string> ReadSends(string folder)
        {
            var images=new Dictionary<string,string>(StringComparer.Ordinal);
            string path=Path.Combine(folder,SendFile);
            if(!File.Exists(path))return images;
            using(var stream=File.OpenRead(path))
            using(var reader=new BinaryReader(stream))
            {
                if(stream.Length>8*1024*1024 || reader.ReadInt32()!=0x31534643)
                    throw new IOException("The project's Material Editor receipts could not be read.");
                int count=reader.ReadInt32();
                if(count<0 || count>MaxEntries*2)throw new IOException("Invalid Material Editor receipt count.");
                for(int i=0;i<count;i++)images.Add(ReadText(reader),ReadText(reader));
                if(stream.Position!=stream.Length)throw new IOException("Invalid Material Editor receipts.");
            }
            return images;
        }

        internal static string SentImage(TextureProject project,string key)
        {
            string value;
            if(project.PendingSends.TryGetValue(key,out value))return value;
            if(!project.IsSaved)return null;
            if(project.SavedSends==null)project.SavedSends=ReadSends(project.Folder);
            return project.SavedSends.TryGetValue(key,out value)?value:null;
        }

        internal static void RememberSend(TextureProject project,string key,string stamp)
        {
            // Several cards or outfits can have different recent sends from the same project.
            var versions=new List<string>((SentImage(project,key)??"").Split(new[]{';'},StringSplitOptions.RemoveEmptyEntries));
            versions.Remove(stamp);
            versions.Insert(0,stamp);
            if(versions.Count>4)versions.RemoveAt(versions.Count-1);
            project.PendingSends[key]=string.Join(";",versions.ToArray());
        }

        internal static void FlushSends(TextureProject project)
        {
            if(!project.IsSaved || project.PendingSends.Count==0)return;
            string lockPath=Path.Combine(project.Folder,".saving");
            using(var writing=new FileStream(lockPath,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))
            {
                if(ReadIndex(project.Folder).Revision!=project.Revision)throw new IOException("The project changed on disk. Reopen it before sending again.");
                var images=ReadSends(project.Folder);
                foreach(var item in project.PendingSends)images[item.Key]=item.Value;
                if(images.Count>MaxEntries*2)throw new IOException("The project's Material Editor receipt limit was reached.");
                string dest=Path.Combine(project.Folder,SendFile), temp=dest+"."+Guid.NewGuid().ToString("N")+".tmp";
                try
                {
                    using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    using(var writer=new BinaryWriter(file))
                    {
                        writer.Write(0x31534643);writer.Write(images.Count);
                        foreach(var image in images){WriteText(writer,image.Key);WriteText(writer,image.Value);}
                    }
                    if(File.Exists(dest))File.Replace(temp,dest,null);else File.Move(temp,dest);
                    project.SavedSends=images;project.PendingSends.Clear();
                }
                finally {TryDeleteFile(temp);}
            }
            TryDeleteFile(lockPath);
        }

        internal static TextureProject New(string root, string name)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0 || name.Length > 70 || name[0] == '.' || name.EndsWith(".") ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) != -1 || IsDeviceName(name))
                throw new IOException("Choose a project name of up to 70 characters that Windows can use as a folder name.");
            return new TextureProject(AvailableFolder(Path.GetFullPath(root), name)) { RequestedName = name };
        }

        private static bool IsDeviceName(string name)
        {
            string stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
            if (stem == "CON" || stem == "PRN" || stem == "AUX" || stem == "NUL" ||
                stem == "CONIN$" || stem == "CONOUT$") return true;
            return stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) &&
                "123456789¹²³".IndexOf(stem[3]) >= 0;
        }

        private static string AvailableFolder(string root, string name)
        {
            string result = Path.Combine(root, name);
            for (int n = 1; Directory.Exists(result) || File.Exists(result); n++)
                result = Path.Combine(root, name + " (" + n + ")");
            return result;
        }

        internal static List<TextureProject> List(string root, Action<string> reportUnreadable = null)
        {
            var result = new List<TextureProject>();
            if (!Directory.Exists(root)) return result;
            foreach (string folder in Directory.GetDirectories(root))
            {
                string index = Path.Combine(folder, IndexName);
                if (!File.Exists(index)) continue;
                try { result.Add(ReadIndex(folder)); }
                catch (IOException e) { if (reportUnreadable != null) reportUnreadable(Path.GetFileName(folder) + ": " + e.Message); }
                catch (UnauthorizedAccessException e) { if (reportUnreadable != null) reportUnreadable(Path.GetFileName(folder) + ": " + e.Message); }
            }
            result.Sort(delegate(TextureProject a, TextureProject b) { return StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name); });
            return result;
        }

        private static void ReserveFolder(TextureProject project)
        {
            if (project.OwnsFolder) return;
            string root = Path.GetDirectoryName(project.Folder), name = project.RequestedName ?? project.Name;
            Directory.CreateDirectory(root);
            // Moving an empty directory makes claiming a name exclusive across Maker and Studio.
            string staging = Path.Combine(root, ".cf-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(staging);
            try
            {
                while (true)
                {
                    string folder = AvailableFolder(root, name);
                    try { Directory.Move(staging, folder); }
                    catch (IOException) { if (!Directory.Exists(folder) && !File.Exists(folder)) throw; continue; }
                    project.Folder = folder;
                    project.OwnsFolder = true;
                    break;
                }
            }
            finally { TryDeleteEmpty(staging); }
        }

        internal static string ProjectExportFolder(string projectFolder)
        {
            string custom = PluginOutputPaths.Get(PluginOutputPaths.Folder.Exports);
            return custom.Length == 0 ? Path.Combine(projectFolder, "exports") : Path.Combine(custom, Path.GetFileName(projectFolder));
        }

        internal static string EnsureExportFolder(TextureProject project)
        {
            ReserveFolder(project);
            string exports = ProjectExportFolder(project.Folder);
            Directory.CreateDirectory(exports);
            return exports;
        }

        internal static FileStream OpenTexture(TextureProject project, TextureProjectEntry entry)
        {
            if (entry.Payload == Guid.Empty) throw new IOException("The saved texture has no layer file.");
            return new FileStream(PayloadPath(project.Folder, entry.Payload), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        }

        internal static void Save(TextureProject project, IList<TextureProjectWrite> changes, IDictionary<string,bool> knownPaint = null, TextureProjectChecklist checklist = null, HashSet<string> removals = null)
        {
            SaveWithCleanupEvidence(project, changes, knownPaint, checklist, removals, null);
        }

        internal static void SaveWithCleanupEvidence(TextureProject project, IList<TextureProjectWrite> changes, IDictionary<string,bool> knownPaint,
            TextureProjectChecklist checklist, HashSet<string> removals, IDictionary<string,Guid> witnessedUntouched)
        {
            Commit(project, changes, removals, knownPaint, checklist ?? project.Checklist, witnessedUntouched);
        }

        internal static void Remove(TextureProject project, IList<string> entryKeys, TextureProject openProject)
        {
            if (!project.IsSaved || entryKeys == null || entryKeys.Count == 0)
                throw new IOException("Choose a saved garment or texture to remove.");
            if (openProject != null && String.Equals(project.Folder, openProject.Folder, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Close this project in Work before removing saved edits.");
            Commit(project, new TextureProjectWrite[0], new HashSet<string>(entryKeys, StringComparer.Ordinal), null, project.Checklist);
        }

        private const string DisplayNameFile = "project.cfdisplayname";

        internal static void Rename(TextureProject project, TextureProject openProject, string name)
        {
            if (project == null || !project.IsSaved) throw new IOException("Choose a saved project first.");
            if (openProject != null && String.Equals(project.Folder, openProject.Folder, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Close this project in Work before renaming it.");
            name = (name ?? "").Trim();
            if (name.Length == 0 || name.Length > 70 || name.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
                throw new IOException("Enter a project name of 1 to 70 characters.");
            string folder = project.Folder;
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("This project uses a linked folder and cannot be renamed here.");
            string lockFile = Path.Combine(folder, ".saving");
            using (var writing = new FileStream(lockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
            {
                var current = ReadIndex(folder);
                if (current.Revision != project.Revision || current.Name != project.Name)
                    throw new IOException("This project changed on disk. Refresh the list before renaming it.");
                string target = Path.Combine(folder, DisplayNameFile);
                string staging = Path.Combine(folder, ".cf-title-" + Guid.NewGuid().ToString("N"));
                try
                {
                    File.WriteAllText(staging, name);
                    if (File.Exists(target)) File.Replace(staging, target, null);
                    else File.Move(staging, target);
                    project.DisplayName = name;
                }
                finally { TryDeleteFile(staging); }
            }
        }

        private static string ReadDisplayName(string folder)
        {
            try
            {
                string path = Path.Combine(folder, DisplayNameFile);
                if (!File.Exists(path)) return null;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    if (stream.Length > 512) return null;
                    using (var reader = new StreamReader(stream))
                    {
                        string name = reader.ReadToEnd().Trim();
                        return name.Length > 0 && name.Length <= 70 && name.IndexOfAny(new[] { '\r', '\n', '\0' }) < 0 ? name : null;
                    }
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        internal static void DeleteProject(string root, TextureProject project, TextureProject openProject)
        {
            if (project == null || !project.IsSaved) throw new IOException("Choose a saved project first.");
            string folder = Path.GetFullPath(project.Folder);
            if (!String.Equals(Path.GetDirectoryName(folder), Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase) ||
                (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Only a project directly inside the texture painting folder can be deleted here.");
            if (openProject != null && String.Equals(folder, Path.GetFullPath(openProject.Folder), StringComparison.OrdinalIgnoreCase))
                throw new IOException("Close this project in Work before deleting it.");
            string payloads = Path.Combine(folder, PayloadDirectory);
            if (Directory.Exists(payloads) && (File.GetAttributes(payloads) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("This project uses a linked textures folder and cannot be deleted here.");
            string lockFile = Path.Combine(folder, ".saving");
            try
            {
                using (var writing = new FileStream(lockFile,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))
                {
                    var current = ReadIndex(folder);
                    if (current.Revision != project.Revision || current.Name != project.Name)
                        throw new IOException("This project changed on disk. Refresh the list before deleting it.");
                    // Removing the index commits the deletion. Only retire files owned by this
                    // index. Exports and anything the user stored alongside them stay in place.
                    File.Delete(Path.Combine(folder,IndexName));
                    foreach (var entry in current.Entries) { TryDeleteFile(PayloadPath(folder,entry.Payload)); TryDeleteFile(PreviewPath(folder,entry.Payload)); }
                    TryDeleteFile(Path.Combine(folder,SendFile));
                    TryDeleteFile(Path.Combine(folder,DisplayNameFile));
                    TryDeleteFile(Path.Combine(folder,UntouchedFile));
                    TextureProjectUvStore.Delete(folder);
                }
            }
            finally { TryDeleteFile(lockFile); }
            TryDeleteEmpty(payloads);
            TryDeleteEmpty(folder);
        }

        private static void Commit(TextureProject project, IList<TextureProjectWrite> changes, HashSet<string> removals, IDictionary<string,bool> knownPaint, TextureProjectChecklist checklist,
            IDictionary<string,Guid> witnessedUntouched = null)
        {
            bool reserved = project.OwnsFolder;
            string originalFolder = project.Folder;
            ReserveFolder(project);
            string lockFile = Path.Combine(project.Folder, ".saving");
            try
            {
                using (var saving = new FileStream(lockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                {
                    string index = Path.Combine(project.Folder, IndexName);
                    if ((File.Exists(index) ? ReadIndex(project.Folder).Revision : Guid.Empty) != project.Revision)
                        throw new IOException("This project changed on disk. Refresh the project list or reopen it before trying again.");
                    SaveLocked(project, changes, index, removals, knownPaint, checklist);
                    UpdateUntouchedProofs(project, witnessedUntouched);
                }
            }
            catch
            {
                TryDeleteFile(lockFile);
                if (!reserved && !project.IsSaved)
                {
                    TryDeleteEmpty(Path.Combine(project.Folder, PayloadDirectory));
                    TryDeleteEmpty(project.Folder);
                    project.OwnsFolder = false;
                    project.Folder = originalFolder;
                }
                throw;
            }
            TryDeleteFile(lockFile);
        }

        private static void SaveLocked(TextureProject project, IList<TextureProjectWrite> changes, string index, HashSet<string> removals, IDictionary<string,bool> knownPaint, TextureProjectChecklist checklist)
        {
            var merged = new List<TextureProjectEntry>(project.Entries.Count);
            var retired = new HashSet<Guid>();
            foreach (var entry in project.Entries)
            {
                if (removals != null && removals.Contains(entry.Key)) retired.Add(entry.Payload);
                else
                {
                    bool painted;
                    if (!entry.HasPaint.HasValue && knownPaint != null && knownPaint.TryGetValue(entry.Key,out painted))
                    {
                        var updated = entry.Copy();
                        updated.HasPaint = painted;
                        merged.Add(updated);
                    }
                    else merged.Add(entry);
                }
            }
            if (removals != null && project.Entries.Count - merged.Count != removals.Count)
                throw new IOException("One of the selected edits is no longer in this project. Refresh the list.");
            var positions = new Dictionary<string,int>(StringComparer.Ordinal);
            for (int i = 0; i < merged.Count; i++) positions.Add(merged[i].Key, i);
            var written = new HashSet<string>(StringComparer.Ordinal);
            var shared = new Dictionary<object,TextureProjectEntry>();
            var created = new List<Guid>();
            Guid revision = Guid.NewGuid();
            string swap = Path.Combine(project.Folder, ".index-" + revision.ToString("N") + ".tmp");
            bool committed = false;
            try
            {
                if (changes.Count > 0) Directory.CreateDirectory(Path.Combine(project.Folder, PayloadDirectory));
                foreach (var change in changes)
                {
                    var entry = change.Entry;
                    if (entry.LayerCount < 1) throw new IOException("A saved texture needs at least one editable layer.");
                    if (string.IsNullOrEmpty(entry.Key) || !written.Add(entry.Key))
                        throw new IOException("Two texture edits have the same project identity. Your previous save is intact.");
                    TextureProjectEntry same;
                    Guid id;
                    if (change.SharedDocument != null && shared.TryGetValue(change.SharedDocument, out same) &&
                        same.SavedIdentity == entry.SavedIdentity && same.Property == entry.Property) id = same.Payload;
                    else
                    {
                        id = Guid.NewGuid();
                        using (var stream = new FileStream(PayloadPath(project.Folder, id), FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        {
                            created.Add(id);
                            change.Write(stream);
                        }
                        WritePreview(project.Folder, id, change.Preview); // By Claude (0.50.45): never fails the save
                    }
                    var saved = entry.WithPayload(id);
                    if (change.SharedDocument != null) shared[change.SharedDocument] = saved;
                    int position;
                    if (positions.TryGetValue(entry.Key, out position))
                    {
                        retired.Add(merged[position].Payload);
                        merged[position] = saved;
                    }
                    else merged.Add(saved);
                }
                WriteIndex(swap, revision, merged, checklist);
                if (project.IsSaved) File.Replace(swap, index, null); else File.Move(swap, index);
                committed = true;
                project.Entries = merged;
                project.Checklist = checklist;
                project.Revision = revision;
            }
            finally
            {
                TryDeleteFile(swap);
                if (!committed)
                    foreach (Guid id in created) { TryDeleteFile(PayloadPath(project.Folder, id)); TryDeleteFile(PreviewPath(project.Folder, id)); }
            }
            foreach (var entry in merged) retired.Remove(entry.Payload);
            foreach (Guid id in retired) { TryDeleteFile(PayloadPath(project.Folder, id)); TryDeleteFile(PreviewPath(project.Folder, id)); }
        }

        // By Claude (0.50.45): texture previews for the Projects inspector, one small file next to
        // each layer file ("<id>.preview": "CFPV", width, height, RGBA). Older saves have none.
        private const int PreviewMagic = 0x56504643; // "CFPV"
        private static string PreviewPath(string folder, Guid id)
        { return Path.Combine(Path.Combine(folder, PayloadDirectory), id.ToString("N") + ".preview"); }

        private static void WritePreview(string folder, Guid id, Func<TexturePreviewImage> make)
        {
            if (make == null) return;
            string path = PreviewPath(folder, id);
            try
            {
                var image = make();
                if (image == null || image.Rgba == null || image.Width < 1 || image.Height < 1 || image.Width > 256 || image.Height > 256 ||
                    image.Rgba.Length != image.Width * image.Height * 4) return;
                using (var stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
                using (var writer = new BinaryWriter(stream))
                { writer.Write(PreviewMagic); writer.Write(image.Width); writer.Write(image.Height); writer.Write(image.Rgba); }
            }
            catch (Exception) { TryDeleteFile(path); }
        }

        internal static TexturePreviewImage ReadPreview(TextureProject project, Guid payload)
        {
            if (project == null || payload == Guid.Empty) return null;
            try
            {
                string path = PreviewPath(project.Folder, payload);
                if (!File.Exists(path)) return null;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                using (var reader = new BinaryReader(stream))
                {
                    if (stream.Length < 12 || reader.ReadInt32() != PreviewMagic) return null;
                    int w = reader.ReadInt32(), h = reader.ReadInt32();
                    if (w < 1 || h < 1 || w > 256 || h > 256 || stream.Length != 12L + w * h * 4) return null;
                    return new TexturePreviewImage { Width = w, Height = h, Rgba = reader.ReadBytes(w * h * 4) };
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (ArgumentException) { return null; }
        }

        // By Claude (0.43.34): save time of a texture from an older inventory.
        internal static DateTime PayloadTime(TextureProject project, TextureProjectEntry entry)
        {
            if (project == null || entry == null || entry.Payload == Guid.Empty) return DateTime.MinValue;
            try
            {
                string path = PayloadPath(project.Folder, entry.Payload);
                return File.Exists(path) ? File.GetLastWriteTime(path) : DateTime.MinValue;
            }
            catch (IOException) { return DateTime.MinValue; }
            catch (UnauthorizedAccessException) { return DateTime.MinValue; }
            catch (ArgumentException) { return DateTime.MinValue; }
        }

        private static string PayloadPath(string folder, Guid id)
        { return Path.Combine(Path.Combine(folder, PayloadDirectory), id.ToString("N") + ".cfpaint"); }

        private static void TryDeleteFile(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static void TryDeleteEmpty(string path)
        {
            try { if (Directory.Exists(path)) Directory.Delete(path, false); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static void WriteIndex(string path, Guid revision, IList<TextureProjectEntry> entries, TextureProjectChecklist checklist)
        {
            if (entries.Count > MaxEntries) throw new IOException("The project contains too many saved textures.");
            using (var w = new BinaryWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write)))
            {
                w.Write(Magic); w.Write(Version); w.Write(revision.ToByteArray()); w.Write(entries.Count);
                foreach (var e in entries)
                {
                    WriteText(w,e.Key); WriteText(w,e.ItemKey); WriteText(w,e.Garment); WriteText(w,e.Mesh);
                    WriteText(w,e.Material); WriteText(w,e.Property); WriteText(w,e.TextureLabel); WriteText(w,e.Geometry);
                    WriteText(w,e.CharacterKey); WriteText(w,e.MeshPath); WriteText(w,e.SavedIdentity); WriteText(w,e.SharedGroup);
                    w.Write(e.Slot); w.Write(e.MeshCount); w.Write(e.VertexCount); w.Write(e.LayerCount); w.Write(e.ItemSlot);
                    w.Write(e.IsAccessory); w.Write(e.IsCharacter); w.Write(e.Payload.ToByteArray());
                    w.Write((byte)(!e.HasPaint.HasValue ? 0 : e.HasPaint.Value ? 2 : 1));
                    WriteText(w,e.CharacterName); WriteText(w,e.BodyName); w.Write(e.SavedAt);
                    if (w.BaseStream.Length > MaxIndexBytes) throw new IOException("The project inventory is too large.");
                }
                w.Write(checklist!=null);
                if(checklist!=null)
                {
                    if(checklist.Rows.Count>MaxEntries)throw new IOException("Too many remembered painting targets.");
                    w.Write(checklist.Enabled);w.Write(checklist.Rows.Count);
                    var keys=new HashSet<string>(StringComparer.Ordinal);
                    foreach(var row in checklist.Rows)
                    {
                        var e=row.Info;
                        if(!keys.Add(e.Key))throw new IOException("Duplicate checklist target.");
                        WriteText(w,e.Key);WriteText(w,e.ItemKey);WriteText(w,e.CharacterKey);WriteText(w,e.MeshPath);
                        WriteText(w,e.Mesh);WriteText(w,e.Garment);WriteText(w,e.Material);WriteText(w,e.Geometry);
                        w.Write(e.ItemSlot);w.Write(e.Slot);w.Write(e.VertexCount);w.Write(e.MeshCount);
                        w.Write(e.IsCharacter);w.Write(e.IsAccessory);w.Write(row.Checked);
                        if(w.BaseStream.Length>MaxIndexBytes)throw new IOException("The project inventory is too large.");
                    }
                }
            }
        }

        private static void WriteText(BinaryWriter writer, string value)
        {
            byte[] bytes = Utf8.GetBytes(value ?? "");
            if (bytes.Length > MaxStringBytes) throw new IOException("A saved texture identity is too long.");
            writer.Write((ushort)bytes.Length);
            writer.Write(bytes);
        }

        private static TextureProject ReadIndex(string folder)
        {
            using (var r = new BinaryReader(new FileStream(Path.Combine(folder, IndexName), FileMode.Open,
                FileAccess.Read, FileShare.Read | FileShare.Delete)))
            {
                if (r.BaseStream.Length > MaxIndexBytes || r.ReadInt32() != Magic)
                    throw new IOException("Unrecognized project inventory.");
                int version = r.ReadInt32();
                if (version < 1 || version > Version) throw new IOException("Unrecognized project inventory version.");
                var result = new TextureProject(folder) { Revision = ReadGuid(r), OwnsFolder = true, DisplayName = ReadDisplayName(folder) };
                int count = r.ReadInt32();
                if (count < 0 || count > MaxEntries) throw new IOException("Invalid project inventory size.");
                var keys = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < count; i++)
                {
                    var e = new TextureProjectEntry();
                    e.Key=ReadText(r); e.ItemKey=ReadText(r); e.Garment=ReadText(r); e.Mesh=ReadText(r);
                    e.Material=ReadText(r); e.Property=ReadText(r); e.TextureLabel=ReadText(r); e.Geometry=ReadText(r);
                    e.CharacterKey=ReadText(r); e.MeshPath=ReadText(r); e.SavedIdentity=ReadText(r); e.SharedGroup=ReadText(r);
                    e.Slot=r.ReadInt32(); e.MeshCount=r.ReadInt32(); e.VertexCount=r.ReadInt32(); e.LayerCount=r.ReadInt32(); e.ItemSlot=r.ReadInt32();
                    e.IsAccessory=r.ReadBoolean(); e.IsCharacter=r.ReadBoolean(); e.Payload=ReadGuid(r);
                    if (version>=2)
                    {
                        byte paint=r.ReadByte();
                        if (paint>2) throw new IOException("Invalid paint status in project inventory.");
                        if (paint!=0) e.HasPaint=paint==2;
                    }
                    if (version>=4)
                    {
                        e.CharacterName=ReadText(r); e.BodyName=ReadText(r); e.SavedAt=r.ReadInt64();
                        if (e.SavedAt<0 || e.SavedAt>DateTime.MaxValue.Ticks) throw new IOException("Invalid save time in project inventory.");
                    }
                    if (e.Key.Length == 0 || !keys.Add(e.Key) || e.LayerCount < 1)
                        throw new IOException("Invalid saved texture entry.");
                    result.Entries.Add(e);
                }
                if(version==3 || (version>=4 && r.ReadBoolean()))
                {
                    var checklist=new TextureProjectChecklist{Enabled=r.ReadBoolean()};
                    int rows=r.ReadInt32();keys.Clear();
                    if(rows<0 || rows>MaxEntries)throw new IOException("Invalid checklist size.");
                    for(int i=0;i<rows;i++)
                    {
                        var e=new TextureProjectEntry{Key=ReadText(r),ItemKey=ReadText(r),CharacterKey=ReadText(r),MeshPath=ReadText(r),
                            Mesh=ReadText(r),Garment=ReadText(r),Material=ReadText(r),Geometry=ReadText(r),
                            ItemSlot=r.ReadInt32(),Slot=r.ReadInt32(),VertexCount=r.ReadInt32(),MeshCount=r.ReadInt32(),
                            IsCharacter=r.ReadBoolean(),IsAccessory=r.ReadBoolean(),Property="_MainTex",TextureLabel="Main texture"};
                        if(e.Key.Length==0 || !keys.Add(e.Key) || e.Slot<0 || e.VertexCount<=0)throw new IOException("Invalid checklist target.");
                        checklist.Rows.Add(new TextureProjectChecklist.Entry{Info=e,Checked=r.ReadBoolean()});
                    }
                    result.Checklist=checklist;
                }
                if (r.BaseStream.Position != r.BaseStream.Length) throw new IOException("Unexpected data after project inventory.");
                return result;
            }
        }

        private static Guid ReadGuid(BinaryReader r)
        {
            var value = r.ReadBytes(16);
            if (value.Length != 16) throw new EndOfStreamException();
            var guid = new Guid(value);
            if (guid == Guid.Empty) throw new IOException("Invalid project file identifier.");
            return guid;
        }

        private static string ReadText(BinaryReader r)
        {
            int size = r.ReadUInt16();
            if (size > MaxStringBytes) throw new IOException("Invalid project text length.");
            byte[] bytes = r.ReadBytes(size);
            if (bytes.Length != size) throw new EndOfStreamException();
            try { return Utf8.GetString(bytes); }
            catch (DecoderFallbackException) { throw new IOException("Unreadable project text."); }
        }
    }
}
