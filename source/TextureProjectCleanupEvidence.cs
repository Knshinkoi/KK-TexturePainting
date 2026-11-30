using System;
using System.Collections.Generic;
using System.IO;

namespace ClothingFitPreview
{
    internal static partial class TextureProjectStore
    {
        // This optional manifest keeps the inventory readable by older versions.
        // Each observation belongs to a single immutable payload and project key.
        private const string UntouchedFile = "untouched-textures.cfpristine";
        private const int UntouchedMagic = 0x31554643;

        private struct UntouchedProof
        {
            internal Guid Payload;
            internal long Bytes, LastWrite;
        }

        private static Dictionary<string, UntouchedProof> ReadUntouchedProofs(string folder)
        {
            var proofs = new Dictionary<string, UntouchedProof>(StringComparer.Ordinal);
            string path = Path.Combine(folder, UntouchedFile);
            try
            {
                if (!File.Exists(path)) return proofs;
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                using (var reader = new BinaryReader(file))
                {
                    if (file.Length > MaxIndexBytes || reader.ReadInt32() != UntouchedMagic)
                        throw new IOException("Invalid untouched texture inventory.");
                    int count = reader.ReadInt32();
                    if (count < 0 || count > MaxEntries) throw new IOException("Invalid untouched texture count.");
                    for (int i = 0; i < count; i++)
                    {
                        string key = ReadText(reader);
                        var proof = new UntouchedProof { Payload = ReadGuid(reader), Bytes = reader.ReadInt64(), LastWrite = reader.ReadInt64() };
                        if (key.Length == 0 || proofs.ContainsKey(key) || proof.Payload == Guid.Empty || proof.Bytes <= 0 || proof.LastWrite <= 0)
                            throw new IOException("Invalid untouched texture evidence.");
                        proofs.Add(key, proof);
                    }
                    if (file.Position != file.Length) throw new IOException("Unexpected untouched texture inventory data.");
                }
            }
            catch (IOException) { proofs.Clear(); }
            catch (UnauthorizedAccessException) { proofs.Clear(); }
            catch (ArgumentException) { proofs.Clear(); }
            return proofs;
        }

        private static bool TrySampleUntouchedPayload(TextureProject project, TextureProjectEntry entry, out UntouchedProof proof)
        {
            proof = new UntouchedProof();
            if (entry.Payload == Guid.Empty || entry.HasLayerLinks || entry.HasPaint == true || entry.LayerCount != 1) return false;
            try
            {
                var file = new FileInfo(PayloadPath(project.Folder, entry.Payload));
                if (!file.Exists || file.Length <= 0) return false;
                proof = new UntouchedProof { Payload = entry.Payload, Bytes = file.Length, LastWrite = file.LastWriteTimeUtc.Ticks };
                return true;
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private static bool SameUntouchedPayload(UntouchedProof a, UntouchedProof b)
        { return a.Payload == b.Payload && a.Bytes == b.Bytes && a.LastWrite == b.LastWrite; }

        internal static HashSet<string> ReadUntouchedPayloads(TextureProject project)
        {
            var result = new HashSet<string>(StringComparer.Ordinal);
            if (!project.IsSaved) return result;
            var proofs = ReadUntouchedProofs(project.Folder);
            foreach (var entry in project.Entries)
            {
                UntouchedProof previous, current;
                if (proofs.TryGetValue(entry.Key, out previous) && previous.Payload == entry.Payload &&
                    TrySampleUntouchedPayload(project, entry, out current) && SameUntouchedPayload(previous, current))
                    result.Add(entry.Key);
            }
            return result;
        }

        internal static void VerifyCleanupProject(TextureProject project)
        {
            if (project.IsSaved && ReadIndex(project.Folder).Revision != project.Revision)
                throw new IOException("This project changed on disk. Reopen it before removing textures.");
        }

        // The normal index was already committed. Losing this optional evidence
        // only means the next cleanup treats an unloaded texture as unverified.
        private static void UpdateUntouchedProofs(TextureProject project, IDictionary<string, Guid> witnessedUntouched)
        {
            string path = Path.Combine(project.Folder, UntouchedFile);
            string temp = Path.Combine(project.Folder, ".untouched-" + project.Revision.ToString("N") + ".tmp");
            try
            {
                if ((witnessedUntouched == null || witnessedUntouched.Count == 0) && !File.Exists(path)) return;
                var previous = ReadUntouchedProofs(project.Folder);
                var valid = new Dictionary<string, UntouchedProof>(StringComparer.Ordinal);
                foreach (var entry in project.Entries)
                {
                    Guid observed;
                    UntouchedProof old, current;
                    bool witnessed = witnessedUntouched != null && witnessedUntouched.TryGetValue(entry.Key, out observed) && observed == entry.Payload;
                    if (!witnessed && (!previous.TryGetValue(entry.Key, out old) || old.Payload != entry.Payload)) continue;
                    if (!TrySampleUntouchedPayload(project, entry, out current)) continue;
                    if (witnessed || (previous.TryGetValue(entry.Key, out old) && SameUntouchedPayload(old, current)))
                        valid.Add(entry.Key, current);
                }
                if (valid.Count == 0) { TryDeleteFile(path); return; }
                using (var writer = new BinaryWriter(new FileStream(temp, FileMode.CreateNew, FileAccess.Write)))
                {
                    writer.Write(UntouchedMagic); writer.Write(valid.Count);
                    foreach (var pair in valid)
                    {
                        WriteText(writer, pair.Key);
                        writer.Write(pair.Value.Payload.ToByteArray());
                        writer.Write(pair.Value.Bytes);
                        writer.Write(pair.Value.LastWrite);
                        if (writer.BaseStream.Length > MaxIndexBytes) throw new IOException("The untouched texture inventory is too large.");
                    }
                }
                if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            finally { TryDeleteFile(temp); }
        }
    }
}
