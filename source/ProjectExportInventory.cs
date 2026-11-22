using System;
using System.Collections.Generic;

namespace ClothingFitPreview
{
    internal static class ProjectExportInventory
    {
        internal sealed class Input
        {
            internal string Key, Garment, Material, Label;
            internal object Document, Companion;
            internal bool Equipped, Edited, Current;
        }

        internal sealed class Row
        {
            internal string Key, Garment, Material, Label;
            internal bool Linked, Edited, Current;
            internal readonly List<Input> Sources=new List<Input>();
        }

        internal static List<Row> Build(IEnumerable<Input> entries)
        {
            // Pick the same representative whichever slot is active and whichever subset is exported.
            var ordered=new List<Input>(entries);
            ordered.Sort(delegate(Input a,Input b){return StringComparer.Ordinal.Compare(a.Key,b.Key);});
            var rows=new List<Row>();
            var shared=new Dictionary<object,Row>();
            foreach(var input in ordered)
            {
                if(!input.Equipped || input.Document==null)continue;
                Add(shared,rows,input,input.Document,false);
                if(input.Companion!=null)Add(shared,rows,input,input.Companion,true);
            }
            rows.Sort(delegate(Row a,Row b){
                int cmp=StringComparer.OrdinalIgnoreCase.Compare(a.Garment,b.Garment);
                if(cmp==0)cmp=StringComparer.OrdinalIgnoreCase.Compare(a.Material,b.Material);
                if(cmp==0)cmp=StringComparer.OrdinalIgnoreCase.Compare(a.Label,b.Label);
                return cmp!=0?cmp:StringComparer.Ordinal.Compare(a.Key,b.Key);
            });
            return rows;
        }

        private static void Add(Dictionary<object,Row> shared,List<Row> rows,Input input,object image,bool linked)
        {
            Row row;
            if(!shared.TryGetValue(image,out row))
            {
                row=new Row{Key=input.Key+(linked?"/overtex1":""),Garment=input.Garment,Material=input.Material,
                    Label=linked?"overtex1":input.Label,Linked=linked};
                rows.Add(row);
                shared.Add(image,row);
            }
            row.Sources.Add(input);
            row.Edited|=input.Edited;
            row.Current|=input.Current;
        }
    }
}
