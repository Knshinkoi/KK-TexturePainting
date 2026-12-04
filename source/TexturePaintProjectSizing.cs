using System;
using System.Collections.Generic;
using UnityEngine;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        // This UI snapshot retains names and dimensions only. Closing a texture
        // must release its layer/history memory even when the canvas is collapsed.
        private sealed class ProjectSizePlan
        {
            internal int Targets,Shrink,Grow,Match;
            internal readonly List<string> Entries=new List<string>();
            internal readonly List<string> Large=new List<string>();
            internal bool Offer { get { return Targets>1 && Shrink+Grow>0; } }
            internal string Summary { get { return Shrink+" will shrink · "+Grow+" will grow · "+Match+" already match."; } }
        }
        private ProjectSizePlan projectSizes=new ProjectSizePlan();

        private ProjectSizePlan PlanProjectSizes(List<ProjectExportInventory.Row> rows,List<TexturePaintDocument> changed)
        {
            var plan=new ProjectSizePlan();
            foreach(var row in rows)
            {
                if(row.Linked)continue; // Always resize a linked image with its main texture.
                NamedTexture edit=null;
                foreach(var source in row.Sources)
                {
                    var candidate=namedTextures[source.Key];
                    if(!candidate.CleanupHidden && HasMeaningfulTextureEdit(candidate)){edit=candidate;break;}
                }
                if(edit==null)continue;
                TexturePaintDocument root=edit.Edit.Document;
                plan.Targets++;
                bool needsResize=false;
                for(var image=root;image!=null;image=image.Companion)
                {
                    int w,h;
                    TexturePaintDocument.StandardDimensions(image.Width,image.Height,out w,out h);
                    var label=edit.Info.Garment+" · "+edit.Info.Mesh+" · Slot "+(edit.Info.Slot+1)+" · "+edit.Info.Material+" · "+(image==root?row.Label:"overtex1");
                    string size=image.Width+" × "+image.Height;
                    plan.Entries.Add(row.Key+"|"+label+"|"+size);
                    if(w==image.Width && h==image.Height){plan.Match++;continue;}
                    needsResize=true;
                    if((long)w*h<(long)image.Width*image.Height){plan.Shrink++;plan.Large.Add(label+" ("+size+")");}
                    else plan.Grow++;
                }
                if(needsResize && changed!=null)changed.Add(root);
            }
            return plan;
        }

        private void RequestProjectResize()
        {
            CheckProjectIdle();
            var project=activeProject;
            var reviewed=PlanProjectSizes(ProjectExportRows(),null);
            if(!reviewed.Offer){nextExportCount=0;return;}
            AskProject("Standardize edited textures?",reviewed.Summary+"\nAll edited textures on equipped items are included, even hidden garments. Each image keeps its proportions. One Undo restores the old sizes and pixels.",
                "Standardize textures",delegate {
                    CheckProjectIdle();
                    var changed=new List<TexturePaintDocument>();
                    var current=PlanProjectSizes(ProjectExportRows(),changed);
                    if(activeProject!=project || current.Entries.Count!=reviewed.Entries.Count)
                        throw new InvalidOperationException("The equipped texture edits changed. Review their sizes again.");
                    for(int i=0;i<current.Entries.Count;i++)
                        if(current.Entries[i]!=reviewed.Entries[i])throw new InvalidOperationException("An edited texture changed. Review its size again.");
                    var installs=TexturePaintDocument.PrepareStandardResizes(changed,EnsureWorkspaceGrowth,WorkspacePixelBudget-WorkspaceBytes(true));
                    multiHistory.ApplyPreparedResizes(changed,installs,HistoryDocument);
                    RefreshResizedPreviews(changed.Contains(document));
                    Message("Standardized textures on equipped items. "+reviewed.Shrink+" reduced · "+reviewed.Grow+" enlarged. Undo restores the previous sizes and pixels.");
                },null,null);
        }

        private static bool Oversized(TexturePaintDocument image)
        {
            if(image==null || (long)image.Width*image.Height<=2048L*2048)return false;
            int w,h;TexturePaintDocument.StandardDimensions(image.Width,image.Height,out w,out h);
            return image.Width!=w || image.Height!=h;
        }

        private void DrawTextureSizing(UiTheme theme)
        {
            RefreshExportCount();
            var plan=projectSizes;
            bool before=GUI.enabled;
            bool mayResize=before && !BakeDecisionPending;
            bool mainLarge=Oversized(document), linkedLarge=Oversized(document.Companion);
            GUILayout.BeginHorizontal();
            GUI.enabled=mayResize && document.CanResize(true);
            if(GUILayout.Button(new GUIContent("×2 resolution — "+(document.Width*2)+" × "+(document.Height*2),"Double this texture's width and height along with its layers and linked overtex1. Maximum 4096 pixels per side. Undo restores the old sizes and pixels.")))Attempt(delegate{ResizePaintingTexture(true);});
            GUI.enabled=mayResize && document.CanResize(false);
            if(GUILayout.Button(new GUIContent("½ resolution — "+Math.Max(1,document.Width/2)+" × "+Math.Max(1,document.Height/2),"Halve this texture and its linked layers. This uses fewer pixels. Fine details can be lost. Undo restores the old sizes and pixels."),plan.Targets<=1 && (mainLarge||linkedLarge)?theme.PendingWrappedButton:theme.WrappedButton))
                Attempt(delegate{ResizePaintingTexture(false);});
            GUI.enabled=mayResize;
            if(plan.Offer && GUILayout.Button(new GUIContent("Standardize edited textures on equipped items",
                plan.Summary+" Aim for the pixel count of 2048 × 2048, up to 4096 on either side. Includes equipped items hidden on the character. Shared images count once. Review before applying."),
                plan.Shrink>0?theme.PendingWrappedButton:theme.WrappedButton))
                RunProjectCommand(RequestProjectResize);
            GUILayout.EndHorizontal();
            GUI.enabled=before;
            if(plan.Large.Count>0)
                GUILayout.Label(new GUIContent("Oversized texture"+(plan.Large.Count==1?"":"s")+" on equipped items: "+string.Join(", ",plan.Large.ToArray()),
                    "These textures use more pixels than a 2048 × 2048 image. Painting may take longer and use more memory."),InspectionWarning(theme));
            else if(mainLarge||linkedLarge)
                GUILayout.Label(new GUIContent("Large texture: "+(target?target.name+" · ":"")+(mainLarge?document.Property:"linked overtex1")+" exceeds the pixel count of 2048 × 2048.",
                    "Use half resolution to reduce processing and memory use for this texture. Undo restores the previous size."),InspectionWarning(theme));
        }
    }
}
