using System;
using System.IO;
using BepInEx;
using BepInEx.Configuration;

namespace ClothingFitPreview
{
    internal static class PluginOutputPaths
    {
        private static ConfigEntry<string> projects, exports, brushes, borderPatterns;
        internal static string Root { get { return Path.Combine(Paths.GameRootPath, "UserData/clothing fit plugin"); } }
        internal static string TexturePainting { get { return Get(Folder.Projects); } }
        internal static string PaintingBrushes { get { return Get(Folder.Brushes); } }
        internal enum Folder { Projects, Exports, Brushes, BorderPatterns }

        internal static void Initialize(ConfigFile config)
        {
            ProjectBrowserOrder.Initialize(config);
            projects = config.Bind("Folders", "Projects", "", "Absolute folder for painting projects. Empty uses the installed game's default.");
            exports = config.Bind("Folders", "Exports", "", "Absolute folder for new PNG exports. Empty uses the default export layout.");
            brushes = config.Bind("Folders", "Brushes", "", "Absolute folder for the painting brush library. Empty uses the installed game's default.");
            borderPatterns = config.Bind("Folders", "BorderPatterns", "", "Absolute folder for border pattern images and captured patterns. Empty uses the installed game's default.");
        }

        private static ConfigEntry<string> Entry(Folder kind)
        {
            if (kind == Folder.Projects) return projects;
            if (kind == Folder.Exports) return exports;
            if (kind == Folder.Brushes) return brushes;
            if (kind == Folder.BorderPatterns) return borderPatterns;
            throw new ArgumentOutOfRangeException("kind");
        }

        internal static string AbsolutePath(string path)
        {
            path = (path ?? "").Trim().Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
            bool drive = path.Length >= 3 && char.IsLetter(path[0]) && path[1] == ':' && path[2] == Path.DirectorySeparatorChar;
            bool unc = path.StartsWith(@"\\", StringComparison.Ordinal) && !path.StartsWith(@"\\?\", StringComparison.Ordinal) && !path.StartsWith(@"\\.\", StringComparison.Ordinal);
            if (!drive && !unc) throw new ArgumentException("Choose an absolute folder path.");
            return Path.GetFullPath(path);
        }

        private static string Custom(Folder kind)
        {
            var entry = Entry(kind);
            if (entry == null || string.IsNullOrEmpty(entry.Value)) return "";
            try { return AbsolutePath(entry.Value); }
            catch (ArgumentException) { return ""; }
            catch (IOException) { return ""; }
            catch (NotSupportedException) { return ""; }
        }

        internal static bool UsesDefault(Folder kind) { return Custom(kind).Length == 0; }

        internal static string Get(Folder kind)
        {
            string custom = Custom(kind);
            if (custom.Length != 0) return custom;
            if (kind == Folder.Projects) return Path.Combine(Root, "texture painting");
            if (kind == Folder.Brushes) return Path.Combine(Root, "painting brushes");
            if (kind == Folder.BorderPatterns) return Path.GetFullPath(Path.Combine(Root, "border patterns"));
            return "";
        }

        internal static void Set(Folder kind, string path)
        {
            if (path != null)
            {
                path = AbsolutePath(path);
                if (!Directory.Exists(path)) throw new DirectoryNotFoundException("The selected folder is unavailable.");
            }
            // BepInEx interprets backslashes as escapes when reloading string settings.
            Entry(kind).Value = path == null ? "" : path.Replace('\\', '/');
        }
    }
}
