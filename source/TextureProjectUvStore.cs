using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ClothingFitPreview
{
    // By Claude (0.39.0). A project's UV edits and its "Keep UV changes on
    // character card" choice live in their own file next to the inventory, so
    // projects saved by older versions (no file) open as before: no UV edits,
    // keep ON. Older plugin versions ignore the file.
    internal sealed class TextureProjectUvEdits
    {
        internal bool KeepOnCard = true;
        // By Claude (0.49.3): "Keep normal changes on character card", separate from the UV choice.
        // Files from before 0.49.3 (version 1) used one choice for both.
        internal bool KeepNormalsOnCard = true;
        internal readonly List<UvProjectRecord> Records = new List<UvProjectRecord>();
    }

    internal static class TextureProjectUvStore
    {
        private const string FileName = "uv-edits.cfuv";
        // By Claude (0.49.3): version 2 adds the normals choice after the UV choice. It is written only
        // when the two differ, so files stay readable by older versions in every other case.
        private const int Magic = 0x56554643, Version = 2, MaxRecords = 4096;
        private const long MaxFileBytes = 256L * 1024 * 1024;
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        internal static string PathFor(TextureProject project) { return Path.Combine(project.Folder, FileName); }

        internal static TextureProjectUvEdits Read(TextureProject project)
        {
            var result = new TextureProjectUvEdits();
            if (project == null || !project.IsSaved) return result;
            string path = PathFor(project);
            if (!File.Exists(path)) return result;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            using (var reader = new BinaryReader(stream))
            {
                if (stream.Length > MaxFileBytes || reader.ReadInt32() != Magic) throw new IOException("The project's UV edits could not be read.");
                int version = reader.ReadInt32();
                if (version < 1 || version > Version) throw new IOException("The project's UV edits were saved by a newer Clothing Fit version.");
                result.KeepOnCard = reader.ReadBoolean();
                result.KeepNormalsOnCard = version >= 2 ? reader.ReadBoolean() : result.KeepOnCard;
                int count = reader.ReadInt32();
                if (count < 0 || count > MaxRecords) throw new IOException("Invalid number of saved UV edits.");
                var keys = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < count; i++)
                {
                    var record = new UvProjectRecord { Key = ReadText(reader), Label = ReadText(reader) };
                    int size = reader.ReadInt32();
                    if (size < -1 || size > stream.Length) throw new IOException("Invalid saved UV edit.");
                    if (size >= 0)
                    {
                        record.Patch = reader.ReadBytes(size);
                        if (record.Patch.Length != size) throw new EndOfStreamException();
                    }
                    if (record.Key.Length == 0 || !keys.Add(record.Key)) throw new IOException("Invalid saved UV edit key.");
                    result.Records.Add(record);
                }
                if (stream.Position != stream.Length) throw new IOException("Unexpected data after the saved UV edits.");
            }
            return result;
        }

        internal static void Write(TextureProject project, TextureProjectUvEdits edits)
        {
            if (project == null || !project.IsSaved) throw new IOException("Save the project before its UV edits.");
            if (edits.Records.Count > MaxRecords) throw new IOException("The project has too many UV edits.");
            string dest = PathFor(project), temp = dest + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                using (var writer = new BinaryWriter(file))
                {
                    bool separate = edits.KeepNormalsOnCard != edits.KeepOnCard;
                    writer.Write(Magic); writer.Write(separate ? 2 : 1); writer.Write(edits.KeepOnCard);
                    if (separate) writer.Write(edits.KeepNormalsOnCard);
                    writer.Write(edits.Records.Count);
                    foreach (var record in edits.Records)
                    {
                        WriteText(writer, record.Key); WriteText(writer, record.Label);
                        if (record.Patch == null) writer.Write(-1);
                        else { writer.Write(record.Patch.Length); writer.Write(record.Patch); }
                        if (file.Length > MaxFileBytes) throw new IOException("The project's UV edits are too large.");
                    }
                }
                if (File.Exists(dest)) File.Replace(temp, dest, null); else File.Move(temp, dest);
            }
            finally { try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }

        internal static void Delete(string folder)
        {
            try { File.Delete(Path.Combine(folder, FileName)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static void WriteText(BinaryWriter writer, string value)
        {
            byte[] bytes = Utf8.GetBytes(value ?? "");
            if (bytes.Length > 65535) throw new IOException("A UV edit identity is too long.");
            writer.Write((ushort)bytes.Length); writer.Write(bytes);
        }

        private static string ReadText(BinaryReader reader)
        {
            int size = reader.ReadUInt16();
            byte[] bytes = reader.ReadBytes(size);
            if (bytes.Length != size) throw new EndOfStreamException();
            try { return Utf8.GetString(bytes); }
            catch (DecoderFallbackException) { throw new IOException("Unreadable UV edit text."); }
        }
    }
}
