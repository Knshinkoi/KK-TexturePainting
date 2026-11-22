using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private List<ProjectExportItem> exportChecklist;
        private readonly HashSet<string> checkedExportKeys = new HashSet<string>();
        private int checklistWardrobe;

        private void CloseExportChecklist()
        {
            exportChecklist=null;
            checkedExportKeys.Clear();
        }

        private void OpenExportChecklist()
        {
            CloseExportChecklist();
            exportChecklist=ListLoadedExports();
            checklistWardrobe=wardrobeFingerprint;
            foreach(var item in exportChecklist)
                if(item.Current)checkedExportKeys.Add(item.Key);
        }

    }
}
