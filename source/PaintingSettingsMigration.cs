using System;
using System.Collections.Generic;
using System.IO;
using BepInEx.Configuration;
using BepInEx.Logging;

namespace ClothingFitPreview
{
    internal static class PaintingSettingsMigration
    {
        internal static void Initialize(ConfigFile config, ManualLogSource log)
        {
            string destination = config.ConfigFilePath;
            if (File.Exists(destination)) return;
            string legacy = Path.Combine(Path.GetDirectoryName(destination), "codex.koikatsu.clothingfitpreview.cfg");
            if (!File.Exists(legacy)) return;
            string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var settings = new List<string>();
                string section = "", lastSection = null;
                foreach (string rawLine in File.ReadAllLines(legacy))
                {
                    string line = rawLine.Trim();
                    if (line.Length == 0 || line[0] == '#') continue;
                    if (line[0] == '[' && line[line.Length - 1] == ']')
                    {
                        section = line.Substring(1, line.Length - 2);
                        continue;
                    }
                    int separator = line.IndexOf('=');
                    if (separator <= 0) continue;
                    string key = line.Substring(0, separator).Trim();
                    if (!IsPaintingSetting(section, key)) continue;
                    if (section == "Folders")
                    {
                        string path = ReadFolder(line.Substring(separator + 1).Trim());
                        if (path == null) continue;
                        // BepInEx 5 can save a UNC path literally, then read its two leading
                        // backslashes as one. Forward slashes round-trip through its converter.
                        line = key + " = " + path.Replace('\\', '/');
                    }
                    if (section != lastSection)
                    {
                        settings.Add("[" + section + "]");
                        lastSection = section;
                    }
                    settings.Add(line);
                }
                if (settings.Count == 0) return;
                File.WriteAllLines(temporary, settings.ToArray());
                try { File.Move(temporary, destination); }
                catch (IOException) { if (!File.Exists(destination)) throw; } // Concurrent Maker/Studio launch.
                config.Reload();
            }
            catch (IOException e) { if (log != null) log.LogWarning("Could not import previous painting settings: " + e.Message); }
            catch (UnauthorizedAccessException e) { if (log != null) log.LogWarning("Could not access previous painting settings: " + e.Message); }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); }
                catch (IOException e) { if (log != null) log.LogWarning("Could not clean up temporary settings: " + e.Message); }
                catch (UnauthorizedAccessException e) { if (log != null) log.LogWarning("Could not clean up temporary settings: " + e.Message); }
            }
        }

        private static bool IsPaintingSetting(string section, string key)
        {
            switch (section)
            {
                case "Folders": return key == "Projects" || key == "Exports" || key == "Brushes";
                case "General": return key == "ToggleWindow" || key == "HoldBackOtherPluginShortcuts";
                case "Appearance": return key == "SolidUI" || key == "ScaleWindowProportionally" || key == "MainWindowScale";
                case "Colors": return key.StartsWith("texture-paint-", StringComparison.Ordinal) ||
                    key.StartsWith("uv-edit-", StringComparison.Ordinal) || key == "uv-mirror-unmatched" ||
                    key == "image-mirror-lines" || key == "brush-editor-ink";
                case "Paint toolbar": case "Paint tools window": case "Layers window":
                case "Painting": case "Pen pressure": case "Reference image": return true;
                default: return false;
            }
        }

        private static string ReadFolder(string serialized)
        {
            if (serialized.Length == 0) return "";
            string decoded = TomlTypeConverter.ConvertToValue<string>(serialized);
            string path = AbsoluteOrNull(decoded);
            if (path == null && serialized.StartsWith(@"\\", StringComparison.Ordinal))
                path = AbsoluteOrNull(serialized);
            return path;
        }

        private static string AbsoluteOrNull(string path)
        {
            try
            {
                return PluginOutputPaths.AbsolutePath(path);
            }
            catch (ArgumentException) { return null; }
            catch (IOException) { return null; }
            catch (NotSupportedException) { return null; }
        }
    }
}
