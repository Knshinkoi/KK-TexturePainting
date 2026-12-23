using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using UnityEngine;

namespace ClothingFitPreview
{
    // By Claude (0.50.284): a project's paths, in their own small file next to its texture inventory (like the
    // UV edits), so older plugin versions still open the project.
    internal static class TextureProjectPathStore
    {
        private const string FileName = "paths.cfpath", UnreadableName = "paths-unreadable-";
        private const int Magic = 0x48504643, Version = 1; // "CFPH"
        private const int MaxHomes = 65536;
        private const long MaxFileBytes = 64L * 1024 * 1024;
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        internal static string PathFor(string folder) { return Path.Combine(folder, FileName); }

        internal static List<PaintPathEntry> Read(string folder, out int chosen)
        {
            chosen = -1;
            string path = PathFor(folder);
            if (!File.Exists(path)) return new List<PaintPathEntry>();
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                return Read(stream, out chosen);
        }

        // keepOld: the file there could not be read, so it is put aside instead of replaced.
        internal static void Write(string folder, List<PaintPathEntry> entries, PaintPathEntry chosen, bool keepOld)
        {
            string dest = PathFor(folder), temp = dest + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) Write(file, entries, chosen);
                if (keepOld && File.Exists(dest)) File.Move(dest, Path.Combine(folder, UnreadableName + Guid.NewGuid().ToString("N") + ".cfpath"));
                if (File.Exists(dest)) File.Replace(temp, dest, null); else File.Move(temp, dest);
            }
            finally { TryDelete(temp); }
        }

        // Part of deleting a project.
        internal static void Delete(string folder)
        {
            TryDelete(PathFor(folder));
            try { foreach (string aside in Directory.GetFiles(folder, UnreadableName + "*.cfpath")) TryDelete(aside); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        private static void TryDelete(string path)
        {
            try { File.Delete(path); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        internal static void Write(Stream output, List<PaintPathEntry> entries, PaintPathEntry chosen)
        {
            var saved = entries.FindAll(e => e.Shape.Points.Count > 0); // a path without points has nothing to keep
            var homes = new List<PaintPathHome>();
            var numbers = new Dictionary<PaintPathHome, int>();
            foreach (var entry in saved)
            {
                foreach (var point in entry.Shape.Points) NoteHome(point, homes, numbers);
                foreach (var bends in entry.Shape.Bends) foreach (var bend in bends) NoteHome(bend, homes, numbers);
            }
            var w = new BinaryWriter(output);
            w.Write(Magic); w.Write(Version); w.Write(saved.IndexOf(chosen));
            w.Write(homes.Count);
            foreach (var home in homes) { WriteText(w, home.Key); WriteText(w, home.Label); w.Write(home.Slot); }
            w.Write(saved.Count);
            foreach (var entry in saved)
            {
                if (entry.Shape.Points.Count > PaintPathList.MaxPoints) throw new IOException("“" + entry.Name + "” has too many points.");
                WriteText(w, entry.Name); w.Write(entry.Shape.Closed); w.Write(entry.Smooth); w.Write(entry.Shape.Points.Count);
                for (int i = 0; i < entry.Shape.Points.Count; i++)
                {
                    WritePoint(w, entry.Shape.Points[i], numbers);
                    var bends = i < entry.Shape.Bends.Count ? entry.Shape.Bends[i] : null;
                    w.Write(bends == null ? 0 : bends.Count);
                    if (bends != null) foreach (var bend in bends) WritePoint(w, bend, numbers);
                }
            }
            w.Flush();
            if (output.Length > MaxFileBytes) throw new IOException("The project's paths are too large.");
        }

        internal static List<PaintPathEntry> Read(Stream input, out int chosen)
        {
            var r = new BinaryReader(input);
            if (input.Length > MaxFileBytes || r.ReadInt32() != Magic) throw new IOException("unrecognized paths file");
            if (r.ReadInt32() != Version) throw new IOException("saved by a newer Texture Painting version");
            chosen = r.ReadInt32();
            var homes = new PaintPathHome[Count(r, MaxHomes)];
            for (int i = 0; i < homes.Length; i++)
            {
                homes[i] = new PaintPathHome { Key = ReadText(r), Label = ReadText(r), Slot = r.ReadInt32() };
                if (homes[i].Key.Length == 0) homes[i].Key = null;
            }
            var result = new List<PaintPathEntry>();
            int count = Count(r, PaintPathList.MaxPaths);
            for (int i = 0; i < count; i++)
            {
                var entry = new PaintPathEntry { Name = ReadText(r) };
                var shape = new PaintPath.State { Closed = r.ReadBoolean() };
                entry.Smooth = r.ReadBoolean();
                int points = Count(r, PaintPathList.MaxPoints);
                for (int p = 0; p < points; p++)
                {
                    shape.Points.Add(ReadPoint(r, homes));
                    var bends = new List<PaintPathPoint>();
                    int bent = Count(r, 64);
                    for (int b = 0; b < bent; b++) bends.Add(ReadPoint(r, homes));
                    shape.Bends.Add(bends);
                }
                bool flat = points > 0 && shape.Points[0].Flat;
                if (points == 0 || shape.Points.Exists(p => p.Flat != flat) || shape.Bends.Exists(l => l.Exists(p => p.Flat != flat)))
                    throw new IOException("invalid saved path");
                entry.Shape = shape; result.Add(entry);
            }
            if (input.Position != input.Length) throw new IOException("unexpected data after the saved paths");
            return result;
        }

        private static void NoteHome(PaintPathPoint point, List<PaintPathHome> homes, Dictionary<PaintPathHome, int> numbers)
        {
            if (point.Home == null) point.Home = new PaintPathHome();
            if (numbers.ContainsKey(point.Home)) return;
            numbers.Add(point.Home, homes.Count); homes.Add(point.Home);
        }

        private static void WritePoint(BinaryWriter w, PaintPathPoint p, Dictionary<PaintPathHome, int> numbers)
        {
            w.Write(p.Flat); w.Write(numbers[p.Home]);
            if (p.Flat) { w.Write(p.Uv.x); w.Write(p.Uv.y); return; }
            w.Write(p.Face); w.Write(p.A); w.Write(p.B); w.Write(p.C);
            w.Write(p.Bary.x); w.Write(p.Bary.y); w.Write(p.Bary.z); w.Write(p.Side < 0);
        }

        private static PaintPathPoint ReadPoint(BinaryReader r, PaintPathHome[] homes)
        {
            var p = new PaintPathPoint { Flat = r.ReadBoolean() };
            int home = r.ReadInt32();
            if (home < 0 || home >= homes.Length) throw new IOException("invalid saved path point");
            p.Home = homes[home];
            if (p.Flat)
            {
                float u = Number(r), v = Number(r);
                p.Uv = new Vector2(u, v); return p;
            }
            p.Face = r.ReadInt32(); p.A = r.ReadInt32(); p.B = r.ReadInt32(); p.C = r.ReadInt32();
            float x = Number(r), y = Number(r), z = Number(r);
            p.Bary = new Vector3(x, y, z); p.Side = r.ReadBoolean() ? -1f : 1f;
            if (p.Face < 0 || p.A < 0 || p.B < 0 || p.C < 0) throw new IOException("invalid saved path point");
            return p;
        }

        private static float Number(BinaryReader r)
        {
            float value = r.ReadSingle();
            if (float.IsNaN(value) || float.IsInfinity(value)) throw new IOException("invalid saved path point");
            return value;
        }

        private static int Count(BinaryReader r, int maximum)
        {
            int count = r.ReadInt32();
            if (count < 0 || count > maximum) throw new IOException("invalid number of saved paths");
            return count;
        }

        private static void WriteText(BinaryWriter w, string value)
        {
            byte[] bytes = Utf8.GetBytes(value ?? "");
            if (bytes.Length > 4096) throw new IOException("a path's name is too long");
            w.Write((ushort)bytes.Length); w.Write(bytes);
        }

        private static string ReadText(BinaryReader r)
        {
            int size = r.ReadUInt16();
            if (size > 4096) throw new IOException("invalid saved path name");
            byte[] bytes = r.ReadBytes(size);
            if (bytes.Length != size) throw new EndOfStreamException();
            try { return Utf8.GetString(bytes); }
            catch (DecoderFallbackException) { throw new IOException("unreadable path name"); }
        }
    }
}
