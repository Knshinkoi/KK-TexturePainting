using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace ClothingFitPreview
{
    internal sealed class TextureProjectPngPlan
    {
        internal readonly string Folder;
        internal readonly ReadOnlyCollection<string> Names;
        internal readonly TextureProjectPngFiles.Destination[] Originals;
        internal readonly int CollisionCount;

        internal TextureProjectPngPlan(string folder,List<string> names,TextureProjectPngFiles.Destination[] originals,int collisions)
        {
            Folder=folder;Names=names.AsReadOnly();Originals=originals;CollisionCount=collisions;
        }
    }

    internal static class TextureProjectPngFiles
    {
        internal struct Destination
        {
            internal bool FilePresent,DirectoryPresent;
            private long length,modified;
            internal bool Occupied { get { return FilePresent || DirectoryPresent; } }

            internal static Destination Read(string path)
            {
                var info=new FileInfo(path);
                if(info.Exists)
                    return new Destination{FilePresent=true,length=info.Length,modified=info.LastWriteTimeUtc.Ticks};
                return new Destination{DirectoryPresent=Directory.Exists(path)};
            }
            internal bool Matches(string path)
            {
                Destination other=Read(path);
                return FilePresent==other.FilePresent && DirectoryPresent==other.DirectoryPresent &&
                       length==other.length && modified==other.modified;
            }
        }

        internal static string SafeName(string label)
        {
            string stem=(label??"").Trim();
            if(stem.EndsWith(".png",StringComparison.OrdinalIgnoreCase))stem=stem.Substring(0,stem.Length-4);
            foreach(char invalid in Path.GetInvalidFileNameChars())stem=stem.Replace(invalid,'_');
            if(stem.Length>120)stem=stem.Substring(0,120);
            stem=stem.Trim().TrimEnd(' ','.');
            if(stem.Length==0)stem="Texture";
            string first=stem.Split('.')[0].TrimEnd().ToUpperInvariant();
            if(first=="CON" || first=="PRN" || first=="AUX" || first=="NUL" || first=="CONIN$" || first=="CONOUT$" ||
                (first.Length==4 && (first.StartsWith("COM",StringComparison.Ordinal)||first.StartsWith("LPT",StringComparison.Ordinal)) &&
                 "123456789¹²³".IndexOf(first[3])>=0))stem="_"+stem;
            return stem+".png";
        }

        private static string Numbered(string name,int number)
        {
            return Path.GetFileNameWithoutExtension(name)+" ("+number.ToString(CultureInfo.InvariantCulture)+").png";
        }

        internal static TextureProjectPngPlan Plan(string exportFolder,IList<string> names)
        {
            if(names==null || names.Count==0)throw new ArgumentException("Choose at least one texture to export.");
            string folder=Path.GetFullPath(exportFolder);
            var result=new List<string>();
            var requested=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(string name in names)requested.Add(SafeName(name));
            var assigned=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var originals=new Destination[names.Count];
            int collisions=0;
            foreach(string raw in names)
            {
                string name=SafeName(raw), candidate=name;
                if(!assigned.Add(candidate))
                {
                    for(int n=1;;n++)
                    {
                        candidate=Numbered(name,n);
                        if(!requested.Contains(candidate) && assigned.Add(candidate))break;
                    }
                }
                Destination current=Destination.Read(Path.Combine(folder,candidate));
                originals[result.Count]=current;
                if(current.Occupied)collisions++;
                result.Add(candidate);
            }
            return new TextureProjectPngPlan(folder,result,originals,collisions);
        }

        internal static string[] Write(TextureProjectPngPlan plan,bool keepBoth,Func<int,byte[]> encode)
        {
            if(plan==null || encode==null)throw new ArgumentNullException();
            string id;
            using(var sha=SHA256.Create())
                id=BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(plan.Folder.TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant())));
            // Maker and Studio may have the same export folder open at once.
            using(var gate=new Mutex(false,"ClothingFit-PNG-"+id))
            {
                bool acquired;
                try { acquired=gate.WaitOne(0,false); }
                catch(AbandonedMutexException) { acquired=true; }
                if(!acquired)throw new IOException("Another export is writing to this folder. Try again when it finishes.");
                try { return WriteLocked(plan,keepBoth,encode); }
                finally { gate.ReleaseMutex(); }
            }
        }

        private static string[] WriteLocked(TextureProjectPngPlan plan,bool keepBoth,Func<int,byte[]> encode)
        {
            var used=new HashSet<string>(plan.Names,StringComparer.OrdinalIgnoreCase);
            var paths=new string[plan.Names.Count];
            var expected=new Destination[paths.Length];
            for(int i=0;i<paths.Length;i++)
            {
                string name=plan.Names[i], path=Path.Combine(plan.Folder,name);
                Destination original=plan.Originals[i];
                if(keepBoth && (original.Occupied || Destination.Read(path).Occupied))
                {
                    for(int n=1;;n++)
                    {
                        string candidate=Numbered(name,n);
                        path=Path.Combine(plan.Folder,candidate);
                        if(!used.Contains(candidate) && !Destination.Read(path).Occupied){used.Add(candidate);break;}
                    }
                }
                else
                {
                    if(!original.Matches(path))throw Changed(path);
                    if(original.DirectoryPresent)throw new IOException("A folder has the same name as an exported PNG. Choose Keep both.");
                    expected[i]=original;
                }
                paths[i]=path;
            }
            Directory.CreateDirectory(plan.Folder);
            TexturePaintExportFiles.Write(paths,encode,delegate(int i)
            {
                if(!expected[i].Matches(paths[i]))throw Changed(paths[i]);
                return expected[i].FilePresent;
            });
            return paths;
        }

        private static IOException Changed(string path)
        {
            return new IOException("The export folder changed. Start the export again to review "+Path.GetFileName(path)+".");
        }
    }
}
