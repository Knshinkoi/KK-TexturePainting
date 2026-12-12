using System;
using System.IO;
using System.Runtime.InteropServices;

namespace ClothingFitPreview
{
    internal static partial class TextureProjectStore
    {
        private const string ExportLeafFile = "project.cfexportfolder";
        private const string ExportOwnerFile = ".cfexportowner";

        [DllImport("kernel32.dll", EntryPoint="MoveFileExW", CharSet=CharSet.Unicode, SetLastError=true)]
        private static extern bool MoveProjectDirectory(string source, string destination, uint flags);

        private static string ValidProjectName(string name)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0 || name.Length > 70 || name[0] == '.' || name.EndsWith(".") ||
                name.IndexOfAny(Path.GetInvalidFileNameChars()) != -1 || IsDeviceName(name))
                throw new IOException("Choose a project name of up to 70 characters that Windows can use as a folder name.");
            return name;
        }

        private static void WriteSmallFile(string path, string value)
        {
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, value);
                if (File.Exists(path)) File.Replace(temporary,path,null);
                else File.Move(temporary,path);
            }
            finally { TryDeleteFile(temporary); }
        }

        private static string ReadSmallFile(string path)
        {
            using (var file = new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete))
            {
                if (file.Length>1024) throw new IOException("The export folder marker is invalid.");
                using (var reader = new StreamReader(file)) return reader.ReadToEnd();
            }
        }

        private static void RememberExistingExports(string folder)
        {
            string root = PluginOutputPaths.Get(PluginOutputPaths.Folder.Exports);
            string marker=Path.Combine(folder,ExportLeafFile);
            if (root.Length==0 || File.Exists(marker)) return;
            if (Directory.Exists(Path.Combine(root,Path.GetFileName(folder))))
                ExternalExportFolder(folder,root,true);
            else WriteSmallFile(marker,Path.GetFileName(folder));
        }

        // Custom exports can live on a different drive. Keep their stable leaf with
        // the project and mark its destination so reusing an old project name is safe.
        internal static string ExternalExportFolder(string folder, string root, bool create)
        {
            string marker = Path.Combine(folder,ExportLeafFile);
            string leaf = File.Exists(marker) ? ReadSmallFile(marker) : Path.GetFileName(folder);
            if (String.IsNullOrEmpty(leaf) || leaf.Length > 255 || leaf != Path.GetFileName(leaf) ||
                leaf.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || leaf.EndsWith(".") || leaf.EndsWith(" ") || IsDeviceName(leaf))
                throw new IOException("The project's saved export folder name is invalid.");
            Guid id = TextureProjectLibrary.Identity(folder,create);
            string basis = leaf;
            for (int attempt = 0; ; attempt++)
            {
                string path = Path.Combine(root,leaf);
                string owner = Path.Combine(path,ExportOwnerFile);
                if (create)
                {
                    Directory.CreateDirectory(path);
                    if (!File.Exists(owner))
                    {
                        string temp = owner + "." + Guid.NewGuid().ToString("N") + ".tmp";
                        try
                        {
                            File.WriteAllText(temp,id.ToString("N"));
                            try { File.Move(temp,owner); }
                            catch (IOException) { if (!File.Exists(owner)) throw; }
                        }
                        finally { TryDeleteFile(temp); }
                    }
                }
                if (!File.Exists(owner) || ReadSmallFile(owner) == id.ToString("N"))
                {
                    if (create && (!File.Exists(marker) || attempt > 0)) WriteSmallFile(marker,leaf);
                    return path;
                }
                leaf = basis + " (" + (attempt + 2) + ")";
            }
        }
    }
}
