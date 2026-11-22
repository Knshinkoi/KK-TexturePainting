using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace ClothingFitPreview
{
    internal static class ProjectExportFileNames
    {
        private sealed class Name
        {
            internal string Key, Simple, Qualified;
        }

        internal static Dictionary<string,string> Build(IEnumerable<TextureProjectEntry> entries)
        {
            var names=new List<Name>();var used=Counts();
            foreach(var entry in entries)
            {
                Add(names,used,entry,entry.TextureLabel,entry.Key);
                // Older inventories do not store separate companion metadata.
                // Reserve its name so loading/unloading a linked image cannot change other filenames.
                if(entry.Property=="_MainTex")Add(names,used,entry,"overtex1",entry.Key+"/overtex1");
            }
            var qualified=Counts();
            foreach(var name in names)
            {
                if(used[name.Simple]>1)name.Simple=name.Qualified;
                Count(qualified,name.Simple);
            }
            names.Sort(delegate(Name a,Name b){return StringComparer.Ordinal.Compare(a.Key,b.Key);});
            var assigned=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result=new Dictionary<string,string>();
            foreach(var name in names)
            {
                string candidate=name.Simple;
                if(qualified[candidate]>1)
                {
                    string stem=Path.GetFileNameWithoutExtension(candidate);
                    if(stem.Length>90)stem=stem.Substring(0,90);
                    string suffix=name.Key.Substring(0,Math.Min(12,name.Key.Length));
                    string unique=stem+" - "+suffix;
                    candidate=unique+".png";
                    for(int n=1;qualified.ContainsKey(candidate)||assigned.Contains(candidate);n++)
                        candidate=unique+" - "+n.ToString(CultureInfo.InvariantCulture)+".png";
                }
                result.Add(name.Key,candidate);
                assigned.Add(candidate);
            }
            return result;
        }

        private static Dictionary<string,int> Counts(){return new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);}
        private static void Count(Dictionary<string,int> used,string value)
        {int n;used.TryGetValue(value,out n);used[value]=n+1;}
        private static void Add(List<Name> names,Dictionary<string,int> used,TextureProjectEntry e,string label,string key)
        {
            string simple=TextureProjectPngFiles.SafeName(e.Garment+" - "+label);
            string qualified=TextureProjectPngFiles.SafeName(e.Garment+" - "+label+" - "+e.Material+" slot "+(e.Slot+1).ToString(CultureInfo.InvariantCulture));
            names.Add(new Name{Key=key,Simple=simple,Qualified=qualified});
            Count(used,simple);
        }
    }
}
