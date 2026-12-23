using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ClothingFitPreview
{
    internal struct TextureProjectLayerLink
    {
        internal readonly int Layer, Number;
        internal readonly Guid Id;
        internal TextureProjectLayerLink(int layer, Guid id, int number)
        { Layer = layer; Id = id; Number = number; }
    }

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
        // Immutable alongside the corresponding texture payload. Empty for pre-link projects.
        internal TextureProjectLayerLink[] LayerLinks;
        internal bool HasLayerLinks { get { return LayerLinks != null && LayerLinks.Length > 0; } }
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
        internal Guid Revision, SelectionPayload;
        internal int LastLinkGroupNumber;
        internal bool SkipLinkedDeleteConfirmation, SavedSkipLinkedDeleteConfirmation;
        internal bool AutosaveEnabled;
        internal int AutosaveMinutes = 5;
        internal int NextLinkGroupNumber()
        {
            if (LastLinkGroupNumber == int.MaxValue) throw new InvalidOperationException("This project has used all linked layer numbers.");
            return LastLinkGroupNumber + 1;
        }
        internal TextureProjectChecklist Checklist;
        internal bool OwnsFolder;
        internal string RequestedName;
        internal Guid RequestedLibraryFolder;
        internal string CreatedFor;
        internal bool CreatedForItem;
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
        private const int Magic = 0x50465443, Version = 6, MaxEntries = 8192, MaxStringBytes = 8192;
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
            name = ValidProjectName(name);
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

        internal static DateTime SavedIndexTime(TextureProject p) { return File.GetLastWriteTime(Path.Combine(p.Folder,IndexName)); }

        internal static bool IsCurrentLibraryProject(TextureProject project)
        {
            return ReadIndex(project.Folder).Revision == project.Revision;
        }

        private const string OriginFile = "project.cforigin";
        private static void ReadLibraryOrigin(TextureProject project)
        {
            string path=Path.Combine(project.Folder,OriginFile);
            if (!File.Exists(path)) return;
            try
            {
                using (var r=new BinaryReader(new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete)))
                {
                    if (r.BaseStream.Length>4096) return;
                    bool item=r.ReadBoolean();
                    project.CreatedFor=r.ReadString();
                    project.CreatedForItem=item;
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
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
                if (project.CreatedFor!=null)
                    using (var w=new BinaryWriter(new FileStream(Path.Combine(staging,OriginFile),FileMode.CreateNew,FileAccess.Write)))
                    {
                        w.Write(project.CreatedForItem);
                        w.Write(project.CreatedFor.Substring(0,Math.Min(512,project.CreatedFor.Length)));
                    }
                while (true)
                {
                    string folder = AvailableFolder(root, name);
                    try { Directory.Move(staging, folder); }
                    catch (IOException) { if (!Directory.Exists(folder) && !File.Exists(folder)) throw; continue; }
                    try { TextureProjectLibrary.PlaceNew(folder,project.RequestedLibraryFolder); }
                    catch
                    {
                        TryDeleteFile(Path.Combine(folder,OriginFile));
                        TryDeleteFile(Path.Combine(folder,TextureProjectLibrary.IdentityFile));
                        TryDeleteEmpty(folder);
                        throw;
                    }
                    project.Folder = folder;
                    project.OwnsFolder = true;
                    break;
                }
            }
            finally { TryDeleteFile(Path.Combine(staging,OriginFile)); TryDeleteEmpty(staging); }
        }

        internal static string ProjectExportFolder(string projectFolder)
        {
            string custom = PluginOutputPaths.Get(PluginOutputPaths.Folder.Exports);
            return custom.Length == 0 ? Path.Combine(projectFolder, "exports") : ExternalExportFolder(projectFolder, custom, false);
        }

        internal static string EnsureExportFolder(TextureProject project)
        {
            ReserveFolder(project);
            string custom = PluginOutputPaths.Get(PluginOutputPaths.Folder.Exports);
            if (custom.Length > 0)
                using (new FileStream(Path.Combine(project.Folder, ".saving"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                    return ExternalExportFolder(project.Folder, custom, true);
            string exports = Path.Combine(project.Folder, "exports");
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
            name = ValidProjectName(name);
            string folder = project.Folder;
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("This project uses a linked folder and cannot be renamed here.");
            string lockFile = Path.Combine(folder, ".saving");
            string parent = Path.GetDirectoryName(folder);
            string destination = Path.Combine(parent, name);
            string oldName = Path.GetFileName(folder);
            using (TextureProjectLibrary.LockCatalog(parent))
            {
                using (new FileStream(lockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                {
                    var current = ReadIndex(folder);
                    if (current.Revision != project.Revision || current.Name != project.Name)
                        throw new IOException("This project changed on disk. Refresh the list before renaming it.");
                    if (!String.Equals(oldName, name, StringComparison.OrdinalIgnoreCase) && (Directory.Exists(destination) || File.Exists(destination)))
                        throw new IOException("A file or folder already uses that name. Choose another project name.");
                    if (oldName != name)
                    {
                        RememberExistingExports(folder);
                        TextureProjectLibrary.RecordRename(parent,folder,name);
                        // Preserve the old title if the move fails, even across a process exit.
                        if (current.DisplayName != null)
                            WriteSmallFile(Path.Combine(folder,DisplayNameFile), oldName + "\n" + current.DisplayName);
                    }
                    else File.Delete(Path.Combine(folder, DisplayNameFile));
                }
                // A single, non-replacing Windows rename also supports a case-only change.
                if (oldName != name && !MoveProjectDirectory(folder, destination, 0))
                    throw new IOException("Could not rename the project folder. " +
                        new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error()).Message);
                project.Folder = destination;
                project.DisplayName = null;
                TryDeleteFile(Path.Combine(destination, DisplayNameFile));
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
                    if (stream.Length > 1024) return null;
                    using (var reader = new StreamReader(stream))
                    {
                        string name = reader.ReadToEnd().Trim();
                        int split = name.IndexOf('\n');
                        if (split >= 0)
                        {
                            if (name.Substring(0,split) != Path.GetFileName(folder)) return null;
                            name = name.Substring(split + 1);
                        }
                        return name.Length > 0 && name.Length <= 70 && name.IndexOfAny(new[] { '\r', '\n', '\0' }) < 0 ? name : null;
                    }
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        internal static void DeleteProject(string root, TextureProject project, TextureProject openProject)
        {
            using (var deletion=PrepareDeletion(root,project,openProject)) deletion.Commit();
        }

        internal sealed class PreparedDeletion : IDisposable
        {
            internal readonly TextureProject Current;
            private readonly FileStream lease;
            private bool removed;
            internal PreparedDeletion(TextureProject current,FileStream lease) { Current=current; this.lease=lease; }

            internal void Commit()
            {
                string folder=Current.Folder;
                File.Delete(Path.Combine(folder,IndexName));
                removed=true;
                foreach (var entry in Current.Entries) { TryDeleteFile(PayloadPath(folder,entry.Payload)); TryDeleteFile(PreviewPath(folder,entry.Payload)); }
                TryDeleteFile(Path.Combine(folder,SendFile));
                TryDeleteFile(Path.Combine(folder,DisplayNameFile));
                TryDeleteFile(Path.Combine(folder,ExportLeafFile));
                TryDeleteFile(Path.Combine(folder,OriginFile));
                TryDeleteFile(Path.Combine(folder,TextureProjectLibrary.IdentityFile));
                TryDeleteFile(Path.Combine(folder,UntouchedFile));
                TryDeleteFile(Path.Combine(folder, LinkedDeletePreferenceFile));
                TryDeleteFile(Path.Combine(folder, AutosavePreferenceFile));
                if (Current.SelectionPayload != Guid.Empty) TryDeleteFile(SelectionPath(folder, Current.SelectionPayload));
                TextureProjectUvStore.Delete(folder);
                TextureProjectPathStore.Delete(folder); // By Claude (0.50.284)
            }

            public void Dispose()
            {
                string folder=Current.Folder;
                lease.Dispose();
                TryDeleteFile(Path.Combine(folder,".saving"));
                if (!removed) return;
                TryDeleteEmpty(Path.Combine(folder,PayloadDirectory));
                TryDeleteEmpty(folder);
            }
        }

        internal static PreparedDeletion PrepareDeletion(string root,TextureProject project,TextureProject openProject)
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
            var lease=new FileStream(lockFile,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
            try
            {
                var current=ReadIndex(folder);
                if (current.Revision!=project.Revision || current.Name!=project.Name)
                    throw new IOException("This project changed on disk. Refresh the list before deleting it.");
                return new PreparedDeletion(current,lease);
            }
            catch { lease.Dispose(); TryDeleteFile(lockFile); throw; }

        }

        private static void Commit(TextureProject project, IList<TextureProjectWrite> changes, HashSet<string> removals, IDictionary<string,bool> knownPaint, TextureProjectChecklist checklist,
            IDictionary<string,Guid> witnessedUntouched = null, bool replaceSelections = false, Action<Stream> writeSelections = null)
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
                    var disk = File.Exists(index) ? ReadIndex(project.Folder) : null;
                    if ((disk != null ? disk.Revision : Guid.Empty) != project.Revision)
                        throw new IOException("This project changed on disk. Refresh the project list or reopen it before trying again.");
                    if (disk != null && disk.SkipLinkedDeleteConfirmation)
                        project.SkipLinkedDeleteConfirmation = project.SavedSkipLinkedDeleteConfirmation = true;
                    SaveLocked(project, changes, index, removals, knownPaint, checklist, replaceSelections, writeSelections);
                    UpdateUntouchedProofs(project, witnessedUntouched);
                }
            }
            catch
            {
                TryDeleteFile(lockFile);
                if (!reserved && !project.IsSaved)
                {
                    TryDeleteEmpty(Path.Combine(project.Folder, PayloadDirectory));
                    TryDeleteFile(Path.Combine(project.Folder,OriginFile));
                    TryDeleteFile(Path.Combine(project.Folder,TextureProjectLibrary.IdentityFile));
                    TryDeleteEmpty(project.Folder);
                    project.OwnsFolder = false;
                    project.Folder = originalFolder;
                }
                throw;
            }
            TryDeleteFile(lockFile);
        }

        internal static string SelectionPath(string folder, Guid id)
        {
            return Path.Combine(folder, "selections-" + id.ToString("N") + ".cfsel");
        }

        private const string LinkedDeletePreferenceFile = "skip-linked-layer-delete.cfpref";
        private const string AutosavePreferenceFile = "autosave.cfpref";

        private static bool IsAutosaveInterval(int minutes)
        {
            return minutes == 2 || minutes == 5 || minutes == 10;
        }

        private static void ReadAutosavePreferences(TextureProject project)
        {
            string path = Path.Combine(project.Folder, AutosavePreferenceFile);
            if (!File.Exists(path)) return;
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    if (stream.Length != 2) return;
                    int enabled = stream.ReadByte(), minutes = stream.ReadByte();
                    if ((enabled != 0 && enabled != 1) || !IsAutosaveInterval(minutes)) return;
                    project.AutosaveEnabled = enabled == 1;
                    project.AutosaveMinutes = minutes;
                }
            }
            // An unreadable preference should never prevent access to the artwork.
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static void WriteAutosavePreferences(string folder, bool enabled, int minutes)
        {
            string path = Path.Combine(folder, AutosavePreferenceFile);
            string staging = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(staging, new byte[] { (byte)(enabled ? 1 : 0), (byte)minutes });
                if (File.Exists(path)) File.Replace(staging, path, null);
                else File.Move(staging, path);
            }
            finally { TryDeleteFile(staging); }
        }

        internal static void SetAutosavePreferences(TextureProject project, bool enabled, int minutes)
        {
            if (!IsAutosaveInterval(minutes)) throw new ArgumentOutOfRangeException("minutes");
            if (project.AutosaveEnabled == enabled && project.AutosaveMinutes == minutes) return;
            if (project.IsSaved)
            {
                string lockFile = Path.Combine(project.Folder, ".saving");
                using (new FileStream(lockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                {
                    var disk = ReadIndex(project.Folder);
                    if (disk.Revision != project.Revision || disk.AutosaveEnabled != project.AutosaveEnabled ||
                        disk.AutosaveMinutes != project.AutosaveMinutes)
                        throw new IOException("This project changed on disk. Reopen it before changing autosave.");
                    WriteAutosavePreferences(project.Folder, enabled, minutes);
                }
                TryDeleteFile(lockFile);
            }
            project.AutosaveEnabled = enabled;
            project.AutosaveMinutes = minutes;
        }

        // This is a project UI preference. Remember it even if the user later discards
        // the painting session. A new project first needs a successfully saved identity.
        internal static void RememberLinkedDeleteConfirmation(TextureProject project)
        {
            project.SkipLinkedDeleteConfirmation = true;
            if (!project.IsSaved || project.SavedSkipLinkedDeleteConfirmation) return;
            string lockFile = Path.Combine(project.Folder, ".saving");
            bool locked = false;
            try
            {
                using (new FileStream(lockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                {
                    locked = true;
                    if (ReadIndex(project.Folder).Revision != project.Revision) return;
                    TrySaveLinkedDeletePreference(project);
                }
            }
            // Keep the option for the current session if a different editor is saving or
            // the project is read-only. A later successful save retries it.
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            finally { if (locked) TryDeleteFile(lockFile); }
        }

        private static void TrySaveLinkedDeletePreference(TextureProject project)
        {
            if (!project.SkipLinkedDeleteConfirmation || project.SavedSkipLinkedDeleteConfirmation) return;
            try
            {
                string path = Path.Combine(project.Folder, LinkedDeletePreferenceFile);
                if (!File.Exists(path))
                    using (new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
                project.SavedSkipLinkedDeleteConfirmation = true;
            }
            // Preference storage is best effort. It must never block an artwork save.
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        internal static void SaveWithSelections(TextureProject project, IList<TextureProjectWrite> changes, IDictionary<string,bool> knownPaint,
            TextureProjectChecklist checklist, HashSet<string> removals, IDictionary<string,Guid> witnesses, Action<Stream> writeSelections)
        {
            Commit(project, changes, removals, knownPaint, checklist ?? project.Checklist, witnesses, true, writeSelections);
        }

        private static void SaveLocked(TextureProject project, IList<TextureProjectWrite> changes, string index, HashSet<string> removals,
            IDictionary<string,bool> knownPaint, TextureProjectChecklist checklist, bool replaceSelections, Action<Stream> writeSelections)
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
            Guid oldSelections = project.SelectionPayload;
            Guid selections = replaceSelections ? Guid.Empty : oldSelections;
            bool committed = false, wroteInitialAutosavePreferences = false;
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
                if (replaceSelections && writeSelections != null)
                {
                    selections = Guid.NewGuid();
                    using (var stream = new FileStream(SelectionPath(project.Folder, selections), FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        writeSelections(stream);
                }
                WriteIndex(swap, revision, merged, checklist, selections, project.LastLinkGroupNumber);
                // A new project has no stable folder until the first save reserves one.
                if (!project.IsSaved && (project.AutosaveEnabled || project.AutosaveMinutes != 5))
                {
                    WriteAutosavePreferences(project.Folder, project.AutosaveEnabled, project.AutosaveMinutes);
                    wroteInitialAutosavePreferences = true;
                }
                if (project.IsSaved) File.Replace(swap, index, null); else File.Move(swap, index);
                committed = true;
                project.Entries = merged;
                project.Checklist = checklist;
                project.SelectionPayload = selections;
                project.Revision = revision;
            }
            finally
            {
                TryDeleteFile(swap);
                if (!committed && wroteInitialAutosavePreferences)
                    TryDeleteFile(Path.Combine(project.Folder, AutosavePreferenceFile));
                if (!committed && selections != oldSelections && selections != Guid.Empty)
                    TryDeleteFile(SelectionPath(project.Folder, selections));
                if (!committed)
                    foreach (Guid id in created) { TryDeleteFile(PayloadPath(project.Folder, id)); TryDeleteFile(PreviewPath(project.Folder, id)); }
            }
            TrySaveLinkedDeletePreference(project);
            if (replaceSelections && oldSelections != Guid.Empty) TryDeleteFile(SelectionPath(project.Folder, oldSelections));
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

        private static void WriteIndex(string path, Guid revision, IList<TextureProjectEntry> entries, TextureProjectChecklist checklist, Guid selections, int lastLinkNumber)
        {
            if (entries.Count > MaxEntries) throw new IOException("The project contains too many saved textures.");
            ValidateLayerLinks(entries, lastLinkNumber);
            int version = lastLinkNumber != 0 ? Version : selections != Guid.Empty ? 5 : 4;
            using (var w = new BinaryWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write)))
            {
                w.Write(Magic); w.Write(version); w.Write(revision.ToByteArray()); w.Write(entries.Count);
                if (version >= 6) w.Write(lastLinkNumber);
                foreach (var e in entries)
                {
                    WriteText(w,e.Key); WriteText(w,e.ItemKey); WriteText(w,e.Garment); WriteText(w,e.Mesh);
                    WriteText(w,e.Material); WriteText(w,e.Property); WriteText(w,e.TextureLabel); WriteText(w,e.Geometry);
                    WriteText(w,e.CharacterKey); WriteText(w,e.MeshPath); WriteText(w,e.SavedIdentity); WriteText(w,e.SharedGroup);
                    w.Write(e.Slot); w.Write(e.MeshCount); w.Write(e.VertexCount); w.Write(e.LayerCount); w.Write(e.ItemSlot);
                    w.Write(e.IsAccessory); w.Write(e.IsCharacter); w.Write(e.Payload.ToByteArray());
                    w.Write((byte)(!e.HasPaint.HasValue ? 0 : e.HasPaint.Value ? 2 : 1));
                    WriteText(w,e.CharacterName); WriteText(w,e.BodyName); w.Write(e.SavedAt);
                    if (version >= 6)
                    {
                        w.Write((byte)(e.HasLayerLinks ? e.LayerLinks.Length : 0));
                        if (e.HasLayerLinks) foreach (var link in e.LayerLinks)
                        { w.Write((byte)link.Layer); w.Write(link.Id.ToByteArray()); w.Write(link.Number); }
                    }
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
                if (version >= 6) w.Write(selections != Guid.Empty);
                if (selections != Guid.Empty) w.Write(selections.ToByteArray());
                if (w.BaseStream.Length > MaxIndexBytes) throw new IOException("The project inventory is too large.");
            }
        }

        private static void ValidateLayerLinks(IList<TextureProjectEntry> entries, int lastNumber)
        {
            if (lastNumber < 0) throw new IOException("Invalid linked layer counter.");
            var ids = new Dictionary<int,Guid>();
            var numbers = new Dictionary<Guid,int>();
            foreach (var entry in entries)
            {
                if (!entry.HasLayerLinks) continue;
                var members = new HashSet<Guid>();
                int previous = -1;
                foreach (var link in entry.LayerLinks)
                {
                    Guid id;
                    int number;
                    if (link.Layer <= previous || link.Layer >= entry.LayerCount || link.Layer >= 16 ||
                        link.Number < 1 || link.Number > lastNumber || link.Id == Guid.Empty || !members.Add(link.Id) ||
                        (ids.TryGetValue(link.Number, out id) && id != link.Id) ||
                        (numbers.TryGetValue(link.Id, out number) && number != link.Number))
                        throw new IOException("The project contains inconsistent linked layer information.");
                    ids[link.Number] = link.Id; numbers[link.Id] = link.Number;
                    previous = link.Layer;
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

        internal static TextureProject ReadIndex(string folder)
        {
            using (var r = new BinaryReader(new FileStream(Path.Combine(folder, IndexName), FileMode.Open,
                FileAccess.Read, FileShare.Read | FileShare.Delete)))
            {
                if (r.BaseStream.Length > MaxIndexBytes || r.ReadInt32() != Magic)
                    throw new IOException("Unrecognized project inventory.");
                int version = r.ReadInt32();
                if (version < 1 || version > Version) throw new IOException("Unrecognized project inventory version.");
                var result = new TextureProject(folder) { Revision = ReadGuid(r), OwnsFolder = true, DisplayName = ReadDisplayName(folder) };
                ReadLibraryOrigin(result);
                int count = r.ReadInt32();
                if (count < 0 || count > MaxEntries) throw new IOException("Invalid project inventory size.");
                if (version >= 6) result.LastLinkGroupNumber = r.ReadInt32();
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
                    if (version >= 6)
                    {
                        int links = r.ReadByte();
                        if (links > 16 || links > e.LayerCount) throw new IOException("Invalid linked layer count.");
                        if (links > 0)
                        {
                            e.LayerLinks = new TextureProjectLayerLink[links];
                            for (int l = 0; l < links; ++l)
                                e.LayerLinks[l] = new TextureProjectLayerLink(r.ReadByte(), ReadGuid(r), r.ReadInt32());
                        }
                    }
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
                if (version == 5 || (version >= 6 && r.ReadBoolean())) result.SelectionPayload = ReadGuid(r);
                if (version >= 6) ValidateLayerLinks(result.Entries, result.LastLinkGroupNumber);
                if (r.BaseStream.Position != r.BaseStream.Length) throw new IOException("Unexpected data after project inventory.");
                result.SkipLinkedDeleteConfirmation = result.SavedSkipLinkedDeleteConfirmation = File.Exists(Path.Combine(folder, LinkedDeletePreferenceFile));
                ReadAutosavePreferences(result);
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
