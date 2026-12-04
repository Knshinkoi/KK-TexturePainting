using System;
using System.Collections.Generic;
using GUILayout = ClothingFitPreview.ExplainedGUILayout;
using UnityEngine;

namespace ClothingFitPreview
{
    internal sealed partial class TexturePaintingPanel
    {
        private readonly HashSet<Renderer> countedGroupMeshes = new HashSet<Renderer>();
        private readonly HashSet<int> countedGroupGarments = new HashSet<int>();

        private static readonly GUIContent[] MultiTools = {
            new GUIContent("Paint   Q","Click or drag across checked pieces. The brush reaches fabric through alpha-mask holes. At a cutout edge it paints slightly past the visible border to keep the stroke continuous. Solid fabric still blocks the brush."),
            new GUIContent("Eraser   W","Drag to erase paint across checked pieces, including fabric visible through a cutout. Erasing extends slightly past the cutout edge so a thin line of paint does not remain. The base textures are protected."),
            new GUIContent("Smear   E","Drag to pull existing paint across joined checked pieces. Turn on Wrap around surface to make the brush follow curved fabric. The painting engine panel shows which engine handled your last stroke."),
            // By Claude (0.43.55): Blur softens existing paint across checked pieces (CPU).
            new GUIContent("Blur   A","Drag to soften paint already on the checked pieces: hard edges, jagged lines and noise. It blends neighbouring pixels instead of adding paint. Blur strength and Blur amount set how much."),
            // By Claude (0.43.49): the eyedropper works the same as in single-mesh painting.
            new GUIContent("Eyedropper   D", EyedropperToolHint)
        };
        // By Claude (0.43.49): tool number for each multi-mesh button above.
        private static readonly int[] MultiToolIds = { 0, 1, 4, 5, 3 };

        private void DrawWorkMultiToggle(UiTheme theme)
        {
            bool before=GUI.enabled;
            bool allowed=!UvEditing; // By Claude (0.43.87, 0.43.89): selected areas and faces may stay on
            GUI.enabled=before && allowed;
            string help=allowed ? "Turn on to include the current eligible material and restore your checklist. With one material slot checked, the brush uses the single-mesh tools on the material open in 2D. With two or more slots checked, on one mesh or several, strokes reach all checked materials." :
                uvResumeMulti ? "Paused while the UV editor is open. It turns back on, with your checklist, when you close the editor." :
                "Close the UV editor before changing the checklist mode.";
            // By Claude (0.50.121): shown ticked while paused for the UV editor.
            bool requested=GUILayout.Toggle(MultiMeshPainting || uvResumeMulti,new GUIContent(uvResumeMulti?"Paint across multiple meshes (paused for UV editing)":"Paint across multiple meshes",help),theme.MultiMeshModeToggle);
            if(uvResumeMulti)requested=MultiMeshPainting;
            GUI.enabled=before;
            if(requested!=MultiMeshPainting)Attempt(delegate{ SetMultiPaint(requested); });
        }

        private static string CleanMultiMaterialName(string name)
        { return OriginalSendMaterialName(name.Replace(" (Instance)","").Replace(" [CF temporary paint preview]","")); }

        private string MultiPreviewName()
        { return target ? target.name+" / Slot "+(slot+1)+" · "+CleanMultiMaterialName(PaintingMaterialName()) : "Choose a texture"; }

        private int CountWorkGroupMeshes(WorkGarment garment)
        {
            if(!MultiMeshPainting || multiTargets.Count==0)return 0;
            countedGroupMeshes.Clear();
            foreach(var part in garment.Targets)
                if(WorkChecklistChecked(part.Renderer,part.Slot))countedGroupMeshes.Add(part.Renderer);
            int count=countedGroupMeshes.Count;
            countedGroupMeshes.Clear();
            return count;
        }

        private string MultiTargetSummary()
        {
            if(multiTargets.Count==0)return "Choose a mesh to paint on";
            countedGroupMeshes.Clear();countedGroupGarments.Clear();
            int others=0;
            foreach(var item in multiTargets)
            {
                if(!countedGroupMeshes.Add(item.Renderer))continue;
                int clothingSlot;
                if(workRendererSlots.TryGetValue(item.Renderer,out clothingSlot))countedGroupGarments.Add(clothingSlot);
                else others++;
            }
            int garments=countedGroupGarments.Count,meshes=countedGroupMeshes.Count;
            countedGroupMeshes.Clear();
            string owners=garments>0 ? garments+(garments==1?" garment":" garments") : "";
            if(others>0 && garments>0)owners+=" + "+others+(others==1?" other mesh":" other meshes");
            if(multiTargets.Count==1)return "Single-mesh painting · 1 checked material slot"; // By Claude (0.50.119): two slots of one mesh paint together
            return (garments>1 || meshes>1 ? "Painting across " : "Painting on ")+(owners.Length>0?owners+" · ":"")+
                meshes+(meshes==1?" mesh":" meshes")+" · "+multiTargets.Count+(multiTargets.Count==1?" material slot":" material slots");
        }

        private void DrawWorkGroupSummary(UiTheme theme)
        {
            if(!MultiMeshPainting)return;
            WorkGarments();
            string summary=MultiTargetSummary();
            if(checklistBounds.width>0)GUILayout.Label(summary,theme.Heading);
            else
            {
                GUILayout.BeginHorizontal();
                GUILayout.BeginVertical();
                GUILayout.Label(summary,theme.Heading);
                if (checklistOpen) DrawChecklist(theme,true);
                GUILayout.EndVertical();
                if (GUILayout.Button(ChecklistToggleContent(false),theme.WrappedButton,
                    GUILayout.Width(ChecklistHandleWidth),GUILayout.Height(checklistOpen ? ChecklistHandleHeight : 25f)))
                    checklistToggleRequested = true;
                GUILayout.EndHorizontal();
            }
        }
    }
}
